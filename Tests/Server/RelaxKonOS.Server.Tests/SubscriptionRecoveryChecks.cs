using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;

internal static class SubscriptionRecoveryChecks
{
    private sealed class TestFeed : IProxySubscriptionDownloader
    {
        public Task<ProxySubscriptionDownload> DownloadAsync(string url, ProxySubscriptionDownloadRoute route,
            CancellationToken ct, RelaxKonOS.ServerModule.Proxy.Contracts.IProxySubscriptionNormalizer? normalizer = null) =>
            Task.FromResult(new ProxySubscriptionDownload(new Uri(url), "mode: rule\nrules:\n  - DOMAIN,private-fixture.test,DIRECT\n"));
        public Task<ProxySubscriptionDownloadOptionsDto> GetDownloadOptionsAsync(CancellationToken ct) =>
            throw new NotSupportedException();
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void WindowsPolicy(string root)
    {
        static bool Trusted(string sddl)
        {
            var acl = new System.Security.AccessControl.RegistrySecurity();
            acl.SetSecurityDescriptorSddlForm(sddl);
            return WindowsMachinePolicy.Trusted(acl);
        }
        Check(Trusted("O:BAD:P(A;;KA;;;BA)(A;;KA;;;SY)(A;;KR;;;LS)"), "administrator policy with reader");
        Check(!Trusted("O:LSD:P(A;;KA;;;BA)"), "untrusted policy owner");
        Check(!Trusted("O:SYD:P(A;;KA;;;SY)(A;;KW;;;BU)"), "user-writable policy");
        Check(!Trusted("O:BAD:P(A;;KA;;;BA)(A;;WD;;;LS)"), "reader may change policy ACL");

        Check(!Trusted("O:BAD:P(A;;KA;;;BA)(A;;LC;;;LS)"), "service may create registry keys");
        Check(!Trusted("O:SYD:P(A;;KA;;;BA)(A;;WO;;;BU)"), "user can replace policy owner");
        Check(Trusted("O:SYD:P(A;;KA;;;BA)(A;;KR;;;BU)(A;CIIO;KA;;;CO)"), "inherit-only creator rights");
        Console.WriteLine("PASS shared machine policy owner, service read, write, ACL, ownership and inheritance checks");

        var config = new Microsoft.Extensions.Configuration.ConfigurationManager();
        using var lifetime = (IDisposable)config;
        config["Server:Mode"] = "system";
        config["Storage:Provider"] = "sqlite";
        config["Storage:DatabasePath"] = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "data")).FullName, "relaxkonos.db");
        config["PrivilegedHelper:UserExecutionBackend"] = "disabled";
        config["Modules:proxy:Enabled"] = "true";
        Check(WindowsSubscriptionService.ValidConfiguration(root, config), "dedicated worker settings");
        foreach (var (name, value) in new[] { ("Server:Mode", "user"), ("Storage:DatabasePath", Path.Combine(root, "other.db")),
            ("Modules:proxy:Enabled", "1"), ("PrivilegedHelper:SharedSecret", "secret"), ("Jwt:Secret", "secret"),
            ("GuardianAgent:SharedSecret", "secret"), ("Other:Password", "secret") })
        {
            var original = config[name];
            config[name] = value;
            Check(!WindowsSubscriptionService.ValidConfiguration(root, config), "unexpected worker setting " + name);
            config[name] = original;
        }
    }

    internal static Task RunAsync(bool crossHost = false) => RunAsync(null, null, crossHost);

    internal static IPAddress PrivateAddress(string value)
    {
        var ip = IPAddress.Parse(value);
        if (ip.ToString() != value || ip.GetAddressBytes() is not
            ([10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _]))
            throw new ArgumentException("Use a private LAN IPv4 address.");
        return ip;
    }

    internal static Task RunPickerAsync()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected)
            throw new ArgumentException("Use the isolated picker test driver.");
        return RunAsync(IPAddress.Loopback, IPAddress.Loopback);
    }

    internal static Task RunDeviceAsync(string server, string device)
    {
        if (server == device) throw new ArgumentException("Expected a separate Android device.");
        return RunAsync(PrivateAddress(server), PrivateAddress(device));
    }

    internal static Task SendAsync(Guid destination, Guid recipient) =>
        RunAsync(null, null, sendTo: (destination, recipient));

    private static async Task RunAsync(IPAddress? listen, IPAddress? peer, bool crossHost = false,
        (Guid Host, Guid Subject)? sendTo = null)
    {
        Check(SubscriptionDraftExecutor.FailureCategory("https://example.test/?token=private") == "unavailable" &&
            SubscriptionDraftExecutor.FailureCategory(ProxyProblemCodes.RuntimeIntegrityFailed) == ProxyProblemCodes.RuntimeIntegrityFailed,
            "subscription diagnostics allow only fixed categories");
        var deviceReview = peer != null;
        var allowed = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        Check(SubscriptionSchedule.Parse(JsonSerializer.SerializeToUtf8Bytes(allowed)).SequenceEqual(allowed),
            "grant ordering");
        foreach (Guid[] invalid in new Guid[][] { [Guid.Empty], [allowed[0], allowed[0]], [.. allowed, Guid.NewGuid()] })
        {
            try
            {
                SubscriptionSchedule.Parse(JsonSerializer.SerializeToUtf8Bytes(invalid));
                throw new InvalidOperationException("Invalid subscription grants were accepted.");
            }
            catch (InvalidDataException) { }
        }
        foreach (var ip in new[] { "::ffff:127.0.0.1", "::ffff:169.254.169.254", "::ffff:192.168.1.1", "fd12::1" })
            Check(ProxySubscriptionNetworkPolicy.IsPrivateAddress(IPAddress.Parse(ip)), "private subscription address");
        var root = Directory.CreateTempSubdirectory("rk-subscription-");
        var keyFile = Path.Combine(root.FullName, "operator.key");
        var host = Guid.NewGuid().ToString("D");
        var subject = Guid.NewGuid();
        var key = RandomNumberGenerator.GetBytes(32);
        var reviewId = Guid.NewGuid().ToString("N");
        var failAuditOn = 0;
        int revokeAfter = 0;
        Action? beforeCommit = null;
        string? replaceClaim = null;
        var exports = 0;
        var imports = 0;
        var platform = OperatingSystem.IsWindows() ? RelaxKonOS.Protocol.Common.HostPlatformKind.Windows
            : RelaxKonOS.Protocol.Common.HostPlatformKind.Linux;
        var identity = OperatingSystem.IsWindows() ? "S-1-5-21-1-2-3-10001" : "10001";
        var binding = $"BusinessRecovery:Subjects:{platform}:{identity}:";
        const string source = "https://feed.example.test/private?token=secret-original";
        const string renewed = "https://feed.example.test/new?token=secret-renewed";
        try
        {
            Check(await WindowsSubscriptionService.RunAsync() == 64, "interactive Windows worker refused");
            if (OperatingSystem.IsWindows()) WindowsPolicy(root.FullName);
            BusinessRecoveryKeyChecks.Create(keyFile, key);
            ProxySubscriptionBackup backup;
            ProxySubscriptionDto before;
            await using (var original = await StartAsync("original"))
            {
                var profiles = original.Services.GetRequiredService<IProxyProfileRepository>();
                var subscriptions = original.Services.GetRequiredService<IProxySubscriptionRepository>();
                var profile = await profiles.UpsertAsync(null, "Draft", MihomoEngine.Id, null, static () => Task.FromResult(true), default);
                before = await subscriptions.CreateAsync("Feed", profile.Id, source, ProxySubscriptionDownloadRoute.SystemProxy, static () => Task.FromResult(true), default);
                if (deviceReview)
                {
                    await using var destination = await StartAsync("fresh");
                    using var originHttp = Client(original);
                    using var destinationHttp = Client(destination);
                    var destinationProfiles = destination.Services.GetRequiredService<IProxyProfileRepository>();
                    var destinationStore = destination.Services.GetRequiredService<IProxySubscriptionRepository>();
                    var running = await destinationProfiles.UpsertAsync(null, "Active", MihomoEngine.Id, null, static () => Task.FromResult(true), default);
                    await destinationProfiles.SetActiveAsync(running.Id, default);
                    Console.WriteLine($"READY {before.Id:D} {originHttp.BaseAddress!.Port} {destinationHttp.BaseAddress!.Port} {reviewId}");
                    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                    var completion = await Task.Run(Console.ReadLine).WaitAsync(deadline.Token);
                    Check(completion == "DONE", "device review interrupted");
                    await destination.StopAsync();
                    await original.StopAsync();
                    var restored = (await destinationStore.ListAsync(default)).Single();
                    Check(exports == 1 && imports == 1 && restored.Id != before.Id && restored.ProfileId != before.ProfileId
                        && restored is { Name: "Feed", IsActive: false, LastUpdatedAt: null }
                        && (await destinationProfiles.GetActiveAsync(default))?.Id == running.Id
                        && await destinationStore.GetAsync(restored.Id, default) is
                            { Url: "https://feed.example.test/device", DownloadRoute: ProxySubscriptionDownloadRoute.SystemProxy },
                        "device restore or activation");
                    Console.WriteLine("PASS device subscription recovery across separate databases and protection rings.");
                    return;
                }
                using var http = Client(original);
                var export = ProxyApiRoutes.Subscriptions + $"/{before.Id:D}/backup";
                using (var denied = await http.PostAsync(export, null))
                    Check(denied.StatusCode == HttpStatusCode.Unauthorized, "anonymous export");
                http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
                using (var forbidden = await http.PostAsync(export, null))
                    Check(forbidden.StatusCode == HttpStatusCode.Forbidden, "reader export");
                http.DefaultRequestHeaders.Remove("X-Test-Role");
                http.DefaultRequestHeaders.Add("X-Test-Role", "manager");
                using (var blocked = await http.PostAsync($"{ProxyApiRoutes.Profiles}/{profile.Id:D}/removal/review", null))
                    Check(blocked.StatusCode == HttpStatusCode.Conflict &&
                        (await subscriptions.GetAsync(before.Id, default))?.Url == source,
                        "deleting an inactive profile detached a subscription");
                foreach (var path in new[] { ProxyApiRoutes.Profiles, $"{ProxyApiRoutes.Profiles}/{profile.Id:D}", ProxyApiRoutes.Subscriptions })
                {
                    revokeAfter = 3;
                    using var withheld = await http.GetAsync(path);
                    Check(withheld.StatusCode == HttpStatusCode.Forbidden && withheld.Headers.CacheControl?.NoStore == true &&
                        (await withheld.Content.ReadAsByteArrayAsync()).Length == 0, "Revoked proxy list or detail response.");
                }
                var create = new UpsertProxyProfileRequest("Control", MihomoEngine.Id);
                replaceClaim = "workspace_id";
                revokeAfter = 3;
                using (var deniedCreate = await http.PostAsJsonAsync(ProxyApiRoutes.Profiles, create))
                    Check(deniedCreate.StatusCode == HttpStatusCode.Forbidden && (await profiles.ListAsync(default)).Count == 1,
                        "Changed workspace committed profile creation.");
                using var created = await http.PostAsJsonAsync(ProxyApiRoutes.Profiles, create);
                Check(created.StatusCode == HttpStatusCode.Created, "Profile creation failed.");
                var control = (await created.Content.ReadFromJsonAsync<ProxyProfileDto>())!;
                var update = create with { Name = "Edited", ExpectedRevision = control.Revision };
                var resource = $"{ProxyApiRoutes.Profiles}/{control.Id:D}";
                using (var invalidCreate = await http.PostAsJsonAsync(ProxyApiRoutes.Profiles, update))
                using (var missingRevision = await http.PutAsJsonAsync(resource, create))
                    Check(invalidCreate.StatusCode == HttpStatusCode.Conflict && missingRevision.StatusCode == HttpStatusCode.Conflict,
                        "Create with revision or update without revision accepted.");
                replaceClaim = "device_id";
                revokeAfter = 3;
                using (var deniedUpdate = await http.PutAsJsonAsync(resource, update))
                    Check(deniedUpdate.StatusCode == HttpStatusCode.Forbidden && await profiles.GetAsync(control.Id, default) == control,
                        "Revoked profile edit remained in SQLite.");
                using var edited = await http.PutAsJsonAsync(resource, update);
                using var staleEdit = await http.PutAsJsonAsync(resource, update);
                Check(edited.StatusCode == HttpStatusCode.OK && staleEdit.StatusCode == HttpStatusCode.Conflict &&
                    (await staleEdit.Content.ReadAsStringAsync()).Contains(ProxyProblemCodes.ProfileRevisionConflict) &&
                    (await profiles.GetAsync(control.Id, default))?.Revision == control.Revision + 1, "Stale profile revision accepted.");
                Console.WriteLine("PASS profile read revocation, workspace and device rollback, stale edit 409 and single revision advance.");
                var import = new ImportProxySubscriptionRequest("https://feed.example.test/synthetic", "Import");
                var folder = Path.Combine(original.Services.GetRequiredService<IProxyPlatformPaths>().GetProtectedConfigurationDirectory(), "profiles");
                foreach (var at in new[] { 4, 6, 7 })
                {
                    revokeAfter = at;
                    using var refused = await http.PostAsJsonAsync(ProxyApiRoutes.Subscriptions, import);
                    Check(refused.StatusCode == HttpStatusCode.Forbidden && revokeAfter == 0 &&
                        (await profiles.ListAsync(default)).Count == 2 && (await subscriptions.ListAsync(default)).Count == 1 &&
                        (!Directory.Exists(folder) ? 0 : Directory.GetFiles(folder, "*.yaml").Length) == (at == 7 ? 1 : 0),
                        $"Subscription rollback or retained YAML mismatch at {at}: {refused.StatusCode}.");
                }
                using var imported = await http.PostAsJsonAsync(ProxyApiRoutes.Subscriptions, import);
                Check(imported.StatusCode == HttpStatusCode.Created, "Subscription creation failed.");
                var feed = (await imported.Content.ReadFromJsonAsync<ProxySubscriptionDto>())!;
                var contentPath = $"{ProxyApiRoutes.Subscriptions}/{feed.Id:D}/content";
                using var allowedContent = await http.GetAsync(contentPath);
                Check(allowedContent.StatusCode == HttpStatusCode.OK && (await allowedContent.Content.ReadAsStringAsync()).Contains("private-fixture"),
                    $"Missing synthetic subscription content. Status {allowedContent.StatusCode}.");
                replaceClaim = "sid";
                revokeAfter = 3;
                using var deniedContent = await http.GetAsync(contentPath);
                Check(deniedContent.StatusCode == HttpStatusCode.Forbidden && (await deniedContent.Content.ReadAsByteArrayAsync()).Length == 0,
                    "Session replacement disclosed subscription content.");
                Console.WriteLine("PASS subscription import revoked at profile, draft and URL commits. Published YAML retained independently. Late content denied.");
                BusinessRecoveryKeyChecks.ExposeTestKey(keyFile);
                using (var shared = await http.PostAsync(export, null))
                    Check(shared.StatusCode == HttpStatusCode.Conflict &&
                        (await shared.Content.ReadAsStringAsync()).Contains(ProxyProblemCodes.SubscriptionRecoveryUnavailable),
                        "Shared recovery key permitted an export.");
                File.Delete(keyFile);
                BusinessRecoveryKeyChecks.Create(keyFile, new byte[32]);
                Console.WriteLine("PASS subscription HTTP export refused shared key permissions.");
                using (var unavailable = await http.PostAsync(export, null))
                    Check(unavailable.StatusCode == HttpStatusCode.Conflict &&
                        (await unavailable.Content.ReadAsStringAsync()).Contains(ProxyProblemCodes.SubscriptionRecoveryUnavailable),
                        "Uninitialized recovery key permitted an export.");
                await File.WriteAllBytesAsync(keyFile, key);
                Console.WriteLine("PASS subscription export refused a zero recovery key without issuing a backup.");
                foreach (var claim in new[] { "sid", "device_id", "workspace_id", "app_id", "sub", null })
                {
                    replaceClaim = claim;
                    revokeAfter = 3;
                    using var deniedExport = await http.PostAsync(export, null);
                    Check(deniedExport.StatusCode == HttpStatusCode.Forbidden &&
                        (await deniedExport.Content.ReadAsByteArrayAsync()).Length == 0 && revokeAfter == 0,
                        "Late actor change or revocation delivered a subscription backup.");
                }
                beforeCommit = () => original.Configuration[binding + "KeyFile"] = keyFile + ".absent";
                revokeAfter = 3;
                using (var missingKey = await http.PostAsync(export, null))
                    Check(missingKey.StatusCode == HttpStatusCode.Conflict &&
                        (await missingKey.Content.ReadAsStringAsync()).Contains(ProxyProblemCodes.SubscriptionRecoveryUnavailable),
                        "Lost key binding delivered a subscription backup.");
                beforeCommit = null;
                original.Configuration[binding + "KeyFile"] = keyFile;
                Console.WriteLine("PASS subscription backup withheld after audit for changed session, device, workspace, app, subject, role and key.");
                using var result = await http.PostAsync(export, null);
                Check(result.StatusCode == HttpStatusCode.OK && result.Headers.CacheControl?.NoStore == true, "export");
                backup = (await result.Content.ReadFromJsonAsync<ProxySubscriptionBackup>())!;
                var clear = EncryptedBusinessStateVault.Restore<JsonDocument>(
                    EncryptedBusinessStateVault.Decode(backup.Data), "mihomo.subscription", host, subject, 0, key);
                using var document = clear.Value;
                Check(document is not null && !document.RootElement.GetRawText().Contains("secret-original")
                    && !document.RootElement.GetRawText().Contains("/private"), "backup includes URL");
                await original.StopAsync();
                if (sendTo is { } target)
                {
                    await BusinessTransferChecks.SendAsync("subscription", backup.Data, keyFile, target.Host, target.Subject);
                    return;
                }
            }

            await using var fresh = await StartAsync("fresh");
            using var client = Client(fresh);
            var store = fresh.Services.GetRequiredService<IProxySubscriptionRepository>();
            var drafts = fresh.Services.GetRequiredService<IProxyProfileRepository>();
            var active = await drafts.UpsertAsync(null, "Active", MihomoEngine.Id, null, static () => Task.FromResult(true), default);
            await drafts.SetActiveAsync(active.Id, default);
            var destinationSubject = subject;
            var rebound = backup.Data;
            byte[]? transferred = null;
            if (crossHost)
            {
                var destinationHost = Guid.NewGuid();
                destinationSubject = Guid.NewGuid();
                var destinationKey = RandomNumberGenerator.GetBytes(32);
                var transit = RandomNumberGenerator.GetBytes(32);
                transferred = await BusinessTransferChecks.TransferProcessAsync("subscription", true, Guid.Parse(host), subject,
                    destinationHost, destinationSubject, key, transit, backup.Data);
                rebound = await BusinessTransferChecks.TransferProcessAsync("subscription", false, Guid.Parse(host), subject,
                    destinationHost, destinationSubject, transit, destinationKey, transferred);
                Console.WriteLine("PASS separate Server send/receive processes for inactive subscription intent.");
                CryptographicOperations.ZeroMemory(transit);
                fresh.Configuration["BusinessRecovery:HostId"] = destinationHost.ToString("D");
                fresh.Configuration[binding + "SubjectId"] = destinationSubject.ToString("D");
                await File.WriteAllBytesAsync(keyFile, destinationKey);
                CryptographicOperations.ZeroMemory(destinationKey);
            }
            var request = new RestoreProxySubscriptionRequest(rebound, renewed, true);
            await Restore(request, HttpStatusCode.Unauthorized);
            client.DefaultRequestHeaders.Add("X-Test-Role", "manager");
            if (transferred is not null)
            {
                await Restore(request with { Data = backup.Data }, HttpStatusCode.BadRequest);
                await Restore(request with { Data = transferred }, HttpStatusCode.BadRequest);
            }
            await Restore(request with { Data = BusinessTransferChecks.WithCredentialWatermark(rebound, keyFile) },
                HttpStatusCode.BadRequest);
            Console.WriteLine("PASS authenticated subscription intent with a credential watermark rejected.");
            await Restore(request with { Confirmed = false }, HttpStatusCode.BadRequest);
            foreach (var url in new[] { "", source.Replace("https:", "http:"), "https://localhost/test", "https://other.example.test",
                "https://feed.example.test:444", "https://user@feed.example.test/", "https://feed.example.test/#token" })
                await Restore(request with { SourceUrl = url }, HttpStatusCode.BadRequest);
            byte[] damaged = [.. rebound];
            damaged[^7] ^= 1;
            await Restore(request with { Data = damaged }, HttpStatusCode.BadRequest);
            fresh.Configuration[binding + "SubjectId"] = Guid.NewGuid().ToString("D");
            await Restore(request, HttpStatusCode.BadRequest);
            fresh.Configuration[binding + "SubjectId"] = destinationSubject.ToString("D");
            fresh.Configuration[binding + "KeyFile"] = keyFile + ".absent";
            await Restore(request, HttpStatusCode.Conflict);
            fresh.Configuration[binding + "KeyFile"] = keyFile;
            Check((await store.ListAsync(default)).Count == 0 && (await drafts.ListAsync(default)).Count == 1, "rejected import left data");
            foreach (var claim in new[] { "sid", "device_id", "workspace_id", "app_id", "sub", null })
            {
                replaceClaim = claim;
                revokeAfter = 2;
                await Restore(request, HttpStatusCode.Forbidden);
            }
            beforeCommit = () => fresh.Configuration[binding + "KeyFile"] = keyFile + ".absent";
            revokeAfter = 2;
            await Restore(request, HttpStatusCode.Conflict, ProxyProblemCodes.SubscriptionRecoveryUnavailable);
            beforeCommit = null;
            fresh.Configuration[binding + "KeyFile"] = keyFile;
            Check((await store.ListAsync(default)).Count == 0 && (await drafts.ListAsync(default)).Count == 1,
                "Late revocation left a subscription or profile.");
            Console.WriteLine("PASS subscription restore rolled back both rows on late role loss and recovery binding change.");
            Console.WriteLine("PASS subscription restore refused changed subject, session, device, workspace and app at commit.");
            Volatile.Write(ref failAuditOn, 1);
            await Restore(request, HttpStatusCode.ServiceUnavailable, ProxyProblemCodes.SubscriptionAuditUnavailable);
            Check((await store.ListAsync(default)).Count == 0 && (await drafts.ListAsync(default)).Count == 1,
                "Unavailable audit sink allowed an import.");
            if (crossHost)
            {
                Volatile.Write(ref failAuditOn, 2);
                await Restore(request, HttpStatusCode.ServiceUnavailable, ProxyProblemCodes.SubscriptionRestoreAuditIncomplete);
            }
            else await Restore(request, HttpStatusCode.Created);
            var item = (await store.ListAsync(default)).Single();
            using (var blocked = await client.PostAsync($"{ProxyApiRoutes.Profiles}/{item.ProfileId:D}/removal/review", null))
                Check(blocked.StatusCode == HttpStatusCode.Conflict, "restored subscription lost its profile");
            Check(item is { IsActive: false, LastUpdatedAt: null, Name: "Feed" } && item.Id != before.Id
                && item.ProfileId != before.ProfileId && (await drafts.GetAsync(item.ProfileId, default))?.Name == "Draft"
                && await store.GetAsync(item.Id, default) is { Url: renewed, DownloadRoute: ProxySubscriptionDownloadRoute.SystemProxy },
                "inactive record or renewed credential");
            static string Removal(Guid id) => $"{ProxyApiRoutes.Subscriptions}/{id:D}/removal";
            async Task<SubscriptionRemovalReview> Review(Guid id)
            {
                using var response = await client.PostAsync(Removal(id) + "/review", null);
                Check(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true,
                    $"review {response.StatusCode}");
                Check(!(await response.Content.ReadAsStringAsync()).Contains("secret-"), "review exposed URL");
                return (await response.Content.ReadFromJsonAsync<SubscriptionRemovalReview>())!;
            }
            async Task<HttpStatusCode> Apply(SubscriptionRemovalReview plan, Guid? confirm = null)
            {
                using var response = await client.PostAsJsonAsync(Removal(plan.SubscriptionId) + "/apply",
                    new SubscriptionRemovalRequest(plan, confirm ?? plan.SubscriptionId));
                return response.StatusCode;
            }
            var stale = await Review(item.Id);
            await drafts.UpsertAsync(item.ProfileId, "Renamed", MihomoEngine.Id, 1, static () => Task.FromResult(true), default);
            await Restore(request, HttpStatusCode.Conflict);
            Check((await drafts.ListAsync(default)).Count == 2 && (await drafts.GetActiveAsync(default))?.Id == active.Id
                && (await store.ListAsync(default)).Count == 1, "partial insert or active switch");
            Check(await Apply(stale) == HttpStatusCode.Conflict, "removed after profile change");
            await drafts.SetActiveAsync(item.ProfileId, default);
            using (var blocked = await client.PostAsync(Removal(item.Id) + "/review", null))
                Check(blocked.StatusCode == HttpStatusCode.Conflict, "active profile accepted");
            await drafts.SetActiveAsync(active.Id, default);
            replaceClaim = "sid";
            revokeAfter = 2;
            using (var withheld = await client.PostAsync(Removal(item.Id) + "/review", null))
                Check(withheld.StatusCode == HttpStatusCode.Forbidden &&
                    (await withheld.Content.ReadAsByteArrayAsync()).Length == 0, "Removal review disclosed to another session.");
            Console.WriteLine("PASS subscription removal review withheld after session replacement.");
            var plan = await Review(item.Id);
            Check(!plan.ProfileMissing && plan.ProfileId == item.ProfileId, "wrong reviewed profile");
            replaceClaim = "device_id";
            revokeAfter = 2;
            Check(await Apply(plan) == HttpStatusCode.Forbidden && await store.GetAsync(item.Id, default) != null,
                "Subscription deletion committed under a replacement device.");
            Console.WriteLine("PASS subscription removal rolled back on device replacement at commit.");
            Check(await Apply(plan, Guid.NewGuid()) == HttpStatusCode.Conflict &&
                await Apply(plan with { Proof = "modified" }) == HttpStatusCode.Conflict &&
                await Apply(plan with { ProfileMissing = true }) == HttpStatusCode.Conflict, "tampered confirmation accepted");
            client.DefaultRequestHeaders.Add("X-Test-Session", Guid.NewGuid().ToString("D"));
            Check(await Apply(plan) == HttpStatusCode.Conflict, "foreign session accepted");
            client.DefaultRequestHeaders.Remove("X-Test-Session");
            using (var reader = Client(fresh))
            {
                reader.DefaultRequestHeaders.Add("X-Test-Role", "reader");
                using var denied = await reader.PostAsJsonAsync(Removal(item.Id) + "/apply", new SubscriptionRemovalRequest(plan, item.Id));
                Check(denied.StatusCode == HttpStatusCode.Forbidden, "reader could remove");
            }
            Volatile.Write(ref failAuditOn, 1);
            Check(await Apply(plan) == HttpStatusCode.ServiceUnavailable && await store.GetAsync(item.Id, default) != null,
                "audit failure not closed");
            var orphan = await store.RestoreInactiveAsync("Lost", "Missing", renewed, ProxySubscriptionDownloadRoute.SystemProxy, () => Task.CompletedTask, default);
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root.FullName, "fresh", "subscriptions.db")}"))
            {
                await db.OpenAsync();
                using var sql = db.CreateCommand();
                sql.CommandText = "DELETE FROM proxy_profiles WHERE profile_id=$id";
                sql.Parameters.AddWithValue("$id", orphan.ProfileId.ToString("D"));
                Check(await sql.ExecuteNonQueryAsync() == 1, "orphan setup");
            }
            var orphans = await client.GetFromJsonAsync<OrphanedProxySubscription[]>(ProxyApiRoutes.SubscriptionOrphans);
            Check(orphans is [var only] && only == new OrphanedProxySubscription(orphan.Id, orphan.ProfileId), "orphan inventory");
            var missing = await Review(orphan.Id);
            var removed = await Apply(missing);
            Check(missing.ProfileMissing && removed == HttpStatusCode.OK &&
                (await client.GetFromJsonAsync<OrphanedProxySubscription[]>(ProxyApiRoutes.SubscriptionOrphans))?.Length == 0,
                $"orphan removal {removed}");
            await using (var db = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                .UseSqlite($"Data Source={Path.Combine(root.FullName, "fresh", "subscriptions.db")}").Options))
            {
                var claims = new ContinuousTaskClaims(db);
                await claims.ProvisionAsync(default);
                var operation = Guid.NewGuid();
                Check(await claims.TryClaimSlotAsync(item.Id, DateTimeOffset.FromUnixTimeSeconds(3600), SubscriptionSchedule.FetchExecutor(true),
                    operation, default), "claim setup");
                Check(await Apply(plan) == HttpStatusCode.Conflict && await store.GetAsync(item.Id, default) != null,
                    "pending claim ignored");
                Check(await claims.CompleteSlotAsync(operation, false, default), "claim close");

                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE p4_task_claims SET State='Completed' WHERE OperationId={operation}");
                Check(await Apply(plan) == HttpStatusCode.Conflict && await store.GetAsync(item.Id, default) != null,
                    "completed fetch allowed removal without a draft writer");
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE p4_task_claims SET State='Failed' WHERE OperationId={operation}");
                Console.WriteLine("PASS subscription removal rejected a completed fetch without draft ownership.");

                // Inject a receipt collision after review. The DELETE must roll back.
                var receiptKey = item.Id.ToString("D");
                var old = orphan.Id.ToString("D");
                Check(await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE proxy_subscription_removal_receipts SET subscription_id={receiptKey} WHERE subscription_id={old}") == 1,
                    "receipt conflict setup");
                Check(await Apply(plan) == HttpStatusCode.ServiceUnavailable && await store.GetAsync(item.Id, default) != null,
                    "committed removal without receipt");
                Check(await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE proxy_subscription_removal_receipts SET subscription_id={old} WHERE subscription_id={receiptKey}") == 1,
                    "restore receipt fixture");
            }
            void AssertOuterRollback(ProxyRemovalSelection selection)
            {
                using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root.FullName, "fresh", "subscriptions.db")}");
                db.Open();
                using var tx = db.BeginTransaction(deferred: false);
                var actor = Guid.NewGuid();
                Check(ProxyRecordRemoval.Matches(tx, selection) &&
                    !ProxyRecordRemoval.Matches(tx, selection with { RecordId = Guid.NewGuid() }) &&
                    !ProxyRecordRemoval.Matches(tx, selection with { DataId = "browser.bookmarks" }) &&
                    !ProxyRecordRemoval.Matches(tx, selection with { ExpiresAt = DateTimeOffset.MinValue }),
                    "approval target, revision or time binding");
                bool Remove(ProxyRemovalSelection value) => value.DataId == "proxy.profiles"
                    ? ProxyRecordRemoval.RemoveProfile(tx, value, actor, () => true, default) != null
                    : ProxyRecordRemoval.RemoveSubscription(tx, value, actor, () => true, default) != null;
                Check(!Remove(selection with { Revision = new string('0', 64) }) && Remove(selection) &&
                    !ProxyRecordRemoval.Matches(tx, selection), "removal transaction must recheck the row");
                tx.Rollback();
                using var after = db.BeginTransaction(deferred: true);
                Check(ProxyRecordRemoval.Matches(after, selection), "uncommitted removal survived rollback");
            }
            using (var scope = fresh.Services.CreateScope())
            {
                var records = scope.ServiceProvider.GetRequiredService<ProxyRecordRemoval>();
                var approved = (await records.ReviewAsync(item.Id, "direct", default))!;
                var selected = ProxyRecordRemoval.VerifySubscription(item.Id, "direct", new(approved, item.Id))!;
                AssertOuterRollback(selected);
                Check(records.Find(selected.PlanId) == null, "subscription receipt survived outer rollback");
            }
            var outcomes = await Task.WhenAll(Apply(plan), Apply(plan));
            Check(outcomes.Order().SequenceEqual([HttpStatusCode.OK, HttpStatusCode.Conflict]), "duplicate execution");
            var receipt = await client.GetFromJsonAsync<SubscriptionRemovalReceipt>($"{ProxyApiRoutes.SubscriptionRemovalReceipts}/{plan.PlanId}");
            Check(receipt?.SubscriptionId == item.Id && receipt.ProfileId == item.ProfileId &&
                (await store.ListAsync(default)).Count == 0 && (await drafts.ListAsync(default)).Count == 2 &&
                (await drafts.GetActiveAsync(default))?.Id == active.Id, "receipt or retained profiles");
            Console.WriteLine("PASS subscription removal: session, role, active, revision, audit, orphan, pending claim, rollback, concurrent replay, receipt and retained profiles.");
            var route = $"{ProxyApiRoutes.Profiles}/{item.ProfileId:D}";
            using (var retired = await client.DeleteAsync(route))
                Check(retired.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, "legacy profile DELETE");
            using (var denied = await client.PostAsync($"{ProxyApiRoutes.Profiles}/{active.Id:D}/removal/review", null))
                Check(denied.StatusCode == HttpStatusCode.Conflict, "active profile review");
            async Task<ProfileRemovalReview> ReviewProfile()
            {
                using var result = await client.PostAsync(route + "/removal/review", null);
                Check(result.IsSuccessStatusCode && result.Headers.CacheControl?.NoStore == true, "profile review");
                return (await result.Content.ReadFromJsonAsync<ProfileRemovalReview>())!;
            }
            async Task<HttpStatusCode> RemoveProfile(ProfileRemovalReview review, Guid? id = null)
            {
                using var result = await client.PostAsJsonAsync(route + "/removal/apply",
                    new ProfileRemovalRequest(review, id ?? review.ProfileId));
                return result.StatusCode;
            }
            var staleProfile = await ReviewProfile();
            await drafts.UpsertAsync(item.ProfileId, "Edited", MihomoEngine.Id, staleProfile.Revision, static () => Task.FromResult(true), default);
            Check(await RemoveProfile(staleProfile) == HttpStatusCode.Conflict, "stale profile");
            var reviewed = await ReviewProfile();
            Check(await RemoveProfile(reviewed, Guid.NewGuid()) == HttpStatusCode.Conflict &&
                await RemoveProfile(reviewed with { Name = "Other" }) == HttpStatusCode.Conflict &&
                await RemoveProfile(reviewed with { Proof = plan.Proof }) == HttpStatusCode.Conflict, "wrong profile proof");
            client.DefaultRequestHeaders.Add("X-Test-Session", Guid.NewGuid().ToString("D"));
            Check(await RemoveProfile(reviewed) == HttpStatusCode.Conflict, "profile session mismatch");
            client.DefaultRequestHeaders.Remove("X-Test-Session");
            Volatile.Write(ref failAuditOn, 1);
            Check(await RemoveProfile(reviewed) == HttpStatusCode.ServiceUnavailable &&
                await drafts.GetAsync(item.ProfileId, default) != null, "profile audit admission");
            using (var scope = fresh.Services.CreateScope())
            {
                var records = scope.ServiceProvider.GetRequiredService<ProxyRecordRemoval>();
                var approved = (await records.ReviewProfileAsync(item.ProfileId, "direct", default))!;
                var selected = ProxyRecordRemoval.VerifyProfile(item.ProfileId, "direct", new(approved, item.ProfileId))!;
                AssertOuterRollback(selected);
                Check(records.FindProfile(selected.PlanId) == null, "profile receipt survived outer rollback");
                Console.WriteLine("PASS profile and subscription selections rechecked, row and receipt rolled back together.");
                var calls = 0;
                var aborted = await records.ApplyProfileAsync(item.ProfileId, "direct", Guid.NewGuid(),
                    new(approved, item.ProfileId), () => ++calls == 1, default);
                Check(calls == 2 && aborted == null && records.FindProfile(approved.PlanId) == null &&
                    await drafts.GetAsync(item.ProfileId, default) != null, "revoked before commit left a change");
            }
            using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(root.FullName, "fresh", "subscriptions.db")}"))
            {
                db.Open();
                using var sql = db.CreateCommand();
                sql.CommandText = "CREATE TRIGGER profile_side_effect AFTER DELETE ON proxy_profiles BEGIN DELETE FROM proxy_profiles; END;";
                sql.ExecuteNonQuery();
                Check(await RemoveProfile(reviewed) == HttpStatusCode.Conflict && (await drafts.ListAsync(default)).Count == 2,
                    "unexpected trigger admitted");
                sql.CommandText = "DROP TRIGGER profile_side_effect;";
                sql.ExecuteNonQuery();
            }
            replaceClaim = "workspace_id";
            revokeAfter = 2;
            Check(await RemoveProfile(reviewed) == HttpStatusCode.Forbidden &&
                await drafts.GetAsync(item.ProfileId, default) != null, "Profile deletion survived a replaced workspace.");
            Console.WriteLine("PASS profile removal rolled back on workspace replacement at commit.");
            var removals = await Task.WhenAll(RemoveProfile(reviewed), RemoveProfile(reviewed));
            Check(removals.Order().SequenceEqual([HttpStatusCode.OK, HttpStatusCode.Conflict]), "profile replay");
            var resultRoute = $"{ProxyApiRoutes.ProfileRemovalReceipts}/{reviewed.PlanId}";
            var removedProfile = await client.GetFromJsonAsync<ProfileRemovalReceipt>(resultRoute);
            Check(removedProfile?.ProfileId == item.ProfileId && removedProfile.Revision == reviewed.Revision &&
                await drafts.GetAsync(item.ProfileId, default) == null && (await drafts.GetActiveAsync(default))?.Id == active.Id,
                "profile receipt and retention");
            Console.WriteLine("PASS profile removal review, audit, stale edit, session, concurrent replay and receipt.");
            replaceClaim = "sid";
            revokeAfter = 3;
            using (var late = await client.PostAsJsonAsync(ProxyApiRoutes.SubscriptionRestore, request))
            {
                Check(late.StatusCode == HttpStatusCode.Forbidden && late.Headers.Location == null &&
                    (await late.Content.ReadAsByteArrayAsync()).Length == 0 &&
                    (await store.ListAsync(default)).Count == 1 && (await drafts.ListAsync(default)).Count == 2 &&
                    (await drafts.GetActiveAsync(default))?.Id == active.Id, "Late restore disclosed or repeated a committed import.");
            }
            Console.WriteLine("PASS post-commit session replacement withheld response and location with one inactive import.");
            await fresh.StopAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories))
            {
                var bytes = await File.ReadAllBytesAsync(file);
                Check(bytes.AsSpan().IndexOf("secret-original"u8) < 0 && bytes.AsSpan().IndexOf("secret-renewed"u8) < 0,
                    "plaintext token in storage or audit");
            }
            Console.WriteLine("PASS subscription recovery: HTTP authorization, independent key and database, origin, no secret replay, inactive profile, conflict rollback.");

            async Task Restore(RestoreProxySubscriptionRequest body, HttpStatusCode expected, string? code = null)
            {
                using var response = await client.PostAsJsonAsync(ProxyApiRoutes.SubscriptionRestore, body);
                Check(response.StatusCode == expected, $"restore {response.StatusCode} expected {expected}");
                var text = await response.Content.ReadAsStringAsync();
                Check(!text.Contains("secret-"), "token in response");
                if (code != null)
                {
                    using var problem = JsonDocument.Parse(text);
                    Check(problem.RootElement.GetProperty("problemCode").GetString() == code, "Wrong audit outcome.");
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }

        async Task<WebApplication> StartAsync(string name)
        {
            var directory = root.CreateSubdirectory(name);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory.FullName });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://{listen ?? IPAddress.Loopback}:0");
            if (deviceReview) builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);
            var user = Guid.NewGuid();
            var users = new InMemoryUserRepository();
            users.Add(new() { Id = user, Username = "fixture", Platform = platform, PlatformIdentity = identity });
            builder.Services.AddSingleton<IUserRepository>(users);
            builder.Configuration["BusinessRecovery:HostId"] = host;
            builder.Configuration[binding + "Username"] = "fixture";
            builder.Configuration[binding + "SubjectId"] = subject.ToString("D");
            builder.Configuration[binding + "KeyFile"] = keyFile;
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>(
                "test", options => options.ClaimsIssuer = user.ToString("D"));
            builder.Services.AddAuthorization(options => options.AddPolicy("ProxyRead", p => p.RequireAuthenticatedUser()
                .RequireAssertion(_ => revokeAfter == 0 || --revokeAfter > 0)));
            builder.Services.AddAuthorization(options => options.AddPolicy("ProxyManage", p => p.RequireRole("manager").RequireAssertion(auth =>
            {
                if (revokeAfter == 0 || --revokeAfter > 0) return true;
                if (replaceClaim is { } claim)
                {
                    var identity = (System.Security.Claims.ClaimsIdentity)auth.User.Identity!;
                    if (identity.FindFirst(claim) is { } old) identity.RemoveClaim(old);
                    identity.AddClaim(new(claim, Guid.NewGuid().ToString("D")));
                    replaceClaim = null;
                    return true;
                }
                if (beforeCommit == null) return false;
                beforeCommit();
                return true;
            })));
            var ids = new HashSet<string> { ServerModules.ProxyId };
            var module = ServerModuleContext.Create(builder.Configuration, builder.Environment, "sqlite");
            builder.Services.AddSingleton(services => new ModuleResidencyCoordinator([new ProxyWorkRuntimeFactory()],
                ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), services, module,
                services.GetRequiredService<ILogger<ModuleResidencyCoordinator>>(), residentWorkModuleIds: ids));
            var db = Path.Combine(directory.FullName, "subscriptions.db");
            await HostGlobalMigrationRunner.MigrateAsync($"Data Source={db}", default);
            builder.Services.AddSingleton(Options.Create(new StorageOptions { DatabasePath = db }));
            builder.Services.AddDataProtection().PersistKeysToFileSystem(directory.CreateSubdirectory("keys"));
            builder.Services.AddSingleton<IProxyPlatformPaths>(new TestProxyPaths(directory.FullName, () =>
                Volatile.Read(ref failAuditOn) > 0 && Interlocked.Decrement(ref failAuditOn) == 0
                    ? Path.Combine(directory.FullName, "subscriptions.db", "blocked")
                    : Path.Combine(directory.FullName, "state")));
            builder.Services.AddSingleton<IProxyProfileRepository, SqliteProxyProfileRepository>();
            builder.Services.AddSingleton<IProxySubscriptionRepository, SqliteProxySubscriptionRepository>();
            builder.Services.AddScoped<IProxyProfileService, ProxyProfileService>();
            builder.Services.AddScoped<IProxySubscriptionService, ProxySubscriptionService>();
            builder.Services.AddSingleton<IProxySubscriptionDownloader, TestFeed>();
            builder.Services.AddScoped<IProxyConfigurationTransactionService>(sp => new ProxyConfigurationTransactionService(
                sp.GetRequiredService<IProxyPlatformPaths>(), new ProxyEngineRegistry([new TransactionTestEngine()]),
                sp.GetRequiredService<IProxyProfileRepository>(), new StaticProxySecretStore(), new MihomoControllerOptions(),
                sp.GetRequiredService<MihomoPublicationStore>()));
            builder.Services.AddScoped<ProxySubscriptionRecovery>();
            builder.Services.AddScoped<ProxyRecordRemoval>();
            builder.Services.AddSingleton<IProxyWorkLeaseSource, TestProxyWorkLeases>();
            builder.Services.AddSingleton<MihomoPublicationStore>();
            builder.Services.AddSingleton<ProxyOperationStore>();
            builder.Services.AddSingleton<ProxyAuditStore>();
            var app = builder.Build();
            if (deviceReview)
            {
                app.Use(async (context, next) =>
                {
                    if (!Equals(context.Connection.RemoteIpAddress, peer) ||
                        context.Request.Headers.Authorization.ToString() != "Bearer review-" + reviewId ||
                        context.Request.Method != "POST" || context.Request.Headers.ContainsKey("X-Test-Role"))
                    {
                        context.Response.StatusCode = 403;
                        return;
                    }
                    context.Response.Headers.Connection = "close";
                    context.Request.Headers["X-Test-Role"] = "manager";
                    if (name == "original") Interlocked.Increment(ref exports);
                    else Interlocked.Increment(ref imports);
                    await next(context);
                });
            }
            app.UseAuthentication();
            var session = Guid.NewGuid().ToString("D");
            var device = Guid.NewGuid().ToString("D");
            var workspace = Guid.NewGuid().ToString("D");
            app.Use(async (context, next) =>
            {
                if (context.User.Identity is System.Security.Claims.ClaimsIdentity { IsAuthenticated: true } identity)
                {
                    identity.AddClaim(new("sid", context.Request.Headers["X-Test-Session"].FirstOrDefault() ?? session));
                    identity.AddClaim(new("device_id", device));
                    identity.AddClaim(new("workspace_id", workspace));
                }
                await next(context);
            });
            app.UseAuthorization();
            if (!deviceReview)
            {
                app.MapSubscriptionRemovalEndpoints();
                app.MapProxyRecordEndpoints();
            }
            app.MapSubscriptionRecoveryEndpoints();
            app.MapProxyProfileRemovalEndpoints();
            await app.StartAsync();
            return app;
        }

        static HttpClient Client(WebApplication app) => new(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Subscription recovery: " + message);
    }
}
