using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.FileServices;

public static partial class FileServiceChecks
{
    private sealed class CreationClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CreationResolver(IFileServiceProvider provider) : IFileServiceProviderResolver
    {
        public IFileServiceProvider Resolve(FileServiceProtocol protocol) => provider;
    }

    private static async Task CheckConditionalCreationAsync(IServiceProvider services, ClaimsPrincipal user)
    {
        foreach (var scenario in new[] { "normal", "parent", "parent-audit", "parent-replaced", "parent-incomplete", "collision", "drift", "lost", "audit", "replaced", "revoked", "revoked-audit" })
        {
            var native = new FakeWindowsPlatform { ChangeAfterWrite = scenario == "drift", LoseCreationReceipt = scenario == "lost" };
            var ledger = new FakeWindowsLedger();
            var manager = new FileServiceManager(new CreationResolver(new WindowsSmbFileServiceProvider(native, ledger)));
            var reads = ActivatorUtilities.CreateInstance<ShareReadSession>(services, manager);
            var reviews = ActivatorUtilities.CreateInstance<ShareChangeReview>(services, reads, manager, ledger, native);
            var grant = new FileServicesLiveChecks.ManagementGrant(true);
            var audit = new PublicationFixture { FailAudit = scenario == "audit" };
            var execution = ActivatorUtilities.CreateInstance<ShareChangeExecution>(services, reads, reviews, grant, manager, ledger, audit);
            var http = new DefaultHttpContext { User = user };
            var location = new ShareCreationLocation("Create-" + scenario, Path.GetFullPath("private-directory"));
            var context = ((Ok<ShareCreationContext>)await reads.CreationContextAsync(http, location, default)).Value!;
            var intent = new ShareChangeIntent(ShareChangeKind.Create, context.ParentRef, context.ExpectedRevision,
                Creation: new(context.DirectoryRef, location.Name, "reviewed", true, true, false,
                    [new("S-1-5-32-544", FileShareAccess.Read)]));
            var preview = ((Ok<ShareChangePreview>)await reviews.PreviewAsync(http, intent, default)).Value!;
            var request = new ApplyShareChange(Guid.NewGuid(), preview.ReviewId, intent);
            Check(preview.Blockers.Count == 0 && await execution.ApplyAsync(http, request, default)
                is IStatusCodeHttpResult { StatusCode: 403 } && native.CreationCalls == 0,
                "Creation bypassed elevation.");
            grant.Grant(user, HostElevationCapability.SmbManage, "smb:managed", false, "system");
            native.CreationDirectory = new string('E', 64);
            var mismatch = ((Ok<ShareChangePreview>)await reviews.PreviewAsync(http, intent, default)).Value!;
            Check(mismatch.Blockers.Contains("creation_publication_unverified") &&
                await execution.ApplyAsync(http, request, default) is Conflict && native.CreationCalls == 0 &&
                await ledger.GetAsync(location.Name, default) == null, "Different service directory reserved a name.");
            native.CreationDirectory = new string('C', 64);
            native.CreationProof = new string('D', 64);
            Check(await execution.ApplyAsync(http, request, default) is Conflict && native.CreationCalls == 0 &&
                await ledger.GetAsync(location.Name, default) == null, "Changed creation evidence reserved a name.");
            native.CreationProof = new string('B', 64);
            if (scenario == "replaced")
                audit.AfterNativeAudit = () => ledger.ReplaceReservedPath(location.Name);
            if (scenario.StartsWith("parent", StringComparison.Ordinal))
            {
                audit.FailAudit = scenario == "parent-audit";
                if (scenario == "parent-replaced")
                    audit.AfterNativeAudit = () => ledger.ReplaceReservedPath(location.Name);
                ledger.AfterReserve = () =>
                {
                    native.Shares.Add(new("Other", "Other", location.Path, "external", false, true, false, [], false));
                    if (scenario == "parent-incomplete") native.Complete = false;
                };
                var conflict = ((Ok<ShareChangeResult>)await execution.ApplyAsync(http, request, default)).Value!;
                var repeated = ((Ok<ShareChangeResult>)await execution.ApplyAsync(http, request, default)).Value!;
                var reserved = await ledger.GetAsync(location.Name, default);
                Check(conflict == repeated && native.CreationCalls == 0 && native.Shares.Single().Name == "Other" &&
                    conflict.NativeCommitted == false && (scenario == "parent"
                        ? conflict.Stage == ShareOperationStage.Conflict && reserved == null &&
                            conflict.LedgerState == ShareRecordState.NotRequired
                        : conflict.Stage == ShareOperationStage.ReconciliationRequired &&
                            reserved?.PendingOperation == request.OperationId &&
                            (scenario != "parent-replaced" || reserved.PathHash == new string('0', 64))),
                    "SMB parent drift lost evidence or leaked an unsent reservation: " + scenario);
                Console.WriteLine("PASS SMB unsent creation " + scenario + ", no native dispatch or replay, " +
                    (reserved == null ? "name released" : "marker retained"));
                continue;
            }
            if (scenario == "collision")
                ledger.AfterReserve = () => native.Shares.Add(new(location.Name, location.Name, location.Path, "external",
                    false, true, false, [], false));
            if (scenario is "revoked" or "revoked-audit")
            {
                audit.FailAudit = scenario == "revoked-audit";
                ledger.AfterReserve = () => http.User = audit.FailAudit ? new ClaimsPrincipal() : user.Clone();
                Check(await execution.ApplyAsync(http, request, default) is ForbidHttpResult && audit.LastActor == user,
                    "Creation outcome or audit moved to a replacement caller.");
                http.User = user;
                ledger.AfterReserve = null;
                var rejected = ((Ok<ShareChangeResult>)await execution.ApplyAsync(http, request, default)).Value!;
                var marker = await ledger.GetAsync(location.Name, default);
                Check(native.CreationCalls == 0 && native.Shares.Count == 0 && rejected.NativeCommitted == false &&
                    (audit.FailAudit ? marker?.PendingOperation == request.OperationId &&
                        rejected.Stage == ShareOperationStage.ReconciliationRequired :
                        marker == null && rejected.Stage == ShareOperationStage.Rejected &&
                        rejected.LedgerState == ShareRecordState.NotRequired),
                    "Unsent creation lost the audit barrier or retained an unused name.");
                Console.WriteLine("PASS SMB unsent creation original actor, no retry dispatch, " +
                    (audit.FailAudit ? "audit gap retained marker" : "audited rejection released name"));
                continue;
            }
            var result = ((Ok<ShareChangeResult>)await execution.ApplyAsync(http, request, default)).Value!;
            var replay = ((Ok<ShareChangeResult>)await execution.ApplyAsync(http, request, default)).Value!;
            var owner = await ledger.GetAsync(location.Name, default);
            Check(replay.OperationId == result.OperationId && native.Shares.Count == 1 &&
                native.CreationCalls == (scenario == "collision" ? 0 : 1), "Creation replay repeated a native operation.");
            if (scenario == "normal")
                Check(await services.GetRequiredService<ShareOperationJournal>().FindAsync(
                        (await reads.CaptureAsync(new DefaultHttpContext { User = user }, default))!, request.OperationId, default)
                        is { CreationProof: not null, Recovery: null } &&
                    result is { Stage: ShareOperationStage.ConfigurationOnly, NativeCommitted: true,
                        LedgerState: ShareRecordState.Recorded, AuditState: ShareRecordState.Recorded } &&
                    owner?.HasCreationReceipt == true && owner.CreationOperation == request.OperationId &&
                    owner.PendingOperation == null && owner.CreationSnapshot == owner.SnapshotHash,
                    "Confirmed creation did not establish a scoped receipt.");
            else
                Check(result.Stage == (scenario == "lost" ? ShareOperationStage.Unknown : ShareOperationStage.ReconciliationRequired) &&
                    owner?.PendingOperation == request.OperationId && !owner.HasCreationReceipt &&
                    (scenario != "replaced" || (result.NativeCommitted == true &&
                        result.LedgerState == ShareRecordState.Failed && owner.PathHash == new string('0', 64))) &&
                    (scenario != "collision" || native.Shares.Single().Description == "external"),
                    "Ambiguous or externally replaced creation became owned: " + scenario);
        }
        Console.WriteLine("PASS SMB conditional creation, policy drift, replay, collision, changed reservation, audit and lost receipt.");
    }

    private static async Task CheckCreationContextAsync(IServiceProvider services, ClaimsPrincipal user)
    {
        var clock = new CreationClock();
        var refs = new RelaxKonOS.Server.FileServices.ShareReferences(clock);
        var native = new FakeWindowsPlatform();
        var ledger = new FakeWindowsLedger();
        var windows = new WindowsSmbFileServiceProvider(native, ledger);
        var manager = new FileServiceManager(new CreationResolver(windows));
        var reads = ActivatorUtilities.CreateInstance<ShareReadSession>(services, manager, refs);
        var http = new DefaultHttpContext { User = user };
        var scope = (await reads.CaptureAsync(new DefaultHttpContext { User = user }, default))!;
        var location = new ShareCreationLocation("New", Path.GetFullPath("private-directory"));
        async Task<ShareCreationContext> Issue() =>
            ((Ok<ShareCreationContext>)await reads.CreationContextAsync(http, location, default)).Value!;
        var initial = await Issue();
        var renewed = await Issue();
        var target = refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef);
        Check(target?.Location == location && http.Response.Headers.CacheControl == "no-store" &&
            initial.ExpectedRevision == renewed.ExpectedRevision && initial.ParentRef != renewed.ParentRef &&
            !JsonSerializer.Serialize(initial).Contains("private-directory") && native.Shares.Count == 0 &&
            (await ledger.ListAsync(default)).Count == 0, "Creation discovery exposed a path or reserved a share.");
        Check(refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, renewed.DirectoryRef) == null &&
            refs.ResolveCreation(scope with { SessionId = Guid.NewGuid() }, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef) == null &&
            refs.ResolveCreation(scope, initial.ParentRef, new string('0', 64), initial.DirectoryRef) == null &&
            refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef + "A") == null &&
            !refs.Valid(scope, "sh_" + initial.ParentRef[3..]), "Creation references could be mixed, replayed or retagged.");
        var reviews = ActivatorUtilities.CreateInstance<ShareChangeReview>(services, reads, manager, refs);
        var intent = new ShareChangeIntent(ShareChangeKind.Create, initial.ParentRef, initial.ExpectedRevision,
            Creation: new(initial.DirectoryRef, location.Name, "description", true, true, false,
                [new("S-1-5-32-544", FileShareAccess.Read)]));
        var wire = JsonSerializer.Serialize(intent);
        var parsed = JsonSerializer.Deserialize<ShareChangeIntent>(wire)!;
        Check(!wire.Contains("private-directory") && !wire.Contains("shareRef") && JsonSerializer.Serialize(parsed) == wire,
            "Creation intent leaked a path or lost the parent reference.");
        foreach (var malformed in new[]
        {
            wire.Replace("\"name\":", "\"path\":\"/other\",\"name\":"),
            wire.Replace("\"enabled\":true", "\"enabled\":true,\"enabled\":true"),
            wire.Replace("\"guestAllowed\":false,", ""),
            wire.Replace("\"read\"", "0"),
            wire.Replace("\"parentRef\"", "\"shareRef\"")
        })
        {
            try { JsonSerializer.Deserialize<ShareChangeIntent>(malformed); }
            catch (JsonException) { continue; }
            throw new Exception("Invalid creation intent accepted.");
        }
        var reviewed = ((Ok<ShareChangePreview>)await reviews.PreviewAsync(http, parsed, default)).Value!;
        Check(reviewed.DirectoryPreserved && reviewed.AccessMayChange &&
            reviewed.Differences.Single(d => d.Field == "directory").After == location.Path &&
            reviewed.Differences.Single(d => d.Field == "grant").After == "S-1-5-32-544:read" &&
            reviewed.Blockers.Contains("creation_publication_unverified") && native.Shares.Count == 0,
            "Creation preview omitted the selected directory, grant or execution gate.");
        Check(await reviews.PreviewAsync(http, intent with { ExpectedRevision = null }, default)
            is IStatusCodeHttpResult { StatusCode: 428 } &&
            await reviews.PreviewAsync(http, intent with { Creation = intent.Creation! with { Name = "Renamed" } }, default)
                is Conflict, "Missing revision or changed creation name was accepted.");
        var directoryReader = (PublicationFixture)services.GetRequiredService<IShareDirectoryReader>();
        var priorRevision = directoryReader.DirectoryRevision;
        directoryReader.DirectoryRevision = "replaced";
        Check(await reviews.PreviewAsync(http, intent, default) is Conflict,
            "Directory authorization changed without invalidating the creation scope.");
        directoryReader.DirectoryRevision = priorRevision;
        var existing = new FileShareDto("Existing", "Existing", location.Path, null, true, true, false, [], false);
        native.Shares.Add(existing);
        var changed = await Issue();
        Check(changed.ExpectedRevision != initial.ExpectedRevision &&
            await reviews.PreviewAsync(http, intent, default) is Conflict &&
            await reads.CreationContextAsync(http, location with { Name = "existing" }, default) is Conflict,
            "Native addition or case-insensitive duplicate ignored.");
        native.Shares.Add(existing with { Id = "Second", Name = "Second" });
        var ordered = await Issue();
        native.Shares.Reverse();
        Check((await Issue()).ExpectedRevision == ordered.ExpectedRevision, "Enumeration order changed parent revision.");
        await CheckConditionalCreationAsync(services, user);
        native.Complete = false;
        Check(await reads.CreationContextAsync(http, location, default) is IStatusCodeHttpResult { StatusCode: 503 },
            "Partial inventory authorized creation.");
        clock.Now = clock.Now.AddMinutes(5);
        Check(refs.ResolveCreation(scope, initial.ParentRef, initial.ExpectedRevision, initial.DirectoryRef) == null,
            "Expired creation scope still resolved.");
        Console.WriteLine("PASS SMB creation references, scope separation, expiry and inventory revisions.");
    }
}
