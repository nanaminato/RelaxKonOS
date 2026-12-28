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
        client.ShareCreationSupported = false;
        var vm = new FileServicesViewModel(client, new Permissions(), () => true, key => key);
        await vm.StartAsync();
        Check(vm.Shares.Single() == external && !vm.NewShareCommand.CanExecute(null) && vm.StopCommand.CanExecute(null),
            "Managed share capability hid native observations or enabled managed creation");
        vm.SelectedShare = external;
        Check(vm.ShareOriginText.Contains("origin.external") && vm.ShareOriginText.Contains("origin.source_windows"),
            "Native source and ownership were conflated");
        Check(vm.ShareOriginText.Contains("remove_identity"), "Deletion continuity denial missing");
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
        Check(vm.ShareOriginText.Contains("remove_evidence") && !vm.ShareOriginText.Contains("remove_identity"),
            "Stale removal reason");
        vm.PatchReadOnly = true;
        vm.PatchDescription = "mixed";
        Check(!vm.PreviewPatchCommand.CanExecute(null) && vm.PatchSummary.Contains("patch_separate"),
            "A mixed Samba draft must be split before review");
        vm.PatchDescription = "before";
        Check(vm.PatchReadOnly && vm.PreviewPatchCommand.CanExecute(null) && vm.PatchSummary.Length == 0,
            "Reverting the description should preserve the access change");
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

        var disk = current with { DiskFlags = new(false, true, false) };
        var linux = new FakeClient { ProviderId = "samba.disk", ShareData = [disk], PartialShares = true };
        var editor = new FileServicesViewModel(linux, new Permissions(), () => true, key => key);
        var grant = result with
        {
            Differences = [new("readOnly", "false", "true")], AccessMayChange = true,
            Blockers = [], ReloadRequired = true,
            Apply = new("apply", ActionAvailability.RequiresConfirmation, "host_elevation")
        };
        linux.PreviewReader = _ => Task.FromResult(grant);
        editor.ConfirmPatchAsync = _ => Task.FromResult(false);
        await editor.StartAsync();
        foreach (var accessOnly in new[] { false, true })
        {
            linux.OnlyAccessMissing = accessOnly;
            await editor.RefreshCommand.ExecuteAsync(null);
            editor.SelectedShare = disk;
            editor.PatchReadOnly = true;
            await editor.PreviewPatchCommand.ExecuteAsync(null);
            Check(editor.SubmitPatchCommand.CanExecute(null) == accessOnly, "Unexpected disk coverage for access change");
        }
        grant = grant with { ReloadRequired = false };
        await editor.PreviewPatchCommand.ExecuteAsync(null);
        Check(!editor.SubmitPatchCommand.CanExecute(null), "Stopped Samba cannot publish an access change");
        Check(!editor.ShowRemoval, "Share without local approval offered removal");
        linux.RemovalOffered = true;
        await editor.RefreshCommand.ExecuteAsync(null);
        editor.SelectedShare = disk;
        Check(editor.ShowRemoval, "Single approved share hidden");
        var sibling = disk with { Id = "sibling", Name = "Archive", Path = "/srv/archive" };
        linux.ShareData = [sibling, disk];
        await editor.RefreshCommand.ExecuteAsync(null);
        editor.SelectedShare = disk;
        Check(!editor.ShowRemoval, "Two simultaneous approvals accepted");
        linux.RemovalTargetId = disk.Id;
        await editor.RefreshCommand.ExecuteAsync(null);
        editor.SelectedShare = sibling;
        Check(!editor.ShowRemoval, "Sibling inherited removal approval");
        editor.SelectedShare = disk;
        Check(editor.ShowRemoval && editor.PreviewRemovalCommand.CanExecute(null), "Authorized removal unavailable");
        editor.PatchDescription = "unsaved";
        Check(!editor.PreviewRemovalCommand.CanExecute(null), "Removal discarded a draft");
        editor.PatchDescription = disk.Description!;
        await editor.PreviewRemovalCommand.ExecuteAsync(null);
        Check(!editor.SubmitPatchCommand.CanExecute(null), "Unrelated access review authorized removal");
        var removeIntent = new ShareChangeIntent(ShareChangeKind.RemoveDefinition, disk.Id, linux.ShareRevision);
        var removeReview = grant with { Differences = [new("definition", disk.Name, null)], ReloadRequired = true };
        linux.PreviewReader = input =>
        {
            Check(input == removeIntent, "Removal sent an unrelated field or target");
            return Task.FromResult(removeReview);
        };
        await editor.PreviewRemovalCommand.ExecuteAsync(null);
        Check(editor.SubmitPatchCommand.CanExecute(null) && editor.PatchSummary.Contains("remove_definition") &&
            editor.PatchSummary.Contains("preview_directory"), "Missing reviewed removal consequences");
        editor.PatchReadOnly = true;
        Check(!editor.SubmitPatchCommand.CanExecute(null), "A changed draft reused removal approval");
        editor.PatchReadOnly = false;
        await editor.PreviewRemovalCommand.ExecuteAsync(null);
        editor.RequestHostAdministratorCredentialsAsync = _ =>
            Task.FromResult<RelaxKonOS.AppSDK.HostAdministratorCredentials?>(new("test", "test"));
        var submittedRemovals = 0;
        linux.SubmitPatch = request =>
        {
            submittedRemovals++;
            Check(request.Intent == removeIntent && request.ReviewId == removeReview.ReviewId, "Wrong removal submitted");
            linux.ShareData = [sibling];
            return Task.FromResult(new ShareChangeResult(request.OperationId, ShareOperationStage.Verified, true,
                ShareRecordState.NotRequired, ShareRecordState.Recorded, ShareVerificationState.Verified, true));
        };
        await editor.SubmitPatchCommand.ExecuteAsync(null);
        Check(submittedRemovals == 0 && linux.ElevationCredentials.Count == 0, "Cancelled removal submitted");
        editor.ConfirmPatchAsync = summary => Task.FromResult(summary.Contains(disk.Name) && summary.Contains(disk.Path)
            && summary.Contains("remove_definition") && summary.Contains("preview_reload"));
        await editor.SubmitPatchCommand.ExecuteAsync(null);
        Check(submittedRemovals == 1 && linux.ElevationCredentials.Count == 1 && !editor.HasPendingPatch && editor.Shares.Single() == sibling &&
            !editor.ShowRemoval && editor.PatchReceipt.Contains("patch_verified"), "Removal not confirmed and refreshed");
        Console.WriteLine("PASS: Samba removal review, target, unsaved draft, cancellation and retained sibling.");
        editor.InvalidateWindowSession();

        client.PartialShares = false;
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectedShare = current;
        vm.PatchDescription = "after";
        var accepted = result with
        {
            Differences = [new("description", "third party", "after")],
            Blockers = [], ReloadRequired = true,
            Apply = new("apply", ActionAvailability.RequiresConfirmation, "host_elevation")
        };
        client.PreviewReader = _ => Task.FromResult(accepted);
        vm.ConfirmPatchAsync = _ => Task.FromResult(false);
        vm.RequestHostAdministratorCredentialsAsync = _ =>
            Task.FromResult<RelaxKonOS.AppSDK.HostAdministratorCredentials?>(new("test", "test"));
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        Check(vm.SubmitPatchCommand.CanExecute(null), "Valid review blocked");
        await vm.SubmitPatchCommand.ExecuteAsync(null);
        Check(client.ElevationCredentials.Count == 0 && !vm.HasPatchReceipt, "Cancellation elevated");
        vm.ConfirmPatchAsync = _ => { vm.PatchDescription = "changed"; return Task.FromResult(true); };
        await vm.SubmitPatchCommand.ExecuteAsync(null);
        Check(client.ElevationCredentials.Count == 0 && !vm.SubmitPatchCommand.CanExecute(null),
            "Edited draft survived confirmation");
        vm.PatchDescription = "after";
        string? confirmation = null;
        vm.ConfirmPatchAsync = text => { confirmation = text; return Task.FromResult(true); };
        var submissions = new List<ApplyShareChange>();
        client.SubmitPatch = request => { submissions.Add(request); throw new IOException("lost receipt"); };
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        await vm.SubmitPatchCommand.ExecuteAsync(null);
        var submitted = submissions.Single();
        Check(confirmation != null && confirmation.Contains(current.Path) && confirmation.Contains("third party → after") &&
            confirmation.Contains("preview_reload") && submitted.OperationId != Guid.Empty &&
            submitted.ReviewId == accepted.ReviewId && submitted.Intent.Patch == new SharePropertyPatch("after") &&
            client.ElevationCredentials.Count == 1 && vm.HasPendingPatch && !vm.CanManage &&
            vm.PatchReceipt.Contains(submitted.OperationId.ToString("D")), "Lost receipt did not freeze management");
        await vm.SubmitPatchCommand.ExecuteAsync(null);
        await vm.RefreshCommand.ExecuteAsync(null);
        Check(submissions.Count == 1 && vm.HasPendingPatch && vm.QueryPatchCommand.CanExecute(null),
            "Pending request was replayed or lost");
        var verified = new ShareChangeResult(submitted.OperationId, ShareOperationStage.Verified, true,
            ShareRecordState.NotRequired, ShareRecordState.Recorded, ShareVerificationState.Verified, true);
        foreach (var invalid in new[] { verified with { OperationId = Guid.NewGuid() },
            verified with { AuditState = ShareRecordState.Failed },
            verified with { NativeCommitted = null },
            verified with { Stage = ShareOperationStage.ReconciliationRequired } })
        {
            client.QueryPatch = _ => Task.FromResult(invalid);
            await vm.QueryPatchCommand.ExecuteAsync(null);
            Check(vm.HasPendingPatch && !vm.CanManage, "Unverified receipt released operation");
        }
        Check(vm.PatchReceipt.Contains("patch_native"), "Known native commit was hidden");
        Guid queried = default;
        client.QueryPatch = id => { queried = id; return Task.FromResult(verified with {
            Stage = ShareOperationStage.ConfigurationOnly, VerificationState = ShareVerificationState.ConfigurationOnly }); };
        await vm.QueryPatchCommand.ExecuteAsync(null);
        Check(queried == submitted.OperationId && vm.PatchReceipt.Contains("patch_configuration") &&
            !vm.HasPendingPatch && vm.CanManage && submissions.Count == 1 && client.ElevationCredentials.Count == 1,
            "Configuration-only receipt reported verified, repeated elevation or resubmitted");
        vm.PatchDescription = "after";
        client.SubmitPatch = request => Task.FromResult(verified with { OperationId = request.OperationId });
        await vm.PreviewPatchCommand.ExecuteAsync(null);
        await vm.SubmitPatchCommand.ExecuteAsync(null);
        Check(vm.PatchReceipt.Contains("patch_verified") && !vm.HasPendingPatch, "Verified receipt ignored");
        vm.InvalidateWindowSession();
        Check(!vm.HasPatchReceipt && !vm.HasPendingPatch, "Receipt leaked across sessions");
        Console.WriteLine("PASS: conditional SMB submission, confirmation, lost receipt and read-only recovery.");
        var ownedClient = new FakeClient { ProviderId = "windows.netshare", ShareData = [external with { Managed = true }] };
        var ownedVm = new FileServicesViewModel(ownedClient, new Permissions(), () => true, key => key)
        {
            ConfirmPatchAsync = _ => Task.FromResult(true),
            RequestHostAdministratorCredentialsAsync = vm.RequestHostAdministratorCredentialsAsync
        };
        await ownedVm.StartAsync();
        ownedVm.SelectedShare = ownedVm.Shares.Single();
        ownedVm.PatchDescription = "after";
        ownedClient.PreviewReader = _ => Task.FromResult(accepted with { ReloadRequired = false, Differences = result.Differences });
        ownedClient.SubmitPatch = request => Task.FromResult(verified with { OperationId = request.OperationId });
        Check(ownedVm.ShareOriginText.Contains("origin.recorded") && !ownedVm.ShareOriginText.Contains("origin.external"),
            "Recorded share was mislabeled as external");
        Check(ownedVm.ShowPatch && !ownedVm.ShowPatchReadOnly, "Recorded Windows remark did not use field review");
        await ownedVm.PreviewPatchCommand.ExecuteAsync(null);
        await ownedVm.SubmitPatchCommand.ExecuteAsync(null);
        Check(ownedVm.HasPendingPatch, "Managed change was accepted without ledger confirmation");
        ownedClient.QueryPatch = id => Task.FromResult(verified with { OperationId = id, LedgerState = ShareRecordState.Recorded });
        await ownedVm.QueryPatchCommand.ExecuteAsync(null);
        Check(!ownedVm.HasPendingPatch && ownedVm.PatchReceipt.Contains("patch_verified"),
            "Managed receipt remained blocked after audited ledger confirmation");
        ownedVm.PatchDescription = "after";
        ownedClient.SubmitPatch = request => Task.FromResult(verified with { OperationId = request.OperationId,
            LedgerState = ShareRecordState.Recorded, Stage = ShareOperationStage.Compensated });
        await ownedVm.PreviewPatchCommand.ExecuteAsync(null);
        await ownedVm.SubmitPatchCommand.ExecuteAsync(null);
        Check(!ownedVm.HasPendingPatch && ownedVm.PatchReceipt.Contains("patch_compensated"),
            "Verified compensation was treated as a successful change or remained pending");
        ownedVm.PatchDescription = "after";
        ownedClient.SubmitPatch = _ => throw new HttpRequestException(FileServiceProblemCodes.AuditUnavailable, null,
            System.Net.HttpStatusCode.ServiceUnavailable);
        await ownedVm.PreviewPatchCommand.ExecuteAsync(null);
        await ownedVm.SubmitPatchCommand.ExecuteAsync(null);
        Check(!ownedVm.HasPendingPatch && ownedVm.PatchReceipt.Contains(FileServiceProblemCodes.AuditUnavailable),
            "Audit preflight refusal created an unqueryable pending operation");

        var reopened = new FileServicesViewModel(client, new Permissions(), () => true, key => key);
        var ids = Enumerable.Range(0, 33).Select(_ => Guid.NewGuid()).Order().ToArray();
        var pages = 0;
        client.PendingReader = cursor =>
        {
            pages++;
            return Task.FromResult<IReadOnlyList<Guid>>(cursor == null ? ids[..32] : cursor == ids[31] ? ids[32..] : []);
        };
        await reopened.StartAsync();
        Check(pages == 0 && reopened.Shares.Count > 0, "Native discovery relied on pending operation storage");
        await reopened.DiscoverCommand.ExecuteAsync(null);
        Check(reopened.HasRecoveredIds && reopened.NextPageCommand.CanExecute(null) &&
            reopened.SelectedOperation == ids[0], "Pending operation discovery lost the first page");
        await reopened.NextPageCommand.ExecuteAsync(null);
        Check(reopened.SelectedOperation == ids[32] && !reopened.NextPageCommand.CanExecute(null), "Incorrect page cursor");
        client.QueryPatch = id => { queried = id; return Task.FromResult(verified with { OperationId = id,
            Stage = ShareOperationStage.ReconciliationRequired }); };
        await reopened.InspectRecoveredCommand.ExecuteAsync(null);
        Check(queried == ids[32] && reopened.HasPendingPatch && !reopened.CanManage &&
            reopened.PatchReceipt.Contains("patch_native") && submissions.Count == 1, "Recovered ID was replayed or lost");
        client.QueryPatch = id => Task.FromResult(verified with { OperationId = id });
        await reopened.QueryPatchCommand.ExecuteAsync(null);
        Check(!reopened.HasPendingPatch && reopened.CanManage, "Verified recovered receipt remained frozen");
        reopened.InvalidateWindowSession();
        Check(!reopened.HasRecoveredIds && reopened.SelectedOperation == null, "Recovered IDs leaked across sessions");
    }
}
