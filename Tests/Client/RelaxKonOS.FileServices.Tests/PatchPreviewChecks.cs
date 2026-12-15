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
        client.PreviewReader = _ => throw new HttpRequestException("Conflict", null, System.Net.HttpStatusCode.Conflict);
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(vm.PatchReadOnly && vm.PatchSummary == "file_services.preview_conflict" && client.Writes == 0,
            "Conflict lost draft or triggered a write");
        Console.WriteLine("PASS: external SMB preview, field selection, stale review, conflicts and denied changes.");
    }
}
