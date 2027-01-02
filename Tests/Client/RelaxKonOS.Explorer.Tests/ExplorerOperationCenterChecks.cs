using System.Reflection;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Protocol.Files;

public static class ExplorerOperationCenterChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var client = DispatchProxy.Create<IExplorerClient, OperationClientFake>();
        var fake = (OperationClientFake)(object)client;
        var session = "initial";
        var center = new ExplorerOperationCenter(client, () => session);
        var clipboard = new RemoteFileClipboard();
        var vm = new ExplorerViewModel(client, fileClipboard: clipboard) { QueueOperationAsync = center.SubmitAsync };
        var file = new FileSystemEntryDto("/source/a.txt", "a.txt", 4, FileSystemEntryType.File, null, null, null, false, false, null);
        var shown = 0;
        var closed = 0;
        center.CloseRequested = () => closed++;
        center.Completed += vm.RefreshAfterOperation;
        center.ShowRequested = () => shown++;
        var downloadEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<string, long, int>? downloadProgress = null;
        center.QueueDownload([new("/source/download.bin", "host/download.bin")], 100, (report, ct) =>
        {
            downloadProgress = report;
            return downloadEnd.Task.WaitAsync(ct);
        });
        var download = center.Jobs.Single();
        var archiveCard = new ExplorerOperationCard(center, download.Snapshot with
        { Kind = FileOperationKind.Extract, State = FileOperationState.Running, CurrentBytes = 100, CurrentTotalBytes = 100 });
        check(archiveCard.ProgressText == RelaxKonOS.Client.Localization.LocalizedText.Format("explorer.operations.extracted_percent", 100),
            "Archive snapshots display aggregate extraction progress");
        archiveCard.Snapshot = archiveCard.Snapshot with { Items = [new("/home/user/Documents/test.zip", "/home/user/Documents")] };
        check(archiveCard.SourceLocation == "/home/user/Documents" && archiveCard.DestinationLocation == "/home/user/Documents",
            "Extract-here shows the actual destination directory rather than its parent");
        downloadProgress!("/source/download.bin", 50, 0);
        check(download.IsDownload && download.IsLocalTransfer && download.Progress == 50 && download.CanCancel,
            "Download opens the operation window with measured bytes and cancellation");
        await download.CancelCommand.ExecuteAsync(null);
        await Eventually(() => center.Jobs.Count == 0);
        check(fake.Requests.Count == 0, "Cancelling a local download does not submit a server operation");
        shown = 0;
        closed = 0;
        await vm.NavigateToAsync("/source");
        vm.SelectedEntry = file;
        vm.UpdatePickerSelection([file]);
        vm.CutCommand.Execute(null);
        await vm.NavigateToAsync("/target");
        await vm.PasteCommand.ExecuteAsync(null);
        check(center.Jobs.Count == 1 && shown == 1 && !vm.IsBusy && !vm.PasteCommand.IsRunning,
            "Background paste opens operation center and releases Explorer immediately");
        check(fake.Requests[0].Kind == FileOperationKind.Move && fake.Requests[0].Items[0].DestinationPath == "/target/a.txt",
            "Background job captures the committed source and destination");
        var pending = center.Jobs.Single();
        fake.ListFails = true;
        await center.RestoreCommand.ExecuteAsync(null);
        check(center.HasError && center.Jobs.Single() == pending, "A failed queue refresh preserves running work");
        fake.ListFails = false;
        await center.RestoreCommand.ExecuteAsync(null);
        check(!center.HasError && center.Jobs.Single() == pending && fake.Requests.Count == 1,
            "Refreshing the queue clears the error without resubmitting the operation");
        vm.SelectedEntry = file;
        vm.UpdatePickerSelection([file]);
        vm.RequestDeleteConfirmationAsync = _ => Task.FromResult(true);
        await vm.DeleteCommand.ExecuteAsync(null);
        check(center.Jobs.Count == 2 && fake.Requests[1].Kind == FileOperationKind.Delete,
            "Another operation can be submitted while the first remains active");
        await vm.NavigateToAsync("/next");
        check(vm.AddressbarPath == "/next" && !vm.IsBusy, "Navigation remains available during background operations");
        var deleteId = center.Jobs[1].Snapshot.Id;
        fake.Finish(center.Jobs[0].Snapshot.Id, [file.Path]);
        await Eventually(() => clipboard.Entries.Count == 0);
        check(clipboard.Entries.Count == 0, "Completed background moves consume only successful cut sources");
        check(center.Jobs.Count == 1 && closed == 0, "Completed cards clear without closing active operations");
        fake.Finish(deleteId, []);
        await Eventually(() => center.Jobs.Count == 0);
        check(closed > 0, "Window closes automatically when all operations finish");
        await center.RestoreAsync();
        check(center.Jobs.Count == 0, "Restoring does not resurrect automatically cleared operations");
        center.ClearCompletedCommand.Execute(null);
        check(center.Jobs.Count == 0, "Finished cards can be cleared");

        await vm.NavigateToAsync("/target");
        var reads = fake.DirectoryReads;
        vm.IsBusy = true;
        vm.RefreshAfterOperation(fake.Jobs[deleteId] with { Items = [new("/target/a.txt")] });
        check(fake.DirectoryReads == reads, "Completion waits while Explorer is busy");
        vm.IsBusy = false;
        await Eventually(() => fake.DirectoryReads > reads);
        check(fake.DirectoryReads == reads + 1, "Completion refreshes the affected folder after Explorer becomes idle");

        vm.QueueUpload = center.QueueUpload;
        var localFile = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(localFile, "upload");
            vm.ReadHostFileClipboardAsync = () =>
                Task.FromResult(new HostFileClipboardSnapshot(false, [new LocalUploadSource(localFile)]));
            fake.UploadCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await vm.PasteCommand.ExecuteAsync(null);
            check(center.Jobs.Single().IsUpload && !vm.IsBusy && !vm.PasteCommand.IsRunning,
                "Host paste uses shared operation window and releases Explorer");
            check(fake.UploadTarget == "/target", "Host upload captures its destination");
            await vm.NavigateToAsync("/next");
            check(fake.UploadTarget == "/target", "Navigation cannot redirect a host upload");
            await vm.NavigateToAsync("/target");
            reads = fake.DirectoryReads;
            fake.UploadCompletion.SetResult(null!);
            await Eventually(() => center.Jobs.Count == 0 && fake.DirectoryReads > reads);
            check(center.Jobs.Count == 0, "Host upload clears and refreshes its destination on completion");

            fake.UploadCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await vm.PasteCommand.ExecuteAsync(null);
            await center.Jobs.Single().CancelCommand.ExecuteAsync(null);
            await Eventually(() => center.Jobs.Count == 0);
            check(fake.UploadToken.IsCancellationRequested, "Upload cancellation reaches the HTTP request");

            clipboard.Set([file], RemoteFileClipboardOperation.Copy);
            fake.UploadCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await vm.PasteCommand.ExecuteAsync(null);
            check(center.Jobs.Single().IsUpload, "A newer host file copy takes precedence over a remote copy");
            fake.UploadCompletion.SetResult(null!);
            await Eventually(() => center.Jobs.Count == 0);

            vm.ReadHostFileClipboardAsync = () =>
                Task.FromResult(new HostFileClipboardSnapshot(true, []));
            await vm.PasteCommand.ExecuteAsync(null);
            check(center.Jobs.Single().Snapshot.Kind == FileOperationKind.Copy && !center.Jobs.Single().IsUpload,
                "A newer remote copy takes precedence over the host clipboard");
            fake.Finish(center.Jobs.Single().Snapshot.Id, [file.Path]);
            await Eventually(() => center.Jobs.Count == 0);

            vm.ReadHostFileClipboardAsync = () => Task.FromResult(new HostFileClipboardSnapshot(false, []));
            await vm.PasteCommand.ExecuteAsync(null);
            check(center.Jobs.Count == 0, "Copying host text cannot revive a stale remote selection");

            var observedDownload = center.BeginClipboardDownload("/clipboard", 1000, action => action());
            observedDownload.Report(400);
            check(center.Jobs.Single().IsDownload && center.Jobs.Single().Snapshot.CurrentBytes == 400,
                "Shell clipboard reads appear in the shared operation center with byte progress");
            await center.Jobs.Single().CancelCommand.ExecuteAsync(null);
            check(observedDownload.CancellationToken.IsCancellationRequested,
                "Operation center cancellation reaches the Shell content stream");
            observedDownload.Complete(new OperationCanceledException());
            await Eventually(() => center.Jobs.Count == 0);
            check(string.IsNullOrEmpty(center.Error), "Cancelled Shell copies finish without a failure notification");

            var uploadEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            center.QueueUpload([new("host", "/target/host")], 1, (_, _) => uploadEnd.Task);
            await center.SubmitAsync(new(Guid.NewGuid(), FileOperationKind.Copy, [new("/a", "/target/a")]), _ => { });
            var remote = center.Jobs.Single(j => !j.IsUpload);
            var closeCount = closed;
            uploadEnd.SetResult();
            await Eventually(() => center.Jobs.Count == 1);
            check(closed == closeCount, "Upload completion does not close a running remote operation");
            fake.Finish(remote.Snapshot.Id, ["/a"]);
            await Eventually(() => center.Jobs.Count == 0);
        }
        finally { File.Delete(localFile); }

        var callbackCount = 0;
        var requestCount = fake.Requests.Count;
        fake.LoseSubmissionResponse = true;
        try { await center.SubmitAsync(new(Guid.NewGuid(), FileOperationKind.Copy, [new("/a", "/b")]), _ => callbackCount++); }
        catch (IOException) { }
        check(center.Jobs.Count == 1 && fake.Requests.Count == requestCount + 1,
            "Lost submission response recovers the existing job without resubmitting");
        fake.Finish(center.Jobs[0].Snapshot.Id, ["/a"]);
        await Eventually(() => callbackCount == 1);
        check(callbackCount == 1, "Recovered submission preserves its completion callback");

        fake.LoseSubmissionResponse = false;
        fake.HoldNextRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await center.SubmitAsync(new(Guid.NewGuid(), FileOperationKind.Copy, [new("/c", "/d")]), _ => { });
        await Eventually(() => fake.ReadHeld);
        var active = center.Jobs.Last();
        await active.CancelCommand.ExecuteAsync(null);
        fake.HoldNextRead.SetResult(active.Snapshot with { State = FileOperationState.Running, Revision = 1 });
        await Task.Delay(600);
        check(active.Snapshot.State == FileOperationState.Cancelled,
            "A delayed poll cannot overwrite a newer cancellation snapshot");
        session = "first";
        center.SessionChanged();
        await center.SubmitAsync(new(Guid.NewGuid(), FileOperationKind.Copy, [new("/old", "/old-target")]), _ => callbackCount++);
        var oldId = center.Jobs.Single().Snapshot.Id;
        session = "second";
        center.SessionChanged();
        fake.Finish(oldId, ["/old"]);
        await Task.Delay(600);
        check(center.Jobs.Count == 0 && callbackCount == 1,
            "Changing login context clears old tasks and prevents old completion callbacks");
    }
    private static async Task Eventually(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate()) await Task.Delay(10, timeout.Token);
    }
}

public class OperationClientFake : DispatchProxy
{
    public List<StartFileOperationRequest> Requests { get; } = [];
    public List<FileOperationDecisionRequest> Decisions { get; } = [];
    public bool ListFails { get; set; }
    public Dictionary<Guid, FileOperationDto> Jobs { get; } = [];
    public TaskCompletionSource<FileEntryDto>? UploadCompletion { get; set; }
    public string? UploadTarget { get; private set; }
    public CancellationToken UploadToken { get; private set; }
    public int DirectoryReads { get; private set; }
    public bool LoseSubmissionResponse { get; set; }
    public bool ReadHeld { get; set; }
    public TaskCompletionSource<FileOperationDto>? HoldNextRead { get; set; }
    public void Finish(Guid id, IReadOnlyList<string> completed) => Jobs[id] = Jobs[id] with
        { State = FileOperationState.Completed, CompletedSources = completed, Revision = 3 };
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case nameof(IExplorerClient.GetDirectoryAsync): DirectoryReads++; return Task.FromResult(ExplorerFake.Directory((string)args![0]!));
            case nameof(IExplorerClient.UploadAsync):
                UploadTarget = (string)args![0]!;
                UploadToken = (CancellationToken)args[4]!;
                return UploadCompletion!.Task.WaitAsync(UploadToken);
            case nameof(IExplorerClient.StartOperationAsync):
                var request = (StartFileOperationRequest)args![0]!;
                Requests.Add(request);
                var dto = new FileOperationDto(Guid.NewGuid(), request.Kind, FileOperationState.Running, request.Items,
                    null, 0, 0, 0, 0, [], null, [], false, DateTimeOffset.UtcNow, request.RequestId, 1);
                Jobs[dto.Id] = dto;
                return LoseSubmissionResponse ? Task.FromException<FileOperationDto>(new IOException("Lost response")) : Task.FromResult(dto);
            case nameof(IExplorerClient.ListOperationsAsync):
                if (ListFails) throw new IOException("Offline");
                return Task.FromResult<IReadOnlyList<FileOperationDto>>(Jobs.Values.ToArray());
            case nameof(IExplorerClient.GetOperationAsync):
                if (HoldNextRead is not null && !ReadHeld) { ReadHeld = true; return HoldNextRead.Task; }
                return Task.FromResult(Jobs[(Guid)args![0]!]);
            case nameof(IExplorerClient.CancelOperationAsync):
                var id = (Guid)args![0]!;
                return Task.FromResult(Jobs[id] = Jobs[id] with { State = FileOperationState.Cancelled, Revision = 4 });
            case nameof(IExplorerClient.DecideOperationAsync):
                var decisionId = (Guid)args![0]!;
                Decisions.Add((FileOperationDecisionRequest)args[1]!);
                return Task.FromResult(Jobs[decisionId] = Jobs[decisionId] with { State = FileOperationState.Completed, Issue = null, Revision = 5 });
            default: throw new NotSupportedException(method.Name);
        }
    }
}
