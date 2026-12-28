using System.Net;
using RelaxKonOS.App.FileServices;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.FileServices;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.FileServices;

internal static class SmbHandoffChecks
{
    private sealed class Scope : IAppPermissionScope
    {
        public bool IsGranted(string id) => id is AppPermissions.ServerFileServicesRead or AppPermissions.ServerFileServicesManage;
        public AppPermissionStatus GetStatus(string id) => IsGranted(id) ? AppPermissionStatus.Granted : AppPermissionStatus.Undecided;
        public Task<AppPermissionStatus> RequestAsync(string id, CancellationToken ct = default) => Task.FromResult(GetStatus(id));
        public Task OpenSettingsAsync() => Task.CompletedTask;
    }

    internal static async Task<int> RunAsync(AuthSession session, string secret, bool removing, CancellationToken ct)
    {
        using var http = new HttpClient(new AuthenticatedHttpHandler(session)
        {
            InnerHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }
        });
        var path = Path.Combine(Path.GetTempPath(), $"smb-{Guid.NewGuid():N}.json");
        try { return await CheckAsync(new UsageMemoryStore(path), http, session, secret, removing, ct); }
        finally { File.Delete(path); }
    }

    private static async Task<int> CheckAsync(UsageMemoryStore memory, HttpClient http, AuthSession session,
        string secret, bool removing, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.file-services");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerFileServicesRead);
        permissions.Granted.Add(AppPermissions.ServerFileServicesManage);
        var connection = new ExternalServerConnection(memory.Capture(session));
        IServerFileServices sdk = new ServerFileServicesCapability(app, permissions, connection,
            new RemoteFileServicesClient(http, session, memory), ct);
        var vm = new FileServicesViewModel(sdk, new Scope(), () => connection.IsCurrent, key => key)
        {
            ConfirmPatchAsync = message => Task.FromResult(message.Contains("/srv/fixture") && message.Contains("preview_access")),
            RequestHostAdministratorCredentialsAsync = error => Task.FromResult<HostAdministratorCredentials?>(
                error == null ? new("rktest", secret) : null)
        };
        await vm.StartAsync();
        if (!vm.FactsAvailable || !vm.ShareCoverageIncomplete || vm.Shares.Count != (removing ? 3 : 1)) return 131;
        if (removing)
        {
            vm.SelectedShare = vm.Shares.Single(x => x.Name == "Archive");
            if (vm.ShowRemoval || vm.PreviewRemovalCommand.CanExecute(null)) return 148;
        }
        vm.SelectedShare = vm.Shares.Single(x => x.Name == "Documents");
        if (vm.SelectedShare is not { Name: "Documents", Managed: false, DiskFlags.ReadOnly: true } ||
            !vm.ShowPatchReadOnly || vm.ShowRemoval != removing) return 132;
        if (removing)
        {
            if (vm.SelectedShare.Path != "/srv/fixture") return 140;
            var initial = (await sdk.ObserveSharesAsync(ct)).Items;
            var resource = initial.Single(i => i.Resource.Value.Name == "Documents").Resource;
            var retained = initial.Where(i => i.Resource.Value.Name != "Documents")
                .Select(i => i.Resource.Value.Name).Order().ToArray();
            if (!retained.SequenceEqual(["Archive", "PublicDocs"])) return 149;
            var remove = new ShareChangeIntent(ShareChangeKind.RemoveDefinition, resource.ResourceKey, resource.Revision);
            var preview = await sdk.PreviewShareChangeAsync(remove, ct);
            if (preview.Blockers.Count != 0 || preview.ReloadRequired != true || !preview.DirectoryPreserved) return 141;
            vm.ConfirmPatchAsync = summary => Task.FromResult(summary.Contains("Documents") &&
                summary.Contains("/srv/fixture") && summary.Contains("remove_definition") && summary.Contains("preview_access"));
            await vm.PreviewRemovalCommand.ExecuteAsync(null);
            if (!vm.SubmitPatchCommand.CanExecute(null)) return 142;
            await vm.SubmitPatchCommand.ExecuteAsync(null);
            if (vm.HasPendingPatch || !vm.Shares.Select(x => x.Name).Order().SequenceEqual(retained) || vm.ShowRemoval || !vm.FactsAvailable ||
                !Guid.TryParse(vm.PatchReceipt.Split(" · ").Last(), out var operation)) return 143;
            var removed = await sdk.GetShareOperationAsync(operation, ct);
            if (removed is not { Stage: ShareOperationStage.Verified, NativeCommitted: true,
                VerificationState: ShareVerificationState.Verified, AuditState: ShareRecordState.Recorded,
                LedgerState: ShareRecordState.NotRequired } || removed.OperationId != operation) return 144;
            Console.WriteLine($"verified {operation:D}");
            Console.Out.Flush();
            if (await Console.In.ReadLineAsync(ct) != "handoff") return 145;
            var absent = await sdk.ObserveSharesAsync(ct);
            if (!absent.Items.Select(i => i.Resource.Value.Name).Order().SequenceEqual(retained) ||
                absent.Items.Any(i => i.Resource.Revision == resource.Revision) ||
                !ShareReviewCoverage.CoversSambaDiskProperties(absent.Summary)) return 146;
            await Denied(() => sdk.GetShareOperationAsync(operation, ct));
            await Denied(() => sdk.PreviewShareChangeAsync(remove, ct));
            await Denied(() => sdk.ApplyShareChangeAsync(new(Guid.NewGuid(), preview.ReviewId, remove), ct));
            Console.WriteLine("PASS desktop observed Archive and PublicDocs only and loss of receipt, review and apply access");
            return 0;
        }
        if (!vm.ShareOriginText.Contains("remove_evidence")) return 147;
        vm.PatchReadOnly = false;
        vm.PatchDescription = "mixed";
        if (vm.PreviewPatchCommand.CanExecute(null)) return 133;
        vm.PatchDescription = "Original remark";
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        if (!vm.SubmitPatchCommand.CanExecute(null)) return 134;
        await vm.SubmitPatchCommand.ExecuteAsync(null);
        if (vm.HasPendingPatch || !Guid.TryParse(vm.PatchReceipt.Split(" · ").Last(), out var id)) return 135;
        var receipt = await sdk.GetShareOperationAsync(id, ct);
        if (receipt is not { Stage: ShareOperationStage.Verified, NativeCommitted: true,
            VerificationState: ShareVerificationState.Verified, AuditState: ShareRecordState.Recorded,
            LedgerState: ShareRecordState.NotRequired } || receipt.OperationId != id ||
            vm.Shares.Single().DiskFlags?.ReadOnly != false) return 136;
        var target = (await sdk.ObserveSharesAsync(ct)).Items.Single().Resource;
        var restore = new ShareChangeIntent(ShareChangeKind.Patch, target.ResourceKey, target.Revision, new(ReadOnly: true));
        var review = await sdk.PreviewShareChangeAsync(restore, ct);
        if (review.Blockers.Count != 0) return 137;
        Console.WriteLine($"verified {id:D}");
        Console.Out.Flush();
        if (await Console.In.ReadLineAsync(ct) != "handoff") return 138;
        var current = (await sdk.ObserveSharesAsync(ct)).Items.Single().Resource;
        if (current.Value.DiskFlags?.ReadOnly != true || current.Revision == target.Revision) return 139;
        async Task Denied(Func<Task> request)
        {
            try { await request(); }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden) { return; }
            throw new InvalidOperationException("Old SMB controller retained privileges");
        }
        await Denied(() => sdk.GetShareOperationAsync(id, ct));
        await Denied(() => sdk.PreviewShareChangeAsync(restore, ct));
        await Denied(() => sdk.ApplyShareChangeAsync(new(Guid.NewGuid(), review.ReviewId, restore), ct));
        Console.WriteLine("PASS desktop observed restored read-only share and loss of receipt, review and apply access");
        return 0;
    }
}
