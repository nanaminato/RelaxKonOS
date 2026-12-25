using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerManagerViewModel
{
    public Func<bool>? ArchiveAccess { get; set; }
    public Func<Task<byte[]?>>? PickArchive { get; set; }
    public Func<string, byte[], Func<bool>, Task<bool>>? SaveArchive { get; set; }
    public Func<string, string, Task<bool>>? ConfirmArchive { get; set; }
    internal CancellationToken ArchiveLifetime { get; set; }
    private long _imageSelection;
    private bool HasArchiveAccess => !ArchiveLifetime.IsCancellationRequested && ArchiveAccess?.Invoke() == true;

    [RelayCommand(CanExecute = nameof(CanDeleteImage))]
    private async Task ExportImageAsync()
    {
        if (SelectedImage is not { } image || !CanDeleteImage || SaveArchive == null) return;
        var generation = _imageSelection;
        bool Current() => HasArchiveAccess && ReferenceEquals(SelectedImage, image) &&
            generation == _imageSelection && !InventoryRefreshFailed;
        IsLoading = true;
        try
        {
            if (!HasArchiveAccess) throw new UnauthorizedAccessException();
            var response = await resources.ExportImageAsync(image.Id, ArchiveLifetime);
            if (!Current()) return;
            var archive = await Task.Run(() => DockerImportArchive.Read(image.Id, response.ContentBase64), ArchiveLifetime);
            if (archive == null || response.ImageId != image.Id ||
                response.ContentBase64 != Convert.ToBase64String(archive.Payload)) throw new InvalidDataException();
            if (Current() && await SaveArchive(image.Id, archive.Payload, Current) && Current())
                StatusText = text.Ref("docker.archive.exported", image.Id);
        }
        catch (OperationCanceledException) when (ArchiveLifetime.IsCancellationRequested) { }
        catch (Exception error) { await ReportArchiveErrorAsync(error); }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private async Task ImportImageAsync()
    {
        if (IsLoading || PickArchive == null || ConfirmArchive == null || !await EnsureDockerAvailableAsync()) return;
        IsLoading = true;
        try
        {
            if (!HasArchiveAccess) throw new UnauthorizedAccessException();
            var file = await PickArchive();
            if (file == null || !HasArchiveAccess) return;
            var archive = await Task.Run(() => DockerImportArchive.Read(file), ArchiveLifetime)
                ?? throw new InvalidDataException();
            var request = new DockerImageImport(archive.ImageId, Convert.ToBase64String(file));
            if (!HasArchiveAccess || !await ConfirmArchive(text.Format("docker.archive.upload", archive.ImageId),
                text.Get("docker.archive.review")) || !HasArchiveAccess) return;
            var proof = await resources.ReviewImageImportAsync(request, ArchiveLifetime);
            if (proof.ImageId != archive.ImageId || proof.LayerCount != archive.LayerCount ||
                proof.ArchiveDigest != archive.Digest || proof.Revision is not { Length: 64 } ||
                proof.OperationId == Guid.Empty || proof.ReviewId is not { Length: 64 }) throw new InvalidDataException();
            var message = text.Format("docker.archive.confirm", archive.ImageId, archive.Digest, archive.LayerCount)
                + "\n" + text.Format("docker.container.review", proof.Revision[..12], proof.OperationId);
            if (!HasArchiveAccess || !await ConfirmArchive(message, text.Get("docker.archive.import")) || !HasArchiveAccess)
                return;
            if (proof.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                StatusText = text.Ref("docker.archive.expired");
                return;
            }
            BeginOperation(text.Get("docker.archive.import"));
            await CompleteOperationAsync(
                () => CommitReviewedAsync(() => resources.ApplyImageImportAsync(new(proof.Bind(request), true), ArchiveLifetime),
                    () => resources.GetImageImportOperationAsync(proof.OperationId, ArchiveLifetime)),
                result => result.Success ? text.Ref("docker.archive.imported", archive.ImageId)
                    : text.Ref("docker.status.failed", ProblemText(result.ProblemCode)), null);
        }
        catch (OperationCanceledException) when (ArchiveLifetime.IsCancellationRequested) { }
        catch (Exception error) { await ReportArchiveErrorAsync(error); }
        finally { IsLoading = false; }
    }

    private async Task ReportArchiveErrorAsync(Exception error)
    {
        if (ArchiveLifetime.IsCancellationRequested) return;
        StatusText = text.Ref(error is InvalidDataException ? "docker.archive.invalid"
            : error is UnauthorizedAccessException ? "docker.archive.access" : "docker.archive.failed");
        await ShowErrorAsync(StatusText);
    }
}
