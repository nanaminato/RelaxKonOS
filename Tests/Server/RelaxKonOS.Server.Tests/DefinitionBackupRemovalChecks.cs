using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.BackupRecovery;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;

internal static class DefinitionBackupRemovalChecks
{
    private static readonly BusinessRemovalScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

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

    internal static void Map(WebApplication app)
    {
        app.Use(async (http, next) =>
        {
            if (http.User.Identity is ClaimsIdentity { IsAuthenticated: true } claims &&
                Guid.TryParse(http.Request.Headers["X-Backup-Session"], out var session))
                claims.AddClaims([new("sub", Scope.UserId.ToString()), new("workspace_id", Scope.WorkspaceId.ToString()),
                    new("device_id", Scope.DeviceId.ToString()), new("sid", session.ToString())]);
            await next();
        });
        app.MapBackupRecoveryEndpoints();
    }

    internal static async Task RunAsync(IServiceProvider services, Uri address, Guid applicationId)
    {
        using var http = new HttpClient { BaseAddress = address };
        var ledger = services.GetRequiredService<BackupRecoveryManifestStore>();
        var objects = services.GetRequiredService<BackupRecoveryObjectStore>();
        var environment = services.GetRequiredService<IHostEnvironment>();
        var options = services.GetRequiredService<BackupRecoveryOptions>();
        var route = BackupRecoveryApiRoutes.DefinitionBackup(applicationId);
        var key = Guid.NewGuid().ToString();
        http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        http.DefaultRequestHeaders.Add("X-Backup-Session", Scope.SessionId.ToString());
        http.DefaultRequestHeaders.Add("Idempotency-Key", key);
        using var created = await http.PostAsync(route, null);
        TestAssert.Assert(created.StatusCode == HttpStatusCode.Accepted, "Definition backup failed: " + created.StatusCode);
        var manifest = (await created.Content.ReadFromJsonAsync<BackupManifestDto>(RelaxKonOsJsonOptions.Default))!;
        var id = manifest.BackupId;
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
        var handoff = new DefinitionBackupRemovalRequest(ledger.ReviewRemoval(id, Scope, objects, uninstall: true), id);
        TestAssert.Assert(ledger.UninstallSelection(id, Scope, handoff, objects).BackupId == id, "Handoff proof rejected.");
        await Refused(handoff);
        try
        {
            ledger.UninstallSelection(id, Scope, request, objects);
            throw new InvalidOperationException("Online review authorized uninstall.");
        }
        catch (BackupRecoveryException error) when (error.ProblemCode == BackupRecoveryProblemCodes.RemovalConflict) { }
        Console.WriteLine("PASS online removal and offline handoff proofs cannot be interchanged.");
        await Refused(request with { ConfirmedBackupId = Guid.NewGuid() });
        await Refused(request with { Review = review with { Length = 0 } });
        http.DefaultRequestHeaders.Remove("X-Backup-Session");
        http.DefaultRequestHeaders.Add("X-Backup-Session", Guid.NewGuid().ToString());
        await Refused(request);
        http.DefaultRequestHeaders.Remove("X-Backup-Session");
        http.DefaultRequestHeaders.Add("X-Backup-Session", Scope.SessionId.ToString());
        using (ledger.ReserveRestore(id)) await Refused(request);
        File.Move(path, path + ".original");
        File.Copy(path + ".original", path);
        await Refused(request);
        File.Delete(path);
        File.Move(path + ".original", path);
        var checks = 0;
        try
        {
            await ledger.ApplyRemovalAsync(id, Scope, request, objects, () => ++checks == 1, default);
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
            && persisted.RemovalReceipt(id, review.PlanId, Scope) == receipt
            && persisted.RemovalReceipt(id, review.PlanId, Scope with { UserId = Guid.NewGuid() }) == null,
            "Durable receipt was lost or disclosed to another user.");
        using var replay = await http.PostAsJsonAsync(applyRoute, request);
        using var duplicate = await http.PostAsync(route, null);
        TestAssert.Assert(replay.StatusCode == HttpStatusCode.Conflict && duplicate.StatusCode == HttpStatusCode.Conflict,
            "Removal replay or stale backup creation resurrected an object.");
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
            TestAssert.Assert(!File.Exists(blockedPath) && restarted.RemovalReceipt(blocked, selected.PlanId, Scope)
                is { CleanupPending: false }, "The committed intent was lost on restart.");
            Console.WriteLine("PASS Windows locked ciphertext returns accepted with pending receipt and reopens for cleanup.");
        }
        Console.WriteLine("PASS definition backup HTTP review, confirmation, restore exclusion, handoff, drift, deletion and durable receipt.");
    }
}
