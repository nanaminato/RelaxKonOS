using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.FileServices;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;

public static partial class FileServiceChecks
{
    private sealed class PublicationFixture : ISharePatchPublisher, ISharePermissionPublisher, IFileServiceAudit, IShareDirectoryReader
    {
        internal string DirectoryRevision = "acl";
        internal bool Managed;
        internal bool Pending;
        public string ProviderId => Managed ? "windows.netshare" : "fixture";
        internal IReadOnlyList<FileSharePermissionDto> Grants = [new("S-1-5-32-544", FileShareAccess.Read)];
        internal ShareWriteOutcome PermissionOutcomeOverride = ShareWriteOutcome.Committed;
        internal bool DropUnrelatedGrant;
        internal int PermissionWrites;
        internal int Writes;
        internal int Audits;
        internal ClaimsPrincipal? LastActor;
        internal bool FailAudit;
        internal Action? OnAuditProbe;
        internal Action? AfterNativeAudit;
        internal bool LoseReply;
        internal Action? Dispatched;
        internal string Revision = new('A', 64);
        internal string Name = "example";
        internal string Description = "old";
        internal FileShareItem Observe() => ShareObservations.Item(ProviderId,
            new(Name, Name, "/fixture", Description, true, true, false, Grants, Managed, Pending),
            Pending ? ShareOwnershipEvidence.Pending : Managed ? ShareOwnershipEvidence.Recorded : ShareOwnershipEvidence.NoRecord, Revision, true, true, Managed)
            with { ShareAcl = Managed ? new(ShareAclKind.Present, false, false) : null };

        public Task<DirectorySecurityEvidence?> ReadAsync(ClaimsPrincipal principal, ObservationScope scope,
            string path, CancellationToken ct) => Task.FromResult<DirectorySecurityEvidence?>(
                new(new string('C', 64), DirectoryRevision, new(ShareAclKind.Present, true, true), null));

        public Task<SharePatchPlan?> PrepareAsync(ShareChangeIntent intent, FileShareItem target,
            DirectorySecurityEvidence directory, SmbLinuxPatchEvidence? candidate,
            SmbWindowsRemarkEvidence? remark, CancellationToken ct) =>
            Task.FromResult<SharePatchPlan?>(new(intent, target, directory,
                new string(Revision[0] == 'A' ? 'B' : 'A', 64), new string('C', 64)));

        public Task<ShareWriteOutcome> PublishAsync(SharePermissionPlan plan, Guid id)
        {
            PermissionWrites++;
            Pending = true;
            if (Revision != plan.Evidence.Before) return Task.FromResult(ShareWriteOutcome.Conflict);
            if (PermissionOutcomeOverride == ShareWriteOutcome.Compensated)
                return Task.FromResult(PermissionOutcomeOverride);
            Revision = plan.Evidence.After;
            Grants = DropUnrelatedGrant ? [plan.ExpectedGrants[0]] : plan.ExpectedGrants;
            return Task.FromResult(PermissionOutcomeOverride);
        }

        public Task<ShareVerificationState> VerifyAsync(SharePermissionPlan plan, Guid id) =>
            Task.FromResult(ShareVerificationState.Verified);

        public async Task<SharePatchReceipt> PublishAsync(SharePatchPlan plan, Guid id)
        {
            Writes++;
            Pending = Managed;
            Dispatched?.Invoke();
            await Task.Yield();
            if (LoseReply) throw new IOException("unknown");
            if (Revision != plan.Intent.ExpectedRevision) return new(ShareWriteOutcome.Conflict);
            Revision = plan.ExpectedAfterRevision;
            Description = plan.Intent.Patch!.Description!;
            return new(ShareWriteOutcome.Committed);
        }

        public Task<ShareVerificationState> VerifyAsync(SharePatchPlan plan, Guid id) =>
            Task.FromResult(ShareVerificationState.ConfigurationOnly);

        public Task<bool> AvailableAsync(CancellationToken ct)
        {
            OnAuditProbe?.Invoke();
            return Task.FromResult(true);
        }
        public Task WriteAsync(ClaimsPrincipal actor, string action, string resource, bool succeeded, string? problemCode,
            Guid operationId, CancellationToken ct)
        {
            Check(!ct.CanBeCanceled && !resource.Contains("/fixture") && !resource.Contains(Description),
                "Audit retained client cancellation or raw target.");
            Audits++;
            LastActor = actor;
            if (FailAudit) throw new IOException("audit unavailable");
            if (action.EndsWith("-native", StringComparison.Ordinal)) AfterNativeAudit?.Invoke();
            return Task.CompletedTask;
        }
    }

    private static async Task CheckConditionalApplyAsync()
    {
        var root = Directory.CreateTempSubdirectory("smb-apply-");
        try
        {
            var database = Path.Combine(root.FullName, "operations.db");
            await HostGlobalMigrationRunner.MigrateAsync($"Data Source={database}", default);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:DatabasePath"] = database }).Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddAuthorization(o =>
            {
                o.AddPolicy("FileServicesRead", p => p.RequireRole("manager"));
                o.AddPolicy("FileServicesManage", p => p.RequireRole("manager"));
            });
            FileServicesLiveChecks.RegisterShareSession(services);
            services.AddSingleton<IServerModeResolver, ProgressTestMode>();
            var fixture = new PublicationFixture();
            var grant = new FileServicesLiveChecks.ManagementGrant(true);
            services.AddSingleton<IHostElevationSessionStore>(grant);
            services.AddSingleton<ISharePatchPublisher>(fixture);
            services.AddSingleton<ISharePermissionPublisher>(fixture);
            services.AddSingleton<IShareDirectoryReader>(fixture);
            services.AddSingleton<IFileServiceAudit>(fixture);
            var ledger = new FakeWindowsLedger();
            services.AddSingleton<IWindowsSmbOwnershipLedger>(ledger);
            var permissionCalls = 0;
            Action? onPermission = null;
            services.AddSingleton<IPrivilegedSmbOperations>(new TimedOutSmbOperations
            {
                Permissions = query =>
                {
                    permissionCalls++;
                    onPermission?.Invoke();
                    return new(query.ExpectedRevision, new string('F', 64), new string('C', 64));
                },
                Remark = query => new(new string(query.ExpectedRevision[0] == 'A' ? 'B' : 'A', 64), new string('C', 64))
            });
            services.AddSingleton<IFileServiceManager>(new FileServiceManager(
                new FileServiceProviderResolver([new FakeProvider { Observed = fixture.Observe }])));
            services.AddSingleton(new ShareOperationJournal(config, new TestHostEnvironment(root.FullName),
                DataProtectionProvider.Create(root)));
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var sp = scope.ServiceProvider;
            var user = await sp.GetRequiredService<IClaimsTransformation>().TransformAsync(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "manager")], "test")));
            var reads = sp.GetRequiredService<ShareReadSession>();
            var reviews = sp.GetRequiredService<ShareChangeReview>();
            var execution = sp.GetRequiredService<ShareChangeExecution>();
            DefaultHttpContext Context() => new() { User = user };
            await CheckHostAccessAsync(Context, reads, grant);
            async Task<ApplyShareChange> Prepare(string description)
            {
                var list = (Ok<Observation<FileShareItem>>)await reads.ReadAsync(Context(), null, default);
                var item = list.Value!.Items.Single().Resource;
                var intent = new ShareChangeIntent(ShareChangeKind.Patch, item.ResourceKey, item.Revision, new(description));
                var review = ((Ok<ShareChangePreview>)await reviews.PreviewAsync(Context(), intent, default)).Value!;
                Check(review.Blockers.Count == 0 && review.Apply.Availability == ActionAvailability.RequiresConfirmation,
                    "Verified publication fixture could not obtain a scoped review.");
                return new(Guid.NewGuid(), review.ReviewId, intent);
            }

            var request = await Prepare("first");
            var payload = JsonSerializer.Serialize(request, RelaxKonOsJsonOptions.Default);
            Check(JsonSerializer.Deserialize<ApplyShareChange>(payload, RelaxKonOsJsonOptions.Default) == request,
                "Conditional request lost operation or review identity.");
            Check(await execution.ApplyAsync(Context(), request, default) is IStatusCodeHttpResult { StatusCode: 403 }
                && fixture.Writes == 0, "Missing elevation reached the publisher.");
            grant.Grant(user, HostElevationCapability.SmbManage, "smb:managed", false, "system");
            var originalScope = (await reads.CaptureAsync(new DefaultHttpContext { User = user }, default))!;
            var journal = sp.GetRequiredService<ShareOperationJournal>();
            foreach (var loseElevation in new[] { true, false })
            {
                var caller = Context();
                fixture.OnAuditProbe = () =>
                {
                    if (loseElevation) grant.Revoke(user);
                    else caller.User = new ClaimsPrincipal();
                };
                var refused = await execution.ApplyAsync(caller, request, default);
                fixture.OnAuditProbe = null;
                Check((loseElevation ? refused is IStatusCodeHttpResult { StatusCode: 403 } : refused is ForbidHttpResult) &&
                    await journal.FindAsync(originalScope, request.OperationId, default) == null &&
                    fixture.Writes == 0 && fixture.Audits == 0, "SMB audit probe consumed a review after authority changed.");
                grant.Grant(user, HostElevationCapability.SmbManage, "smb:managed", false, "system");
            }
            Console.WriteLine("PASS SMB audit preflight lost elevation or caller without reserving an operation.");
            var changed = request with { Intent = request.Intent with { Patch = new("different") } };
            Check(await execution.ApplyAsync(Context(), changed, default) is Conflict && fixture.Writes == 0,
                "A changed draft reused a review.");
            using var disconnect = new CancellationTokenSource();
            fixture.Dispatched = disconnect.Cancel;
            var both = await Task.WhenAll(execution.ApplyAsync(Context(), request, disconnect.Token),
                execution.ApplyAsync(Context(), request, default));
            Check(both.All(x => x is Ok<ShareChangeResult> { Value.Stage: ShareOperationStage.ConfigurationOnly,
                Value.NativeCommitted: true, Value.AuditState: ShareRecordState.Recorded }) &&
                fixture.Writes == 1 && fixture.Audits == 1 && disconnect.IsCancellationRequested,
                "Concurrent retry or disconnect lost the receipt or repeated dispatch.");
            Check(await execution.ApplyAsync(Context(), changed, default) is Conflict && fixture.Writes == 1,
                "An operation number was reused with different intent.");
            fixture.Dispatched = null;
            fixture.FailAudit = true;
            var failed = await Prepare("second");
            Check(await execution.ApplyAsync(Context(), failed, default) is Ok<ShareChangeResult>
                { Value.Stage: ShareOperationStage.ReconciliationRequired, Value.NativeCommitted: true, Value.AuditState: ShareRecordState.Failed },
                "Post-commit audit failure lost the native outcome.");
            Check(await execution.ApplyAsync(Context(), await Prepare("third"), default) is Conflict && fixture.Writes == 2,
                "Pending reconciliation did not freeze subsequent edits.");
            fixture.Name = "other";
            fixture.FailAudit = false;
            fixture.LoseReply = true;
            var unknown = await Prepare("unknown");
            for (var i = 0; i < 2; i++)
                Check(await execution.ApplyAsync(Context(), unknown, default) is Ok<ShareChangeResult>
                    { Value.Stage: ShareOperationStage.Unknown, Value.NativeCommitted: null } && fixture.Writes == 3,
                    "An indeterminate publication was repeated or reported as a refusal.");
            var context = Context();
            var pending = await reads.PendingAsync(context, sp.GetRequiredService<ShareOperationJournal>(), null, default);
            Check(pending is Ok<IReadOnlyList<Guid>> { Value: { Count: 2 } ids } &&
                ids.Contains(failed.OperationId) && ids.Contains(unknown.OperationId) &&
                context.Response.Headers.CacheControl == "no-store" && fixture.Writes == 3,
                "Pending discovery omitted unresolved operations, exposed history or replayed a write.");

            fixture.Managed = true;
            fixture.LoseReply = false;
            fixture.Name = "owned";
            var initial = new WindowsSmbOwnershipRecord(fixture.Name, fixture.Name, WindowsSmbOwnershipLedger.PathHash("/fixture"),
                fixture.Revision, false, Guid.NewGuid(), fixture.Revision, null);
            await ledger.UpsertAsync(initial, default);
            var inventory = (Ok<Observation<FileShareItem>>)await reads.ReadAsync(Context(), null, default);
            var reference = inventory.Value!.Items.Single().Resource.ResourceKey;
            var details = (Ok<SharePermissionDetails>)await reads.ReadAsync(Context(), reference, default);
            var permissions = new SharePermissionIntent(fixture.Revision, details.Value!.PermissionRevision,
                [new("S-1-5-21-11-22-33-1001", null, FileShareAccess.Read)]);
            var evaluated = await reviews.PreviewPermissionsAsync(Context(), reference, permissions, default);
            Check(evaluated is Ok<SharePermissionPreview> { Value.Apply.Availability: ActionAvailability.RequiresConfirmation }
                && permissionCalls == 1 && fixture.Writes == 3, "Permission review must not dispatch a mutation.");
            var wireTransport = new ReplayCheckingSmbTransport();
            var publisher = new WindowsSharePermissionPublisher(new PrivilegedSmbOperations(wireTransport));
            var wirePlan = new SharePermissionPlan(reference, permissions, inventory.Value.Items.Single(),
                (await fixture.ReadAsync(user, (await reads.CaptureAsync(new DefaultHttpContext { User = user }, default))!, "/fixture", default))!,
                initial, new(fixture.Revision, new string('F', 64), new string('C', 64)),
                SharePermissionPlan.Expected(fixture.Observe().Resource.Value, permissions)!);
            foreach (var rejected in new[]
            {
                wirePlan with { Ownership = initial with { PathHash = new string('B', 64) } },
                wirePlan with { Ownership = initial with { PendingOperation = Guid.NewGuid() } },
                wirePlan with { Ownership = initial with { ReconciliationRequired = true } },
                wirePlan with { Target = wirePlan.Target with { Ownership = ShareOwnershipEvidence.NoRecord } },
                wirePlan with { ExpectedGrants = [] }
            })
                Check(await publisher.PublishAsync(rejected, Guid.NewGuid()) == ShareWriteOutcome.Rejected &&
                    wireTransport.RequestIds.Count == 0, "Unsafe permission dispatch reached the Helper.");
            foreach (var (native, expected) in new[]
            {
                (PermissionOutcome.Committed, ShareWriteOutcome.Committed),
                (PermissionOutcome.Compensated, ShareWriteOutcome.Compensated),
                (PermissionOutcome.ReconciliationRequired, ShareWriteOutcome.CommittedUnverified),
                (PermissionOutcome.Unknown, ShareWriteOutcome.Unknown),
                (PermissionOutcome.Conflict, ShareWriteOutcome.Conflict)
            })
            {
                wireTransport.PermissionResult = native;
                var id = Guid.NewGuid();
                Check(await publisher.PublishAsync(wirePlan, id) == expected && wireTransport.RequestIds.Contains(id),
                    "Permission dispatch lost the operation identity or native outcome.");
            }
            wireTransport.PermissionResult = PermissionOutcome.Committed;
            wireTransport.WrongProof = true;
            Check(await publisher.PublishAsync(wirePlan, Guid.NewGuid()) == ShareWriteOutcome.Unknown, "Accepted foreign proof.");
            wireTransport.WrongProof = false;
            wireTransport.WrongOperation = true;
            Check(await publisher.PublishAsync(wirePlan, Guid.NewGuid()) == ShareWriteOutcome.Unknown, "Accepted foreign receipt.");
            Check(await reviews.PreviewPermissionsAsync(Context(), reference,
                permissions with { PermissionRevision = new string('1', 64) }, default) is Conflict && permissionCalls == 1,
                "Stale directory revision reached the Helper.");
            onPermission = () => fixture.DirectoryRevision = "changed";
            Check(await reviews.PreviewPermissionsAsync(Context(), reference, permissions, default) is Conflict,
                "Directory change during permission review escaped the final read.");
            fixture.DirectoryRevision = "acl";
            onPermission = () => ledger.UpsertAsync(initial with { CreationOperation = Guid.NewGuid() }, default).GetAwaiter().GetResult();
            Check(await reviews.PreviewPermissionsAsync(Context(), reference, permissions, default) is Conflict && fixture.Writes == 3,
                "Changed creation receipt did not invalidate permission review.");
            var permissionRequest = new ApplySharePermissions(Guid.NewGuid(),
                ((Ok<SharePermissionPreview>)evaluated).Value!.ReviewId, permissions);
            var roundTrip = JsonSerializer.Deserialize<ApplySharePermissions>(
                JsonSerializer.Serialize(permissionRequest, RelaxKonOsJsonOptions.Default), RelaxKonOsJsonOptions.Default)!;
            onPermission = null;
            Check(await execution.ApplyPermissionsAsync(Context(), reference, roundTrip, default) is Conflict &&
                fixture.PermissionWrites == 0, "A superseded ownership receipt was accepted for permission publication.");
            await ledger.UpsertAsync(initial, default);
            for (var attempt = 0; attempt < 2; attempt++)
                Check(await execution.ApplyPermissionsAsync(Context(), reference, roundTrip, default) is Ok<ShareChangeResult>
                    { Value: { Stage: ShareOperationStage.Verified, NativeCommitted: true, LedgerState: ShareRecordState.Recorded,
                        AuditState: ShareRecordState.Recorded } } && fixture.PermissionWrites == 1,
                    "Permission apply did not verify and replay exactly once.");
            var changedPermission = roundTrip with { Intent = permissions with
                { Changes = [permissions.Changes.Single() with { After = FileShareAccess.ReadWrite }] } };
            Check(await execution.ApplyPermissionsAsync(Context(), reference, changedPermission, default) is Conflict &&
                await execution.ApplyPermissionsAsync(Context(), reference + "other", roundTrip, default) is Conflict &&
                await execution.ApplyAsync(Context(), request with { OperationId = roundTrip.OperationId }, default) is Conflict &&
                fixture.PermissionWrites == 1, "Permission receipt allowed another SID delta, reference or operation kind.");
            fixture.Pending = false;
            foreach (var simulated in new[] { ShareWriteOutcome.Compensated, ShareWriteOutcome.CommittedUnverified })
            {
                fixture.PermissionOutcomeOverride = simulated;
                fixture.Pending = false;
                fixture.Name = "owned-" + simulated;
                fixture.Grants = [new("S-1-5-32-544", FileShareAccess.Read)];
                fixture.Revision = initial.SnapshotHash;
                var prior = initial with { Id = fixture.Name, Name = fixture.Name, CreationOperation = Guid.NewGuid() };
                await ledger.UpsertAsync(prior, default);
                var snapshot = (Ok<Observation<FileShareItem>>)await reads.ReadAsync(Context(), null, default);
                var key = snapshot.Value!.Items.Single().Resource.ResourceKey;
                var review = (Ok<SharePermissionPreview>)await reviews.PreviewPermissionsAsync(Context(), key, permissions, default);
                var apply = new ApplySharePermissions(Guid.NewGuid(), review.Value!.ReviewId, permissions);
                var result = (Ok<ShareChangeResult>)await execution.ApplyPermissionsAsync(Context(), key, apply, default);
                var restored = simulated == ShareWriteOutcome.Compensated;
                Check(result.Value!.NativeCommitted == true && result.Value.Stage == (restored
                    ? ShareOperationStage.Compensated : ShareOperationStage.ReconciliationRequired) &&
                    await ledger.GetAsync(fixture.Name, default) == (restored ? prior :
                        prior with { PendingOperation = apply.OperationId, ReconciliationRequired = true }),
                    "Permission compensation or acknowledged failure lost the original ownership state.");
            }
            fixture.PermissionOutcomeOverride = ShareWriteOutcome.Committed;
            fixture.Pending = false;
            fixture.Name = "owned-mismatch";
            fixture.DropUnrelatedGrant = true;
            fixture.Grants = [new("S-1-5-32-544", FileShareAccess.Read), new("S-1-5-32-545", FileShareAccess.Read)];
            var mixedChanges = permissions with { Changes = [permissions.Changes.Single(),
                new("S-1-5-32-545", FileShareAccess.Read, null)] };
            fixture.Revision = initial.SnapshotHash;
            await ledger.UpsertAsync(initial with { Name = fixture.Name, Id = fixture.Name, CreationOperation = Guid.NewGuid() }, default);
            var mismatchList = (Ok<Observation<FileShareItem>>)await reads.ReadAsync(Context(), null, default);
            var mismatchRef = mismatchList.Value!.Items.Single().Resource.ResourceKey;
            var mismatchReview = (Ok<SharePermissionPreview>)await reviews.PreviewPermissionsAsync(Context(), mismatchRef, mixedChanges, default);
            var mismatchRequest = new ApplySharePermissions(Guid.NewGuid(), mismatchReview.Value!.ReviewId, mixedChanges);
            Check(await execution.ApplyPermissionsAsync(Context(), mismatchRef, mismatchRequest, default) is Ok<ShareChangeResult>
                { Value: { Stage: ShareOperationStage.ReconciliationRequired, NativeCommitted: true,
                    VerificationState: ShareVerificationState.Failed, LedgerState: ShareRecordState.Pending } } &&
                (await ledger.GetAsync(fixture.Name, default))?.PendingOperation == mismatchRequest.OperationId,
                "Loss of an unrelated grant was masked by the candidate fingerprint.");
            var permissionOwner = (await reads.CaptureAsync(new DefaultHttpContext { User = user }, default))!;
            var reopened = new ShareOperationJournal(config, new TestHostEnvironment(root.FullName), DataProtectionProvider.Create(root));
            var pendingPermissions = await reopened.FindAsync(permissionOwner, mismatchRequest.OperationId, default);
            var completedPermissions = await reopened.FindAsync(permissionOwner, roundTrip.OperationId, default);
            Check(pendingPermissions?.Recovery is { Description: null, ReadOnly: null,
                    PriorGrants: [{ Sid: "S-1-5-21-11-22-33-1001", Access: null },
                        { Sid: "S-1-5-32-545", Access: FileShareAccess.Read }] } &&
                completedPermissions is { Pending: false, Recovery: null } &&
                !JsonSerializer.Serialize(pendingPermissions.Result).Contains("S-1-5-21-11-22-33-1001"),
                "Permission recovery lost a prior absence, retained unrelated data or exposed a SID in the receipt.");
            fixture.Pending = false;
            fixture.Name = "owned-remark";
            initial = initial with { Name = fixture.Name, Id = fixture.Name, SnapshotHash = fixture.Revision,
                CreationOperation = Guid.NewGuid() };
            await ledger.UpsertAsync(initial, default);
            var stale = await Prepare("reviewed");
            var replaced = initial with { CreationOperation = Guid.NewGuid() };
            await ledger.UpsertAsync(replaced, default);
            Check(await execution.ApplyAsync(Context(), stale, default) is Conflict && fixture.Writes == 3,
                "Changing only the creation receipt did not invalidate a managed review.");
            var cancelled = await Prepare("reviewed");
            var replacedCaller = Context();
            ledger.AfterReserve = () => replacedCaller.User = user.Clone();
            Check(await execution.ApplyAsync(replacedCaller, cancelled, default) is ForbidHttpResult &&
                fixture.LastActor == user && await ledger.GetAsync(fixture.Name, default) == replaced &&
                await execution.ApplyAsync(Context(), cancelled, default) is Ok<ShareChangeResult>
                    { Value.Stage: ShareOperationStage.Rejected, Value.NativeCommitted: false } && fixture.Writes == 3,
                "Revoked SMB edit retained its reservation, leaked its receipt or changed audit actor.");
            ledger.AfterReserve = null;
            Console.WriteLine("PASS SMB unsent edit restores prior ownership and preserves original audit actor");
            var managed = await Prepare("reviewed");
            var duringWrite = Context();
            fixture.Dispatched = () => duringWrite.User = user.Clone();
            Check(await execution.ApplyAsync(duringWrite, managed, default) is ForbidHttpResult && fixture.LastActor == user,
                "SMB changed the audit actor or exposed the committed result after dispatch.");
            fixture.Dispatched = null;
            Check(await execution.ApplyAsync(Context(), managed, default) is Ok<ShareChangeResult>
                { Value.Stage: ShareOperationStage.ConfigurationOnly, Value.LedgerState: ShareRecordState.Recorded } &&
                fixture.Writes == 4 && await ledger.GetAsync(fixture.Name, default) == (replaced with { SnapshotHash = fixture.Revision }),
                "Reviewed remark did not preserve creation evidence and advance only the current digest.");
            Console.WriteLine("PASS SMB dispatched edit audits original actor and limits readback to authorized replay");
            foreach (var beforeDispatch in new[] { true, false })
            {
                fixture.Name = beforeDispatch ? "reserved-before" : "reserved-after";
                fixture.Pending = false;
                var before = initial with { Id = fixture.Name, Name = fixture.Name, CreationOperation = Guid.NewGuid(),
                    SnapshotHash = fixture.Revision };
                await ledger.UpsertAsync(before, default);
                var attempt = await Prepare(fixture.Name + "-new");
                var count = fixture.Writes;
                void ReplacePath() => ledger.ReplaceReservedPath(fixture.Name);
                if (beforeDispatch) ledger.AfterReserve = ReplacePath;
                else fixture.AfterNativeAudit = ReplacePath;
                var result = await execution.ApplyAsync(Context(), attempt, default);
                fixture.AfterNativeAudit = ledger.AfterReserve = null;
                var replay = await execution.ApplyAsync(Context(), attempt, default);
                Check(result is Ok<ShareChangeResult> { Value: { Stage: ShareOperationStage.ReconciliationRequired } receipt } &&
                    replay is Ok<ShareChangeResult> { Value.Stage: ShareOperationStage.ReconciliationRequired } &&
                    receipt.NativeCommitted == !beforeDispatch &&
                    receipt.LedgerState == (beforeDispatch ? ShareRecordState.Pending : ShareRecordState.Failed) &&
                    fixture.Writes == count + (beforeDispatch ? 0 : 1) &&
                    await ledger.GetAsync(fixture.Name, default) == (before with { PendingOperation = attempt.OperationId,
                        PathHash = new string('0', 64), ReconciliationRequired = true }),
                    "A changed SMB reservation allowed dispatch, settlement or replay.");
            }
            Console.WriteLine("PASS SMB changed reservation before dispatch and after native audit, no repeated write.");
            foreach (var auditFailure in new[] { true, false })
            {
                fixture.Name = auditFailure ? "owned-audit" : "owned-ledger";
                fixture.Pending = false;
                fixture.FailAudit = auditFailure;
                ledger.FailCompletion = !auditFailure;
                var before = initial with { Id = fixture.Name, Name = fixture.Name, CreationOperation = Guid.NewGuid(),
                    SnapshotHash = fixture.Revision };
                await ledger.UpsertAsync(before, default);
                var attempt = await Prepare(fixture.Name + "-new");
                var outcome = await execution.ApplyAsync(Context(), attempt, default);
                Check(outcome is Ok<ShareChangeResult> { Value: { Stage: ShareOperationStage.ReconciliationRequired,
                        NativeCommitted: true } receipt } &&
                    receipt.LedgerState == (auditFailure ? ShareRecordState.Pending : ShareRecordState.Failed) &&
                    (await ledger.GetAsync(fixture.Name, default)) == (before with
                        { PendingOperation = attempt.OperationId, ReconciliationRequired = true }),
                    "Failed managed accounting released ownership or hid native commit.");
            }
            await CheckCreationContextAsync(sp, user);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    private static async Task CheckHostAccessAsync(Func<DefaultHttpContext> context, ShareReadSession reads,
        FileServicesLiveChecks.ManagementGrant grant)
    {
        var caller = context();
        var actor = caller.User;
        var audit = new PublicationFixture();
        var provider = new FakeProvider();
        provider.Capabilities = provider.Capabilities with { SambaCredentialsSupported = true };
        var manager = new FileServiceManager(new FileServiceProviderResolver([provider]));
        provider.OnCapabilities = () => caller.User = new ClaimsPrincipal();
        Check(await FileServiceEndpoints.ReadAsync(caller, reads, () => manager.GetCapabilitiesAsync(default), default)
            is ForbidHttpResult && caller.Response.Headers.CacheControl == "no-store",
            "An SMB capability response survived caller replacement.");

        Task<IResult> Run(FileServiceEndpoints.SmbMutation operation) =>
            FileServiceEndpoints.RunAsync(caller, grant, audit, "start", "smb:managed",
                ct => reads.CaptureManagementAsync(caller, ct), operation);
        foreach (var operation in new FileServiceEndpoints.SmbMutation[]
        {
            demand => manager.LifecycleAsync(SmbLifecycleAction.Start, demand, default),
            demand => manager.SetUserEnabledAsync("fixture", true, demand, default),
            demand => manager.SetUserPasswordAsync("fixture", "fixture", demand, default)
        })
        {
            caller = context();
            grant.Grant(actor, HostElevationCapability.SmbManage, "smb:managed", false, "system");
            provider.OnCapabilities = () => grant.Revoke(actor);
            Check(await Run(operation) is IStatusCodeHttpResult { StatusCode: 403 } &&
                provider.LifecycleCalls == 0 && audit.Audits == 0, "SMB dispatched after elevation expired during detection.");
        }
        caller = context();
        grant.Grant(actor, HostElevationCapability.SmbManage, "smb:managed", false, "system");
        provider.OnCapabilities = null;
        await FileServiceManager.SmbGate.WaitAsync();
        Task<IResult> blocked;
        try
        {
            blocked = Run(demand => manager.LifecycleAsync(SmbLifecycleAction.Stop, demand, default));
            Check(!blocked.IsCompleted, "Expected the SMB gate to delay dispatch.");
            caller.User = new ClaimsPrincipal();
        }
        finally { FileServiceManager.SmbGate.Release(); }
        Check(await blocked is ForbidHttpResult && provider.LifecycleCalls == 0 && audit.Audits == 0,
            "SMB dispatched for a different caller after the gate opened.");

        caller = context();
        Check(await Run(async demand =>
        {
            await demand();
            caller.User = new ClaimsPrincipal();
            return new(Guid.NewGuid(), true);
        }) is ForbidHttpResult && audit.Audits == 1 && audit.LastActor == actor,
            "An SMB outcome leaked to another caller or lost the original audit actor.");
        grant.Revoke(actor);
        Console.WriteLine("PASS SMB read, queued control, account actions and post-dispatch audit isolated by caller and grant.");
    }
}
