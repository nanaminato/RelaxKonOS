using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.Server.ApplicationDeployments;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.BackupRecovery;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Protocol.ApplicationDeployments;

internal static class DefinitionBackupRemovalChecks
{

    private static async Task VerifyRestoreAsync(IServiceProvider services, HttpClient http)
    {
        var source = await services.GetRequiredService<ApplicationDeploymentManager>().CreateAsync(
            new CreateApplicationRequest("proof-source", ApplicationSourceKind.Image, ApplicationWorkloadKind.Worker,
                ApplicationReadinessLevel.Process, HealthCheckPath: null), "definition-test", default);
        void NewKey()
        {
            http.DefaultRequestHeaders.Remove("Idempotency-Key");
            http.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }
        async Task<Guid> BackupAsync()
        {
            NewKey();
            using var created = await http.PostAsync(BackupRecoveryApiRoutes.DefinitionBackup(source.Id), null);
            created.EnsureSuccessStatusCode();
            return (await created.Content.ReadFromJsonAsync<BackupManifestDto>(RelaxKonOsJsonOptions.Default))!.BackupId;
        }
        var id = await BackupAsync();
        using var response = await http.GetAsync(BackupRecoveryApiRoutes.RestorePreflight(id));
        var review = await response.Content.ReadFromJsonAsync<BackupRestorePreflightDto>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(response.Headers.CacheControl?.NoStore == true && review is { CanRestore: true, RestoreProof.Length: > 0 },
            "Eligible preflight did not return an uncached proof.");
        var other = await BackupAsync();
        NewKey();
        var route = BackupRecoveryApiRoutes.RestoreDefinition(id);
        var request = new RestoreApplicationDefinitionRequest("proof-copy", review!.RestoreProof!, true);
        async Task RejectAsync(string url, object body, HttpStatusCode expected = HttpStatusCode.Conflict)
        {
            using var denied = await http.PostAsJsonAsync(url, body);
            TestAssert.Assert(denied.StatusCode == expected, $"Unexpected restore status {denied.StatusCode}, expected {expected}.");
        }
        await RejectAsync(route, new { newApplicationName = "proof-copy", confirmed = true }, HttpStatusCode.BadRequest);
        await RejectAsync(route, request with { RestoreProof = "invalid" });
        await RejectAsync(BackupRecoveryApiRoutes.RestoreDefinition(other), request);
        http.DefaultRequestHeaders.Add("X-Other-Workspace", "1");
        await RejectAsync(route, request);
        http.DefaultRequestHeaders.Remove("X-Other-Workspace");
        http.DefaultRequestHeaders.Add("X-Log-Read", "1");
        await RejectAsync(route, request);
        http.DefaultRequestHeaders.Remove("X-Log-Read");
        using var accepted = await http.PostAsJsonAsync(route, request);
        accepted.EnsureSuccessStatusCode();
        var copy = await accepted.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default);
        using var replay = await http.PostAsJsonAsync(route, request);
        TestAssert.Assert(accepted.StatusCode == HttpStatusCode.Created && copy is { DesiredState: ApplicationDesiredState.Stopped }
            && copy.Id != source.Id && (await replay.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default))!.Id == copy.Id,
            "Restore did not preserve the stopped copy on exact replay.");
        await RejectAsync(route, request with { NewApplicationName = "changed-copy" });
        NewKey();
        using var removal = await http.PostAsync(BackupRecoveryApiRoutes.RemovalReview(id), null);
        var plan = await removal.Content.ReadFromJsonAsync<DefinitionBackupRemovalReview>(RelaxKonOsJsonOptions.Default);
        using var deleted = await http.PostAsJsonAsync(BackupRecoveryApiRoutes.RemovalApply(id), new DefinitionBackupRemovalRequest(plan!, id));
        deleted.EnsureSuccessStatusCode();
        await RejectAsync(route, request with { NewApplicationName = "deleted-copy" }, HttpStatusCode.NotFound);
        Console.WriteLine("PASS deleting the selected backup prevents a new restore with an outstanding proof.");
        Console.WriteLine("PASS restore preflight rejects missing, invalid, foreign backup, workspace and second-device proofs, creates a stopped copy and replays its receipt.");
    }

    // Neither mode has a BusinessUninstall issuer in this online-only host.
    private sealed class ModeFixture : IServerModeResolver
    {
        public ServerMode Mode { get; set; } = ServerMode.System;
        public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
        public bool Supports(ServerHostFeature feature) => true;
    }

    internal static void Configure(WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<IServerModeResolver>(new ModeFixture());
        builder.Services.AddBackupRecoveryState();
        builder.Services.AddSingleton(new BackupRecoveryOptions
        {
            KeyEncryptionKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        });
        builder.Services.AddSingleton<BackupRecoveryObjectStore>();
        builder.Services.AddSingleton<ApplicationDefinitionBackupService>();
        builder.Services.AddSingleton<RelaxKonOS.Server.EventAlerts.IOperationalEventPublisher, CatalogUpdateEventPublisher>();
        builder.Services.AddSingleton<DeploymentCatalogRecovery>(_ => throw new NotSupportedException());
    }

    internal static async Task RunAsync(IServiceProvider services, Uri address, Guid applicationId, DeploymentLogChecks logins)
    {
        var scope = logins.RegularScope;
        using var http = new HttpClient { BaseAddress = address };
        var ledger = services.GetRequiredService<BackupRecoveryManifestStore>();
        var objects = services.GetRequiredService<BackupRecoveryObjectStore>();
        var environment = services.GetRequiredService<IHostEnvironment>();
        var options = services.GetRequiredService<BackupRecoveryOptions>();
        var route = BackupRecoveryApiRoutes.DefinitionBackup(applicationId);
        var key = Guid.NewGuid().ToString();
        http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        http.DefaultRequestHeaders.Add("Idempotency-Key", key);
        http.DefaultRequestHeaders.Add("X-No-Scope", "1");
        using (var denied = await http.PostAsync(route, null))
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && denied.Headers.CacheControl?.NoStore == true
                && ledger.Read().Length == 0, "Missing deployment scope allocated a backup.");
        http.DefaultRequestHeaders.Remove("X-No-Scope");

        var backups = services.GetRequiredService<ApplicationDefinitionBackupService>();
        var interrupted = Guid.NewGuid().ToString();
        var owner = logins.ArchiveOwner();
        var calls = 0;
        try
        {
            await backups.CreateAsync(applicationId, owner, interrupted, _ =>
            {
                if (++calls == 2) throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PermissionDenied, 403);
                return Task.CompletedTask;
            }, default);
            throw new Exception("Backup survived loss of control before verification commit.");
        }
        catch (ApplicationDeploymentException error) when (error.StatusCode == 403) { }
        var failed = backups.Find(applicationId, owner, interrupted);
        TestAssert.Assert(calls == 2 && failed is { State: BackupRecoveryOperationState.Failed,
            ProblemCode: BackupRecoveryProblemCodes.BackupInterrupted } &&
            !File.Exists(Path.Combine(options.StorageDirectory(environment.ContentRootPath), "objects",
                failed.BackupId.ToString("N"), "definition.rkbr")), "Interrupted backup left a verified manifest or ciphertext.");
        Console.WriteLine("PASS missing deployment scope rejected before allocation and late control loss failed backup and cleaned ciphertext.");

        using var disconnect = new CancellationTokenSource();
        var checksAtCommit = 0;
        var transportKey = Guid.NewGuid().ToString();
        var durable = await backups.CreateAsync(applicationId, owner, transportKey, token =>
        {
            if (++checksAtCommit == 1)
                TestAssert.Assert(token == disconnect.Token, "Admission ignored request abort.");
            else
            {
                disconnect.Cancel();
                TestAssert.Assert(token == services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping,
                    "Accepted backup still used transport lifetime.");
                token.ThrowIfCancellationRequested();
            }
            return Task.CompletedTask;
        }, disconnect.Token);
        TestAssert.Assert(checksAtCommit == 2 && disconnect.IsCancellationRequested &&
            durable.State == BackupRecoveryOperationState.Verified && backups.Find(applicationId, owner, transportKey)?.BackupId == durable.BackupId,
            "Accepted backup lost on transport cancellation.");
        Console.WriteLine("PASS simulated transport cancellation at verification retained the accepted backup and request lookup.");

        using var created = await http.PostAsync(route, null);
        TestAssert.Assert(created.StatusCode == HttpStatusCode.Accepted, "Definition backup failed: " + created.StatusCode);
        var manifest = (await created.Content.ReadFromJsonAsync<BackupManifestDto>(RelaxKonOsJsonOptions.Default))!;
        var id = manifest.BackupId;
        var blockedReview = await http.GetFromJsonAsync<BackupRestorePreflightDto>(BackupRecoveryApiRoutes.RestorePreflight(id), RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(blockedReview is { CanRestore: false, RestoreProof: null, Blockers.Count: > 0 }, "Blocked definition issued restore proof.");
        var lookupRoute = BackupRecoveryApiRoutes.DefinitionBackupRequest(applicationId);
        http.DefaultRequestHeaders.Add("X-Other-Workspace", "1");
        using (var other = await http.GetAsync(lookupRoute))
            TestAssert.Assert(other.StatusCode == HttpStatusCode.NotFound && other.Headers.CacheControl?.NoStore == true,
                "Backup request crossed workspace.");
        http.DefaultRequestHeaders.Remove("X-Other-Workspace");
        var path = Path.Combine(options.StorageDirectory(environment.ContentRootPath), "objects", id.ToString("N"), "definition.rkbr");
        var reviewRoute = BackupRecoveryApiRoutes.RemovalReview(id);
        var applyRoute = BackupRecoveryApiRoutes.RemovalApply(id);
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        using (var denied = await http.PostAsync(reviewRoute, null))
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Unauthorized, "Anonymous review accepted.");
        http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        using (var denied = await http.PostAsync(reviewRoute, null))
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, "Read permission allowed backup removal.");
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        var mode = (ModeFixture)services.GetRequiredService<IServerModeResolver>();
        foreach (var selected in new[] { ServerMode.User, ServerMode.System })
        {
            mode.Mode = selected;
            using var unavailable = await http.PostAsync(BackupRecoveryApiRoutes.UninstallReview(id), null);
            TestAssert.Assert(unavailable.StatusCode == HttpStatusCode.Conflict && unavailable.Headers.CacheControl?.NoStore == true,
                "An uninstall review needs the handoff service in either mode: " + unavailable.StatusCode);
            using var online = await http.PostAsync(reviewRoute, null);
            TestAssert.Assert(online.IsSuccessStatusCode, "Absent handoff service disabled online review.");
        }
        Console.WriteLine("PASS both modes reject missing backup handoff service while retaining online review.");
        using var reviewed = await http.PostAsync(reviewRoute, null);
        TestAssert.Assert(reviewed.IsSuccessStatusCode && reviewed.Headers.CacheControl?.NoStore == true, "Review must be private.");
        var review = (await reviewed.Content.ReadFromJsonAsync<DefinitionBackupRemovalReview>())!;
        var request = new DefinitionBackupRemovalRequest(review, id);
        async Task Refused(DefinitionBackupRemovalRequest invalid)
        {
            using var result = await http.PostAsJsonAsync(applyRoute, invalid);
            TestAssert.Assert(result.StatusCode == HttpStatusCode.Conflict && File.Exists(path) && ledger.Get(id) != null,
                "A rejected review changed the backup or failed to return conflict: " + result.StatusCode);
        }
        var handoff = new DefinitionBackupRemovalRequest(ledger.ReviewRemoval(id, scope, objects, uninstall: true), id);
        TestAssert.Assert(ledger.UninstallSelection(id, scope, handoff, objects).BackupId == id, "Handoff proof rejected.");
        await Refused(handoff);
        try
        {
            ledger.UninstallSelection(id, scope, request, objects);
            throw new InvalidOperationException("Online review authorized uninstall.");
        }
        catch (BackupRecoveryException error) when (error.ProblemCode == BackupRecoveryProblemCodes.RemovalConflict) { }
        Console.WriteLine("PASS online removal and offline handoff proofs cannot be interchanged.");
        await Refused(request with { ConfirmedBackupId = Guid.NewGuid() });
        await Refused(request with { Review = review with { Length = 0 } });
        http.DefaultRequestHeaders.Add("X-Log-Read", "1");
        using (var resumed = await http.GetAsync(lookupRoute))
            TestAssert.Assert(resumed.Headers.CacheControl?.NoStore == true &&
                (await resumed.Content.ReadFromJsonAsync<BackupManifestDto>(RelaxKonOsJsonOptions.Default))?.BackupId == id,
                "Same owner on second device could not resume backup request.");
        Console.WriteLine("PASS backup request isolated by workspace and resumed from second device with no-store.");
        await Refused(request);
        http.DefaultRequestHeaders.Remove("X-Log-Read");
        using (ledger.ReserveRestore(id)) await Refused(request);
        File.Move(path, path + ".original");
        File.Copy(path + ".original", path);
        await Refused(request);
        File.Delete(path);
        File.Move(path + ".original", path);
        var checks = 0;
        try
        {
            await ledger.ApplyRemovalAsync(id, scope, request, objects, () => ++checks == 1, default);
            throw new Exception("Stale controller removed a backup.");
        }
        catch (BackupRecoveryException error) when (error.ProblemCode == BackupRecoveryProblemCodes.RemovalConflict) { }
        TestAssert.Assert(checks == 2 && File.Exists(path), "Did not recheck authorization before committing.");
        using var applied = await http.PostAsJsonAsync(applyRoute, request);
        TestAssert.Assert(applied.StatusCode == HttpStatusCode.OK && !File.Exists(path) && ledger.Get(id) == null,
            "Verified backup removal failed: " + applied.StatusCode);
        var receipt = await applied.Content.ReadFromJsonAsync<DefinitionBackupRemovalReceipt>();
        var lookup = BackupRecoveryApiRoutes.RemovalReceipt(id, review.PlanId);
        var persisted = new BackupRecoveryManifestStore(environment, options);
        TestAssert.Assert(receipt is { CleanupPending: false } && receipt.BackupId == id && receipt.ApplicationId == applicationId
            && await http.GetFromJsonAsync<DefinitionBackupRemovalReceipt>(lookup) == receipt
            && persisted.RemovalReceipt(id, review.PlanId, scope) == receipt
            && persisted.RemovalReceipt(id, review.PlanId, scope with { UserId = Guid.NewGuid() }) == null,
            "Durable receipt was lost or disclosed to another user.");
        using var replay = await http.PostAsJsonAsync(applyRoute, request);
        using var duplicate = await http.PostAsync(route, null);
        TestAssert.Assert(replay.StatusCode == HttpStatusCode.Conflict && duplicate.StatusCode == HttpStatusCode.Conflict,
            "Removal replay or stale backup creation resurrected an object.");
        await VerifyRestoreAsync(services, http);
        if (OperatingSystem.IsWindows())
        {
            http.DefaultRequestHeaders.Remove("Idempotency-Key");
            http.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var next = await http.PostAsync(route, null);
            var blocked = (await next.Content.ReadFromJsonAsync<BackupManifestDto>(RelaxKonOsJsonOptions.Default))!.BackupId;
            var blockedPath = Path.Combine(options.StorageDirectory(environment.ContentRootPath), "objects", blocked.ToString("N"), "definition.rkbr");
            using var nextReview = await http.PostAsync(BackupRecoveryApiRoutes.RemovalReview(blocked), null);
            var selected = (await nextReview.Content.ReadFromJsonAsync<DefinitionBackupRemovalReview>())!;
            var receiptUrl = BackupRecoveryApiRoutes.RemovalReceipt(blocked, selected.PlanId);
            using (File.Open(blockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                using var pending = await http.PostAsJsonAsync(BackupRecoveryApiRoutes.RemovalApply(blocked),
                    new DefinitionBackupRemovalRequest(selected, blocked));
                TestAssert.Assert(pending.StatusCode == HttpStatusCode.Accepted && pending.Headers.Location?.OriginalString == receiptUrl
                    && (await pending.Content.ReadFromJsonAsync<DefinitionBackupRemovalReceipt>()) is { CleanupPending: true }
                    && (await http.GetFromJsonAsync<DefinitionBackupRemovalReceipt>(receiptUrl)) is { CleanupPending: true }
                    && ledger.Get(blocked) == null && File.Exists(blockedPath), "A locked file was misreported as removed.");
            }
            var restarted = new BackupRecoveryManifestStore(environment, options);
            await new BackupRecoveryCoordinator(restarted, objects, options,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<BackupRecoveryCoordinator>.Instance).StartAsync(default);
            TestAssert.Assert(!File.Exists(blockedPath) && restarted.RemovalReceipt(blocked, selected.PlanId, scope)
                is { CleanupPending: false }, "The committed intent was lost on restart.");
            Console.WriteLine("PASS Windows locked ciphertext returns accepted with pending receipt and reopens for cleanup.");
        }
        Console.WriteLine("PASS definition backup HTTP review, confirmation, restore exclusion, handoff, drift, deletion and durable receipt.");
    }
}
