extern alias desktopclient;

using ClientAuth = desktopclient::RelaxKonOS.Client.Services.Auth;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Server.Registry;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Hubs;
using RelaxKonOS.Server.Observability;
using System.Text.Json;

internal static class SettingsSystemVerification
{
    public static async Task RunAsync(string root)
    {
        await SettingsOperationVerification.RunAsync(root);
        await SettingsIdentityVerification.RunAsync(root);
        await HostSettingsWireChecks.RunAsync(root);
        WorkspaceEnvironmentChecks.Run(root);
        await WorkspaceTerminalChecks.RunAsync(root);
        await VerifyHttpAsync(root);
        Verify(new InMemoryRegistryRepository());
        var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite($"Data Source={Path.Combine(root, "settings-concurrency.db")};Pooling=False").Options;
        await using (var db = new RelaxKonOsDbContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            Verify(new SqliteRegistryRepository(db), concurrent: false);
        }
        var factory = new PooledDbContextFactory<RelaxKonOsDbContext>(options);
        var cache = new CachedSqliteRegistryRepository(factory);
        await cache.StartAsync(CancellationToken.None);
        var workspace = Verify(cache);
        var before = new WorkspaceSettingsService(cache).Read(workspace);
        Check(before.PersistedRevision is null, "Cached acceptance must not claim durable persistence before flush.");
        await cache.StopAsync(CancellationToken.None);
        var restarted = new CachedSqliteRegistryRepository(factory);
        await restarted.StartAsync(CancellationToken.None);
        try
        {
            var restored = new WorkspaceSettingsService(restarted).Read(workspace);
            Check(restored.PersistedRevision == restored.Revision, "Restarted SQLite snapshot must report the durable revision.");
            Check(restored.Revision == before.Revision && ModeOf(restored) == ModeOf(before),
                "Preference value and revision must survive cache flush and restart.");
        }
        finally { await restarted.StopAsync(CancellationToken.None); }
        Console.WriteLine("Settings verification passed: stale writes, parallel writers, tenant isolation, corrupt data, SQLite restart.");
    }

    private static async Task VerifyWorkspaceEnvironmentHttpAsync(HttpClient http, Workspace workspace)
    {
        var route = WorkspaceApiRoutes.Environment.Replace("{id}", workspace.Id.ToString("D"));
        using var initial = await http.GetAsync(route);
        Check(initial.IsSuccessStatusCode && initial.Headers.CacheControl?.NoStore == true, "Environment HTTP reads prohibit cache storage.");
        var snapshot = (await initial.Content.ReadFromJsonAsync<RelaxKonOS.Protocol.Settings.WorkspaceEnvironmentSnapshot>(RelaxKonOsJsonOptions.Default))!;
        var update = new RelaxKonOS.Protocol.Settings.WorkspaceEnvironmentUpdate(snapshot.Revision,
            new([new("HTTP_ENV", RelaxKonOS.Protocol.Settings.EnvironmentMutationKind.Set, "value")]), RelaxKonOS.Protocol.Settings.EnvironmentPathMode.Append);
        using var saved = await http.PutAsJsonAsync(route, update, RelaxKonOsJsonOptions.Default);
        Check(saved.IsSuccessStatusCode && saved.Headers.CacheControl?.NoStore == true, "Environment HTTP writes use the typed service and prohibit caches.");
        using var stale = await http.PutAsJsonAsync(route, update, RelaxKonOsJsonOptions.Default);
        Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale environment HTTP writes return conflict.");
        var problem = JsonSerializer.Deserialize<JsonElement>(await stale.Content.ReadAsStringAsync());
        Check(problem.GetProperty("problemCode").GetString() == "settings.revision_conflict", "Environment errors expose stable problem codes.");
        using var missing = await http.PutAsJsonAsync(route, update with { ExpectedRevision = "" }, RelaxKonOsJsonOptions.Default);
        Check((int)missing.StatusCode == 428, "Missing environment revisions are rejected.");
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put })
        {
            using var request = new HttpRequestMessage(method, route);
            if (method == HttpMethod.Put) request.Content = JsonContent.Create(update, options: RelaxKonOsJsonOptions.Default);
            request.Headers.Add("X-Test-Subject", Guid.NewGuid().ToString("D"));
            using var denied = await http.SendAsync(request);
            Check(denied.StatusCode == HttpStatusCode.NotFound && denied.Headers.CacheControl?.NoStore == true, "Foreign Workspace environment cannot be read or written.");
        }
        Console.WriteLine("PASS: Workspace environment HTTP ownership, no-store, typed snapshots, required revisions and conflict problems.");
    }

    internal static Task VerifyQuietHttpAsync(string root) => VerifyHttpAsync(root);

    private static async Task VerifyHttpAsync(string root)
    {
        var owner = Guid.NewGuid();
        var workspace = new Workspace { Id = Guid.NewGuid(), UserId = owner };
        var workspaces = new InMemoryWorkspaceRepository();
        workspaces.Add(workspace);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        int revokeAt = 0;
        var revokedSessions = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>();
        builder.Services.AddAuthorization(options =>
            RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (user, _) =>
                !revokedSessions.ContainsKey(user.FindFirst("sid")?.Value ?? "") &&
                (revokeAt == 0 || Interlocked.Decrement(ref revokeAt) != 0)));
        builder.Services.AddSignalR();
        builder.Services.AddSingleton(new RelaxKonOS.Server.Settings.ServerRuntimeSettingsStore(Path.Combine(root, "runtime-settings.json")));
        builder.Services.AddSingleton<SettingsSubscriptions>();
        builder.Services.AddHostedService<SettingsChangesBroadcastService>();
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            foreach (var converter in RelaxKonOsJsonOptions.Default.Converters)
                options.SerializerOptions.Converters.Add(converter);
        });
        builder.Services.AddSingleton<IWorkspaceRepository>(workspaces);
        builder.Services.AddSingleton<InMemoryRegistryRepository>();
        builder.Services.AddSingleton<IRegistryRepository>(sp => sp.GetRequiredService<InMemoryRegistryRepository>());
        builder.Services.AddSingleton<IAppSettingsRepository, InMemoryAppSettingsRepository>();
        var users = new InMemoryUserRepository();
        users.Add(new User { Id = owner, Username = "settings-owner", PlatformIdentity = "settings-owner" });
        builder.Services.AddSingleton<IUserRepository>(users);
        builder.Services.AddSingleton<RelaxKonOS.Server.Privileged.IHostAccountPrivilegeService>(new TestHostAccountPrivilegeService());
        builder.Services.AddSingleton<RelaxKonOS.Server.HostMode.IServerModeResolver>(new UploadSessionChecks.SystemMode());
        builder.Services.AddSingleton<RelaxKonOS.Server.Privileged.HostElevationSessionState>();
        builder.Services.AddSingleton<RelaxKonOS.Server.Privileged.IHostElevationSessionStore, RelaxKonOS.Server.Privileged.HostElevationSessionStore>();
        builder.Services.AddSingleton<IWorkspaceSettingsService, WorkspaceSettingsService>();
        builder.Services.AddSingleton(new WorkspaceEnvironmentService(root, Microsoft.AspNetCore.DataProtection.DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "workspace-environment-keys")))));
        builder.Services.AddSingleton<WorkspaceWallpaperStore>();
        builder.Services.Configure<StorageOptions>(_ => { });
        var logDirectory = Path.Combine(root, "request-logs");
        builder.Services.AddSingleton(new ObservabilityOptions { LogDirectory = logDirectory, SuccessfulRequestSampleRate = 0 });
        builder.Services.AddSingleton<ICorrelationContextAccessor, CorrelationContextAccessor>();
        builder.Services.AddSingleton<IObservabilitySanitizer, ObservabilitySanitizer>();
        builder.Services.AddSingleton<IRuntimeLogSink, JsonRuntimeLogSink>();
        builder.Services.AddSingleton<IEventLogger, EventLogger>();
        await using var app = builder.Build();
        app.UseMiddleware<RequestObservationMiddleware>();
        // Test-only authenticated principals exercise production authorization/ownership checks.
        // This harness is bound solely to ephemeral loopback, never a remote configuration target.
        app.Use(async (context, next) =>
        {
            var subject = context.Request.Headers["X-Test-Subject"].FirstOrDefault() ?? owner.ToString();
            context.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, subject), new Claim("workspace_id", workspace.Id.ToString()), new Claim("sid", context.Request.Headers["X-Test-Session"].FirstOrDefault() ?? Guid.NewGuid().ToString()),
                new Claim("device_id", Guid.NewGuid().ToString()), new Claim("role", context.Request.Headers.ContainsKey("X-Test-Session") ? "observer" : "controller"), new Claim("jti", "registry-test")
            ], "settings-test"));
            await next(context);
        });
        app.UseAuthorization();
        app.MapWorkspaceEndpoints();
        app.MapRegistryEndpoints();
        app.MapAppSettingsEndpoints();
        app.MapHub<SettingsChangesHub>(RelaxKonOsEndpoints.SettingsChangesHubPath);
        await app.StartAsync();
        var rejectedRequests = new List<(string Correlation, int Status)>();
        var validationFailures = new List<(string Correlation, string Field)>();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http = new HttpClient { BaseAddress = new Uri(address) };
            var grants = app.Services.GetRequiredService<RelaxKonOS.Server.Privileged.IHostElevationSessionStore>();
            var principal = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, owner.ToString()), new Claim("role", "controller"), new Claim("jti", "registry-test")
            ], "settings-test"));
            async Task<bool> ProbeAsync(RegistryElevationQuery query)
            {
                using var result = await http.PostAsJsonAsync(RegistryApiRoutes.CheckElevation, query, RelaxKonOsJsonOptions.Default);
                result.EnsureSuccessStatusCode();
                Check(result.Headers.CacheControl?.NoStore == true, "Elevation observations must not be cached.");
                return await result.Content.ReadFromJsonAsync<bool>();
            }
            var target = Guid.NewGuid();
            var probe = new RegistryElevationQuery(true, [target], false);
            Check(!await ProbeAsync(probe), "Observation must not create a grant.");
            grants.Grant(principal, RelaxKonOS.Protocol.Privileged.HostElevationCapability.RegistryManage, "registry/users", false, "test");
            Check(await ProbeAsync(new(true, [], false)) && !await ProbeAsync(probe), "Listing cannot authorize an owner.");
            grants.Grant(principal, RelaxKonOS.Protocol.Privileged.HostElevationCapability.RegistryManage, $"registry/users/{target:D}", false, "test");
            Check(await ProbeAsync(probe) && !await ProbeAsync(probe with { ServerRuntime = true }), "Server runtime requires separate authorization.");
            grants.Revoke(principal);
            Check(!await ProbeAsync(probe), "Revoked grants must not survive another observation.");
            await VerifyWorkspaceEnvironmentHttpAsync(http, workspace);
            var route = WorkspaceApiRoutes.Preferences.Replace("{id}", workspace.Id.ToString());
            var initial = await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default);
            Check(initial is { Revision: 0, PersistedRevision: null }, "HTTP GET must project defaults without a durable revision.");
            Check(initial!.WallpaperKey == WorkspacePreferencesDto.DefaultWallpaperKey,
                "A workspace without a wallpaper preference must use the bundled photograph.");
            revokeAt = 2;
            using (var late = await http.GetAsync(route))
                Check((int)late.StatusCode == 403 && late.Headers.CacheControl?.NoStore == true, "Late read was returned.");
            revokeAt = 2;
            using (var rejectedWrite = await http.PutAsJsonAsync(route, WithMode(initial!, ThemeKind.Dark), RelaxKonOsJsonOptions.Default))
                Check((int)rejectedWrite.StatusCode == 403 && revokeAt == 0, "Late preference write allowed.");
            var beforeImages = Directory.GetFiles(root, "*.img", SearchOption.AllDirectories);
            using (var upload = new HttpRequestMessage(HttpMethod.Post, WorkspaceApiRoutes.Wallpaper.Replace("{id}", workspace.Id.ToString())))
            {
                upload.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
                upload.Content = new MultipartFormDataContent { { new ByteArrayContent([137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4]), "file", "test.png" } };
                revokeAt = 2;
                using var rejectedWrite = await http.SendAsync(upload);
                Check((int)rejectedWrite.StatusCode == 403 && revokeAt == 0 &&
                    Directory.GetFiles(root, "*.img", SearchOption.AllDirectories).Order().SequenceEqual(beforeImages.Order()),
                    "Revoked wallpaper left an unpublished file.");
            }
            Check((await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!.Revision == 0,
                "Revocation advanced the preference revision.");
            Console.WriteLine("PASS workspace late read and preference write denied, revoked wallpaper removed without advancing revision.");
            using var missing = await http.PutAsJsonAsync(route, initial! with { Revision = null }, RelaxKonOsJsonOptions.Default);
            Check((int)missing.StatusCode == 428, "HTTP PUT without revision must return 428.");
            using var saved = await http.PutAsJsonAsync(route, WithMode(initial!, ThemeKind.Dark), RelaxKonOsJsonOptions.Default);
            Check(saved.IsSuccessStatusCode, "Versioned HTTP preference write failed.");
            var pinBaseline = (await saved.Content.ReadFromJsonAsync<WorkspacePreferencesDto>(RelaxKonOsJsonOptions.Default))!;
            var pinnedIds = new[] { "relaxkonos.tunnels", "relaxkonos.terminal" };
            using var pinResponse = await http.PutAsJsonAsync(route, pinBaseline with
            {
                DesktopDisplay = pinBaseline.DesktopDisplay! with { PinnedAppIds = pinnedIds.ToList() }
            }, RelaxKonOsJsonOptions.Default);
            pinResponse.EnsureSuccessStatusCode();
            var pinSaved = (await pinResponse.Content.ReadFromJsonAsync<WorkspacePreferencesDto>(RelaxKonOsJsonOptions.Default))!;
            Check(pinSaved.DesktopDisplay!.PinnedAppIds.SequenceEqual(pinnedIds), "HTTP PUT must return the submitted taskbar pins in order.");
            var pinReloaded = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
            Check(pinReloaded.Revision == pinSaved.Revision && pinReloaded.DesktopDisplay!.PinnedAppIds.SequenceEqual(pinnedIds),
                "HTTP GET must retain taskbar pins at the saved revision.");
            using var unpinResponse = await http.PutAsJsonAsync(route, pinReloaded with
            {
                DesktopDisplay = pinReloaded.DesktopDisplay! with { PinnedAppIds = [pinnedIds[1]] }
            }, RelaxKonOsJsonOptions.Default);
            unpinResponse.EnsureSuccessStatusCode();
            var unpinReloaded = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
            Check(unpinReloaded.DesktopDisplay!.PinnedAppIds.SequenceEqual(pinnedIds.Skip(1)), "Unpinning must remove only the selected taskbar pin.");
            using var stale = await http.PutAsJsonAsync(route, initial!, RelaxKonOsJsonOptions.Default);
            Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale HTTP PUT must return 409.");
            using var invalid = await http.PutAsJsonAsync(route, initial! with { TimeFormat = "invalid" }, RelaxKonOsJsonOptions.Default);
            var invalidProblem = await invalid.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default);
            Check(invalid.StatusCode == HttpStatusCode.BadRequest && invalidProblem is { Status: 400, Title: "settings.invalid_preferences" },
                "Invalid settings must return a structured 400 problem.");
            var invalidBody = JsonSerializer.Deserialize<JsonElement>(await invalid.Content.ReadAsStringAsync());
            Check(invalidBody.GetProperty("invalidField").GetString() == "timeFormat", "A validation rejection must identify the invalid field.");
            validationFailures.Add((invalid.Headers.GetValues(RequestObservationMiddleware.CorrelationHeader).Single(), "timeFormat"));
            foreach (var rejected in new[] { missing, stale, invalid })
                rejectedRequests.Add((rejected.Headers.GetValues(RequestObservationMiddleware.CorrelationHeader).Single(), (int)rejected.StatusCode));
            using var foreignRequest = new HttpRequestMessage(HttpMethod.Get, route);
            foreignRequest.Headers.Add("X-Test-Subject", Guid.NewGuid().ToString());
            using var foreign = await http.SendAsync(foreignRequest);
            Check(foreign.StatusCode == HttpStatusCode.NotFound, "Cross-user HTTP reads must not reveal preferences.");
            using var foreignWrite = new HttpRequestMessage(HttpMethod.Put, route)
            {
                Content = JsonContent.Create(initial!, options: RelaxKonOsJsonOptions.Default)
            };
            foreignWrite.Headers.Add("X-Test-Subject", Guid.NewGuid().ToString());
            using var denied = await http.SendAsync(foreignWrite);
            Check(denied.StatusCode == HttpStatusCode.NotFound, "Cross-user HTTP writes must be rejected.");

            var value = System.Text.Json.JsonSerializer.SerializeToElement(initial!, RelaxKonOsJsonOptions.Default);
            using var registryStale = await http.PutAsJsonAsync(RegistryApiRoutes.ForUser(RegistryApiRoutes.Values, owner),
                new PutRegistryEntryRequest(RegistryScope.Workspace, WorkspaceConfigurationRegistry.DesktopPath,
                    WorkspaceConfigurationRegistry.DefaultValueName, RegistryValueType.Json, value, initial!.Revision), RelaxKonOsJsonOptions.Default);
            Check(registryStale.StatusCode == HttpStatusCode.Conflict, "The registry editor must not bypass preference revisions.");
            using var deleted = await http.DeleteAsync(RegistryApiRoutes.ForUser(RegistryApiRoutes.Values, owner) + "?scope=Workspace&path=Workspace%5CDesktop&name=%28Default%29");
            Check(deleted.StatusCode == HttpStatusCode.Conflict, "Deleting managed preferences must not reset their revision.");
            foreach (var preset in new[] { "alpine-lake", "ocean-waves", "desert-dunes", "bloom" })
            {
                var current = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
                var key = WorkspacePreferencesDto.BuiltInWallpaperPrefix + preset;
                using var selected = await http.PutAsJsonAsync(route,
                    current with { WallpaperKey = key }, RelaxKonOsJsonOptions.Default);
                selected.EnsureSuccessStatusCode();
                var roundTrip = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
                Check(roundTrip.WallpaperKey == key, "The server must persist built-in wallpaper identifiers without an image blob.");
            }
            var wallpaperRoot = Path.Combine(root, "data", "wallpapers");
            Check(!Directory.Exists(wallpaperRoot) || !Directory.EnumerateFiles(wallpaperRoot, "*", SearchOption.AllDirectories).Any(),
                "Selecting built-in photographs or gradients must not create server image files.");
            foreach (var shellId in new[] { "relaxkonos.windows-like", "relaxkonos.macos-like", "relaxkonos.ubuntu-like" })
            {
                var current = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
                using var wrongMetadata = await http.PutAsJsonAsync(route, current with
                {
                    DesktopExperience = current.DesktopExperience! with { Shell = new ShellSelectionDto(shellId, packageVersion: "1.0.0") }
                }, RelaxKonOsJsonOptions.Default);
                var rejectedBody = await wrongMetadata.Content.ReadFromJsonAsync<JsonElement>();
                Check(wrongMetadata.StatusCode == HttpStatusCode.BadRequest
                    && rejectedBody.GetProperty("invalidField").GetString() == "desktopExperience.shell.packageVersion",
                    "Built-in package metadata must be rejected with the exact invalid field.");
                var correlation = wrongMetadata.Headers.GetValues(RequestObservationMiddleware.CorrelationHeader).Single();
                rejectedRequests.Add((correlation, 400));
                validationFailures.Add((correlation, "desktopExperience.shell.packageVersion"));
                using var selected = await http.PutAsJsonAsync(route, current with
                {
                    DesktopExperience = current.DesktopExperience! with { Shell = new ShellSelectionDto(shellId) }
                }, RelaxKonOsJsonOptions.Default);
                selected.EnsureSuccessStatusCode();
                var restored = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
                Check(restored.DesktopExperience!.Shell is { PackageId: null, PackageVersion: null }
                    && restored.DesktopExperience.Shell.ShellId == shellId, "Built-in layout selection lost its ID-only intent.");
                using var changed = await http.PutAsJsonAsync(route, WithMode(restored, ThemeKind.Dark) with
                {
                    WallpaperKey = "builtin:alpine-lake"
                }, RelaxKonOsJsonOptions.Default);
                changed.EnsureSuccessStatusCode();
            }
            var exportedPalette = new ThemePaletteDto
            {
                FormatVersion = 2, Id = "full-palette", Name = "Full exported palette",
                LightColors = ThemePaletteDefaults.Resolve(AppearancePreferencesDto.Default, dark: false),
                DarkColors = ThemePaletteDefaults.Resolve(AppearancePreferencesDto.Default, dark: true),
            };
            Check(exportedPalette.LightColors.Count == ThemePaletteContract.ColorTokens.Count,
                "The exported palette must include every current color role.");
            Check(ThemePaletteImport.TryNormalize(exportedPalette, [], null, out var importedPalette, out _),
                "A full current palette export cannot be imported.");
            var paletteSnapshot = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
            using var paletteSaved = await http.PutAsJsonAsync(route, paletteSnapshot with
            {
                DesktopExperience = paletteSnapshot.DesktopExperience! with
                {
                    Appearance = new AppearancePreferencesDto { PaletteId = "custom:" + importedPalette!.Id, CustomPalettes = [importedPalette] }
                }
            }, RelaxKonOsJsonOptions.Default);
            Check(paletteSaved.IsSuccessStatusCode, "A full imported palette could not be saved through the preference endpoint.");
            var auth = DispatchProxy.Create<ClientAuth.IAuthSession, DesktopLogin>();
            ((DesktopLogin)auth).Initialize(http.BaseAddress!.AbsoluteUri, owner, workspace.Id);
            await VerifyTerminalSettingsAsync(http, workspace.Id, owner, auth, () => revokeAt = 2);
            await VerifyWindowLayoutsAsync(http, workspace.Id, auth, () => revokeAt = 2);
            await VerifyWallpaperHttpAsync(http, workspace.Id, route, auth);
            await WallpaperPersistenceChecks.RunAsync(root, app.Services.GetRequiredService<WorkspaceWallpaperStore>());
            await SettingsNotificationsVerification.VerifyExplorerResetAsync(http, address, owner, workspace.Id,
                id => revokedSessions.TryAdd(id.ToString(), 0));
            await SettingsNotificationsVerification.RunAsync(address, owner, workspace.Id, async () =>
            {
                var current = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(route, RelaxKonOsJsonOptions.Default))!;
                using var response = await http.PutAsJsonAsync(route, current with { Language = "ja-JP" }, RelaxKonOsJsonOptions.Default);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<WorkspacePreferencesDto>(RelaxKonOsJsonOptions.Default))!.Revision!.Value;
            });
        }
        finally { await app.StopAsync(); }
        // Drain request middleware before reading files: a response body can arrive before its
        // completion event is appended, even though the runtime sink itself is synchronous.
        var entries = Directory.EnumerateFiles(logDirectory, "*.jsonl").SelectMany(File.ReadLines)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        foreach (var (correlation, status) in rejectedRequests)
            Check(entries.Any(entry => entry.GetProperty("correlationId").GetString() == correlation
                && entry.GetProperty("problemCode").GetString() == $"http.{status}"),
                "A rejected preference request was lost when successful request sampling was disabled.");
        foreach (var (correlation, field) in validationFailures)
            Check(entries.Any(entry => entry.GetProperty("correlationId").GetString() == correlation
                && entry.GetProperty("eventName").GetString() == "input.rejected"
                && entry.GetProperty("message").GetString() == $"Workspace preference validation rejected field: {field}."),
                "Validation diagnostics did not record the exact field for the failed request.");
        Console.WriteLine("Settings HTTP verification passed: built-in layout switches followed by color/wallpaper saves, exact validation fields, structured 400/428/409, correlated failure logs at zero sampling, full palette import/save, cross-user denial, registry bypass rejection, built-in wallpapers without image blobs.");
    }

    /// <summary>Colour mode now lives under DesktopExperience; these helpers keep the checks readable.</summary>
    private static ThemeKind ModeOf(WorkspacePreferencesDto preferences) =>
        (preferences.DesktopExperience ?? DesktopExperiencePreferencesDto.Default).Appearance.Mode;

    private static WorkspacePreferencesDto WithMode(WorkspacePreferencesDto preferences, ThemeKind mode)
    {
        var experience = preferences.DesktopExperience ?? DesktopExperiencePreferencesDto.Default;
        return preferences with
        {
            DesktopExperience = experience with { Appearance = experience.Appearance with { Mode = mode } },
        };
    }

    public class DesktopLogin : DispatchProxy
    {
        private readonly DeviceDto _device = new(Guid.NewGuid(), "test", "windows", "1", null);
        private string _url = "";
        private SessionDto _login = null!;
        private WorkspaceDto _workspace = null!;
        private RelaxKonOS.Protocol.Identity.UserDto _user = null!;

        internal void Initialize(string address, Guid user, Guid workspace)
        {
            _url = address;
            var now = DateTimeOffset.UtcNow;
            _user = new(user, "test", HostPlatformKind.Windows, "test", now, null);
            _login = new(Guid.NewGuid(), workspace, _device.Id, now, now, SessionStatus.Active, user, "test", now);
            _workspace = new(workspace, user, "test", WorkspaceState.Running, now, null);
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_State" => ClientAuth.AuthSessionState.Authenticated,
            "get_ServiceId" or "get_EffectiveBaseUrl" => _url,
            "get_CurrentSession" => _login,
            "get_CurrentWorkspace" => _workspace,
            "get_CurrentDevice" => _device,
            "get_CurrentUser" => _user,
            "get_AssignedRole" => DeviceRole.Controller,
            "get_Tokens" => new RelaxKonOS.Protocol.Identity.AuthTokens("test", "refresh", DateTimeOffset.MaxValue, DateTimeOffset.MaxValue),
            _ => throw new NotSupportedException(method?.Name)
        };
    }

    private static async Task VerifyTerminalSettingsAsync(HttpClient http, Guid id, Guid owner, ClientAuth.IAuthSession auth, Action revokeBeforeCommit)
    {
        var changes = new desktopclient::RelaxKonOS.Client.Services.PresentationSettingsChanges();
        var client = new desktopclient::RelaxKonOS.Client.Apps.Terminal.TerminalSettingsClient(http, auth, changes);
        var server = http.BaseAddress!.AbsoluteUri;
        var route = WorkspaceApiRoutes.TerminalSettings.Replace("{id}", id.ToString());
        var initial = await client.GetAsync(server, "test", id);
        Check(initial is { Revision: 0, PersistedRevision: null }, "Terminal default acquired a stored revision.");
        using var missing = await http.PutAsJsonAsync(route, new { value = initial.Value }, RelaxKonOsJsonOptions.Default);
        Check((int)missing.StatusCode == 428, "Terminal write lacked a revision guard.");
        var notifications = 0;
        changes.TerminalSaved += (_, _, _) => notifications++;
        revokeBeforeCommit();
        using (var denied = await http.PutAsJsonAsync(route,
            new WorkspaceSettingsUpdate<TerminalSettingsDto>(initial.Value with { FontSize = 19 }, 0), RelaxKonOsJsonOptions.Default))
            Check(denied.StatusCode == HttpStatusCode.Forbidden && (await client.GetAsync(server, "test", id)).Revision == 0,
                "Terminal accepted an edit after controller transfer.");
        Console.WriteLine("PASS terminal settings denied at commit and retained revision zero.");
        var saved = await client.SaveAsync(server, "test", id, new(initial.Value with { FontSize = 18 }, 0));
        Check(saved.Revision == 1 && saved.Value.FontSize == 18, "Terminal write lost its revision.");
        try
        {
            await client.SaveAsync(server, "test", id, new(initial.Value, 0));
            throw new Exception("Stale terminal save succeeded.");
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Conflict) { }
        Check(notifications == 1 && (await client.GetAsync(server, "test", id)).Value.FontSize == 18,
            "A stale terminal save published a change or damaged the root.");
        using var edited = await http.PutAsJsonAsync(RegistryApiRoutes.ForUser(RegistryApiRoutes.Values, owner),
            new PutRegistryEntryRequest(RegistryScope.Workspace, WorkspaceConfigurationRegistry.TerminalPath,
                "fontSize", RegistryValueType.Number, JsonSerializer.SerializeToElement(21), saved.Revision),
            RelaxKonOsJsonOptions.Default);
        edited.EnsureSuccessStatusCode();
        using var obsolete = await http.PutAsJsonAsync(route, new WorkspaceSettingsUpdate<TerminalSettingsDto>(
            saved.Value with { CursorBlink = false }, saved.Revision), RelaxKonOsJsonOptions.Default);
        var latest = await client.GetAsync(server, "test", id);
        Check(obsolete.StatusCode == HttpStatusCode.Conflict && latest.Revision == 2 && latest.Value.FontSize == 21,
            "Terminal editor bypassed a newer registry field edit.");
        Console.WriteLine("PASS: Terminal appearance revision, registry conflict, stale draft rejection and notification isolation.");
    }

    private static async Task VerifyWindowLayoutsAsync(HttpClient http, Guid id, ClientAuth.IAuthSession auth, Action revokeBeforeCommit)
    {
        var client = new desktopclient::RelaxKonOS.Client.Services.WindowLayout.WindowLayoutClient(http, auth);
        var server = http.BaseAddress!.AbsoluteUri;
        var route = WorkspaceApiRoutes.WindowLayouts.Replace("{id}", id.ToString());
        var initial = await client.GetAsync(server, "test", id);
        Check(initial is { Revision: 0, PersistedRevision: null, Value.Windows.Count: 0 }, "Missing layout did not project.");
        var value = new WorkspaceWindowLayoutDto([new("editor", 800.2, 600.1)]);
        async Task<int> Put(long? revision, WorkspaceWindowLayoutDto data)
        {
            using var result = await http.PutAsJsonAsync(route, new WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto>(data, revision),
                RelaxKonOsJsonOptions.Default);
            return (int)result.StatusCode;
        }
        Check(await Put(null, value) == 428 && await Put(-1, value) == 400 &&
            await Put(0, new([new("bad", -1, 1)])) == 400, "Invalid layout write passed validation.");
        revokeBeforeCommit();
        Check(await Put(initial.Revision, value) == 403 && (await client.GetAsync(server, "test", id)).Revision == 0,
            "Window layouts changed after controller transfer.");
        Console.WriteLine("PASS window layouts denied at commit and retained revision zero.");
        var first = await client.SaveAsync(server, "test", id, new(value, initial.Revision));
        Check(first.Revision == 1 && first.Value.Windows.Single().Width == 800, "Layout was not normalized.");
        Check(await Put(0, new([])) == 409, "Stale layout replaced a current root.");
        var second = await client.GetAsync(server, "test", id);
        Check(second.Revision == 1 && second.Value.Windows.Single().Key == "editor", "Layout conflict lost the first write.");
        var writes = await Task.WhenAll(Put(second.Revision, new([])), Put(second.Revision, value));
        Check(writes.Order().SequenceEqual([200, 409]), "Concurrent layout writes did not serialize.");
        Console.WriteLine("PASS: Window layout default, required revision, normalization and competing writers.");
    }

    private static async Task VerifyWallpaperHttpAsync(HttpClient http, Guid workspaceId, string preferencesRoute, ClientAuth.IAuthSession auth)
    {
        var route = WorkspaceApiRoutes.Wallpaper.Replace("{id}", workspaceId.ToString());
        byte[] bytes = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4];
        async Task<int> Post(string? tag)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, route);
            if (tag is not null) request.Headers.TryAddWithoutValidation("If-Match", tag);
            request.Content = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", "test.png" } };
            using var response = await http.SendAsync(request);
            return (int)response.StatusCode;
        }

        Check(await Post(null) == 428 && await Post("*") == 400 && await Post("W/\"1\"") == 400 &&
            await Post("\"-1\"") == 400, "Wallpaper replacement accepted a missing or invalid precondition.");
        var snapshot = (await http.GetFromJsonAsync<WorkspacePreferencesDto>(preferencesRoute, RelaxKonOsJsonOptions.Default))!;
        var client = new desktopclient::RelaxKonOS.Client.Services.WorkspaceSettings.WorkspaceWallpaperClient(http, auth);
        var server = http.BaseAddress!.AbsoluteUri;
        var saved = await client.UploadAsync(server, "test", workspaceId, snapshot.Revision!.Value, new MemoryStream(bytes), "test.png");
        Check(saved.Revision == snapshot.Revision + 1 && saved.WallpaperKey.StartsWith(WorkspacePreferencesDto.CustomWallpaperPrefix),
            "Wallpaper upload did not return its own revision.");
        Check(await Post($"\"{snapshot.Revision}\"") == 409, "Stale upload replaced a newer wallpaper.");
        var id = saved.WallpaperKey[WorkspacePreferencesDto.CustomWallpaperPrefix.Length..];
        Check((await client.DownloadAsync(server, "test", workspaceId, id)).SequenceEqual(bytes),
            "A conflict damaged the active image.");
    }

    private static Workspace Verify(IRegistryRepository registry, bool concurrent = true)
    {
        var workspace = new Workspace { Id = Guid.NewGuid(), UserId = Guid.NewGuid() };
        var service = new WorkspaceSettingsService(registry);
        var initial = service.Read(workspace);
        Check(initial is { Revision: 0, PersistedRevision: null } && registry.List(workspace.UserId).Count == 0,
            "Reading default preferences created a registry entry.");
        var changed = service.Save(static () => { }, workspace, WithMode(initial, ThemeKind.Dark), "test")!;
        Check(changed.Revision > initial.Revision, "A successful mutation must advance the revision.");
        Check(service.Save(static () => { }, workspace, initial with { Language = "ja-JP" }, "stale") is null,
            "A stale draft must not overwrite another client's theme.");
        Check(ModeOf(service.Read(workspace)) == ThemeKind.Dark, "Conflict handling lost the committed theme.");
        changed = service.Save(static () => { }, workspace, changed with { Language = WorkspacePreferencesDto.LanguageFollowSystem }, "language")!;
        Check(changed.Language == WorkspacePreferencesDto.LanguageFollowSystem,
            "The follow-system language preference was not retained.");
        var other = new Workspace { Id = workspace.Id, UserId = Guid.NewGuid() };
        Check(ModeOf(service.Read(other)) == ThemeKind.Light, "User keys must isolate the same workspace id.");

        if (concurrent)
        {
            var successes = 0;
            Parallel.For(0, 32, _ =>
            {
                if (service.Save(static () => { }, workspace, changed with { Region = "ja-JP" }, "parallel") is not null)
                    Interlocked.Increment(ref successes);
            });
            Check(successes == 1, "Exactly one writer may commit against a shared revision.");
        }
        var corrupt = new Workspace { Id = Guid.NewGuid(), UserId = Guid.NewGuid() };
        WorkspaceConfigurationRegistry.Write(static () => { }, registry, corrupt, WorkspaceConfigurationRegistry.DesktopPath, new { malformed = true }, "test");
        try { service.Read(corrupt); throw new Exception("Corrupt preferences were silently replaced with defaults."); }
        catch (InvalidDataException) { }
        Check(registry.Find(corrupt.UserId, RelaxKonOS.Protocol.Registry.RegistryScope.Workspace, corrupt.Id,
            WorkspaceConfigurationRegistry.DesktopPath, WorkspaceConfigurationRegistry.DefaultValueName)!.ValueJson.Contains("malformed"),
            "Corruption must preserve recovery evidence.");
        return workspace;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
