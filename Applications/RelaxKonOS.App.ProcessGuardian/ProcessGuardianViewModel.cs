using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.App.ProcessGuardian;

public sealed partial class ProcessGuardianViewModel(IServerGuardian client,
    Func<string?> username, Func<bool> isWindows, Func<string, string> localize,
    Func<string?, string?> helperProblem, Func<bool>? mayManage = null) : ObservableObject
{
    // The Guardian Agent accepts one local pipe connection at a time. Keep UI refreshes
    // serialized too, otherwise concurrent status/list requests can time out and replace
    // a freshly saved workload list with an empty response.
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private int _activeRefreshes;
    private long _definitionLoadVersion;
    private ProcessDefinitionDto? _loadedDefinition;
    private bool _suppressSelectionDefinitionLoad;
    public ObservableCollection<GuardianWorkloadDto> Workloads { get; } = [];
    [ObservableProperty] private GuardianWorkloadDto? _selectedWorkload;
    private Func<string>? _status;
    public string StatusText => _status?.Invoke() ?? localize("guardian.status.loading");

    public void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args) =>
        OnPropertyChanged(string.Empty);

    private void SetStatus(Func<string> status)
    {
        _status = status;
        OnPropertyChanged(nameof(StatusText));
    }

    private Func<string> Message(string key, params object?[] args) => () =>
        args.Length == 0 ? localize(key) : string.Format(CultureInfo.CurrentCulture, localize(key), args);
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _definitionId = string.Empty;
    [ObservableProperty] private string _definitionName = string.Empty;
    [ObservableProperty] private string _executablePath = string.Empty;
    [ObservableProperty] private string _workingDirectory = string.Empty;
    [ObservableProperty] private string _argumentsText = string.Empty;
    [ObservableProperty] private string _runAs = string.Empty;
    [ObservableProperty] private bool _enabledOnBoot;

    [ObservableProperty] private bool _agentNeedsInstallation;
    public Func<string, AppActivationResult>? OpenApplication { get; set; }
    private bool _offerInstaller;
    public string ManagementAction => localize(_offerInstaller ? "guardian.install.installer" : "guardian.install.manage");

    [RelayCommand]
    private void ManageInstallation()
    {
        if (!AgentNeedsInstallation || OpenApplication is null) return;
        var installer = _offerInstaller;
        var result = OpenApplication(installer ? "relaxkonos.appinstaller" : "relaxkonos.server-center");
        _offerInstaller = !result.IsAccepted && (installer || result.Status == AppActivationStatus.RouteNotFound);
        OnPropertyChanged(nameof(ManagementAction));
        SetStatus(Message(result.IsAccepted ? "guardian.status.install_required"
            : installer ? "guardian.install.installer_failed"
            : _offerInstaller ? "guardian.install.center_missing" : "guardian.install.center_failed"));
    }
    public Func<string, string, string, Task<bool>>? ConfirmWorkloadAsync { get; set; }
    public Func<bool, Task>? ShowEditorAsync { get; set; }
    public Func<GuardianWorkloadDto, Task>? ShowLogsAsync { get; set; }
    public Func<Task>? CloseEditorAsync { get; set; }
    /// <summary>Provided by the window to surface unavailable privileged operations prominently.</summary>
    public Func<string?, Task>? ShowPrivilegedHelperUnavailableAsync { get; set; }
    /// <summary>Provided by the window and called only for a cross-account RunAs change.</summary>
    public Func<ProcessDefinitionDto, Task<GuardianAgentResponse?>>? SaveWithAdministratorApprovalAsync { get; set; }
    private static GuardianBackup CheckedBackup(GuardianBackup backup) =>
        new(DefinitionEnvelope.Snapshot(backup.Data, GuardianBackup.MaximumBytes, "guardian.workload"));

    public Func<GuardianBackup, Task<bool>>? SaveBackupAsync { get; set; }
    public Func<Task<GuardianBackup?>>? OpenBackupAsync { get; set; }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task BackupAsync(GuardianWorkloadDto? row)
    {
        bool Current() => mayManage?.Invoke() != false && Workloads.Any(x => ReferenceEquals(row, x));
        if (row == null || !CanManage() || !Current() || SaveBackupAsync == null) return;
        IsLoading = true;
        try
        {
            var backup = await client.BackupAsync(row.Id);
            if (Current() && await SaveBackupAsync(CheckedBackup(backup)) && Current())
                SetStatus(Message("guardian.backup.saved"));
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (Current()) SetStatus(Message("guardian.backup.failed")); }
        finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RestoreAsync()
    {
        if (!CanManage() || OpenBackupAsync == null || ConfirmWorkloadAsync == null) return;
        IsLoading = true;
        try
        {
            var backup = await OpenBackupAsync();
            if (backup == null || mayManage?.Invoke() == false) return;
            backup = CheckedBackup(backup);
            if (!await ConfirmWorkloadAsync(localize("guardian.restore"), localize("guardian.restore.confirm"),
                    localize("guardian.restore")) || mayManage?.Invoke() == false) return;
            var receipt = await client.RestoreAsync(backup);
            if (!Guid.TryParse(receipt.WorkloadId, out var id) || id == Guid.Empty) throw new InvalidDataException();
            if (mayManage?.Invoke() != false) await ReadWorkloadsAsync(Message("guardian.restore.saved"), receipt.WorkloadId);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (mayManage?.Invoke() != false) SetStatus(Message("guardian.restore.failed")); }
        finally { IsLoading = false; }
    }

    public async Task StartAsync() => await RefreshAsync();
    public event Action<GuardianWorkloadDto>? WorkloadRefreshed;

    [RelayCommand]
    private Task RefreshAsync() => ReadWorkloadsAsync();

    private async Task ReadWorkloadsAsync(Func<string>? feedback = null, string? targetId = null)
    {
        void Report(Func<string> status, bool showBoth = false)
        {
            if (feedback is null) SetStatus(status);
            else if (showBoth) SetStatus(() => feedback() + Environment.NewLine + status());
            else SetStatus(feedback);
        }

        await _refreshGate.WaitAsync();
        Interlocked.Increment(ref _activeRefreshes);
        IsLoading = true;
        try
        {
            // These are deliberately sequential: the Agent's pipe server has one instance.
            var status = await client.GetStatusAsync();
            _offerInstaller = false;
            OnPropertyChanged(nameof(ManagementAction));
            AgentNeedsInstallation = status.ProblemCode is "guardian.agent_not_configured" or "guardian.agent_not_installed";
            var workloads = status.IsInstalled ? await client.ListWorkloadsAsync() : Array.Empty<GuardianWorkloadDto>();
            Report(status.IsInstalled
                ? Message("guardian.status.available", status.Version ?? "")
                : helperProblem(status.ProblemCode) is { } helperMessage
                    ? () => helperProblem(status.ProblemCode) ?? helperMessage
                    : status.ProblemCode is "guardian.agent_not_configured" or "guardian.agent_not_installed"
                    ? Message("guardian.status.install_required")
                    : Message("guardian.status.unavailable", status.ProblemCode), showBoth: !status.IsInstalled);
            if (!status.IsInstalled) await ShowPrivilegedHelperUnavailableAsyncIfNeeded(status.ProblemCode);
            Workloads.Clear(); foreach (var workload in workloads) Workloads.Add(workload);
            if (targetId != null && workloads.FirstOrDefault(row => row.Id == targetId) is { } current)
                WorkloadRefreshed?.Invoke(current);
        }
        catch (Exception exception)
        {
            Report(Message("guardian.status.failed", exception.Message), showBoth: true);
        }
        finally
        {
            if (Interlocked.Decrement(ref _activeRefreshes) == 0)
                IsLoading = false;
            _refreshGate.Release();
        }
    }
    [RelayCommand(CanExecute = nameof(CanManage))] private Task OpenCreateWorkloadAsync()
    {
        ClearDefinition();
        return ShowEditorAsync?.Invoke(false) ?? Task.CompletedTask;
    }
    [RelayCommand(CanExecute = nameof(CanManage))] private async Task EditWorkloadAsync(GuardianWorkloadDto? workload)
    {
        workload ??= SelectedWorkload;
        if (workload is null) return;

        // An action button does not reliably select its DataGrid row first. Select it here
        // and suppress the selection callback so one edit produces exactly one pipe call.
        _suppressSelectionDefinitionLoad = true;
        try { SelectedWorkload = workload; }
        finally { _suppressSelectionDefinitionLoad = false; }

        if (!await LoadDefinitionAsync(workload.Id))
        {
            SetStatus(Message("guardian.definition_load_failed"));
            return;
        }
        await (ShowEditorAsync?.Invoke(true) ?? Task.CompletedTask);
    }
    [RelayCommand(CanExecute = nameof(CanManage))] private Task StartWorkloadAsync(GuardianWorkloadDto? workload) => ApplyActionAsync("start", workload ?? SelectedWorkload);
    [RelayCommand(CanExecute = nameof(CanManage))] private Task StopWorkloadAsync(GuardianWorkloadDto? workload) => ApplyActionAsync("stop", workload ?? SelectedWorkload);
    [RelayCommand(CanExecute = nameof(CanManage))] private Task RestartWorkloadAsync(GuardianWorkloadDto? workload) => ApplyActionAsync("restart", workload ?? SelectedWorkload);
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task DeleteWorkloadAsync(GuardianWorkloadDto? workload)
    {
        workload ??= SelectedWorkload;
        if (workload is null || ConfirmWorkloadAsync is null || !CanManage()) return;
        bool Current() => Workloads.Any(row => ReferenceEquals(row, workload));
        if (!Current()) return;
        IsLoading = true;
        try
        {
            if (!await ConfirmWorkloadAsync(localize("guardian.delete.title"),
                    Message("guardian.delete.confirm", workload.Name, workload.Id)(),
                    localize("guardian.action.delete"))) return;
            if (!Current() || mayManage?.Invoke() == false)
            {
                SetStatus(Message("guardian.delete.changed"));
                return;
            }
            var result = await client.DeleteAsync(workload.Id);
            if (!result.Success)
            {
                SetStatus(Message("guardian.delete.failed", ProblemText(result.ProblemCode)));
                await ShowPrivilegedHelperUnavailableAsyncIfNeeded(result.ProblemCode);
                return;
            }
            ClearDefinition();
            await ReadWorkloadsAsync(Message("guardian.delete.succeeded", workload.Name));
        }
        catch (Exception exception)
        {
            SetStatus(Message("guardian.delete.failed", exception.Message));
            return;
        }
        finally { IsLoading = false; }
    }

    [RelayCommand] private async Task OpenLogsAsync(GuardianWorkloadDto? workload)
    {
        workload ??= SelectedWorkload;
        if (workload is not null && ShowLogsAsync is not null) await ShowLogsAsync(workload);
    }
    internal bool HasManagementAccess => mayManage?.Invoke() ?? true;
    private bool CanManage() => !IsLoading && HasManagementAccess;
    partial void OnSelectedWorkloadChanged(GuardianWorkloadDto? value)
    {
        NotifyActionCommands();
        if (value is not null && !_suppressSelectionDefinitionLoad) _ = LoadDefinitionAsync(value.Id);
    }
    partial void OnIsLoadingChanged(bool value) => NotifyActionCommands();
    public void RefreshAccess() => NotifyActionCommands();

    private void NotifyActionCommands()
    {
        BackupCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
        OpenCreateWorkloadCommand.NotifyCanExecuteChanged();
        EditWorkloadCommand.NotifyCanExecuteChanged();
        StartWorkloadCommand.NotifyCanExecuteChanged();
        StopWorkloadCommand.NotifyCanExecuteChanged();
        RestartWorkloadCommand.NotifyCanExecuteChanged();
        DeleteWorkloadCommand.NotifyCanExecuteChanged();
        CreateWorkloadCommand.NotifyCanExecuteChanged();
    }
    private async Task ApplyActionAsync(string action, GuardianWorkloadDto? workload)
    {
        if (workload is null || !CanManage() || !Workloads.Any(row => ReferenceEquals(row, workload))) return;
        IsLoading = true;
        string ActionName() => localize("guardian.action." + action);
        if (action is "stop" or "restart")
        {
            var approved = false;
            try
            {
                if (ConfirmWorkloadAsync is null || !await ConfirmWorkloadAsync(localize($"guardian.{action}.title"),
                    Message($"guardian.{action}.confirm", workload.Name, workload.Id)(), ActionName())) return;
                if (mayManage?.Invoke() == false || !Workloads.Any(row => ReferenceEquals(row, workload)))
                {
                    SetStatus(Message("guardian.action.changed"));
                    return;
                }
                approved = true;
            }
            catch (Exception)
            {
                SetStatus(Message("guardian.action.confirm_failed"));
                return;
            }
            finally { if (!approved) IsLoading = false; }
        }
        Func<string> feedback;
        try
        {
            var result = await client.ApplyActionAsync(workload.Id, action);
            feedback = result.Success
                ? () => Message("guardian.action.succeeded", ActionName(), workload.Name)()
                : () => Message("guardian.action.failed", ActionName(), workload.Name, ProblemText(result.ProblemCode))();
            if (!result.Success) await ShowPrivilegedHelperUnavailableAsyncIfNeeded(result.ProblemCode);
        }
        catch (Exception)
        {
            feedback = () => Message("guardian.action.unconfirmed", ActionName(), workload.Name)();
        }
        await ReadWorkloadsAsync(feedback, workload.Id);
    }

    public event Action<string?, string?>? EditorFeedback;

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CreateWorkloadAsync()
    {
        foreach (var (property, label, value) in new[]
        {
            (nameof(DefinitionName), "guardian.create.name", DefinitionName),
            (nameof(ExecutablePath), "guardian.create.executable", ExecutablePath),
            (nameof(WorkingDirectory), "guardian.create.working_directory", WorkingDirectory),
            (nameof(RunAs), "guardian.create.run_as", RunAs)
        })
        {
            if (!string.IsNullOrWhiteSpace(value)) continue;
            EditorFeedback?.Invoke(property, Message("guardian.validation.required", localize(label))());
            return;
        }
        EditorFeedback?.Invoke(null, null);
        IsLoading = true;
        try
        {
            var definition = GuardianDefinitionEditor.Merge(_loadedDefinition, DefinitionId, DefinitionName,
                ExecutablePath, ArgumentsText, WorkingDirectory, EnabledOnBoot, RunAs,
                isWindows());
            var result = RequiresAdministratorApproval()
                ? await (SaveWithAdministratorApprovalAsync?.Invoke(definition) ?? Task.FromResult<GuardianAgentResponse?>(null))
                : await client.UpsertAsync(definition);
            if (result is null) return;
            if (!result.Success)
            {
                EditorFeedback?.Invoke(null, Message("guardian.create.failed", ProblemText(result.ProblemCode))());
                await ShowPrivilegedHelperUnavailableAsyncIfNeeded(result.ProblemCode);
                return;
            }
            await ReadWorkloadsAsync(Message("guardian.create.succeeded", DefinitionName));
        }
        catch (Exception exception)
        {
            EditorFeedback?.Invoke(null, Message("guardian.create.failed", exception.Message)());
            return;
        }
        finally
        {
            IsLoading = false;
        }
        if (CloseEditorAsync is not null) await CloseEditorAsync();
    }

    private string ProblemText(string? problemCode) => helperProblem(problemCode) ?? (string.IsNullOrWhiteSpace(problemCode) ? "unknown error" : problemCode);

    private Task ShowPrivilegedHelperUnavailableAsyncIfNeeded(string? problemCode) =>
        helperProblem(problemCode) is not null
            ? ShowPrivilegedHelperUnavailableAsync?.Invoke(problemCode) ?? Task.CompletedTask
            : Task.CompletedTask;

    /// <summary>
    /// Loads a definition only if it is still the current editor target. Selection changes
    /// and opening a new workload invalidate older requests, preventing late responses from
    /// replacing the text currently being edited.
    /// </summary>
    private async Task<bool> LoadDefinitionAsync(string workloadId)
    {
        var loadVersion = Interlocked.Increment(ref _definitionLoadVersion);
        try
        {
            var result = await client.GetDefinitionAsync(workloadId);
            if (loadVersion != Volatile.Read(ref _definitionLoadVersion)
                || !result.Success
                || result.Definition is null
                || SelectedWorkload?.Id != workloadId)
                return false;
            var definition = result.Definition;
            _loadedDefinition = definition;
            DefinitionId = definition.Id;
            DefinitionName = definition.Name;
            ExecutablePath = definition.ExecutablePath;
            WorkingDirectory = definition.WorkingDirectory;
            ArgumentsText = string.Join(Environment.NewLine, definition.Arguments);
            EnabledOnBoot = definition.EnabledOnBoot;
            RunAs = definition.RunAs ?? string.Empty;
            return true;
        }
        catch
        {
            // Do not open an empty editor when the Agent did not return a definition.
            return false;
        }
    }

    private void ClearDefinition()
    {
        Interlocked.Increment(ref _definitionLoadVersion);
        _loadedDefinition = null;
        // The ID is the immutable key used by routes, persistence, and audit records.
        // It is deliberately generated by the client and never exposed for editing.
        DefinitionId = Guid.NewGuid().ToString("N");
        DefinitionName = ExecutablePath = WorkingDirectory = ArgumentsText = string.Empty;
        RunAs = username() ?? string.Empty;
        EnabledOnBoot = false;
        SelectedWorkload = null;
    }

    private bool RequiresAdministratorApproval() => isWindows()
        ? !string.Equals(username()?.Trim(), RunAs.Trim(), StringComparison.OrdinalIgnoreCase)
        : !string.Equals(username()?.Trim(), RunAs.Trim(), StringComparison.Ordinal);
}
