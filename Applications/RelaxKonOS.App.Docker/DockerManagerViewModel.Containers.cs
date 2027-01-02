using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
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
            var revision = _containerSelectionRevision;
            var logs = await resources.GetContainerLogsAsync(container.Id);
            if (revision != _containerSelectionRevision || !ReferenceEquals(SelectedContainer, container)) return true;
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
            var revision = _containerSelectionRevision;
            var stats = await resources.GetContainerStatsAsync(container.Id);
            if (revision != _containerSelectionRevision || !ReferenceEquals(SelectedContainer, container)) return true;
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
            var revision = _containerSelectionRevision;
            var details = await resources.GetContainerAsync(container.Id);
            if (revision != _containerSelectionRevision || !ReferenceEquals(SelectedContainer, container)) return true;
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
            StatusText = text.Ref("docker.status.failed", text.Error(error));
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

}
