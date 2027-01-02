using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
    [RelayCommand(CanExecute = nameof(CanDeleteImage))] private async Task DeleteImageAsync()
    {
        var image = SelectedImage;
        if (image == null || !CanDeleteImage) return;
        var change = new DockerImageRemoval(image.Id, $"{image.Repository}:{image.Tag}");
        var selection = _imageSelection;
        bool Current() => selection == _imageSelection && ReferenceEquals(image, SelectedImage) && CanDeleteImage;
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
            if (error is UnauthorizedAccessException) ForgetInventory();
            StatusText = text.Ref("docker.status.failed", text.Error(error));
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
            if (error is UnauthorizedAccessException) ForgetInventory();
            StatusText = text.Ref("docker.status.failed", text.Error(error));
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
        var selection = _networkSelection;
        bool Current() => selection == _networkSelection && ReferenceEquals(network, SelectedNetwork) && CanDeleteNetwork;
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
            if (error is UnauthorizedAccessException) ForgetInventory();
            StatusText = text.Ref("docker.status.failed", text.Error(error));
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
        var selection = _networkSelection;
        ResourceDetailsText = string.Empty;
        var loaded = false;
        await RunQuietReadAsync(text.Get("docker.resource.details"), async () =>
        {
            var details = await resources.GetNetworkAsync(network.Id);
            if (selection != _networkSelection || !ReferenceEquals(network, SelectedNetwork)) return true;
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
    private long _networkSelection;
    partial void OnSelectedNetworkChanged(DockerNetworkDto? value)
    {
        _networkSelection++;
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
            if (error is UnauthorizedAccessException) ForgetInventory();
            StatusText = text.Ref("docker.status.failed", text.Error(error));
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
        var selection = _volumeSelection;
        bool Current() => selection == _volumeSelection && ReferenceEquals(volume, SelectedVolume) && CanDeleteVolume;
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
            if (error is UnauthorizedAccessException) ForgetInventory();
            StatusText = text.Ref("docker.status.failed", text.Error(error));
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
        var selection = _volumeSelection;
        ResourceDetailsText = string.Empty;
        var loaded = false;
        await RunQuietReadAsync(text.Get("docker.resource.details"), async () =>
        {
            var details = await resources.GetVolumeAsync(volume.Name);
            if (selection != _volumeSelection || !ReferenceEquals(volume, SelectedVolume)) return true;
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
    private long _volumeSelection;
    partial void OnSelectedVolumeChanged(DockerVolumeDto? value)
    {
        _volumeSelection++;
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
            StatusText = text.Ref("docker.status.failed", text.Error(exception));
            AppendOperationLog([text.Error(exception)]);
            CompleteOperation(StatusText);
            await ShowUnavailableForExceptionAsync();
        }
        finally { IsOperationRunning = false; IsLoading = false; }
        if (succeeded || refreshOnFailure) await RefreshAsync();
        return succeeded;
    }
}
