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
        try
        {
            statusTask = resources.GetStatusAsync();
            var containersTask = resources.ListContainersAsync();
            var imagesTask = resources.ListImagesAsync();
            var networksTask = resources.ListNetworksAsync();
            var volumesTask = resources.ListVolumesAsync();
            var stacksTask = resources.ListStacksAsync();
            await Task.WhenAll(statusTask, containersTask, imagesTask, networksTask, volumesTask, stacksTask);
            ApplyEngineStatus(await statusTask);
            var selectedId = SelectedContainer?.Id;
            SelectedContainer = null;
            Replace(Containers, await containersTask);
            SelectedContainer = Containers.FirstOrDefault(item => item.Id == selectedId);
            var image = SelectedImage;
            var networkId = SelectedNetwork?.Id;
            var volumeName = SelectedVolume?.Name;
            SelectedImage = null;
            SelectedNetwork = null;
            SelectedVolume = null;
            Replace(Images, await imagesTask);
            var networks = await networksTask;
            Replace(Networks, networks);
            Replace(Volumes, await volumesTask);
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
            // A stopped engine may still report its status while inventory calls fail.
            if (statusTask is { IsCompletedSuccessfully: true }) ApplyEngineStatus(await statusTask);
            else
            {
                _engineObservation = null;
                EngineStatusFailed = true;
                IsDockerAvailable = false;
                StatusText = text.Ref("docker.status.failed", statusTask?.Exception?.GetBaseException().Message ?? exception.Message);
            }
        }
        finally { IsLoading = false; }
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

    [RelayCommand(CanExecute = nameof(CanStartContainer))] private Task StartContainerAsync() => ApplyContainerActionAsync("start");
    [RelayCommand(CanExecute = nameof(CanStopContainer))] private Task StopContainerAsync() => ApplyContainerActionAsync("stop");
    [RelayCommand(CanExecute = nameof(CanRestartContainer))] private Task RestartContainerAsync() => ApplyContainerActionAsync("restart");
    [RelayCommand(CanExecute = nameof(CanPauseContainer))] private Task PauseContainerAsync() => ApplyContainerActionAsync("pause");
    [RelayCommand(CanExecute = nameof(CanUnpauseContainer))] private Task UnpauseContainerAsync() => ApplyContainerActionAsync("unpause");
    [RelayCommand(CanExecute = nameof(HasSelectedContainer))] private Task LoadContainerDetailsAsync() => LoadSelectedContainerDetailsAsync();
    [RelayCommand(CanExecute = nameof(HasSelectedContainer))]
    private async Task EditContainerAsync()
    {
        if (SelectedContainer is null || ShowEditContainerAsync is null) return;
        await ShowEditContainerAsync();
    }
    [RelayCommand(CanExecute = nameof(CanDeleteContainer))]
    private Task DeleteContainerAsync() => ApplyContainerActionAsync("delete");
    [RelayCommand(CanExecute = nameof(HasSelectedContainer))] private async Task LoadContainerLogsAsync()
    {
        var container = SelectedContainer; if (container is null) return;
        await RunQuietReadAsync(text.Get("docker.container.logs"), async () =>
        {
            var logs = await resources.GetContainerLogsAsync(container.Id);
            if (SelectedContainer?.Id != container.Id) return true;
            if (logs is null) return false;
            ContainerLogs = string.Join(Environment.NewLine, logs.Lines);
            StatusText = text.Ref("docker.action.succeeded", OperationText("logs"), container.Names);
            return true;
        });
    }
    [RelayCommand(CanExecute = nameof(HasSelectedContainer))] private async Task LoadContainerStatsAsync()
    {
        var container = SelectedContainer; if (container is null) return;
        await RunQuietReadAsync(text.Get("docker.container.stats"), async () =>
        {
            var stats = await resources.GetContainerStatsAsync(container.Id);
            if (SelectedContainer?.Id != container.Id) return true;
            if (stats is null) return false;
            ContainerStats = text.Format("docker.stats.summary", stats.CpuPercent, stats.MemoryUsage, stats.NetworkIo, stats.BlockIo);
            StatusText = text.Ref("docker.action.succeeded", OperationText("stats"), container.Names);
            return true;
        });
    }

    private bool HasSelectedContainer => SelectedContainer is not null && !IsLoading && !InventoryRefreshFailed;
    private int _containerSelectionRevision;
    private bool _reviewingContainer;
    private bool CanChangeContainer => HasSelectedContainer && !_reviewingContainer && !IsEngineActionRunning && IsDockerAvailable;
    private bool CanStartContainer => CanChangeContainer && SelectedContainer!.State is "created" or "exited";
    private bool CanStopContainer => CanChangeContainer && SelectedContainer!.State == "running";
    private bool CanRestartContainer => CanStopContainer;
    private bool CanPauseContainer => CanChangeContainer && SelectedContainer!.State == "running";
    private bool CanUnpauseContainer => CanChangeContainer && SelectedContainer!.State == "paused";
    private bool CanDeleteContainer => CanStartContainer;
    partial void OnIsDockerAvailableChanged(bool value)
    {
        _engineRevision++;
        NotifyContainerCommands();
        NotifyStackCommands();
    }
    partial void OnIsEngineActionRunningChanged(bool value)
    {
        NotifyContainerCommands();
        NotifyStackCommands();
    }
    partial void OnSelectedContainerChanged(DockerContainerDto? value)
    {
        _containerSelectionRevision++;
        ContainerLogs = ContainerStats = string.Empty;
        ContainerDetails = null;
        ContainerDetailsText = string.Empty;
        ContainerPortsText = ContainerMountsText = ContainerNetworksText = ContainerEnvironmentText = ContainerLabelsText = string.Empty;
        NotifyContainerCommands();
    }
    partial void OnIsLoadingChanged(bool value)
    {
        if (value)
        {
            _engineRevision++;
            PendingResolutions = [];
            ResolutionStatus = default;
            _containerSelectionRevision++;
            OpenSourceFailed = false;
        }
        OnPropertyChanged(nameof(ShowEmptyContainers));
        OnPropertyChanged(nameof(ShowEmptyImages));
        OnPropertyChanged(nameof(ShowEmptyNetworks));
        OnPropertyChanged(nameof(ShowEmptyVolumes));
        OnPropertyChanged(nameof(ShowEmptyStacks));
        NotifyContainerCommands();
        NotifyStackCommands();
        ExportImageCommand.NotifyCanExecuteChanged();
        DeleteImageCommand.NotifyCanExecuteChanged(); DeleteNetworkCommand.NotifyCanExecuteChanged(); DeleteVolumeCommand.NotifyCanExecuteChanged();
        LoadNetworkDetailsCommand.NotifyCanExecuteChanged(); LoadVolumeDetailsCommand.NotifyCanExecuteChanged();
    }
    private void NotifyContainerCommands()
    {
        StartContainerCommand.NotifyCanExecuteChanged(); StopContainerCommand.NotifyCanExecuteChanged(); RestartContainerCommand.NotifyCanExecuteChanged();
        PauseContainerCommand.NotifyCanExecuteChanged(); UnpauseContainerCommand.NotifyCanExecuteChanged(); DeleteContainerCommand.NotifyCanExecuteChanged();
        OpenContainerTimelineCommand.NotifyCanExecuteChanged();
        EditContainerCommand.NotifyCanExecuteChanged(); LoadContainerDetailsCommand.NotifyCanExecuteChanged(); LoadContainerLogsCommand.NotifyCanExecuteChanged(); LoadContainerStatsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Loads the selected container's inspectable runtime details and opens the details window.</summary>
    public async Task LoadSelectedContainerDetailsAsync()
    {
        var container = SelectedContainer;
        if (container is null) return;
        var loaded = false;
        await RunQuietReadAsync(text.Get("docker.resource.details"), async () =>
        {
            var details = await resources.GetContainerAsync(container.Id);
            if (SelectedContainer?.Id != container.Id) return true;
            ContainerDetails = details;
            if (details is null) return false;
            ContainerDetailsText = FormatContainerDetails(details);
            ContainerPortsText = string.Join(Environment.NewLine, details.Ports);
            ContainerMountsText = string.Join(Environment.NewLine, details.Mounts);
            ContainerNetworksText = string.Join(Environment.NewLine, details.Networks);
            ContainerEnvironmentText = string.Join(Environment.NewLine, details.Environment);
            ContainerLabelsText = string.Join(Environment.NewLine, details.Labels.Select(label => $"{label.Key}={label.Value}"));
            StatusText = text.Ref("docker.container.details_loaded", container.Names);
            loaded = true;
            return true;
        });
        if (loaded && ContainerDetails is not null && ShowContainerDetailsAsync is not null)
            await ShowContainerDetailsAsync();
    }
    private async Task ApplyContainerActionAsync(string action)
    {
        var allowed = action switch
        {
            "start" => CanStartContainer,
            "stop" => CanStopContainer,
            "restart" => CanRestartContainer,
            "pause" => CanPauseContainer,
            "unpause" => CanUnpauseContainer,
            "delete" => CanDeleteContainer,
            _ => false
        };
        if (!allowed || SelectedContainer is not { } container) return;
        var change = new DockerContainerChange(container.Id, container.Names, container.State, action);
        var revision = _containerSelectionRevision;
        var review = await ConfirmContainerAsync(change, () => revision == _containerSelectionRevision);
        if (review is null || revision != _containerSelectionRevision || !CanChangeContainer) return;
        Func<DockerOperationResult, DockerLabel> status = result => result.Success
            ? text.Ref("docker.action.succeeded", OperationText(action), container.Names)
            : text.Ref("docker.action.failed", OperationText(action), ProblemText(result.ProblemCode));
        if (action is "start" or "stop" or "restart" or "pause" or "unpause")
        {
            await RunQuietOperationAsync(
                () => CommitContainerAsync(review),
                result => result.Success,
                status);
            return;
        }
        await RunOperationAsync(
            () => CommitContainerAsync(review),
            status,
            operationName: text.Format("docker.operation.container_action", OperationText(action), container.Names));
    }

    private async Task<DockerChangeReview<DockerContainerChange>?> ConfirmContainerAsync(DockerContainerChange change, Func<bool> current)
    {
        if (_reviewingContainer || RequestContainerConfirmationAsync is not { } confirm) return null;
        _reviewingContainer = true;
        NotifyContainerCommands();
        try
        {
            var review = await resources.ReviewContainerChangeAsync(change);
            if (!current() || review.Change != change || review.Revision is not { Length: 64 }) return null;
            var message = text.Format($"docker.container.{change.Action}_confirmation", change.Name, change.ContainerId, change.NewName ?? "")
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            var label = change.Action == "rename" ? text.Get("docker.container.edit") : OperationText(change.Action);
            return await confirm(message, label) && current() ? review : null;
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            await ShowErrorAsync(StatusText);
            return null;
        }
        finally
        {
            _reviewingContainer = false;
            NotifyContainerCommands();
        }
    }

    private Task<DockerOperationResult> CommitContainerAsync(DockerChangeReview<DockerContainerChange> review) =>
        CommitReviewedAsync(() => resources.ApplyContainerChangeAsync(new(review, true)),
            () => resources.GetContainerOperationAsync(review.OperationId));

    private static async Task<DockerOperationResult> CommitReviewedAsync(
        Func<Task<DockerChangeReceipt>> apply, Func<Task<DockerChangeReceipt>> lookup)
    {
        DockerChangeReceipt? receipt = null;
        try { receipt = await apply(); }
        catch (Exception error) when (error is System.Net.Http.HttpRequestException or TimeoutException or TaskCanceledException
            or DockerStackRequestException { ProblemCode: "docker.operation_unavailable" })
        {
            // The Engine may have accepted the request. Only query the original operation.
        }
        if (receipt is null or { Phase: "reconcile" or "dispatching" })
            receipt = await lookup();
        return new(receipt.Success, receipt.ProblemCode);
    }

    /// <summary>Waits for the rename result before allowing the dialog to close.</summary>
    internal async Task<bool> TryUpdateContainerAsync(DockerContainerDto container, string name)
    {
        name = name.Trim();
        if (IsLoading || name.Length == 0 || name == container.Names || !await EnsureDockerAvailableAsync()) return false;
        var review = await ConfirmContainerAsync(new(container.Id, container.Names, container.State, "rename", name), () => !IsLoading);
        if (review == null || IsLoading) return false;
        IsLoading = true;
        BeginOperation(text.Format("docker.operation.update_container", container.Names));
        return await CompleteOperationAsync(
            () => CommitContainerAsync(review),
            result => result.Success ? text.Ref("docker.container.updated", name) : text.Ref("docker.container.update_failed", ProblemText(result.ProblemCode)),
            null, refreshOnFailure: false);
    }

    [RelayCommand] private Task ValidateStackAsync() => PreviewStackAsync();

    /// <summary>
    /// Parses the definition with the server's Compose parser and reports what it would run. Nothing is
    /// applied, so the operator reviews the same document that a deployment will later carry.
    /// </summary>
    private async Task PreviewStackAsync()
    {
        if (IsLoading || !HasStackInput) return;
        var revision = _draftRevision;
        _approvedDraft = null;
        NotifyReviewChanged();
        SetStackPreview(default);
        if (!await EnsureDockerAvailableAsync())
        {
            SetStackPreview(StatusText);
            return;
        }
        IsLoading = true;
        try
        {
            var preview = await resources.PreviewStackAsync(new DockerStackDefinitionDto(StackName.Trim(), ComposeYaml));
            if (revision != _draftRevision) return;
            if (preview.ProjectName != StackName.Trim() || preview.DefinitionVersion is not { Length: >= 12 })
                throw new InvalidDataException();
            _approvedDraft = preview;
            NotifyReviewChanged();
            SetStackPreview(new DockerLabel(() => FormatPreview(preview)));
            StatusText = text.Ref("docker.stack.preview_succeeded", preview.ProjectName, preview.Services.Count, preview.Volumes.Count, preview.Networks.Count);
        }
        catch (Exception exception)
        {
            if (revision != _draftRevision) return;
            StatusText = exception is DockerStackRequestException refusal
                ? StackFailure("docker.stack.validate", refusal.ProblemCode, "docker.stack.validation_failed")
                : text.Ref("docker.stack.validation_failed");
            SetStackPreview(StatusText);
        }
        finally { IsLoading = false; }
    }

    /// <summary>Closes the editor only after the server returns a deployment receipt.</summary>
    public async Task<bool> TryDeployStackAsync()
    {
        if (IsLoading) return false;
        if (HasStackInput && !CanDeployDraft)
        {
            if (NeedsHistoryReview) SetStackPreview(ReviewReminder());
            return false;
        }
        var reviewed = _approvedDraft;
        if (!HasStackInput)
        {
            SetStackPreview(text.Ref("docker.stack.required"));
            return false;
        }
        if (!await EnsureDockerAvailableAsync())
        {
            SetStackPreview(StatusText);
            return false;
        }
        if (reviewed == null || !ReferenceEquals(reviewed, _approvedDraft) || !CanDeployDraft || IsLoading) return false;
        _approvedDraft = null;
        NotifyReviewChanged();
        SetStackPreview(default);
        var name = StackName.Trim();
        var title = text.Format("docker.operation.stack", OperationText("deploy"), name);
        IsLoading = true;
        BeginOperation(title);
        var definition = new DockerStackDefinitionDto(name, ComposeYaml);
        DeploymentReview? submitting = null;
        try
        {
            // Never replace the revision the operator saw with a new preview at submit time.
            AppendOperationLog(Lines(FormatPreview(reviewed)));
            var version = reviewed.DefinitionVersion;
            var key = _deployments.TryGetValue(name, out var prior) && prior.OperationId is null && prior.Version == version
                ? prior.Key : StackKey(DockerStackOperationKind.Deploy, name, version);
            submitting = new DeploymentReview(key, version);
            var operation = await resources.DeployStackAsync(new DockerStackDeployRequest(definition, version), key);
            ForgetConfirmedRequest(key);
            _deployments.Remove(name);
            _ = TrackAcceptedDeploymentAsync(operation);
            return true;
        }
        catch (Exception exception)
        {
            if (exception is DockerStackRequestException refusal)
            {
                StatusText = StackFailure("docker.stack.deploy", refusal.ProblemCode, "docker.stack.refused");
                await ShowUnavailableForProblemAsync(refusal.ProblemCode);
            }
            else
            {
                if (submitting != null) SetReview(name, submitting);
                // A status probe cannot establish whether the server recorded this deployment.
                StatusText = text.Ref(submitting != null ? "docker.stack.receipt_unknown" : "docker.stack.validation_failed");
            }
            SetStackPreview(StatusText);
            CompleteOperation(StatusText);
            IsOperationRunning = false;
            IsLoading = false;
            return false;
        }
    }

    private async Task TrackAcceptedDeploymentAsync(DockerStackOperationDto operation)
    {
        try { await TrackStackOperationAsync(operation); }
        catch (Exception exception) { await FailStackOperationAsync(exception); }
        finally
        {
            IsOperationRunning = false;
            IsLoading = false;
            await RefreshAsync();
        }
    }

    private long _stackRead;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyServices), nameof(ShowEmptyOperations))]
    private bool _loadingStackDetails;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyServices), nameof(ShowEmptyOperations), nameof(ShowPreviousDetails), nameof(RefreshDetailsLabel))]
    private bool _stackDetailsFailed;
    public bool ShowEmptyServices => !LoadingStackDetails && !StackDetailsFailed && StackServices.Count == 0;
    public bool ShowEmptyOperations => !LoadingStackDetails && !StackDetailsFailed && StackOperations.Count == 0;
    public string RefreshDetailsLabel => text.Get(StackDetailsFailed ? "docker.stack.retry" : "docker.stack.refresh_details");
    public bool ShowPreviousDetails => StackDetailsFailed && (StackServices.Count > 0 || StackOperations.Count > 0);
    public bool ShowStackDetails => SelectedStack is not null && !InventoryRefreshFailed;
    private bool CanRefreshStack => HasSelectedStack && !LoadingStackDetails;

    [RelayCommand(CanExecute = nameof(CanRefreshStack))]
    private async Task LoadStackServicesAsync()
    {
        var stack = SelectedStack;
        if (stack is null || InventoryRefreshFailed || !IsDockerAvailable) return;
        var read = ++_stackRead;
        LoadingStackDetails = true;
        StackDetailsFailed = false;
        LoadStackServicesCommand.NotifyCanExecuteChanged();
        try
        {
            var services = await resources.ListStackServicesAsync(stack.Name);
            if (read != _stackRead) return;
            var operations = await resources.ListStackOperationsAsync(stack.Name);
            if (read != _stackRead) return;
            Replace(StackServices, services);
            Replace(StackOperations, operations.Select(operation =>
                new StackOperationRow(operation, this)));
        }
        catch (Exception)
        {
            if (read != _stackRead) return;
            StackDetailsFailed = true;
        }
        finally
        {
            if (read == _stackRead)
            {
                LoadingStackDetails = false;
                LoadStackServicesCommand.NotifyCanExecuteChanged();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task StartStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Start);
    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task StopStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Stop);
    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task RestartStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Restart);
    [RelayCommand(CanExecute = nameof(CanChangeStack))] private Task DeleteStackAsync() => ApplySelectedStackActionAsync(DockerStackOperationKind.Delete);
    [RelayCommand(CanExecute = nameof(HasSelectedStack))]
    private async Task EditStackAsync()
    {
        var stack = SelectedStack;
        if (stack is null || ShowEditStackAsync is null) return;
        DockerStackDefinitionDto? definition = null;
        await RunQuietReadAsync(text.Get("docker.stack.edit"), async () =>
        {
            definition = await resources.GetStackDefinitionAsync(stack.Name);
            if (SelectedStack?.Name != stack.Name)
            {
                definition = null;
                return true;
            }
            if (definition is null) return false;
            StatusText = text.Ref("docker.stack.source_loaded", stack.Name);
            return true;
        }, text.Get("docker.stack.source_unavailable"));
        if (definition is null) return;
        StackName = definition.Name;
        ComposeYaml = definition.ComposeYaml;
        await ShowEditStackAsync();
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenSourceLabel))]
    private bool _openSourceFailed;
    public string OpenSourceLabel => text.Get(OpenSourceFailed ? "docker.stack.retry_source" : "docker.stack.open_source");
    private bool CanOpenStackSource => HasSelectedStack && !string.IsNullOrWhiteSpace(SelectedStack?.ConfigDirectory) && TryOpenFileBrowser is not null;

    [RelayCommand(CanExecute = nameof(CanOpenStackSource))]
    private void OpenSelectedStackSource()
    {
        if (!CanOpenStackSource) return;
        var stack = SelectedStack!;
        var accepted = TryOpenFileBrowser!(stack.ConfigDirectory);
        if (stack == SelectedStack && HasSelectedStack) OpenSourceFailed = !accepted;
    }

    private bool HasSelectedStack => ShowStackDetails && !IsLoading;
    private bool _reviewingStack;
    private bool CanChangeStack => HasSelectedStack && IsDockerAvailable && !IsEngineActionRunning && !_reviewingStack;
    partial void OnSelectedStackChanged(DockerStackDto? value)
    {
        OpenSourceFailed = false;
        ++_stackRead;
        LoadingStackDetails = StackDetailsFailed = false;
        Replace(StackServices, []);
        Replace(StackOperations, []);
        NotifyStackCommands();
        if (value is not null) _ = LoadStackServicesAsync();
    }
    private void NotifyStackCommands()
    {
        OpenStackTimelineCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowStackDetails));
        LoadStackServicesCommand.NotifyCanExecuteChanged();
        StartStackCommand.NotifyCanExecuteChanged(); StopStackCommand.NotifyCanExecuteChanged(); RestartStackCommand.NotifyCanExecuteChanged();
        EditStackCommand.NotifyCanExecuteChanged(); OpenSelectedStackSourceCommand.NotifyCanExecuteChanged();
        DeleteStackCommand.NotifyCanExecuteChanged();
    }
    private async Task ApplySelectedStackActionAsync(DockerStackOperationKind kind)
    {
        if (!CanChangeStack || SelectedStack is not { } stack) return;
        var action = DockerStackActionRoutes.Segment(kind);
        var label = OperationText(action);
        if (RequestStackConfirmationAsync is not { } confirm) return;
        var read = _stackRead;
        _reviewingStack = true;
        NotifyStackCommands();
        DockerStackActionReview review;
        try
        {
            review = await resources.ReviewStackActionAsync(stack.Name, kind);
            if (read != _stackRead || SelectedStack != stack) return;
            if (review.ProjectName != stack.Name || review.Action != action ||
                review.Revision is not { Length: 64 } || !review.Revision.All(char.IsAsciiHexDigitUpper) ||
                review.ReviewId is not { Length: 75 } || review.Containers < 0 || review.Networks < 0 || review.Volumes < 0)
            {
                StatusText = text.Ref("docker.status.failed", ProblemText("docker.stack_definition_changed"));
                return;
            }
            var message = text.Format($"docker.stack.{action}_confirmation", stack.Name) + "\n\n" +
                text.Format("docker.stack.impact", review.Containers, review.Networks, review.Volumes, review.Revision[..12]);
            if (!string.IsNullOrWhiteSpace(stack.ConfigFiles))
                message += $"\n\n{text.Get("docker.table.config_files")} · {stack.ConfigFiles}";
            if (!await confirm(message, label)) return;
        }
        catch (Exception error)
        {
            if (read == _stackRead) StatusText = text.Ref("docker.status.failed",
                error is DockerStackRequestException refusal ? ProblemText(refusal.ProblemCode) : error.Message);
            return;
        }
        finally
        {
            _reviewingStack = false;
            NotifyStackCommands();
        }
        if (read != _stackRead || !CanChangeStack || SelectedStack != stack) return;
        IsLoading = true;
        BeginOperation(text.Format("docker.operation.stack", label, stack.Name));
        _ = ApplyStackActionCoreAsync(stack.Name, kind, review);
    }

    private async Task ApplyStackActionCoreAsync(string name, DockerStackOperationKind kind, DockerStackActionReview review)
    {
        try
        {
            var key = StackKey(kind, name, review.Revision);
            var operation = await resources.ApplyStackActionAsync(name, kind, new DockerStackActionRequest(review.Revision, review.ReviewId, true), key);
            ForgetConfirmedRequest(key);
            await TrackStackOperationAsync(operation);
        }
        catch (Exception exception) { await FailStackOperationAsync(exception); }
        finally
        {
            IsOperationRunning = false;
            IsLoading = false;
            await RefreshAsync();
        }
    }

    private async Task<bool> SubmitResourceAsync(string title, Func<Task<DockerOperationResult>> operation,
        Func<DockerOperationResult, DockerLabel> status)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return false;
        IsLoading = true;
        BeginOperation(title);
        return await CompleteOperationAsync(operation, status, null, refreshOnFailure: false);
    }

    internal async Task<bool> TryPullImageAsync(string name, Func<string, Task<bool>> confirm)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return false;
        var change = new DockerImageOperationRequest(name);
        var title = text.Format("docker.operation.pull", name);
        DockerChangeReview<DockerImageOperationRequest> review;
        try
        {
            review = await resources.ReviewImagePullAsync(change);
            if (IsLoading || review.Change != change || review.Revision is not { Length: 64 }) return false;
            var message = title
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            if (!await confirm(message))
            {
                StatusText = default;
                return false;
            }
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            return false;
        }
        return await SubmitResourceAsync(title,
            () => CommitReviewedAsync(() => resources.ApplyImagePullAsync(new(review, true)),
                () => resources.GetImagePullOperationAsync(review.OperationId)),
            result => result.Success ? text.Ref("docker.image.pull_succeeded", name)
                : text.Ref("docker.image.pull_failed", ProblemText(result.ProblemCode)));
    }

    internal async Task<bool> TryCreateContainerAsync(Func<string, Task<bool>> confirm)
    {
        if (IsLoading) return false;
        if (string.IsNullOrWhiteSpace(ContainerName) || string.IsNullOrWhiteSpace(ContainerImage))
        {
            StatusText = text.Ref("docker.container.required");
            return false;
        }
        if (!await EnsureDockerAvailableAsync()) return false;
        var request = new DockerContainerCreateRequest(ContainerName.Trim(), ContainerImage.Trim(),
            Lines(ContainerArguments), Lines(ContainerPorts), Lines(ContainerEnvironment), Lines(ContainerMounts),
            ContainerNetwork, ContainerRestartPolicy);
        var title = text.Format("docker.operation.create_container", request.Name);
        DockerContainerCreationReview proof;
        try
        {
            proof = await resources.ReviewContainerCreationAsync(request);
            if (IsLoading || !DockerImageRemoval.FullId(proof.ImageId) ||
                proof.NetworkId is not { Length: 64 } || proof.Revision is not { Length: 64 }) return false;
            var message = title + "\n" + request.Image + "\n" + proof.ImageId
                + "\n" + text.Get("docker.container.network") + " · " + request.Network + " · " + proof.NetworkId[..12]
                + "\n" + text.Get("docker.container.restart") + " · " + request.RestartPolicy
                + (request.Ports is { Count: > 0 } ? "\n" + text.Get("docker.container.ports") + "\n" + string.Join("\n", request.Ports) : "")
                + (request.Mounts is { Count: > 0 } ? "\n" + text.Get("docker.container.mounts") + "\n" + string.Join("\n", request.Mounts) : "")
                + "\n" + text.Format("docker.container.review", proof.Revision[..12], proof.OperationId);
            if (!await confirm(message) || IsLoading)
            {
                StatusText = default;
                return false;
            }
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            return false;
        }
        IsLoading = true;
        BeginOperation(title);
        return await CompleteOperationAsync(
            () => CommitReviewedAsync(() => resources.ApplyContainerCreationAsync(new(proof.Bind(request), true)),
                () => resources.GetContainerCreationOperationAsync(proof.OperationId)),
            result => result.Success ? text.Ref("docker.container.created", request.Name) : text.Ref("docker.container.create_failed", ProblemText(result.ProblemCode)),
            onSuccess: () =>
            {
                ContainerName = ContainerImage = ContainerArguments = ContainerPorts = ContainerEnvironment = ContainerMounts = string.Empty;
                ContainerNetwork = "bridge";
                ContainerRestartPolicy = "unless-stopped";
            },
            refreshOnFailure: false);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteImage))] private async Task DeleteImageAsync()
    {
        var image = SelectedImage;
        if (image == null || !CanDeleteImage) return;
        var change = new DockerImageRemoval(image.Id, $"{image.Repository}:{image.Tag}");
        bool Current() => ReferenceEquals(image, SelectedImage) && CanDeleteImage;
        DockerChangeReview<DockerImageRemoval> review;
        try
        {
            review = await resources.ReviewImageRemovalAsync(change);
            if (!Current() || review.Change != change || review.Revision is not { Length: 64 }) return;
            var message = text.Format("docker.image.delete_confirmation", $"{change.Reference} ({image.Id})")
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            if (!await ConfirmDeletionAsync(message) || !Current()) return;
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            await ShowErrorAsync(StatusText);
            return;
        }
        await RunOperationAsync(
            () => CommitReviewedAsync(() => resources.ApplyImageRemovalAsync(new(review, true)),
                () => resources.GetImageOperationAsync(review.OperationId)),
            result => result.Success ? text.Ref("docker.image.deleted", image.Repository) : text.Ref("docker.image.delete_failed", ProblemText(result.ProblemCode)),
            operationName: text.Format("docker.operation.delete_image", image.Repository));
    }
    private bool CanDeleteImage => DockerImageRemoval.FullId(SelectedImage?.Id) && !IsLoading && !InventoryRefreshFailed;
    partial void OnSelectedImageChanged(DockerImageDto? value)
    {
        _imageSelection++;
        ExportImageCommand.NotifyCanExecuteChanged();
        DeleteImageCommand.NotifyCanExecuteChanged();
    }

    internal async Task<bool> TryCreateNetworkAsync(string name, string driver, Func<string, Task<bool>> confirm)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return false;
        var change = new DockerNetworkCreateRequest(name, driver);
        var title = text.Format("docker.operation.create_network", name);
        DockerChangeReview<DockerNetworkCreateRequest> review;
        try
        {
            review = await resources.ReviewNetworkCreationAsync(change);
            if (IsLoading || review.Change != change || review.Revision is not { Length: 64 }) return false;
            var message = title + "\n" + text.Get("docker.network.driver") + " · " + driver
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            if (!await confirm(message))
            {
                StatusText = default;
                return false;
            }
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            return false;
        }
        return await SubmitResourceAsync(title,
            () => CommitReviewedAsync(() => resources.ApplyNetworkCreationAsync(new(review, true)),
                () => resources.GetNetworkCreationOperationAsync(review.OperationId)),
            result => result.Success ? text.Ref("docker.network.created", name)
                : text.Ref("docker.network.create_failed", ProblemText(result.ProblemCode)));
    }

    [RelayCommand(CanExecute = nameof(CanDeleteNetwork))] private async Task DeleteNetworkAsync()
    {
        var network = SelectedNetwork;
        if (network == null || !CanDeleteNetwork) return;
        var change = new DockerNetworkRemoval(network.Id, network.Name, network.Driver, network.Scope);
        bool Current() => ReferenceEquals(network, SelectedNetwork) && CanDeleteNetwork;
        DockerChangeReview<DockerNetworkRemoval> review;
        try
        {
            review = await resources.ReviewNetworkRemovalAsync(change);
            if (!Current() || review.Change != change || review.Revision is not { Length: 64 }) return;
            var message = text.Format("docker.network.delete_confirmation", $"{network.Name} ({network.Id})")
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            if (!await ConfirmDeletionAsync(message) || !Current()) return;
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            await ShowErrorAsync(StatusText);
            return;
        }
        await RunOperationAsync(
            () => CommitReviewedAsync(() => resources.ApplyNetworkRemovalAsync(new(review, true)),
                () => resources.GetNetworkOperationAsync(review.OperationId)),
            result => result.Success ? text.Ref("docker.network.deleted", network.Name) : text.Ref("docker.network.delete_failed", ProblemText(result.ProblemCode)),
            operationName: text.Format("docker.operation.delete_network", network.Name));
    }
    private bool CanDeleteNetwork => SelectedNetwork is { Id.Length: 64, Scope: "local" } network &&
        network.Id.All(char.IsAsciiHexDigitLower) && network.Name is not ("bridge" or "host" or "none" or "docker_gwbridge" or "ingress") &&
        !IsLoading && !InventoryRefreshFailed;
    [RelayCommand(CanExecute = nameof(CanLoadNetworkDetails))]
    private async Task LoadNetworkDetailsAsync()
    {
        var network = SelectedNetwork;
        if (network is null) return;
        ResourceDetailsText = string.Empty;
        var loaded = false;
        await RunQuietReadAsync(text.Get("docker.resource.details"), async () =>
        {
            var details = await resources.GetNetworkAsync(network.Id);
            if (SelectedNetwork?.Id != network.Id) return true;
            if (details is null) return false;

            ResourceDetailsTitle = text.Format("docker.resource.network_details", network.Name);
            ResourceDetailsText = FormatNetworkDetails(details);
            StatusText = text.Ref("docker.resource.details_loaded", network.Name);
            loaded = true;
            return true;
        }, text.Format("docker.resource.details_unavailable", network.Name));
        if (loaded && !string.IsNullOrWhiteSpace(ResourceDetailsText) && ShowResourceDetailsAsync is not null)
            await ShowResourceDetailsAsync();
    }
    private bool CanLoadNetworkDetails => SelectedNetwork is not null && !IsLoading && !InventoryRefreshFailed;
    partial void OnSelectedNetworkChanged(DockerNetworkDto? value)
    {
        ResourceDetailsText = string.Empty;
        DeleteNetworkCommand.NotifyCanExecuteChanged();
        LoadNetworkDetailsCommand.NotifyCanExecuteChanged();
    }

    internal async Task<bool> TryCreateVolumeAsync(string name, string driver, Func<string, Task<bool>> confirm)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return false;
        if (!DockerVolumeChange.ValidDriver(driver)) return false;
        var change = new DockerVolumeChange(name, driver, "create");
        var title = text.Format("docker.operation.create_volume", name);
        DockerChangeReview<DockerVolumeChange> review;
        try
        {
            review = await resources.ReviewVolumeAsync(change);
            if (IsLoading || !change.Matches(review.Change) || review.Revision is not { Length: 64 }) return false;
            var message = title + "\n" + text.Get("docker.volume.driver") + " · " + driver
                + VolumeDriverWarning(driver)
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            if (!await confirm(message))
            {
                StatusText = default;
                return false;
            }
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            return false;
        }
        return await SubmitResourceAsync(title,
            () => CommitReviewedAsync(() => resources.ApplyVolumeAsync(new(review, true)),
                () => resources.GetVolumeOperationAsync(review.OperationId)),
            result => result.Success ? text.Ref("docker.volume.created", name)
                : text.Ref("docker.volume.create_failed", ProblemText(result.ProblemCode)));
    }

    [RelayCommand(CanExecute = nameof(CanDeleteVolume))] private async Task DeleteVolumeAsync()
    {
        var volume = SelectedVolume;
        if (volume == null || !CanDeleteVolume) return;
        var change = new DockerVolumeChange(volume.Name, volume.Driver, "remove");
        bool Current() => ReferenceEquals(volume, SelectedVolume) && CanDeleteVolume;
        DockerChangeReview<DockerVolumeChange> review;
        try
        {
            review = await resources.ReviewVolumeAsync(change);
            if (!Current() || !change.Matches(review.Change) || review.Revision is not { Length: 64 }) return;
            var message = text.Format("docker.volume.delete_confirmation", volume.Name)
                + "\n" + text.Get("docker.volume.driver") + " · " + volume.Driver + VolumeDriverWarning(volume.Driver)
                + "\n" + text.Format("docker.container.review", review.Revision[..12], review.OperationId);
            if (!await ConfirmDeletionAsync(message) || !Current()) return;
        }
        catch (Exception error)
        {
            StatusText = text.Ref("docker.status.failed", error.Message);
            await ShowErrorAsync(StatusText);
            return;
        }
        await RunOperationAsync(
            () => CommitReviewedAsync(() => resources.ApplyVolumeAsync(new(review, true)),
                () => resources.GetVolumeOperationAsync(review.OperationId)),
            result => result.Success ? text.Ref("docker.volume.deleted", volume.Name) : text.Ref("docker.volume.delete_failed", ProblemText(result.ProblemCode)),
            operationName: text.Format("docker.operation.delete_volume", volume.Name));
    }
    private string VolumeDriverWarning(string driver) =>
        driver == "local" ? "" : "\n" + text.Get("docker.volume.plugin_warning");

    private bool CanDeleteVolume => DockerVolumeChange.ValidDriver(SelectedVolume?.Driver) && !IsLoading && !InventoryRefreshFailed;
    [RelayCommand(CanExecute = nameof(CanLoadVolumeDetails))]
    private async Task LoadVolumeDetailsAsync()
    {
        var volume = SelectedVolume;
        if (volume is null) return;
        ResourceDetailsText = string.Empty;
        var loaded = false;
        await RunQuietReadAsync(text.Get("docker.resource.details"), async () =>
        {
            var details = await resources.GetVolumeAsync(volume.Name);
            if (SelectedVolume?.Name != volume.Name) return true;
            if (details is null) return false;

            ResourceDetailsTitle = text.Format("docker.resource.volume_details", volume.Name);
            ResourceDetailsText = FormatVolumeDetails(details);
            StatusText = text.Ref("docker.resource.details_loaded", volume.Name);
            loaded = true;
            return true;
        }, text.Format("docker.resource.details_unavailable", volume.Name));
        if (loaded && !string.IsNullOrWhiteSpace(ResourceDetailsText) && ShowResourceDetailsAsync is not null)
            await ShowResourceDetailsAsync();
    }
    private bool CanLoadVolumeDetails => SelectedVolume is not null && !IsLoading && !InventoryRefreshFailed;
    partial void OnSelectedVolumeChanged(DockerVolumeDto? value)
    {
        ResourceDetailsText = string.Empty;
        DeleteVolumeCommand.NotifyCanExecuteChanged();
        LoadVolumeDetailsCommand.NotifyCanExecuteChanged();
    }

    private async Task<bool> ConfirmDeletionAsync(string message) =>
        RequestDeletionConfirmationAsync is not null && await RequestDeletionConfirmationAsync(message);

    private async Task<bool> RunOperationAsync(Func<Task<DockerOperationResult>> operation, Func<DockerOperationResult, DockerLabel> status, Action? onSuccess = null, string? operationName = null)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return false;
        IsLoading = true;
        BeginOperation(operationName);
        _ = CompleteOperationAsync(operation, status, onSuccess);
        return true;
    }
    private async Task<bool> CompleteOperationAsync(Func<Task<DockerOperationResult>> operation, Func<DockerOperationResult, DockerLabel> status, Action? onSuccess, bool refreshOnFailure = true)
    {
        var succeeded = false;
        try
        {
            var result = await operation();
            succeeded = result.Success;
            StatusText = status(result);
            AppendOperationLog(result.LogLines);
            CompleteOperation(StatusText);
            if (result.Success) onSuccess?.Invoke();
            else await ShowUnavailableForProblemAsync(result.ProblemCode);
        }
        catch (Exception exception)
        {
            StatusText = text.Ref("docker.status.failed", exception.Message);
            AppendOperationLog([exception.Message]);
            CompleteOperation(StatusText);
            await ShowUnavailableForExceptionAsync();
        }
        finally { IsOperationRunning = false; IsLoading = false; }
        if (succeeded || refreshOnFailure) await RefreshAsync();
        return succeeded;
    }
    /// <summary>
    /// Watches a durable operation until it reaches a terminal state. The ledger, not this loop, is the
    /// authority: keep showing progress until a terminal state is observed; an operation
    /// that outlives the window is still readable from its own record.
    /// </summary>
    private async Task TrackStackOperationAsync(DockerStackOperationDto operation)
    {
        var current = operation;
        var action = OperationText(DockerStackActionRoutes.Segment(current.Kind));
        AppendOperationLog([text.Format("docker.stack.operation_queued", current.OperationId.ToString("D"))]);
        var lastStage = string.Empty;
        var operationPrefix = OperationLog;
        var diagnosticSnapshot = string.Empty;
        while (current.State is DockerStackOperationState.Queued or DockerStackOperationState.Running)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            DockerStackOperationDto? update;
            try { update = await resources.GetStackOperationAsync(current.OperationId); }
            catch (Exception) { update = null; }
            if (update is null || update.OperationId != current.OperationId)
            {
                // The receipt remains valid even if the operation can no longer be read.
                OperationStatus = StatusText = text.Ref("docker.stack.tracking_lost");
                AppendOperationLog([StatusText.Resolve(), current.OperationId.ToString("D")]);
                return;
            }
            current = update;
            if (current.State is not (DockerStackOperationState.Queued or DockerStackOperationState.Running)) break;
            StatusText = text.Ref("docker.stack.operation_running", action, current.ProjectName, current.Stage.ToString());
            OperationStatus = StatusText;
            if (lastStage != current.Stage.ToString())
            {
                lastStage = current.Stage.ToString();
                operationPrefix += Environment.NewLine + $"[{DateTime.Now:HH:mm:ss}] {StatusText}";
            }
            try
            {
                var live = await resources.GetStackOperationDiagnosticsAsync(current.OperationId);
                if (live is not null) diagnosticSnapshot = string.Join(Environment.NewLine, live.Lines);
            }
            catch (Exception) { /* A diagnostic read must not interrupt tracking the operation. */ }
            OperationLog = string.Join(Environment.NewLine, new[] { operationPrefix, diagnosticSnapshot }.Where(value => !string.IsNullOrEmpty(value)));
        }

        try
        {
            var diagnostics = await resources.GetStackOperationDiagnosticsAsync(current.OperationId);
            if (diagnostics is not null)
                OperationLog = string.Join(Environment.NewLine, new[] { operationPrefix }.Concat(diagnostics.Lines));
        }
        catch (Exception) { AppendOperationLog([text.Get("docker.stack.diagnostics_unavailable")]); }

        // The observed services are the outcome. A partial failure is exactly the case where the
        // operator has to choose between retrying, stopping, or removing the project.
        AppendOperationLog(ServiceOutcomeLines(current));
        StatusText = text.Ref(OutcomeKey(current.State), action, current.ProjectName);
        if (current.State is DockerStackOperationState.Failed) await ShowUnavailableForProblemAsync(current.ProblemCode ?? string.Empty);
        CompleteOperation(StatusText);
    }

    private async Task FailStackOperationAsync(Exception exception)
    {
        var reason = exception is DockerStackRequestException error ? ProblemText(error.ProblemCode) : exception.Message;
        StatusText = text.Ref("docker.status.failed", reason);
        AppendOperationLog([reason]);
        if (exception is DockerStackRequestException refusal) await ShowUnavailableForProblemAsync(refusal.ProblemCode);
        else await ShowUnavailableForExceptionAsync();
        CompleteOperation(StatusText);
    }

    private static string OutcomeKey(DockerStackOperationState state) => state switch
    {
        DockerStackOperationState.Succeeded => "docker.stack.succeeded",
        DockerStackOperationState.PartialFailed => "docker.stack.partial_failed",
        DockerStackOperationState.Interrupted => "docker.stack.interrupted",
        DockerStackOperationState.Cancelled => "docker.stack.cancelled",
        _ => "docker.stack.failed",
    };

    private IEnumerable<string> ServiceOutcomeLines(DockerStackOperationDto operation) =>
        operation.Services.Select(service => $"{service.Service} · {service.State} · {service.Status}")
            .Prepend($"{text.Get("docker.stack.observed_services")}:");

    private DockerLabel StackFailure(string actionKey, string problemCode, string fallbackKey) =>
        new(() => text.Format("docker.action.failed", text.Get(actionKey), ProblemText(problemCode, fallbackKey)));

    private string FormatPreview(DockerStackPreviewDto preview) => string.Join(Environment.NewLine, new[]
    {
        $"{text.Get("docker.stack.preview_version")}: {preview.DefinitionVersion[..12]}",
        $"{text.Get("docker.stack.services")}: {string.Join(", ", preview.Services.Select(service => service.Image.Length > 0 ? $"{service.Service} ({service.Image})" : service.Service))}",
        $"{text.Get("docker.stack.preview_volumes")}: {string.Join(", ", preview.Volumes)}",
        $"{text.Get("docker.stack.preview_networks")}: {string.Join(", ", preview.Networks)}",
    });

    // A receipt ends the retry window. A later explicit action must not replay that receipt.
    private void ForgetConfirmedRequest(string key)
    {
        if (_lastStackKey != key) return;
        _lastStackRequest = null;
        _lastStackKey = null;
    }

    private string StackKey(DockerStackOperationKind kind, string name, string reference)
    {
        var request = $"{kind}|{name}|{reference}";
        if (!string.Equals(request, _lastStackRequest, StringComparison.Ordinal))
        {
            _lastStackRequest = request;
            _lastStackKey = Guid.NewGuid().ToString("N");
        }
        return _lastStackKey!;
    }
    private string? _lastStackRequest;
    private string? _lastStackKey;

    private async Task RunQuietOperationAsync<TResult>(Func<Task<TResult>> operation, Func<TResult, bool> isSuccess, Func<TResult, DockerLabel> status)
    {
        if (IsLoading || !await EnsureDockerAvailableAsync()) return;
        IsLoading = true;
        try
        {
            var result = await operation();
            StatusText = status(result);
            if (!isSuccess(result)) await ShowErrorAsync(StatusText);
        }
        catch (Exception exception)
        {
            StatusText = text.Ref("docker.status.failed", exception.Message);
            await ShowErrorAsync(StatusText);
        }
        finally { IsLoading = false; }
        await RefreshAsync();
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
            StatusText = text.Ref("docker.action.failed", operationName, exception.Message);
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
            return text.Format("docker.status.failed", error.Message);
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
