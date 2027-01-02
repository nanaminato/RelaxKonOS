using System.Collections.ObjectModel;
using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

/// <summary>State and safe, typed operations for the server-local Docker Manager.</summary>
public sealed partial class DockerManagerViewModel(IServerDockerResources resources, DockerText text) : ObservableObject
{
    public Func<bool>? ManagementAccess { get; set; }
    internal CancellationToken WorkspaceLifetime { get; set; }
    private bool HasManagementAccess => !WorkspaceLifetime.IsCancellationRequested && ManagementAccess?.Invoke() == true;
    private DockerStatusDto? _engineObservation;
    private long _engineRevision;

    public DockerText Labels => new(text.Get);

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Labels));
        OnPropertyChanged(nameof(ResolutionStatus));
        OnPropertyChanged(nameof(RefreshDetailsLabel));
        OnPropertyChanged(nameof(OpenSourceLabel));
        OnPropertyChanged(nameof(ReviewActionText));
        RefreshStackPreview();
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(OperationStatus));
        foreach (var row in StackOperations) row.RefreshLocalization();
    }


    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyContainers), nameof(ShowEmptyImages), nameof(ShowEmptyNetworks), nameof(ShowEmptyVolumes), nameof(ShowEmptyStacks))]
    private bool _inventoryRefreshFailed;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartEngineCommand), nameof(StopEngineCommand), nameof(RestartEngineCommand))]
    private bool _engineStatusFailed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyContainers), nameof(ShowEmptyImages), nameof(ShowEmptyNetworks), nameof(ShowEmptyVolumes), nameof(ShowEmptyStacks))]
    private bool _inventoryLoaded;
    private bool InventoryReady => InventoryLoaded && !InventoryRefreshFailed && IsDockerAvailable && !IsLoading;
    public bool ShowEmptyContainers => InventoryReady && Containers.Count == 0;
    public bool ShowEmptyImages => InventoryReady && Images.Count == 0;
    public bool ShowEmptyNetworks => InventoryReady && Networks.Count == 0;
    public bool ShowEmptyStacks => InventoryReady && Stacks.Count == 0;
    public bool ShowEmptyVolumes => InventoryReady && Volumes.Count == 0;

    public ObservableCollection<DockerContainerDto> Containers { get; } = [];
    public ObservableCollection<DockerImageDto> Images { get; } = [];
    public ObservableCollection<DockerNetworkDto> Networks { get; } = [];
    public ObservableCollection<DockerVolumeDto> Volumes { get; } = [];
    public ObservableCollection<DockerStackDto> Stacks { get; } = [];
    public ObservableCollection<DockerStackServiceDto> StackServices { get; } = [];
    /// <summary>Recent operations of the selected project, newest first. The durable record is the
    /// authority, so this list is re-read from the server instead of being kept from live events.</summary>
    public ObservableCollection<StackOperationRow> StackOperations { get; } = [];
    public ObservableCollection<string> AvailableNetworks { get; } = ["bridge"];

    // Docker's built-in drivers that can create a user-defined network. Host and none are
    // built-in special networks, rather than choices for `docker network create`.
    public IReadOnlyList<string> NetworkDrivers { get; } = ["bridge", "ipvlan", "macvlan", "overlay"];
    public IReadOnlyList<string> RestartPolicies { get; } = ["no", "always", "unless-stopped", "on-failure"];

    [ObservableProperty] private DockerLabel _statusText;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartEngineCommand), nameof(StopEngineCommand), nameof(RestartEngineCommand))]
    private bool _isLoading;
    [ObservableProperty] private bool _isOperationRunning;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOperationActivity))]
    private string _operationTitle = string.Empty;
    [ObservableProperty] private string _operationLog = string.Empty;
    [ObservableProperty] private DockerLabel _operationStatus;
    [ObservableProperty] private bool _isOperationLogExpanded;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopEngineCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartEngineCommand))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyContainers), nameof(ShowEmptyImages), nameof(ShowEmptyNetworks), nameof(ShowEmptyVolumes), nameof(ShowEmptyStacks))]
    [NotifyCanExecuteChangedFor(nameof(StartEngineCommand))]
    private bool _isDockerAvailable;
    [ObservableProperty] private string _engineVersion = "—";
    [ObservableProperty] private string _enginePlatform = "—";
    [ObservableProperty] private DockerContainerDto? _selectedContainer;
    [ObservableProperty] private DockerContainerDetailsDto? _containerDetails;
    [ObservableProperty] private string _containerDetailsText = string.Empty;
    [ObservableProperty] private string _containerPortsText = string.Empty;
    [ObservableProperty] private string _containerMountsText = string.Empty;
    [ObservableProperty] private string _containerNetworksText = string.Empty;
    [ObservableProperty] private string _containerEnvironmentText = string.Empty;
    [ObservableProperty] private string _containerLabelsText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContainerLogs))]
    private string _containerLogs = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContainerStats))]
    private string _containerStats = string.Empty;
    public bool HasContainerLogs => !string.IsNullOrWhiteSpace(ContainerLogs);
    public bool HasContainerStats => !string.IsNullOrWhiteSpace(ContainerStats);
    [ObservableProperty] private DockerStackDto? _selectedStack;
    [ObservableProperty] private string _stackName = string.Empty;
    [ObservableProperty] private string _composeYaml = string.Empty;
    /// <summary>What the server's Compose parser resolved for the current draft. Empty until a preview runs.</summary>
    private DockerLabel _stackPreview;
    private void SetStackPreview(DockerLabel preview)
    {
        _stackPreview = preview;
        RefreshStackPreview();
    }

    private void RefreshStackPreview()
    {
        StackPreviewText = _stackPreview.Resolve();
        OnPropertyChanged(nameof(StackPreviewText));
        OnPropertyChanged(nameof(HasStackPreview));
    }

    public string StackPreviewText { get; private set; } = string.Empty;
    public bool HasStackPreview => StackPreviewText.Length != 0;
    public bool HasStackInput => !string.IsNullOrWhiteSpace(StackName) && !string.IsNullOrWhiteSpace(ComposeYaml);
    private long _draftRevision;
    // One editor can submit several project names before it receives a confirmed receipt.
    private sealed record DeploymentReview(string Key, string Version, bool Reviewed = false,
        Guid? OperationId = null, DockerStackOperationState? LastState = null);
    private readonly Dictionary<string, DeploymentReview> _deployments = new(StringComparer.Ordinal);
    public bool ShowSubmissionHistory => _deployments.ContainsKey(StackName.Trim());
    public bool NeedsHistoryReview => _deployments.TryGetValue(StackName.Trim(), out var review) && !review.Reviewed;
    private DockerStackPreviewDto? _approvedDraft;
    public bool CanDeployDraft => HasStackInput && !NeedsHistoryReview && _approvedDraft != null;

    public string ReviewActionText
    {
        get
        {
            var action = text.Get("docker.stack.verify");
            return _deployments.TryGetValue(StackName.Trim(), out var review) &&
                review.LastState is DockerStackOperationState.Queued or DockerStackOperationState.Running
                ? $"{StateText(review.LastState.Value)} · {action}" : action;
        }
    }

    private DockerLabel ReviewReminder()
    {
        if (!_deployments.TryGetValue(StackName.Trim(), out var review) || review.Reviewed) return default;
        if (review.LastState is not { } state) return text.Ref("docker.stack.receipt_unknown");
        return new DockerLabel(() => $"{text.Get("docker.stack.last_verified")} · {StateText(state)}\n{review.OperationId:D}");
    }

    private void SetReview(string name, DeploymentReview review)
    {
        _deployments[name] = review;
        NotifyReviewChanged();
    }

    private void NotifyReviewChanged()
    {
        OnPropertyChanged(nameof(ReviewActionText));
        OnPropertyChanged(nameof(NeedsHistoryReview));
        OnPropertyChanged(nameof(ShowSubmissionHistory));
        OnPropertyChanged(nameof(CanDeployDraft));
    }

    internal async Task ReadSubmissionHistoryAsync()
    {
        if (IsLoading || !ShowSubmissionHistory) return;
        var name = StackName.Trim();
        var revision = _draftRevision;
        IsLoading = true;
        var review = _deployments[name] with { Reviewed = false };
        SetReview(name, review);
        try
        {
            var receipt = await resources.GetStackOperationByRequestAsync(review.Key);
            if (_draftRevision != revision) return;
            if (receipt is not null)
            {
                if (receipt.ProjectName != name || receipt.Kind != DockerStackOperationKind.Deploy ||
                    receipt.OperationId == Guid.Empty || (review.OperationId is Guid known && receipt.OperationId != known))
                {
                    SetStackPreview(text.Ref("docker.stack.history_failed"));
                    return;
                }
                ForgetConfirmedRequest(review.Key);
                var row = new StackOperationRow(receipt, this);
                SetStackPreview(new DockerLabel(() =>
                    $"{name} · {text.Get("docker.stack.this_deployment")} · {row.Result}\n{row.Created} · {row.OperationId:D}"));
                SetReview(name, review with
                {
                    OperationId = receipt.OperationId,
                    LastState = receipt.State,
                    Reviewed = receipt.State is not (DockerStackOperationState.Queued or DockerStackOperationState.Running)
                });
                return;
            }
            if (review.OperationId != null)
            {
                SetStackPreview(text.Ref("docker.stack.history_failed"));
                return;
            }
            var history = await resources.ListStackOperationsAsync(name);
            if (_draftRevision != revision) return;
            var rows = history.Where(item => item.ProjectName == name)
                .OrderByDescending(item => item.CreatedAt)
                .Select(item => new StackOperationRow(item, this)).ToArray();
            SetStackPreview(new DockerLabel(() =>
            {
                var content = rows.Length == 0 ? text.Get("docker.stack.operations_empty")
                    : string.Join(Environment.NewLine, rows.Select(row =>
                        $"{row.Created} · {row.Operation} · {row.Result} · {row.OperationId:D}"));
                return $"{name} · {text.Get("docker.stack.operations")}\n{text.Get("docker.stack.history_notice")}\n{content}";
            }));
            SetReview(name, review with { Reviewed = true });
        }
        catch (Exception)
        {
            if (_draftRevision == revision) SetStackPreview(text.Ref("docker.stack.history_failed"));
        }
        finally { IsLoading = false; }
    }

    partial void OnStackNameChanged(string value) => InvalidatePreview();
    partial void OnComposeYamlChanged(string value) => InvalidatePreview();

    private void InvalidatePreview()
    {
        _approvedDraft = null;
        _draftRevision++;
        SetStackPreview(ReviewReminder());
        OnPropertyChanged(nameof(HasStackInput));
        NotifyReviewChanged();
    }

    internal void ClearStackDraft()
    {
        _deployments.Clear();
        StackName = ComposeYaml = string.Empty;
        SetStackPreview(default);
    }

    [ObservableProperty] private string _containerName = string.Empty;
    [ObservableProperty] private string _containerImage = string.Empty;
    [ObservableProperty] private string _containerArguments = string.Empty;
    [ObservableProperty] private string _containerPorts = string.Empty;
    [ObservableProperty] private string _containerEnvironment = string.Empty;
    [ObservableProperty] private string _containerMounts = string.Empty;
    [ObservableProperty] private string _containerNetwork = "bridge";
    [ObservableProperty] private string _containerRestartPolicy = "unless-stopped";
    [ObservableProperty] private DockerImageDto? _selectedImage;
    [ObservableProperty] private DockerNetworkDto? _selectedNetwork;
    [ObservableProperty] private DockerVolumeDto? _selectedVolume;
    [ObservableProperty] private string _resourceDetailsText = string.Empty;
    [ObservableProperty] private string _resourceDetailsTitle = string.Empty;

    /// <summary>Assigned by the app shell so operations can surface an unavailable Engine immediately.</summary>
    public Func<Task>? ShowDockerUnavailableAsync { get; set; }
    /// <summary>Assigned by the app shell to display edit dialogs without coupling the VM to views.</summary>
    public Func<Task>? ShowEditContainerAsync { get; set; }
    public Func<Task>? ShowEditStackAsync { get; set; }
    public Func<Task>? ShowContainerDetailsAsync { get; set; }
    /// <summary>Assigned by the app shell to display read-only network and volume inspection data.</summary>
    public Func<Task>? ShowResourceDetailsAsync { get; set; }
    /// <summary>Assigned by the app shell to report an error without using the operation log panel.</summary>
    public Func<string, Task>? ShowErrorDialogAsync { get; set; }
    public IAppActivation? TimelineActivation { get; set; }

    [RelayCommand(CanExecute = nameof(HasSelectedContainer))]
    private void OpenContainerTimeline()
    {
        if (SelectedContainer is { } container)
            TimelineActivation?.OpenLogsTimeline(RelaxKonOS.Protocol.Observability.LogsTimelineSource.DockerContainer, container.Id);
    }

    [RelayCommand(CanExecute = nameof(HasSelectedStack))]
    private void OpenStackTimeline()
    {
        if (SelectedStack is { } stack)
            TimelineActivation?.OpenLogsTimeline(RelaxKonOS.Protocol.Observability.LogsTimelineSource.DockerStack, stack.Name);
    }
    /// <summary>Assigned by the app shell to confirm destructive operations before they reach Docker.</summary>
    public Func<string, string, Task<bool>>? RequestStackConfirmationAsync { get; set; }
    public Func<string, string, Task<bool>>? RequestContainerConfirmationAsync { get; set; }
    public Func<string, Task<bool>>? RequestDeletionConfirmationAsync { get; set; }
    /// <summary>Routes a known server-side Compose directory into RemoteExplorer.</summary>
    public Func<string, bool>? TryOpenFileBrowser { get; set; }
    private bool _isUnavailableDialogShowing;

    public int RunningContainerCount => Containers.Count(container => container.State.Equals("running", StringComparison.OrdinalIgnoreCase));
    public bool HasOperationActivity => !string.IsNullOrWhiteSpace(OperationTitle);

    public async Task StartAsync() => await RefreshAsync();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        Task<DockerStatusDto>? statusTask = null;
        Task? refresh = null;
        try
        {
            statusTask = resources.GetStatusAsync();
            var catalogTask = resources.GetCatalogAsync();
            var stacksTask = resources.ListStacksAsync();
            refresh = Task.WhenAll(statusTask, catalogTask, stacksTask);
            await refresh;
            if (WorkspaceLifetime.IsCancellationRequested) return;
            ApplyEngineStatus(await statusTask);
            var selectedId = SelectedContainer?.Id;
            SelectedContainer = null;
            var catalog = await catalogTask;
            Replace(Containers, catalog.Containers);
            SelectedContainer = Containers.FirstOrDefault(item => item.Id == selectedId);
            var image = SelectedImage;
            var networkId = SelectedNetwork?.Id;
            var volumeName = SelectedVolume?.Name;
            SelectedImage = null;
            SelectedNetwork = null;
            SelectedVolume = null;
            Replace(Images, catalog.Images);
            var networks = catalog.Networks;
            Replace(Networks, networks);
            Replace(Volumes, catalog.Volumes);
            SelectedImage = Images.FirstOrDefault(item => image is not null && item.Id == image.Id &&
                item.Repository == image.Repository && item.Tag == image.Tag);
            SelectedNetwork = Networks.FirstOrDefault(item => item.Id == networkId);
            SelectedVolume = Volumes.FirstOrDefault(item => item.Name == volumeName);
            InventoryLoaded = true;
            InventoryRefreshFailed = false;
            var project = SelectedStack?.Name;
            SelectedStack = null;
            Replace(Stacks, await stacksTask);
            SelectedStack = Stacks.FirstOrDefault(item => item.Name == project);
            Replace(AvailableNetworks, networks.Select(network => network.Name).Prepend("bridge").Distinct(StringComparer.Ordinal));
            if (!AvailableNetworks.Contains(ContainerNetwork, StringComparer.Ordinal)) ContainerNetwork = "bridge";
            OnPropertyChanged(nameof(RunningContainerCount));
        }
        catch (Exception exception)
        {
            InventoryRefreshFailed = true;
            // Await rethrows only one failure. A concurrent transport failure must
            // not hide an authorization refusal from a different inventory source.
            if (exception is UnauthorizedAccessException ||
                refresh?.Exception?.Flatten().InnerExceptions.Any(e => e is UnauthorizedAccessException) == true)
            {
                ForgetInventory();
                return;
            }
            // A stopped engine may still report its status while inventory calls fail.
            if (statusTask is { IsCompletedSuccessfully: true }) ApplyEngineStatus(await statusTask);
            else
            {
                _engineObservation = null;
                EngineStatusFailed = true;
                IsDockerAvailable = false;
                StatusText = text.Ref("docker.status.failed", text.Error(statusTask?.Exception?.GetBaseException() ?? exception));
            }
        }
        finally { IsLoading = false; }
    }

    private void ForgetInventory()
    {
        InventoryLoaded = false;
        InventoryRefreshFailed = true;
        _engineObservation = null;
        EngineStatusFailed = true;
        IsDockerAvailable = false;
        SelectedContainer = null;
        SelectedImage = null;
        SelectedNetwork = null;
        SelectedVolume = null;
        SelectedStack = null;
        Containers.Clear();
        Images.Clear();
        Networks.Clear();
        Volumes.Clear();
        Stacks.Clear();
        AvailableNetworks.Clear();
        ResourceDetailsText = string.Empty;
        InvalidatePreview();
        OnPropertyChanged(nameof(RunningContainerCount));
        StatusText = text.Ref("docker.status.failed", text.Get("docker.error.not_signed_in"));
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> values)
    {
        target.Clear(); foreach (var value in values) target.Add(value);
    }

    /// <summary>
    /// Asked before a stop or restart, which terminates every running container on the host. The
    /// manager has no window of its own, so the shell supplies the dialog.
    /// </summary>
    public Func<string, string, Task<bool>>? RequestEngineConfirmationAsync { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartEngineCommand), nameof(StopEngineCommand), nameof(RestartEngineCommand))]
    private bool _isEngineActionRunning;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEngineFeedback))]
    private DockerLabel _engineActionText;
    public bool HasEngineFeedback => !string.IsNullOrWhiteSpace(EngineActionText.Resolve());

    /// <summary>A stopped engine can be started; only a reachable one can be stopped or restarted.</summary>
    private bool CanStartEngine => !IsEngineActionRunning && !IsLoading && !EngineStatusFailed && !IsDockerAvailable &&
        _engineObservation is { IsAvailable: false, ProblemCode: "docker.unavailable" };
    private bool CanStopEngine => !IsEngineActionRunning && !IsLoading && IsDockerAvailable && !EngineStatusFailed && _engineObservation is { IsAvailable: true };

    [RelayCommand(CanExecute = nameof(CanStartEngine))] private Task StartEngineAsync() => ApplyEngineActionAsync(DockerEngineAction.Start);
    [RelayCommand(CanExecute = nameof(CanStopEngine))] private Task StopEngineAsync() => ApplyEngineActionAsync(DockerEngineAction.Stop);
    [RelayCommand(CanExecute = nameof(CanStopEngine))] private Task RestartEngineAsync() => ApplyEngineActionAsync(DockerEngineAction.Restart);

    private async Task ApplyEngineActionAsync(DockerEngineAction action)
    {
        var start = action == DockerEngineAction.Start;
        if ((start ? !CanStartEngine : !CanStopEngine) || _engineObservation is not { } expected) return;
        var revision = _engineRevision;
        bool Current() => HasManagementAccess && revision == _engineRevision && !IsLoading && !EngineStatusFailed;
        var segment = DockerEngineActionRoutes.Segment(action);
        var dispatched = false;
        IsEngineActionRunning = true;
        try
        {
            if (!HasManagementAccess)
            {
                EngineActionText = text.Ref("docker.error.manage_permission");
                return;
            }
            var confirm = RequestEngineConfirmationAsync;
            if (!start && confirm == null)
            {
                EngineActionText = text.Ref("docker.engine.problem.confirmation_required");
                return;
            }
            var change = new DockerEngineChange(segment, action == DockerEngineAction.Stop);
            var review = await resources.ReviewEngineChangeAsync(change, WorkspaceLifetime);
            if (!Current() || review.Change != change || review.OperationId == Guid.Empty ||
                review.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                EngineActionText = text.Ref("docker.engine.status.changed");
                return;
            }
            if ((!start && !await confirm!(text.Get($"docker.engine.confirm.{segment}"),
                    text.Get($"docker.engine.{segment}"))) || !Current())
            {
                EngineActionText = text.Ref("docker.engine.status.cancelled");
                return;
            }

            var latest = await resources.GetStatusAsync(WorkspaceLifetime);
            if (!Current() || latest != expected || review.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                EngineActionText = text.Ref("docker.engine.status.changed");
                if (Current()) await RefreshAsync();
                return;
            }

            EngineActionText = text.Ref($"docker.engine.status.{segment}");
            DockerChangeReceipt result;
            try
            {
                dispatched = true;
                try { result = await resources.ApplyEngineChangeAsync(new(review, true), WorkspaceLifetime); }
                catch (Exception) when (HasManagementAccess && !WorkspaceLifetime.IsCancellationRequested)
                {
                    result = await resources.GetEngineOperationAsync(review.OperationId, WorkspaceLifetime);
                }
                if (result.Phase is "reconcile" or "dispatching" && HasManagementAccess)
                    result = await resources.GetEngineOperationAsync(review.OperationId, WorkspaceLifetime);
            }
            finally
            {
                if (HasManagementAccess) await RefreshAsync();
            }
            if (!HasManagementAccess)
            {
                EngineActionText = text.Ref("docker.engine.status.unverified");
                return;
            }
            if (!result.Success)
            {
                EngineActionText = text.Ref(result.ProblemCode);
                return;
            }
            var matched = result.OperationId == review.OperationId && result.Phase == "verified" &&
                !IsLoading && !EngineStatusFailed && _engineObservation is { } observed && (action == DockerEngineAction.Stop
                    ? !observed.IsAvailable && observed.ProblemCode == "docker.unavailable"
                    : observed.IsAvailable);
            EngineActionText = text.Ref(matched ? "docker.engine.status.completed" : "docker.engine.status.unverified");
        }
        catch (Exception)
        {
            EngineActionText = text.Ref(dispatched ? "docker.engine.status.unverified" : "docker.engine.status.changed");
        }
        finally { IsEngineActionRunning = false; }
    }

    private async Task RunQuietReadAsync(string operationName, Func<Task<bool>> operation, string? unavailableDetail = null)
    {
        if (!await EnsureDockerAvailableAsync()) return;
        IsLoading = true;
        try
        {
            if (await operation()) return;
            StatusText = text.Ref("docker.action.failed", operationName, unavailableDetail ?? text.Get("docker.read_error.not_found"));
            await ShowErrorAsync(StatusText);
        }
        catch (Exception exception)
        {
            if (exception is UnauthorizedAccessException) ForgetInventory();
            StatusText = text.Ref("docker.action.failed", operationName, text.Error(exception));
            await ShowErrorAsync(StatusText);
        }
        finally { IsLoading = false; }
    }
    private Task ShowErrorAsync(string message) => ShowErrorDialogAsync?.Invoke(message) ?? Task.CompletedTask;
    private async Task<bool> EnsureDockerAvailableAsync()
    {
        if (IsDockerAvailable) return true;
        StatusText = text.Ref("docker.status.unavailable_operation");
        await ShowDockerUnavailableDialogAsync();
        return false;
    }
    private async Task ShowUnavailableForProblemAsync(string problemCode)
    {
        if (problemCode is not ("docker.unavailable" or "docker.not_installed" or "docker.api_incompatible")) return;
        IsDockerAvailable = false;
        StatusText = EngineProblem(problemCode);
        await ShowDockerUnavailableDialogAsync();
    }
    private async Task ShowUnavailableForExceptionAsync()
    {
        try
        {
            var status = await resources.GetStatusAsync();
            if (status.IsAvailable) return;
            IsDockerAvailable = false;
            StatusText = EngineProblem(status.ProblemCode);
        }
        catch
        {
            IsDockerAvailable = false;
            StatusText = text.Ref("docker.status.unavailable_operation");
        }
        await ShowDockerUnavailableDialogAsync();
    }
    private string EngineProblem(string code)
    {
        var description = ProblemText(code);
        return description == code ? text.Format("docker.status.unavailable", code) : description;
    }

    private void ApplyEngineStatus(DockerStatusDto status, bool updateMessage = true)
    {
        _engineRevision++;
        _engineObservation = status;
        EngineStatusFailed = false;
        IsDockerAvailable = status.IsAvailable;
        EngineVersion = status.ServerVersion ?? "—";
        EnginePlatform = string.Join(" / ", new[] { status.OperatingSystem, status.Architecture }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (string.IsNullOrWhiteSpace(EnginePlatform)) EnginePlatform = "—";
        if (!updateMessage) return;
        StatusText = status.IsAvailable
            ? text.Ref("docker.status.available", status.ServerVersion ?? "", status.OperatingSystem ?? "")
            : EngineProblem(status.ProblemCode);
    }

    // A failed operation may still own IsLoading while the dialog is open.
    // Probe only the engine here, without resubmitting the operation or discarding its error.
    internal async Task<string?> CheckEngineAsync(Task dialogClosed)
    {
        try
        {
            var status = await resources.GetStatusAsync();
            if (dialogClosed.IsCompleted) return null;
            ApplyEngineStatus(status, updateMessage: !IsLoading);
            return status.IsAvailable ? null : EngineProblem(status.ProblemCode);
        }
        catch (Exception error)
        {
            return text.Format("docker.status.failed", text.Error(error));
        }
    }

    private async Task ShowDockerUnavailableDialogAsync()
    {
        if (_isUnavailableDialogShowing || ShowDockerUnavailableAsync is null) return;
        _isUnavailableDialogShowing = true;
        try { await ShowDockerUnavailableAsync(); }
        finally { _isUnavailableDialogShowing = false; }
    }
    private string OperationText(string operation) => operation switch
    {
        "validate" => text.Get("docker.stack.validate"),
        "deploy" => text.Get("docker.stack.deploy"),
        "logs" => text.Get("docker.container.logs"),
        "stats" => text.Get("docker.container.stats"),
        "delete" => text.Get("common.delete"),
        _ => text.Get($"docker.action.{operation}"),
    };

    /// <summary>Display text of a durable operation's kind, shared by the history grid and the messages.</summary>
    internal string OperationTextFor(DockerStackOperationKind kind) => kind == DockerStackOperationKind.Deploy
        ? text.Get("docker.stack.deploy")
        : kind == DockerStackOperationKind.Delete
            ? text.Get("common.delete")
            : OperationText(DockerStackActionRoutes.Segment(kind));

    /// <summary>Display text of a durable operation's state.</summary>
    internal string StateText(DockerStackOperationState state) => text.Get(state switch
    {
        DockerStackOperationState.Queued => "docker.stack.state.queued",
        DockerStackOperationState.Running => "docker.stack.state.running",
        DockerStackOperationState.Succeeded => "docker.stack.state.succeeded",
        DockerStackOperationState.PartialFailed => "docker.stack.state.partial_failed",
        DockerStackOperationState.Failed => "docker.stack.state.failed",
        DockerStackOperationState.Cancelled => "docker.stack.state.cancelled",
        _ => "docker.stack.state.interrupted",
    });
    private void BeginOperation(string? operationName)
    {
        OperationTitle = string.IsNullOrWhiteSpace(operationName) ? text.Get("docker.operation.reading") : operationName;
        OperationLog = text.Format("docker.operation.started", OperationTitle);
        OperationStatus = text.Ref("docker.operation.running_label");
        IsOperationRunning = true;
        StatusText = text.Ref("docker.operation.running", OperationTitle);
    }
    [RelayCommand]
    private void CloseOperationActivity()
    {
        if (IsOperationRunning) return;
        IsOperationLogExpanded = false;
        OperationTitle = string.Empty;
        OperationStatus = string.Empty;
        OperationLog = string.Empty;
    }
    private void AppendOperationLog(IEnumerable<string>? lines)
    {
        if (lines is null) return;
        var values = lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        if (values.Length == 0) return;
        OperationLog = string.Join(Environment.NewLine, new[] { OperationLog }.Concat(values).SelectMany(value => value.Split(Environment.NewLine)).TakeLast(500));
    }
    private void CompleteOperation(string outcome)
    {
        OperationStatus = outcome;
        AppendOperationLog([text.Format("docker.operation.finished", outcome)]);
    }
    /// <summary>
    /// The sentence for a Docker problem code. A refusal from the Compose domain is something an
    /// operator has to be able to act on, so every code this client can provoke is named here rather
    /// than being printed as the raw protocol identifier.
    /// </summary>
    private string ProblemText(string problemCode, string? fallbackKey = null) => problemCode switch
    {
        "docker.image_pull_refused" => text.Get("docker.problem.image_pull_refused"),
        "docker.operation_timeout" => text.Get("docker.problem.timeout"),
        "docker.operation_failed" or "docker.compose_failed" => text.Get("docker.problem.failed"),
        "docker.stack_no_services" => text.Get("docker.problem.stack_no_services"),
        "docker.stack_source_unavailable" => text.Get("docker.stack.source_unavailable"),
        "docker.volume_in_use" => text.Get("docker.volume.in_use"),
        "docker.application_resource_managed" => text.Get("docker.problem.application_resource_managed"),
        "docker.stack_invalid_name" => text.Get("docker.problem.stack_invalid_name"),
        "docker.stack_invalid_compose" => text.Get("docker.problem.stack_invalid_compose"),
        "docker.compose_feature_unsupported" => text.Get("docker.problem.compose_feature_unsupported"),
        "docker.compose_variable_unresolved" => text.Get("docker.problem.compose_variable_unresolved"),
        "docker.stack_definition_changed" => text.Get("docker.problem.stack_definition_changed"),
        "docker.confirmation_required" => text.Get("docker.problem.confirmation_required"),
        "docker.stack_not_found" => text.Get("docker.problem.stack_not_found"),
        "docker.stack_operation_conflict" => text.Get("docker.problem.stack_operation_conflict"),
        "docker.stack_idempotency_required" => text.Get("docker.problem.stack_idempotency_required"),
        "docker.stack_idempotency_conflict" => text.Get("docker.problem.stack_idempotency_conflict"),
        "docker.stack_not_cancellable" => text.Get("docker.problem.stack_not_cancellable"),
        "docker.stack_store_unavailable" => text.Get("docker.problem.stack_store_unavailable"),
        "docker.not_installed" => text.Get("docker.problem.not_installed"),
        "docker.api_incompatible" => text.Get("docker.problem.api_incompatible"),
        "docker.unavailable" or "" => text.Get("docker.problem.engine_unavailable"),
        _ => fallbackKey is null ? problemCode : text.Get(fallbackKey)
    };
    private static IReadOnlyList<string> Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private string FormatContainerDetails(DockerContainerDetailsDto details) => string.Join(Environment.NewLine, new[]
    {
        $"{text.Get("docker.container.name")}: {details.Name}",
        $"{text.Get("docker.container.id")}: {details.Id}",
        $"{text.Get("docker.container.image")}: {details.Image}",
        $"{text.Get("docker.table.state")}: {details.State}",
        $"{text.Get("docker.table.status")}: {details.Status}",
        $"{text.Get("docker.container.created_at")}: {details.Created}",
        $"{text.Get("docker.container.restart")}: {details.RestartPolicy}",
        $"{text.Get("docker.container.working_directory")}: {details.WorkingDirectory}",
        $"{text.Get("docker.container.command")}: {details.Command}",
        FormatSection(text.Get("docker.container.ports"), details.Ports),
        FormatSection(text.Get("docker.container.mounts"), details.Mounts),
        FormatSection(text.Get("docker.container.networks"), details.Networks),
        FormatSection(text.Get("docker.container.environment"), details.Environment),
        FormatSection(text.Get("docker.container.labels"), details.Labels.Select(label => $"{label.Key}={label.Value}"))
    });
    private string FormatNetworkDetails(DockerNetworkDetailsDto details) => string.Join(Environment.NewLine, new[]
    {
        $"{text.Get("docker.table.name")}: {details.Name}",
        $"{text.Get("docker.container.id")}: {details.Id}",
        $"{text.Get("docker.network.driver")}: {details.Driver}",
        $"{text.Get("docker.table.scope")}: {details.Scope}",
        FormatSection(text.Get("docker.resource.attached_containers"), details.Containers),
        FormatSection(text.Get("docker.container.labels"), details.Labels.Select(label => $"{label.Key}={label.Value}"))
    });
    private string FormatVolumeDetails(DockerVolumeDetailsDto details)
    {
        var lines = new List<string>
        {
            $"{text.Get("docker.table.name")}: {details.Name}",
            $"{text.Get("docker.volume.driver")}: {details.Driver}",
            $"{text.Get("docker.table.mount_point")}: {details.Mountpoint}",
        };
        // Deleting an in-use volume is refused, so this list is the impact the operator has to see
        // before deciding to release the data. A container keeps the volume reserved even when stopped.
        if (details.UsedBy.Count > 0)
            lines.Add(FormatSection(text.Get("docker.resource.attached_containers"), details.UsedBy));
        if (details.Labels.Count > 0)
            lines.Add(FormatSection(text.Get("docker.container.labels"), details.Labels.Select(label => $"{label.Key}={label.Value}")));
        return string.Join(Environment.NewLine, lines);
    }
    private static string FormatSection(string heading, IEnumerable<string> values) => $"{heading}:{Environment.NewLine}{string.Join(Environment.NewLine, values)}";
}

/// <summary>
/// Read-only projection of one durable stack operation. The history grid binds to display text, so the
/// kind and the state are localized in one place instead of leaking enum names onto the screen.
/// </summary>
public sealed class StackOperationRow(DockerStackOperationDto operation, DockerManagerViewModel owner) : ObservableObject
{
    public Guid OperationId => operation.OperationId;
    public string Operation => owner.OperationTextFor(operation.Kind);
    public string Result => owner.StateText(operation.State);
    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Operation));
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(Created));
    }
    /// <summary>Empty for a success; the stable code is shown verbatim because it is what a support
    /// request or a bug report has to name.</summary>
    public string Problem => operation.ProblemCode ?? string.Empty;
    public string Created => operation.CreatedAt.ToLocalTime().ToString("g");
}
