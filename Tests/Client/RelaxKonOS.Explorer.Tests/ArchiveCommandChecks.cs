using System.Reflection;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Protocol.Files;

public static class ArchiveCommandChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var client = DispatchProxy.Create<IExplorerClient, OperationClientFake>();
        using var vm = new ExplorerViewModel(client);
        var requests = new List<StartFileOperationRequest>();
        vm.QueueOperationAsync = (request, _) => { requests.Add(request); return Task.CompletedTask; };
        var scope = "session";
        vm.FileListCacheScope = () => scope;
        await vm.NavigateToAsync("/source");
        var first = new FileSystemEntryDto("/source/first.txt", "first.txt", 4, FileSystemEntryType.File, null, null, null, false, false, null);
        var second = first with { Path = "/source/second.txt", Name = "second.txt" };
        vm.SelectedEntry = first; vm.UpdatePickerSelection([first, second]);
        check(vm.CanCompress && !vm.CanExtract, "Multiple files enable ZIP compression only");
        vm.RequestTextInputAsync = async (_, _, _, _, validate) =>
        {
            check(validate is not null && validate("invalid:name") is not null && validate("archive.zip") is null,
                "Archive editor validates the destination name inline");
            vm.SelectedEntry = second; vm.UpdatePickerSelection([second]);
            await vm.NavigateToAsync("/other");
            return "bundle";
        };
        await vm.CompressCommand.ExecuteAsync(null);
        check(requests.Count == 1 && requests[0].Kind == FileOperationKind.Compress
            && requests[0].Items.Select(item => item.SourcePath).SequenceEqual(new[] { first.Path, second.Path })
            && requests[0].Items.All(item => item.DestinationPath == "/source/bundle.zip"),
            "ZIP prompt freezes source selection and destination before navigation");
        var archive = first with { Name = "bundle.ZIP", Path = "/source/bundle.ZIP" };
        await vm.NavigateToAsync("/source"); vm.SelectedEntry = archive; vm.UpdatePickerSelection([archive]);
        check(vm.CanExtract, "Single ZIP selection enables extraction case-insensitively");
        vm.RequestTextInputAsync = (_, _, name, _, _) => Task.FromResult<string?>(name);
        await vm.ExtractCommand.ExecuteAsync(null);
        check(requests.Count == 2 && requests[1].Kind == FileOperationKind.Extract && requests[1].Items.Single().DestinationPath == "/source",
            "Extraction submits into the current directory without a name prompt");
        vm.RequestExtractionFolderAsync = initial => Task.FromResult<string?>("/chosen");
        await vm.ExtractToCommand.ExecuteAsync(null);
        check(requests.Count == 3 && requests.Last().Items.Single().DestinationPath == "/chosen", "Extraction uses the selected folder");
        vm.RequestExtractionFolderAsync = _ => Task.FromResult<string?>(null);
        await vm.ExtractToCommand.ExecuteAsync(null);
        check(requests.Count == 3, "Cancelling the folder picker submits nothing");
        vm.RequestExtractionFolderAsync = _ => { scope = "new-session"; return Task.FromResult<string?>("/stale"); };
        await vm.ExtractToCommand.ExecuteAsync(null);
        check(requests.Count == 3, "Session changes discard folder picker results");
        var expectedCount = requests.Count;
        foreach (var suffix in new[] { ".tar", ".tar.gz", ".TGZ", ".7z", ".rar", ".iso", ".cab", ".xz", ".bz2", ".zst", ".wim" })
        {
            var item = archive with { Name = "bundle" + suffix, Path = "/source/bundle" + suffix };
            vm.SelectedEntry = item; vm.UpdatePickerSelection([item]);
            check(vm.CanExtract, suffix + " enables extraction");
            vm.RequestTextInputAsync = (_, _, name, _, _) => Task.FromResult<string?>(name);
            await vm.ExtractCommand.ExecuteAsync(null);
            check(requests[++expectedCount - 1].Items.Single().DestinationPath == "/source", suffix + " extracts into the current directory");
        }
        vm.RequestTextInputAsync = (_, _, name, _, _) => Task.FromResult<string?>(name);
        await vm.CompressTarCommand.ExecuteAsync(null);
        check(requests.Last().Items.Single().DestinationPath!.EndsWith(".tar", StringComparison.Ordinal), "TAR compression command selects TAR output");
        await vm.CompressTarGZipCommand.ExecuteAsync(null);
        check(requests.Last().Items.Single().DestinationPath!.EndsWith(".tar.gz", StringComparison.Ordinal), "TAR.GZ compression command selects compressed TAR output");
        await vm.CompressSevenZipCommand.ExecuteAsync(null);
        check(requests.Last().Items.Single().DestinationPath!.EndsWith(".7z", StringComparison.Ordinal) && requests.Last().Credentials is null,
            "Plain 7z creation remains available without credentials");
        vm.RequestArchivePasswordAsync = (format, _, _) => Task.FromResult<string?>(format == FileArchiveFormat.Zip ? " test password " : " 中文密码 ");
        await vm.CompressEncryptedZipCommand.ExecuteAsync(null);
        check(requests.Last().Credentials?.Password == " test password " && requests.Last().Items.Single().DestinationPath!.EndsWith(".zip", StringComparison.Ordinal),
            "Encrypted ZIP command submits a request-only password without trimming");
        await vm.CompressEncryptedSevenZipCommand.ExecuteAsync(null);
        check(requests.Last().Credentials?.Password == " 中文密码 " && requests.Last().Items.Single().DestinationPath!.EndsWith(".7z", StringComparison.Ordinal),
            "Encrypted 7z accepts Unicode passwords");
        var beforePasswordCancel = requests.Count;
        vm.RequestArchivePasswordAsync = (_, _, _) => Task.FromResult<string?>(null);
        await vm.CompressEncryptedZipCommand.ExecuteAsync(null);
        check(requests.Count == beforePasswordCancel, "Cancelling a password prompt submits no archive task");
        vm.RequestArchivePasswordAsync = (_, _, _) => { scope = "changed-during-password"; return Task.FromResult<string?>("stale"); };
        await vm.CompressEncryptedZipCommand.ExecuteAsync(null);
        check(requests.Count == beforePasswordCancel, "Session changes during password entry discard the secret and task");
        vm.QueueOperationAsync = null;
        check(!vm.CanCompress && !vm.CanExtract, "Archive commands require the shared operation service");
        await CheckPasswordRetryAsync(check);
    }

    private static async Task CheckPasswordRetryAsync(Action<bool, string> check)
    {
        var client = DispatchProxy.Create<IExplorerClient, OperationClientFake>();
        var fake = (OperationClientFake)(object)client;
        var issue = new FileOperationIssue(Guid.NewGuid(), "archive-password-required", "/encrypted.7z", "/output", "Password required", [FileOperationDecision.Retry, FileOperationDecision.Skip]);
        var job = new FileOperationDto(Guid.NewGuid(), FileOperationKind.Extract, FileOperationState.WaitingForDecision,
            [new("/encrypted.7z", "/output")], null, 0, 0, 0, 0, [], issue, [], false, DateTimeOffset.UtcNow);
        fake.Jobs[job.Id] = job;
        var center = new RelaxKonOS.Client.Apps.Explorer.Models.ExplorerOperationCenter(client, () => "archive");
        await center.RestoreAsync();
        var card = center.Jobs.Single(); card.ApplyToAll = true;
        await card.ReplaceCommand.ExecuteAsync(null);
        check(fake.Decisions.Count == 0, "Reject choices absent from the current conflict");
        var prompt = new TaskCompletionSource<string?>();
        center.RequestArchivePasswordAsync = (_, _) => prompt.Task;
        var retry = card.RetryCommand.ExecuteAsync(null);
        await card.SkipCommand.ExecuteAsync(null);
        check(card.IsActing && fake.Decisions.Count == 0, "A password prompt blocks competing decisions");
        fake.Jobs[job.Id] = card.Snapshot = job with { Issue = issue with { Id = Guid.NewGuid(), Choices = [FileOperationDecision.Retry] } };
        prompt.SetResult("obsolete");
        await retry;
        check(!card.IsActing && !card.ApplyToAll && !card.CanSkip && fake.Decisions.Count == 0,
            "New conflicts reset scope and discard obsolete prompt results");
        center.RequestArchivePasswordAsync = (_, _) => Task.FromResult<string?>(null);
        await card.RetryCommand.ExecuteAsync(null);
        check(fake.Decisions.Count == 0 && !card.CanApplyToAll, "Cancelling a task password prompt keeps the task waiting");
        center.RequestArchivePasswordAsync = (_, _) => Task.FromResult<string?>("correct");
        await card.RetryCommand.ExecuteAsync(null);
        check(fake.Decisions.Single() is { Credentials.Password: "correct", ApplyToAll: false }, "Password retries carry credentials once and cannot apply to every task");
    }
}
