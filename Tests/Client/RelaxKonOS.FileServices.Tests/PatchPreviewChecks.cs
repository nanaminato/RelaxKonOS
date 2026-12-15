using RelaxKonOS.App.FileServices;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

internal static class PatchPreviewChecks
{
    public static async Task RunAsync()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        var external = new FileShareDto("external", "external", @"D:\team", "before", false, true, false, [], false);
        var client = new FakeClient { ProviderId = "windows.netshare", ShareData = [external] };
        var vm = new FileServicesViewModel(client, new Permissions(), () => true, key => key);
        await vm.StartAsync();
        vm.SelectedShare = external;
        Check(vm.ShowPatch && !vm.ShowPatchReadOnly && !vm.PreviewPatchCommand.CanExecute(null), "Unchanged share");
        vm.PatchDescription = "after";
        vm.PatchReadOnly = true;
        ShareChangeIntent? received = null;
        var reply = new TaskCompletionSource<ShareChangePreview>();
        client.PreviewReader = request => { received = request; return reply.Task; };
        var pending = vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(received == new ShareChangeIntent(ShareChangeKind.Patch, external.Id, "test", new("after")),
            "Windows preview must only send description");
        var result = new ShareChangePreview("review", DateTimeOffset.UtcNow.AddMinutes(1),
            [new("description", "before", "after")], false, false, true, ["remark_preservation_unverified"],
            new("apply", ActionAvailability.Denied, "remark_preservation_unverified"));
        vm.PatchDescription = "later";
        vm.PatchDescription = "after";
        reply.SetResult(result);
        await pending;
        Check(vm.PatchSummary.Length == 0, "Stale review after draft change");
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(vm.PatchSummary.Contains("before → after") && vm.PatchSummary.Contains("remark_preservation_unverified"),
            "Missing diff or blocker");
        vm.SelectedShare = null;
        Check(vm.PatchSummary.Length == 0 && !vm.ShowPatch, "Stale review after deselection");

        client.Linux = true;
        client.ProviderId = "samba.disk";
        client.PartialShares = true;
        client.ShareData = [external with { Path = "/srv/team", DiskFlags = new(false, null, null) }];
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedShare = vm.Shares.Single();
        vm.PatchReadOnly = true;
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(received?.Patch == new SharePropertyPatch(ReadOnly: true) && vm.PatchSummary == "file_services.preview_failed",
            "Samba preview must reject substituted fields");
        client.ShareReference = "fresh";
        client.ShareRevision = "v2";
        var current = client.ShareData.Single() with { Description = "third party" };
        client.ShareData = [current];
        client.PreviewReader = _ => throw new HttpRequestException("Conflict", null, System.Net.HttpStatusCode.Conflict);
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(vm.HasPatchConflict && !vm.ShowPatch && !vm.PreviewPatchCommand.CanExecute(null) &&
            vm.PatchComparison.Contains("before → third party") && vm.RestorePatchCommand.CanExecute(null) && client.Writes == 0,
            "Conflict lost draft or triggered a write");
        client.ShareData = [current with { Path = "/srv/replaced" }];
        await vm.RefreshCommand.ExecuteAsync(null);
        Check(!vm.RestorePatchCommand.CanExecute(null) && vm.HasPatchConflict, "Same-name replacement received the draft");
        client.FailRead = "connection";
        await vm.RefreshCommand.ExecuteAsync(null);
        Check(!vm.RestorePatchCommand.CanExecute(null), "Draft restored on failed refresh");
        client.FailRead = null;
        client.ShareData = [current];
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.RestorePatchCommand.Execute(null);
        Check(!vm.HasPatchConflict && vm.PatchReadOnly && vm.PatchDescription == "third party" &&
            vm.PatchSummary.Length == 0 && client.Writes == 0, "Restore changed a clean field or reused review");
        client.PreviewReader = request => { received = request; return reply.Task; };
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(received == new ShareChangeIntent(ShareChangeKind.Patch, "fresh", "v2", new(ReadOnly: true)),
            "Restored patch did not bind fresh evidence");
        client.PreviewReader = _ => throw new HttpRequestException("Expired", null, System.Net.HttpStatusCode.NotFound);
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(vm.HasPatchConflict, "Expired reference discarded the draft");
        vm.InvalidateWindowSession();
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedShare = current;
        Check(!vm.HasPatchConflict && !vm.PatchReadOnly && !vm.RestorePatchCommand.CanExecute(null),
            "Draft escaped its window session");
        Console.WriteLine("PASS: external SMB preview, field selection, stale review, conflicts and denied changes.");
    }
}
