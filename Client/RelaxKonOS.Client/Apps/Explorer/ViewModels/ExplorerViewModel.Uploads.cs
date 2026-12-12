// 数据流移植自 Jaya ExplorerViewModel / NavigationViewModel / AddressbarViewModel / ToolbarViewModel /
// StatusbarViewModel（BSD-3），合并为单一 VM 适配 RelaxKonOS DI 约定（去 ServiceLocator/EventAggregator）。
// Copyright (c) 2020, Rubal Walia. 原始许可见 LICENSE-jaya.txt 与 THIRD_PARTY_NOTICES.md。
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.Uploads;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.ViewModels;

public sealed partial class ExplorerViewModel
{
    public bool HasTransferProgress => IsTransferActive;
    public double TransferProgress => TransferTotalBytes > 0
        ? Math.Clamp(TransferBytesCompleted * 100d / TransferTotalBytes, 0, 100)
        : TransferItemTotal > 0 ? Math.Clamp(TransferItemCompleted * 100d / TransferItemTotal, 0, 100) : 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransferProgress))]
    private bool _isTransferActive;
    [ObservableProperty] private string _transferText = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferProgress))]
    private long _transferBytesCompleted;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferProgress))]
    private long _transferTotalBytes;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferProgress))]
    private int _transferItemCompleted;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TransferProgress))]
    private int _transferItemTotal;
    /// <summary>Queues host files at a captured target, also used by the desktop shell.</summary>
    public Task PasteHostFilesAsync(string targetDirectory, IReadOnlyList<LocalUploadSource> sources) =>
        UploadSourcesAsync(sources, LocalizedText.Get("explorer.status.pasting_host_files"), targetDirectory);

    private async Task UploadSourcesAsync(IReadOnlyList<LocalUploadSource> sources, string operationName, string? targetDirectory = null)
    {
        var destination = targetDirectory ?? AddressbarPath;
        if (string.IsNullOrWhiteSpace(destination))
        {
            StatusText = LocalizedText.Ref("explorer.status.enter_target_directory_first");
            return;
        }

        LocalUploadPlan plan;
        try { plan = LocalUploadPlan.Build(sources); }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.status.upload_failed", ex.Message); return; }
        if (plan.Files.Count == 0 && plan.Directories.Count == 0)
        {
            StatusText = LocalizedText.Ref("explorer.status.no_uploadable_files");
            return;
        }

        if (QueueUpload is not null)
        {
            var items = plan.Directories.Select(path => new FileOperationItem(path, LocalUploadPlan.CombineRemotePath(destination, path)))
                .Concat(plan.Files.Select(file => new FileOperationItem(file.SourcePath, LocalUploadPlan.CombineRemotePath(destination, file.RelativePath)))).ToArray();
            QueueUpload(items, plan.TotalBytes, async (report, ct) =>
            {
                var count = 0;
                long bytes = 0;
                foreach (var directory in plan.Directories)
                {
                    ct.ThrowIfCancellationRequested();
                    var path = LocalUploadPlan.CombineRemotePath(destination, directory);
                    report(path, bytes, count);
                    if (!await RetryWithOperationElevationAsync(async () =>
                        {
                            ct.ThrowIfCancellationRequested();
                            await _client.CreateDirectoryAsync(path, ct);
                        }, FileElevationCapability.CreateDirectory, destination))
                        throw new InvalidOperationException(LocalizedText.Get("explorer.status.elevation_required"));
                    report(path, bytes, ++count);
                }
                foreach (var file in plan.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    var path = LocalUploadPlan.CombineRemotePath(destination, file.RelativePath);
                    var start = bytes;
                    var processed = count;
                    // Progress comes from the server's confirmed offset plus the current chunk in flight, and
                    // it never moves backwards: a resynchronisation may discover fewer bytes than the estimate
                    // showed, and the honest answer to that is to hold the bar, not to rewind it.
                    long shown = 0;
                    void Report(long confirmed, long inFlight, bool reconciling)
                    {
                        // The operation centre's per-item row carries a path and a byte count and no status
                        // line, so a check in flight is expressed by holding the counter — which is what the
                        // absence of a new number already does. Nothing here may claim bytes it cannot prove.
                        if (reconciling) return;
                        var value = Math.Min(confirmed + inFlight, file.Length);
                        if (value < shown) return;
                        shown = value;
                        report(path, start + value, processed);
                    }
                    report(path, bytes, count);
                    if (!await UploadPlannedFileAsync(destination, file, Report, ct))
                        throw new InvalidOperationException(LocalizedText.Get("explorer.status.elevation_required"));
                    bytes += file.Length;
                    report(path, bytes, ++count);
                }
            });
            StatusText = LocalizedText.Ref("explorer.operations.submitted");
            return;
        }

        IsBusy = true;
        BeginTransfer(operationName, plan.Directories.Count + plan.Files.Count, plan.TotalBytes);
        try
        {
            for (var index = 0; index < plan.Directories.Count; index++)
            {
                var directory = plan.Directories[index];
                TransferText = LocalizedText.Format("explorer.status.creating_folder", directory, index + 1, TransferItemTotal);
                var remoteDirectory = LocalUploadPlan.CombineRemotePath(destination, directory);
                if (!await RetryWithOperationElevationAsync(
                        async () => { await _client.CreateDirectoryAsync(remoteDirectory); }, FileElevationCapability.CreateDirectory, destination)) return;
                TransferItemCompleted = index + 1;
            }

            long completedBytes = 0;
            for (var index = 0; index < plan.Files.Count; index++)
            {
                var file = plan.Files[index];
                var operationIndex = plan.Directories.Count + index + 1;
                TransferText = LocalizedText.Format("explorer.status.uploading_item", file.RelativePath, operationIndex, TransferItemTotal);
                var currentFileStart = completedBytes;
                long shown = 0;
                void Report(long confirmed, long inFlight, bool reconciling)
                {
                    // While the authoritative offset is being re-read there is no number worth showing, so
                    // the line says what is happening instead and the bar holds where it is
                    // (`RelaxKonOS.FileUpload.Design.md` §5.4). A bar that moved on a guess would be the
                    // same lie as one that fills before the socket does.
                    TransferText = LocalizedText.Format(
                        reconciling ? "explorer.status.upload_reconciling" : "explorer.status.uploading_item",
                        file.RelativePath, operationIndex, TransferItemTotal);
                    if (reconciling) return;
                    var value = Math.Min(confirmed + inFlight, file.Length);
                    if (value < shown) return;
                    shown = value;
                    TransferBytesCompleted = currentFileStart + value;
                }
                if (!await UploadPlannedFileAsync(destination, file, Report)) return;
                completedBytes += file.Length;
                TransferBytesCompleted = completedBytes;
                TransferItemCompleted = operationIndex;
            }

            StatusText = plan.Directories.Count > 0
                ? LocalizedText.Ref("explorer.status.upload_completed_with_folders", plan.Files.Count, plan.Directories.Count)
                : LocalizedText.Ref("explorer.status.upload_completed", plan.Files.Count);
            await ReloadCurrentDirectoryAsync();
        }
        catch (Exception ex) { StatusText = LocalizedText.Ref("explorer.status.upload_failed", ex.Message); }
        finally
        {
            IsTransferActive = false;
            IsBusy = false;
            PasteCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Uploads one planned file, choosing the route by its declared length. Both routes are wired to the
    /// same elevation prompt, so which one a file takes never changes what the user is asked. Returns false
    /// only when the destination needs authorization that was refused or unavailable.
    /// </summary>
    private async Task<bool> UploadPlannedFileAsync(string destination, LocalUploadFile file,
        Action<long, long, bool> onProgress, CancellationToken ct = default)
    {
        var targetDirectory = GetRelativeDirectory(file.RelativePath) is { Length: > 0 } relative
            ? LocalUploadPlan.CombineRemotePath(destination, relative)
            : destination;
        var fileName = GetRelativeFileName(file.RelativePath);
        if (LargeFileUploader is { } uploader && file.Length > FileUploadProtocol.SingleShotThresholdBytes)
        {
            await uploader.UploadAsync(
                new LargeFileUploadRequest(file.SourcePath, targetDirectory, fileName, file.Length,
                    File.GetLastWriteTimeUtc(file.SourcePath)),
                (paths, capability) => RequestFileOperationElevationAsync?.Invoke(paths, capability) ?? Task.FromResult(false),
                update => onProgress(update.ConfirmedBytes, update.InFlightBytes, update.Reconciling), ct);
            return true;
        }

        // A single request has one number and no doubts about it: nothing is ever re-read, so the third
        // piece of the report is always false on this route.
        var progress = new Progress<long>(sent => onProgress(sent, 0, false));
        return await RetryWithOperationElevationAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            // A fresh stream for each attempt: an elevation retry must not reuse a partially consumed one.
            using var stream = File.OpenRead(file.SourcePath);
            await _client.UploadAsync(targetDirectory, fileName, stream, progress, ct);
        }, FileElevationCapability.Upload, destination);
    }
    private void BeginTransfer(string text, int itemTotal, long totalBytes)
    {
        TransferText = text;
        TransferItemTotal = itemTotal;
        TransferItemCompleted = 0;
        TransferTotalBytes = totalBytes;
        TransferBytesCompleted = 0;
        IsTransferActive = true;
    }

    // These paths originate in the client's upload plan, so System.IO.Path is intentional here.
    private static string? GetRelativeDirectory(string relativePath) => Path.GetDirectoryName(relativePath);
    private static string GetRelativeFileName(string relativePath) => Path.GetFileName(relativePath);
}
