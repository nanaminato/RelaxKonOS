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
    internal static async Task RunAsync()
    {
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
        const string binding = "BusinessRecovery:Subjects:Linux:10001:";
        const string source = "https://feed.example.test/private?token=secret-original";
        const string renewed = "https://feed.example.test/new?token=secret-renewed";
        try
        {
            await File.WriteAllBytesAsync(keyFile, key);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            ProxySubscriptionBackup backup;
            ProxySubscriptionDto before;
            await using (var original = await StartAsync("original"))
            {
                var profiles = original.Services.GetRequiredService<IProxyProfileRepository>();
                var subscriptions = original.Services.GetRequiredService<IProxySubscriptionRepository>();
                var profile = await profiles.UpsertAsync(null, "Draft", MihomoEngine.Id, null, default);
                before = await subscriptions.CreateAsync("Feed", profile.Id, source, ProxySubscriptionDownloadRoute.SystemProxy, default);
                using var http = Client(original);
                var export = ProxyApiRoutes.Subscriptions + $"/{before.Id:D}/backup";
                using (var denied = await http.PostAsync(export, null))
                    Check(denied.StatusCode == HttpStatusCode.Unauthorized, "anonymous export");
                http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
                using (var forbidden = await http.PostAsync(export, null))
                    Check(forbidden.StatusCode == HttpStatusCode.Forbidden, "reader export");
                http.DefaultRequestHeaders.Remove("X-Test-Role");
                http.DefaultRequestHeaders.Add("X-Test-Role", "manager");
                using var result = await http.PostAsync(export, null);
                Check(result.StatusCode == HttpStatusCode.OK && result.Headers.CacheControl?.NoStore == true, "export");
                backup = (await result.Content.ReadFromJsonAsync<ProxySubscriptionBackup>())!;
                var clear = EncryptedBusinessStateVault.Restore<JsonDocument>(
                    EncryptedBusinessStateVault.Decode(backup.Data), "mihomo.subscription", host, subject, 0, key);
                using var document = clear.Value;
                Check(document is not null && !document.RootElement.GetRawText().Contains("secret-original")
                    && !document.RootElement.GetRawText().Contains("/private"), "backup includes URL");
                await original.StopAsync();
            }

            await using var fresh = await StartAsync("fresh");
            using var client = Client(fresh);
            var store = fresh.Services.GetRequiredService<IProxySubscriptionRepository>();
            var drafts = fresh.Services.GetRequiredService<IProxyProfileRepository>();
            var active = await drafts.UpsertAsync(null, "Active", MihomoEngine.Id, null, default);
            await drafts.SetActiveAsync(active.Id, default);
            var request = new RestoreProxySubscriptionRequest(backup.Data, renewed, true);
            await Restore(request, HttpStatusCode.Unauthorized);
            client.DefaultRequestHeaders.Add("X-Test-Role", "manager");
            await Restore(request with { Confirmed = false }, HttpStatusCode.BadRequest);
            foreach (var url in new[] { "", source.Replace("https:", "http:"), "https://localhost/test", "https://other.example.test",
                "https://feed.example.test:444", "https://user@feed.example.test/", "https://feed.example.test/#token" })
                await Restore(request with { SourceUrl = url }, HttpStatusCode.BadRequest);
            byte[] damaged = [.. backup.Data];
            damaged[^7] ^= 1;
            await Restore(request with { Data = damaged }, HttpStatusCode.BadRequest);
            fresh.Configuration[binding + "SubjectId"] = Guid.NewGuid().ToString("D");
            await Restore(request, HttpStatusCode.BadRequest);
            fresh.Configuration[binding + "SubjectId"] = subject.ToString("D");
            fresh.Configuration[binding + "KeyFile"] = keyFile + ".absent";
            await Restore(request, HttpStatusCode.Conflict);
            fresh.Configuration[binding + "KeyFile"] = keyFile;
            Check((await store.ListAsync(default)).Count == 0 && (await drafts.ListAsync(default)).Count == 1, "rejected import left data");
            await Restore(request, HttpStatusCode.Created);
            var item = (await store.ListAsync(default)).Single();
            Check(item is { IsActive: false, LastUpdatedAt: null, Name: "Feed" } && item.Id != before.Id
                && item.ProfileId != before.ProfileId && (await drafts.GetAsync(item.ProfileId, default))?.Name == "Draft"
                && await store.GetAsync(item.Id, default) is { Url: renewed, DownloadRoute: ProxySubscriptionDownloadRoute.SystemProxy },
                "inactive record or renewed credential");
            await drafts.UpsertAsync(item.ProfileId, "Renamed", MihomoEngine.Id, 1, default);
            await Restore(request, HttpStatusCode.Conflict);
            Check((await drafts.ListAsync(default)).Count == 2 && (await drafts.GetActiveAsync(default))?.Id == active.Id
                && (await store.ListAsync(default)).Count == 1, "partial insert or active switch");
            await fresh.StopAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories))
            {
                var bytes = await File.ReadAllBytesAsync(file);
                Check(bytes.AsSpan().IndexOf("secret-original"u8) < 0 && bytes.AsSpan().IndexOf("secret-renewed"u8) < 0,
                    "plaintext token in storage or audit");
            }
            Console.WriteLine("PASS subscription recovery: HTTP authorization, independent key and database, origin, no secret replay, inactive profile, conflict rollback.");

            async Task Restore(RestoreProxySubscriptionRequest body, HttpStatusCode expected)
            {
                using var response = await client.PostAsJsonAsync(ProxyApiRoutes.SubscriptionRestore, body);
                Check(response.StatusCode == expected, $"restore {response.StatusCode} expected {expected}");
                Check(!(await response.Content.ReadAsStringAsync()).Contains("secret-"), "token in response");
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
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var user = Guid.NewGuid();
            var users = new InMemoryUserRepository();
            users.Add(new() { Id = user, Username = "fixture", Platform = RelaxKonOS.Protocol.Common.HostPlatformKind.Linux,
                PlatformIdentity = "10001" });
            builder.Services.AddSingleton<IUserRepository>(users);
            builder.Configuration["BusinessRecovery:HostId"] = host;
            builder.Configuration[binding + "Username"] = "fixture";
            builder.Configuration[binding + "SubjectId"] = subject.ToString("D");
            builder.Configuration[binding + "KeyFile"] = keyFile;
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>(
                "test", options => options.ClaimsIssuer = user.ToString("D"));
            builder.Services.AddAuthorization(options => options.AddPolicy("ProxyManage", p => p.RequireRole("manager")));
            var ids = new HashSet<string> { ServerModules.ProxyId };
            var module = ServerModuleContext.Create(builder.Configuration, builder.Environment, "sqlite");
            builder.Services.AddSingleton(services => new ModuleResidencyCoordinator([new ProxyWorkRuntimeFactory()],
                ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), services, module,
                services.GetRequiredService<ILogger<ModuleResidencyCoordinator>>(), residentWorkModuleIds: ids));
            var db = Path.Combine(directory.FullName, "subscriptions.db");
            await HostGlobalMigrationRunner.MigrateAsync($"Data Source={db}", default);
            builder.Services.AddSingleton(Options.Create(new StorageOptions { DatabasePath = db }));
            builder.Services.AddDataProtection().PersistKeysToFileSystem(directory.CreateSubdirectory("keys"));
            builder.Services.AddSingleton<IProxyPlatformPaths>(new TestProxyPaths(directory.FullName));
            builder.Services.AddSingleton<IProxyProfileRepository, SqliteProxyProfileRepository>();
            builder.Services.AddSingleton<IProxySubscriptionRepository, SqliteProxySubscriptionRepository>();
            builder.Services.AddScoped<ProxySubscriptionRecovery>();
            builder.Services.AddSingleton<ProxyAuditStore>();
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapSubscriptionRecoveryEndpoints();
            await app.StartAsync();
            return app;
        }

        static HttpClient Client(WebApplication app) => new(new HttpClientHandler { UseProxy = false })
        {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Subscription recovery: " + message);
        }
    }
}
