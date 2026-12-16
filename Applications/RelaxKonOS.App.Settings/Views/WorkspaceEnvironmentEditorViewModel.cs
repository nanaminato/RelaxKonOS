using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Protocol.Settings;

namespace RelaxKonOS.App.Settings.Views;

/// <summary>Explicit batch editing, retaining the baseline on failure and never silently replaying writes.</summary>
public sealed partial class WorkspaceEnvironmentEditorViewModel : ObservableObject, IDisposable
{
    private readonly IWorkspaceEnvironmentEditorSession _session;
    private readonly ISystemLanguage _language;
    private readonly Func<string, string> _resolveLabel;
    private Dictionary<string, EnvironmentMutation> _draft;
    private readonly bool _windows;
    private IWorkspaceEnvironmentEditorConnection? _connection;
    private WorkspaceEnvironmentSnapshot? _snapshot;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private bool _uncertain;

    public WorkspaceEnvironmentEditorViewModel(IWorkspaceEnvironmentEditorSession session, ISystemLanguage language, Func<string, string> resolveLabel)
    {
        _session = session;
        _language = language;
        _resolveLabel = resolveLabel;
        _windows = session.IsWindows;
        _draft = new Dictionary<string, EnvironmentMutation>(_windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        session.ConnectionChanged += SessionChanged;
        language.LanguageChanged += LanguageChanged;
    }

    public Action? RequestClose { get; set; }
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private IReadOnlyList<EnvironmentVariable> _variables = [];
    [ObservableProperty] private EnvironmentVariable? _selectedVariable;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private IReadOnlyList<EnvironmentVariable> _visibleVariables = [];
    public bool NoMatches => !string.IsNullOrWhiteSpace(Filter) && VisibleVariables.Count == 0;

    partial void OnFilterChanged(string value) => FilterVariables();
    partial void OnVariablesChanged(IReadOnlyList<EnvironmentVariable> value) => FilterVariables();

    private void FilterVariables()
    {
        var selection = SelectedVariable;
        var term = Filter.Trim();
        VisibleVariables = term.Length == 0 ? Variables
            : Variables.Where(item => item.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        SelectedVariable = selection != null && VisibleVariables.Contains(selection) ? selection : null;
        OnPropertyChanged(nameof(NoMatches));
    }

    [ObservableProperty] private string _variableName = "";
    [ObservableProperty] private string _variableValue = "";
    [ObservableProperty] private bool _appendPath = true;
    [ObservableProperty] private bool _confirmHighImpact;
    private string _statusKey = "";
    public bool HasStatus => _statusKey.Length > 0;
    public string Status => _statusKey.Length == 0 ? "" : _resolveLabel(_statusKey);

    public Func<string, string> Labels
    {
        get
        {
            var resolve = _resolveLabel;
            return key => resolve(key);
        }
    }

    private void SetStatus(string key)
    {
        _statusKey = key;
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(Status));
    }

    private void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(DraftSummary));
        OnPropertyChanged(nameof(Status));
    }
    public bool CanEdit => !_disposed && !IsBusy && !ConfirmDiscard && !_uncertain && _snapshot is not null;
    public bool HasDraft => _draft.Count > 0 || _snapshot is not null && PathMode != _snapshot.PathMode;
    public bool NeedsHighImpactConfirmation => _draft.Keys.Any(name => EnvironmentValidation.IsHighImpact(name, _windows))
        || _snapshot is not null && PathMode != _snapshot.PathMode && _snapshot.Variables.Any(value => value.Name.Equals("PATH", _windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    public string DraftSummary
    {
        get
        {
            var changes = _draft.Values.Select(change => string.Format(_resolveLabel(
                change.Operation == EnvironmentMutationKind.Delete
                    ? "settings.workspace_environment.summary_remove"
                    : "settings.workspace_environment.summary_set"), change.Name));
            if (_snapshot is not null && PathMode != _snapshot.PathMode)
                changes = changes.Append(_resolveLabel(AppendPath
                    ? "settings.workspace_environment.summary_append"
                    : "settings.workspace_environment.summary_replace"));
            return string.Join(Environment.NewLine, changes);
        }
    }
    public EnvironmentPathMode PathMode => AppendPath ? EnvironmentPathMode.Append : EnvironmentPathMode.Replace;
    public bool HasInput => VariableName != (SelectedVariable?.Name ?? "") || VariableValue != (SelectedVariable?.RawValue ?? "");
    public bool CanSelect => CanEdit && !HasInput;
    public bool InvalidName => VariableName.Length > 0 && !EnvironmentValidation.IsValidName(VariableName, _windows);
    private bool CanSet => CanEdit && HasInput && VariableName.Length > 0 && !InvalidName
        && Find(Variables)?.RawValue != VariableValue;
    private bool CanDelete => CanEdit && Find(Variables) is not null && (!HasInput || SelectedVariable is null && VariableValue.Length == 0);
    private EnvironmentVariable? Find(IEnumerable<EnvironmentVariable> items) =>
        items.FirstOrDefault(item => _draft.Comparer.Equals(item.Name, VariableName));
    private bool CanApply() => CanEdit && !HasInput && HasDraft && (!NeedsHighImpactConfirmation || ConfirmHighImpact);
    private bool CanReload() => !IsBusy && !_disposed && !ConfirmDiscard;
    private bool _reloadAfterDiscard;
    [ObservableProperty] private bool _confirmDiscard;
    partial void OnConfirmDiscardChanged(bool value) => Update();
    partial void OnVariableNameChanged(string value) => Update();
    partial void OnVariableValueChanged(string value) => Update();

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void ClearInput()
    {
        SelectedVariable = null;
        VariableName = VariableValue = "";
    }

    public Task<bool> CanCancelAsync()
    {
        if (IsBusy) return Task.FromResult(false);
        if (ConfirmDiscard) { ConfirmDiscard = false; return Task.FromResult(false); }
        if (!HasInput && !HasDraft) return Task.FromResult(true);
        _reloadAfterDiscard = false;
        ConfirmDiscard = true;
        return Task.FromResult(false);
    }

    [RelayCommand]
    private void KeepEditing() => ConfirmDiscard = false;

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!ConfirmDiscard || _disposed || IsBusy) return;
        ConfirmDiscard = false;
        if (_reloadAfterDiscard) await ReadAsync();
        else RequestClose?.Invoke();
    }
    partial void OnIsBusyChanged(bool value) => Update();
    partial void OnAppendPathChanged(bool value) { ConfirmHighImpact = false; Update(); }
    partial void OnConfirmHighImpactChanged(bool value) => Update();
    partial void OnSelectedVariableChanged(EnvironmentVariable? value)
    {
        VariableName = value?.Name ?? "";
        VariableValue = value?.RawValue ?? "";
        Update();
    }

    [RelayCommand(CanExecute = nameof(CanReload))]
    private Task ReloadAsync()
    {
        if (!CanReload()) return Task.CompletedTask;
        if (!_uncertain && (HasDraft || HasInput))
        {
            _reloadAfterDiscard = true;
            ConfirmDiscard = true;
            return Task.CompletedTask;
        }
        return ReadAsync();
    }

    private Task ReadAsync() => RunAsync(async ct =>
    {
        var connection = _connection ??= _session.CaptureConnection();
        Check(connection, ct);
        if (!_uncertain) ClearValues();
        var snapshot = await connection.ReadAsync(ct);
        Check(connection, ct);
        Load(snapshot);
        SetStatus("");
    });

    [RelayCommand(CanExecute = nameof(CanSet))]
    private void StageSet()
    {
        if (CanSet) Stage(EnvironmentMutationKind.Set);
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void StageDelete()
    {
        if (CanDelete) Stage(EnvironmentMutationKind.Delete);
    }

    private void Stage(EnvironmentMutationKind operation)
    {
        var original = Find(_snapshot!.Variables);
        var name = original?.Name ?? VariableName;
        var next = new Dictionary<string, EnvironmentMutation>(_draft, _draft.Comparer);
        if (operation == EnvironmentMutationKind.Delete ? original is null : original?.RawValue == VariableValue)
            next.Remove(name);
        else
            next[name] = operation == EnvironmentMutationKind.Delete
                ? new EnvironmentMutation(name, operation)
                : new EnvironmentMutation(name, operation, VariableValue, original?.ValueKind ?? EnvironmentValueKind.String);
        if (next.Count > 0 && EnvironmentValidation.Validate(new EnvironmentChangeSet(next.Values.ToArray(), true), _windows) is { } error)
        {
            SetStatus(error == "settings.environment.invalid_value" ? "settings.workspace_environment.invalid_value"
                : "settings.workspace_environment.limit");
            return;
        }
        _draft = next;
        ConfirmHighImpact = false;
        ClearInput();
        Variables = _snapshot.Variables.Where(item => !_draft.ContainsKey(item.Name))
            .Concat(_draft.Values.Where(item => item.Operation == EnvironmentMutationKind.Set)
                .Select(item => new EnvironmentVariable(item.Name, item.Value, null, item.ValueKind, SettingsScope.Workspace,
                    EnvironmentValidation.IsPotentiallySensitive(item.Name), false, [])))
            .OrderBy(item => item.Name, _windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        SetStatus("");
        Update();
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync() => !CanApply() ? Task.CompletedTask : RunAsync(async ct =>
    {
        var connection = _connection!;
        Check(connection, ct);
        var changes = _draft.Values.ToArray();
        _uncertain = true;
        var saved = await connection.SaveAsync(new WorkspaceEnvironmentUpdate(_snapshot!.Revision, new EnvironmentChangeSet(changes, ConfirmHighImpact), PathMode), ct);
        Check(connection, ct);
        Load(saved);
        SetStatus("settings.workspace_environment.saved");
    });

    private void Load(WorkspaceEnvironmentSnapshot snapshot)
    {
        _snapshot = snapshot; _draft.Clear(); _uncertain = false;
        Variables = snapshot.Variables; SelectedVariable = null;
        VariableName = VariableValue = ""; AppendPath = snapshot.PathMode == EnvironmentPathMode.Append;
        ConfirmHighImpact = false; Update();
    }
    private void Check(IWorkspaceEnvironmentEditorConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed || !ReferenceEquals(connection, _connection) || !connection.IsCurrent)
            throw new OperationCanceledException(ct);
    }
    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy || _disposed) return;
        IsBusy = true;
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (CloseIfExpired()) return;
            if (!_disposed)
            {
                // Structured HTTP rejection proves no commit. Transport failure leaves the outcome uncertain.
                if (error is WorkspaceEnvironmentWriteRejectedException) _uncertain = false;
                SetStatus(_uncertain ? "settings.workspace_environment.unknown"
                    : error is WorkspaceEnvironmentWriteRejectedException { IsConflict: true } ? "settings.workspace_environment.conflict" : "settings.workspace_environment.failed");
            }
        }
        finally { IsBusy = false; }
    }
    private void Update()
    {
        OnPropertyChanged(nameof(HasInput));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(InvalidName));
        ClearInputCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(HasDraft));
        OnPropertyChanged(nameof(DraftSummary)); OnPropertyChanged(nameof(NeedsHighImpactConfirmation));
        StageSetCommand.NotifyCanExecuteChanged(); StageDeleteCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged(); ReloadCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task CloseAsync()
    {
        if (await CanCancelAsync()) RequestClose?.Invoke();
    }
    private void SessionChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() => CloseIfExpired());

    private bool CloseIfExpired()
    {
        if (_disposed || _connection is null || _connection.IsCurrent) return false;
        Dispose();
        RequestClose?.Invoke();
        return true;
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _lifetime.Cancel(); _lifetime.Dispose();
        _session.ConnectionChanged -= SessionChanged;
        _language.LanguageChanged -= LanguageChanged;
        _connection = null; Filter = "";
        ClearValues();
    }

    private void ClearValues()
    {
        _snapshot = null; _draft.Clear(); Variables = []; SelectedVariable = null;
        ConfirmDiscard = ConfirmHighImpact = false;
        AppendPath = true;
        VariableName = VariableValue = ""; Update();
    }
}
