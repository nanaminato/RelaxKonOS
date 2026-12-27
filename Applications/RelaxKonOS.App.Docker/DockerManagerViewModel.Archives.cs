using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
    public Func<string, Task<byte[]?>>? PickArchive { get; set; }
    public Func<string, byte[], Func<bool>, Task<bool>>? SaveArchive { get; set; }
    public Func<string, string, Task<bool>>? ConfirmArchive { get; set; }
    private long _imageSelection;

    [RelayCommand(CanExecute = nameof(CanDeleteImage))]
    private async Task ExportImageAsync()
    {
        if (SelectedImage is not { } image || !CanDeleteImage || SaveArchive == null) return;
        var generation = _imageSelection;
        bool Current() => HasManagementAccess && ReferenceEquals(SelectedImage, image) &&
            generation == _imageSelection && !InventoryRefreshFailed;
        IsLoading = true;
        try
        {
            if (!HasManagementAccess) throw new UnauthorizedAccessException();
            var response = await resources.ExportImageAsync(image.Id, WorkspaceLifetime);
            if (!Current()) return;
            var archive = await Task.Run(() => DockerImportArchive.Read(image.Id, response.ContentBase64), WorkspaceLifetime);
            if (archive == null || response.ImageId != image.Id ||
                response.ContentBase64 != Convert.ToBase64String(archive.Payload)) throw new InvalidDataException();
            if (Current() && await SaveArchive(image.Id, archive.Payload, Current) && Current())
                StatusText = text.Ref("docker.archive.exported", image.Id);
        }
        catch (OperationCanceledException) when (WorkspaceLifetime.IsCancellationRequested) { }
        catch (Exception error) { await ReportArchiveErrorAsync(error); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task BuildImageAsync()
    {
        if (IsLoading || PickArchive == null || ConfirmArchive == null || !await EnsureDockerAvailableAsync()) return;
        IsLoading = true;
        try
        {
            if (!HasManagementAccess) throw new UnauthorizedAccessException();
            var file = await PickArchive(text.Get("docker.build.action"));
            if (file == null || !HasManagementAccess) return;
            var archive = await Task.Run(() => DockerBuildContext.Read(file), WorkspaceLifetime)
                ?? throw new InvalidDataException();
            var request = new DockerImageBuild(archive.Digest, Convert.ToBase64String(file));
            if (!HasManagementAccess || !await ConfirmArchive(text.Format("docker.build.upload", archive.Digest),
                text.Get("docker.archive.review")) || !HasManagementAccess) return;
            var proof = await resources.ReviewImageBuildAsync(request, WorkspaceLifetime);
            if (proof.ContextDigest != archive.Digest || proof.Reference != request.Reference || !archive.StageBases.SequenceEqual(proof.StageBases, StringComparer.Ordinal) ||
                proof.FileCount != archive.FileCount || proof.RunsCommands != archive.RunsCommands ||
                proof.Revision is not { Length: 64 } || proof.OperationId == Guid.Empty || proof.ReviewId is not { Length: 64 })
                throw new InvalidDataException();
            var message = text.Format("docker.build.confirm", request.Reference, string.Join("\n", archive.StageBases.Select((basis, index) => $"[{index}] {basis}")), archive.FileCount)
                + (archive.RunsCommands ? "\n" + text.Get("docker.build.run") : "")
                + "\n" + text.Format("docker.container.review", proof.Revision[..12], proof.OperationId);
            if (!HasManagementAccess || !await ConfirmArchive(message, text.Get("docker.build.action")) || !HasManagementAccess)
                return;
            if (proof.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                StatusText = text.Ref("docker.archive.expired");
                return;
            }
            BeginOperation(text.Get("docker.build.action"));
            await CompleteOperationAsync(
                () => CommitReviewedAsync(() => resources.ApplyImageBuildAsync(new(proof.Bind(request), true), WorkspaceLifetime),
                    () => resources.GetImageBuildOperationAsync(proof.OperationId, WorkspaceLifetime)),
                result => result.Success ? text.Ref("docker.build.done", request.Reference)
                    : text.Ref("docker.status.failed", ProblemText(result.ProblemCode)), null);
        }
        catch (OperationCanceledException) when (WorkspaceLifetime.IsCancellationRequested) { }
        catch (Exception error) { await ReportArchiveErrorAsync(error, build: true); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task ImportImageAsync()
    {
        if (IsLoading || PickArchive == null || ConfirmArchive == null || !await EnsureDockerAvailableAsync()) return;
        IsLoading = true;
        try
        {
            if (!HasManagementAccess) throw new UnauthorizedAccessException();
            var file = await PickArchive(text.Get("docker.archive.import"));
            if (file == null || !HasManagementAccess) return;
            var archive = await Task.Run(() => DockerImportArchive.Read(file), WorkspaceLifetime)
                ?? throw new InvalidDataException();
            var request = new DockerImageImport(archive.ImageId, Convert.ToBase64String(file));
            if (!HasManagementAccess || !await ConfirmArchive(text.Format("docker.archive.upload", archive.ImageId),
                text.Get("docker.archive.review")) || !HasManagementAccess) return;
            var proof = await resources.ReviewImageImportAsync(request, WorkspaceLifetime);
            if (proof.ImageId != archive.ImageId || proof.LayerCount != archive.LayerCount ||
                proof.ArchiveDigest != archive.Digest || proof.Revision is not { Length: 64 } ||
                proof.OperationId == Guid.Empty || proof.ReviewId is not { Length: 64 }) throw new InvalidDataException();
            var message = text.Format("docker.archive.confirm", archive.ImageId, archive.Digest, archive.LayerCount)
                + "\n" + text.Format("docker.container.review", proof.Revision[..12], proof.OperationId);
            if (!HasManagementAccess || !await ConfirmArchive(message, text.Get("docker.archive.import")) || !HasManagementAccess)
                return;
            if (proof.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                StatusText = text.Ref("docker.archive.expired");
                return;
            }
            BeginOperation(text.Get("docker.archive.import"));
            await CompleteOperationAsync(
                () => CommitReviewedAsync(() => resources.ApplyImageImportAsync(new(proof.Bind(request), true), WorkspaceLifetime),
                    () => resources.GetImageImportOperationAsync(proof.OperationId, WorkspaceLifetime)),
                result => result.Success ? text.Ref("docker.archive.imported", archive.ImageId)
                    : text.Ref("docker.status.failed", ProblemText(result.ProblemCode)), null);
        }
        catch (OperationCanceledException) when (WorkspaceLifetime.IsCancellationRequested) { }
        catch (Exception error) { await ReportArchiveErrorAsync(error); }
        finally { IsLoading = false; }
    }

    private async Task ReportArchiveErrorAsync(Exception error, bool build = false)
    {
        if (WorkspaceLifetime.IsCancellationRequested) return;
        StatusText = text.Ref(error is InvalidDataException ? (build ? "docker.build.invalid" : "docker.archive.invalid")
            : error is UnauthorizedAccessException ? "docker.archive.access" : "docker.archive.failed");
        await ShowErrorAsync(StatusText);
    }
}
