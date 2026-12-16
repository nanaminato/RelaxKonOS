using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Settings;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed partial class EnvironmentPageViewModel : SettingsPageViewModel
{
    private readonly IHostEnvironmentService _service;
    private readonly IAuthSession _session;
    private HostSettingsConnection? _connection;
    private HostEnvironmentSnapshot? _snapshot;
    private HostEnvironmentSnapshot? _userSnapshot;
    private HostEnvironmentSnapshot? _machineSnapshot;
    private readonly List<EnvironmentMutation> _draft = new();
    private CancellationTokenSource _lifetime = new();
    private bool _submitted, _disposed;
    public EnvironmentPageViewModel(ShellSettings settings, IHostEnvironmentService service, IAuthSession session) : base(settings, null)
    { _service = service; _session = session; session.StateChanged += SessionChanged; }
    public override string Route => "environment";
    public override string DisplayNameKey => "settings.environment.title";
    public override string DisplayName => "Environment variables";
    public Func<HostSettingsConnection, SettingsScope, HostElevationCapability, Task<bool>>? RequestAuthorizationAsync { get; set; }
    public Func<SettingsScope, EnvironmentVariable?, Task<EnvironmentMutation?>>? RequestEnvironmentMutationAsync { get; set; }
    public Func<SettingsScope, EnvironmentVariable, Task<bool>>? RequestEnvironmentDeletionConfirmationAsync { get; set; }
    public Action? RequestClose { get; set; }
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _machineScope;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string _variableName = "";
    [ObservableProperty] private string _variableValue = "";
    [ObservableProperty] private bool _expandString;
    [ObservableProperty] private EnvironmentVariable? _selectedVariable;
    [ObservableProperty] private IReadOnlyList<EnvironmentVariable> _variables = Array.Empty<EnvironmentVariable>();
    [ObservableProperty] private IReadOnlyList<EnvironmentVariable> _userVariables = Array.Empty<EnvironmentVariable>();
    [ObservableProperty] private IReadOnlyList<EnvironmentVariable> _systemVariables = Array.Empty<EnvironmentVariable>();
    [ObservableProperty] private EnvironmentVariable? _selectedUserVariable;
    [ObservableProperty] private EnvironmentVariable? _selectedSystemVariable;
    [ObservableProperty] private string _draftText = "";
    [ObservableProperty] private LocalizedStatus _statusText;
    [ObservableProperty] private string _problemCode = "";
    public SettingsScope Scope => MachineScope ? SettingsScope.HostMachine : SettingsScope.HostUser;
    public bool CanEdit => !IsBusy && !_submitted && _snapshot is not null;
    private bool CanEditUser => CanEdit && SelectedUserVariable is not null;
    private bool CanEditSystem => CanEdit && SelectedSystemVariable is not null;
    private bool CanEditSelection => CanEdit && SelectedVariable is not null;
    public bool CanLoad => !IsBusy && _draft.Count == 0 && !_submitted;
    public bool CanChangeScope => CanLoad;
    public bool CanApply => CanEdit && _draft.Count > 0;
    public string TargetText => _connection is null ? "" : _connection.ServiceId + " · " + _session.CurrentUser?.Username + " · " + _snapshot?.Target.ResourceId;
    public string ScopeHeading => MachineScope
        ? IsLinuxPamEnvironment
            ? T("settings.environment.pam_login_environment", "PAM login environment")
            : T("settings.environment.system_variables", "System variables")
        : T("settings.environment.user_variables", "User variables");
    public bool IsWindowsEnvironment => _userSnapshot is not null && !_userSnapshot.CaseSensitiveNames;
    public bool IsNotWindowsEnvironment => !IsWindowsEnvironment;
    public bool IsLinuxPamEnvironment => _snapshot?.Provider == "linux-pam-environment";
    public string EnvironmentEffectText => _snapshot?.EffectiveState == SettingsEffectiveState.NewLogin
        ? T("settings.environment.pam_login_effect", "Changes apply to new login sessions and new ordinary RelaxKonOS terminals. Existing processes and system services are unchanged.")
        : T("settings.environment.effect", "Saved changes affect new processes. Running processes retain their environment.");
    /// <summary>True only after the administrator grant has succeeded and the unmasked snapshot is loaded.</summary>
    public bool HasLoadedEnvironment => _snapshot is not null;
    public string SelectedDetails => SelectedVariable is not { } value ? "" : value.ValueKind + " · " + value.Source + Environment.NewLine
        + (value.ExpandedPreview ?? "") + Environment.NewLine + string.Join(Environment.NewLine, value.Warnings);
    partial void OnIsBusyChanged(bool value) => Update();
    partial void OnFilterChanged(string value) => RefreshVariables();
    partial void OnMachineScopeChanged(bool value)
    {
        if (IsWindowsEnvironment)
        {
            _snapshot = value ? _machineSnapshot : _userSnapshot;
            OnPropertyChanged(nameof(ScopeHeading));
            return;
        }
        Clear();
        OnPropertyChanged(nameof(ScopeHeading));
    }
    partial void OnSelectedVariableChanged(EnvironmentVariable? value)
    {
        VariableName = value?.Name ?? "";
        VariableValue = value?.RawValue ?? "";
        ExpandString = value?.ValueKind == EnvironmentValueKind.ExpandString;
        OnPropertyChanged(nameof(SelectedDetails));
        EditVariableCommand.NotifyCanExecuteChanged();
        DeleteVariableCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedUserVariableChanged(EnvironmentVariable? value)
    {
        EditUserVariableCommand.NotifyCanExecuteChanged();
        DeleteUserVariableCommand.NotifyCanExecuteChanged();
        if (value is null)
        {
            if (Scope == SettingsScope.HostUser) SelectedVariable = null;
            return;
        }
        SelectWindowsScope(SettingsScope.HostUser, value);
    }
    partial void OnSelectedSystemVariableChanged(EnvironmentVariable? value)
    {
        EditSystemVariableCommand.NotifyCanExecuteChanged();
        DeleteSystemVariableCommand.NotifyCanExecuteChanged();
        if (value is null)
        {
            if (Scope == SettingsScope.HostMachine) SelectedVariable = null;
            return;
        }
        SelectWindowsScope(SettingsScope.HostMachine, value);
    }

    /// <summary>Open the machine store first. Windows elevation expands to both registry stores;
    /// Linux has only the explicitly supported PAM machine-login store.</summary>
    public Task InitializeAsync() => !CanLoad ? Task.CompletedTask : RunAsync(async ct =>
    {
        Clear();
        _connection = null;
        var connection = _service.CaptureConnection();
        _connection = connection;
        if (!await Authorize(connection, SettingsScope.HostMachine, HostElevationCapability.HostEnvironmentRead, ct)) return;
        await LoadHostScopesAsync(connection, ct);
        StatusText = T("settings.host_time.loaded", "Loaded");
    });

    private async Task LoadHostScopesAsync(HostSettingsConnection connection, CancellationToken ct)
    {
        var machine = await _service.ReadAsync(connection, SettingsScope.HostMachine, ct);
        VerifyConnection(connection, ct);
        if (machine.Target.Scope != SettingsScope.HostMachine)
            throw new InvalidOperationException("settings.environment.identity_mismatch");
        if (machine.CaseSensitiveNames)
        {
            MachineScope = true;
            _snapshot = machine;
            _userSnapshot = _machineSnapshot = null;
            RefreshVariables();
            OnPropertyChanged(nameof(IsWindowsEnvironment));
            OnPropertyChanged(nameof(IsNotWindowsEnvironment));
            OnPropertyChanged(nameof(IsLinuxPamEnvironment));
            OnPropertyChanged(nameof(EnvironmentEffectText));
            OnPropertyChanged(nameof(ScopeHeading));
            return;
        }
        var user = await _service.ReadAsync(connection, SettingsScope.HostUser, ct);
        VerifyConnection(connection, ct);
        if (user.Target.Scope != SettingsScope.HostUser || user.CaseSensitiveNames || user.Provider != machine.Provider)
            throw new InvalidOperationException("settings.environment.identity_mismatch");
        _userSnapshot = user;
        _machineSnapshot = machine;
        SelectedUserVariable = SelectedSystemVariable = null;
        RefreshVariables();
        SelectWindowsScope(SettingsScope.HostUser, null);
        OnPropertyChanged(nameof(IsWindowsEnvironment));
        OnPropertyChanged(nameof(IsNotWindowsEnvironment));
        OnPropertyChanged(nameof(IsLinuxPamEnvironment));
        OnPropertyChanged(nameof(EnvironmentEffectText));
    }

    private void SelectWindowsScope(SettingsScope scope, EnvironmentVariable? variable)
    {
        MachineScope = scope == SettingsScope.HostMachine;
        _snapshot = scope == SettingsScope.HostMachine ? _machineSnapshot : _userSnapshot;
        SelectedVariable = variable;
        if (variable is null)
        {
            VariableName = "";
            VariableValue = "";
        }
        RefreshPath();
        Update();
    }
    [RelayCommand(CanExecute = nameof(CanLoad))]
    private Task LoadAsync() => InitializeAsync();

    private void VerifyConnection(HostSettingsConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed || connection != Connection()) throw new InvalidOperationException("settings.connection_changed");
    }

    private void VerifyPlan(HostSettingsConnection connection, HostEnvironmentSnapshot baseline, SettingsPlan plan, CancellationToken ct)
    {
        VerifyConnection(connection, ct);
        if (plan.PlanId == Guid.Empty || plan.Target != baseline.Target || plan.ExpectedRevision != baseline.Revision
            || plan.RequiredCapability != HostElevationCapability.HostEnvironmentChange || plan.AuthorizationTarget != baseline.Target.ResourceId)
            throw new InvalidOperationException("settings.environment.identity_mismatch");
    }

    private void VerifyReceipt(HostSettingsConnection connection, SettingsPlan plan, SettingsOperation operation, CancellationToken ct)
    {
        VerifyConnection(connection, ct);
        if (operation.OperationId != plan.PlanId || operation.Target != plan.Target || operation.SettingId != "host.environment")
            throw new InvalidOperationException("settings.operation_mismatch");
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task NewUserVariableAsync() => EditEnvironmentVariableAsync(SettingsScope.HostUser, null);
    [RelayCommand(CanExecute = nameof(CanEditUser))]
    private Task EditUserVariableAsync() => EditEnvironmentVariableAsync(SettingsScope.HostUser, SelectedUserVariable);
    [RelayCommand(CanExecute = nameof(CanEditUser))]
    private Task DeleteUserVariableAsync() => DeleteEnvironmentVariableAsync(SettingsScope.HostUser, SelectedUserVariable);
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task NewSystemVariableAsync() => EditEnvironmentVariableAsync(SettingsScope.HostMachine, null);
    [RelayCommand(CanExecute = nameof(CanEditSystem))]
    private Task EditSystemVariableAsync() => EditEnvironmentVariableAsync(SettingsScope.HostMachine, SelectedSystemVariable);
    [RelayCommand(CanExecute = nameof(CanEditSystem))]
    private Task DeleteSystemVariableAsync() => DeleteEnvironmentVariableAsync(SettingsScope.HostMachine, SelectedSystemVariable);

    private Task EditEnvironmentVariableAsync(SettingsScope scope, EnvironmentVariable? variable) => RunAsync(async ct =>
    {
        if (!IsWindowsEnvironment || RequestEnvironmentMutationAsync is null) return;
        var mutation = await RequestEnvironmentMutationAsync(scope, variable);
        if (mutation is not { } edit) return;
        await ApplyEnvironmentMutationAsync(scope, edit, ct);
    });

    private Task DeleteEnvironmentVariableAsync(SettingsScope scope, EnvironmentVariable? variable) => RunAsync(async ct =>
    {
        if (!IsWindowsEnvironment || variable is null) return;
        if (RequestEnvironmentDeletionConfirmationAsync is null || !await RequestEnvironmentDeletionConfirmationAsync(scope, variable)) return;
        await ApplyEnvironmentMutationAsync(scope, new EnvironmentMutation(variable.Name, EnvironmentMutationKind.Delete), ct);
    });

    private async Task ApplyEnvironmentMutationAsync(SettingsScope scope, EnvironmentMutation mutation, CancellationToken ct)
    {
        var baseline = scope == SettingsScope.HostMachine ? _machineSnapshot : _userSnapshot;
        if (baseline is null) return;
        var change = new EnvironmentChangeSet([mutation], ConfirmHighImpact: true);
        if (EnvironmentValidation.Validate(change, windows: true) is { } error) throw new InvalidOperationException(error);
        var connection = Connection();
        ct.ThrowIfCancellationRequested();
        if (!await Authorize(connection, scope, HostElevationCapability.HostEnvironmentChange, ct)) return;
        var plan = await _service.PreviewAsync(connection, new EnvironmentPreviewRequest(scope, baseline.Revision, Guid.NewGuid().ToString("N"), change), ct);
        VerifyPlan(connection, baseline, plan, ct);
        _submitted = true;
        try
        {
            var operation = await _service.ApplyAsync(connection, plan.PlanId, ct);
            VerifyReceipt(connection, plan, operation, ct);
            if (operation.State == SettingsOperationState.Applied)
            {
                Clear();
                await LoadHostScopesAsync(connection, ct);
            }
            StatusText = Ref("settings.operation." + operation.State.ToString().ToLowerInvariant(), operation.State.ToString());
            ProblemCode = operation.ProblemCode ?? "";
        }
        finally { _submitted = false; }
    }
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task NewVariableAsync() => EditBatchVariableAsync(null);
    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private Task EditVariableAsync() => SelectedVariable is { } variable ? EditBatchVariableAsync(variable) : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private Task DeleteVariableAsync() => RunAsync(async ct =>
    {
        if (IsWindowsEnvironment || SelectedVariable is not { } variable || RequestEnvironmentDeletionConfirmationAsync is null
            || !await RequestEnvironmentDeletionConfirmationAsync(Scope, variable)) return;
        ct.ThrowIfCancellationRequested();
        _ = Connection();
        Stage(new EnvironmentMutation(variable.Name, EnvironmentMutationKind.Delete));
    });
    private Task EditBatchVariableAsync(EnvironmentVariable? variable) => RunAsync(async ct =>
    {
        if (IsWindowsEnvironment || RequestEnvironmentMutationAsync is null) return;
        var mutation = await RequestEnvironmentMutationAsync(Scope, variable);
        ct.ThrowIfCancellationRequested();
        _ = Connection();
        if (mutation is { } edit) Stage(edit);
    });
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void StageSet() => Stage(new EnvironmentMutation(VariableName, EnvironmentMutationKind.Set, VariableValue,
        ExpandString ? EnvironmentValueKind.ExpandString : EnvironmentValueKind.String));
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void StageDelete() => Stage(new EnvironmentMutation(VariableName, EnvironmentMutationKind.Delete));
    private void Stage(EnvironmentMutation mutation)
    {
        var windows = !_snapshot!.CaseSensitiveNames;
        // Each staged mutation is validated immediately; the complete batch is validated again when applied.
        if (EnvironmentValidation.Validate(new EnvironmentChangeSet(new[] { mutation }, true), windows) is { } error)
        { ProblemCode = error; return; }
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var next = _draft.Where(item => !item.Name.Equals(mutation.Name, comparison)).Append(mutation).ToArray();
        if (EnvironmentValidation.Validate(new EnvironmentChangeSet(next, true), windows) is { } batchError) { ProblemCode = batchError; return; }
        _draft.Clear(); _draft.AddRange(next); ProblemCode = "";
        RefreshDraft();
        VariableValue = ""; Update();
    }
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var applied = false;
        await RunAsync(async ct =>
        {
            var connection = Connection();
            if (!await Authorize(connection, Scope, HostElevationCapability.HostEnvironmentRead, ct)
                || !await Authorize(connection, Scope, HostElevationCapability.HostEnvironmentChange, ct)) return;
            var change = new EnvironmentChangeSet(_draft.ToArray(), ConfirmHighImpact: true);
            if (EnvironmentValidation.Validate(change, !_snapshot!.CaseSensitiveNames) is { } error) throw new InvalidOperationException(error);
            var baseline = _snapshot;
            var plan = await _service.PreviewAsync(connection, new EnvironmentPreviewRequest(Scope, baseline.Revision, Guid.NewGuid().ToString("N"), change), ct);
            VerifyPlan(connection, baseline, plan, ct);
            _submitted = true;
            try
            {
                var operation = await _service.ApplyAsync(connection, plan.PlanId, ct);
                VerifyReceipt(connection, plan, operation, ct);
                applied = operation.State == SettingsOperationState.Applied;
                if (!applied)
                {
                    StatusText = Ref("settings.operation." + operation.State.ToString().ToLowerInvariant(), operation.State.ToString());
                    ProblemCode = operation.ProblemCode ?? "";
                }
            }
            finally { _submitted = false; }
        });
        if (applied) Close();
    }
    [RelayCommand]
    private void Close()
    {
        Clear();
        RequestClose?.Invoke();
    }
    private async Task<bool> Authorize(HostSettingsConnection connection, SettingsScope scope, HostElevationCapability capability, CancellationToken ct)
    {
        if (RequestAuthorizationAsync is null || !await RequestAuthorizationAsync(connection, scope, capability))
        { StatusText = Ref("settings.host_time.authorization_cancelled", "Authorization cancelled"); return false; }
        ct.ThrowIfCancellationRequested();
        VerifyConnection(connection, ct);
        return true;
    }
    private HostSettingsConnection Connection()
    {
        if (_connection is { } connection && _service.IsCurrent(connection)) return connection;
        _connection = null;
        Clear();
        throw new InvalidOperationException("settings.connection_changed");
    }
    public bool NoFilterMatches => !string.IsNullOrWhiteSpace(Filter) && (IsWindowsEnvironment
        ? UserVariables.Count == 0 && SystemVariables.Count == 0 : Variables.Count == 0);

    private void RefreshVariables()
    {
        var query = Filter?.Trim() ?? "";
        EnvironmentVariable[] Match(HostEnvironmentSnapshot? snapshot) =>
            snapshot?.Variables.Where(v => v.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
        if (IsWindowsEnvironment)
        {
            var user = SelectedUserVariable;
            var system = SelectedSystemVariable;
            UserVariables = Match(_userSnapshot);
            SystemVariables = Match(_machineSnapshot);
            SelectedUserVariable = user is not null && UserVariables.Contains(user) ? user : null;
            SelectedSystemVariable = system is not null && SystemVariables.Contains(system) ? system : null;
        }
        else
        {
            var selected = SelectedVariable;
            Variables = Match(_snapshot);
            SelectedVariable = selected is not null && Variables.Contains(selected) ? selected : null;
        }
        OnPropertyChanged(nameof(NoFilterMatches));
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy || _disposed) return;
        var lifetime = _lifetime; IsBusy = true; ProblemCode = "";
        try { await action(lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (lifetime == _lifetime && !_disposed) ProblemCode = error is RelaxKonOsAuthException auth ? $"{auth.Status} · {auth.Type} · {auth.Title}" : error.Message;
        }
        finally { IsBusy = false; Update(); }
    }
    private void Clear()
    {
        _snapshot = null; _submitted = false; _draft.Clear();
        Variables = Array.Empty<EnvironmentVariable>(); UserVariables = Array.Empty<EnvironmentVariable>(); SystemVariables = Array.Empty<EnvironmentVariable>();
        SelectedVariable = null; SelectedUserVariable = null; SelectedSystemVariable = null; VariableName = ""; VariableValue = "";
        _userSnapshot = _machineSnapshot = null;
        Filter = "";
        DraftNames = Array.Empty<string>(); SelectedDraftName = null;
        DraftText = ""; StatusText = ""; ProblemCode = ""; Update();
    }
    private void Update()
    {
        OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanChangeScope)); OnPropertyChanged(nameof(TargetText));
        OnPropertyChanged(nameof(IsWindowsEnvironment)); OnPropertyChanged(nameof(IsNotWindowsEnvironment));
        OnPropertyChanged(nameof(IsLinuxPamEnvironment)); OnPropertyChanged(nameof(EnvironmentEffectText)); OnPropertyChanged(nameof(ScopeHeading));
        OnPropertyChanged(nameof(HasLoadedEnvironment));
        UpdatePathCommands();
        LoadCommand.NotifyCanExecuteChanged(); StageSetCommand.NotifyCanExecuteChanged(); StageDeleteCommand.NotifyCanExecuteChanged();
        NewVariableCommand.NotifyCanExecuteChanged(); EditVariableCommand.NotifyCanExecuteChanged(); DeleteVariableCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
        NewUserVariableCommand.NotifyCanExecuteChanged(); NewSystemVariableCommand.NotifyCanExecuteChanged();
        EditUserVariableCommand.NotifyCanExecuteChanged(); DeleteUserVariableCommand.NotifyCanExecuteChanged(); EditSystemVariableCommand.NotifyCanExecuteChanged(); DeleteSystemVariableCommand.NotifyCanExecuteChanged();
    }
    private void SessionChanged(object? sender, AuthSessionStateChangedEventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed || _connection is null || _service.IsCurrent(_connection)) return;
        _lifetime.Cancel(); _lifetime.Dispose(); _lifetime = new CancellationTokenSource(); _connection = null; Clear();
    });
    protected override void DisposeCore()
    { _disposed = true; _lifetime.Cancel(); _lifetime.Dispose(); _session.StateChanged -= SessionChanged; Clear(); }
}
