using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Registry;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Registry;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class RegistryAccessChecks
{
    public static async Task RunAsync(string? desktopRunner = null, string? archive = null)
    {
        var root = Directory.CreateTempSubdirectory("relaxkonos-registry-http-");
        try
        {
            if (desktopRunner is null) await RunAsync(root.FullName, null, null, false);
            await RunAsync(root.FullName, desktopRunner, archive, true);
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task RunAsync(string root, string? desktopRunner, string? archive, bool sqlite)
    {
        var owner = Guid.NewGuid(); var other = Guid.NewGuid(); var third = Guid.NewGuid();
        var device = Guid.NewGuid();
        var users = new InMemoryUserRepository();
        foreach (var id in new[] { owner, other, third }) users.Add(new User { Id = id, Username = id.ToString("N"), PlatformIdentity = id.ToString("D") });
        var workspaces = new InMemoryWorkspaceRepository();
        var ownWorkspace = workspaces.Add(new Workspace { Id = Guid.NewGuid(), UserId = owner });
        var otherWorkspace = workspaces.Add(new Workspace { Id = Guid.NewGuid(), UserId = other });
        var thirdWorkspace = workspaces.Add(new Workspace { Id = Guid.NewGuid(), UserId = third });
        PooledDbContextFactory<RelaxKonOsDbContext>? factory = null;
        if (sqlite)
        {
            if (desktopRunner is not null)
                TestAssert.Assert(Path.GetFileName(archive) == "relaxkonos.registry.roapp", "Supply the official Registry archive.");
            var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                .UseSqlite($"Data Source={Path.Combine(root, "registry.db")};Pooling=False").Options;
            factory = new PooledDbContextFactory<RelaxKonOsDbContext>(options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
        }
        IRegistryRepository registry = factory is null ? new InMemoryRegistryRepository() : new CachedSqliteRegistryRepository(factory);
        var privileges = new TestHostAccountPrivilegeService();
        var store = new HostElevationSessionStore(privileges, new UploadSessionChecks.SystemMode(), new HostElevationSessionState());
        ClaimsPrincipal Principal() => new(new ClaimsIdentity([new Claim("sub", owner.ToString("D")),
            new Claim("role", "controller"), new Claim("jti", "registry-test"), new Claim("amr", "system"), new Claim("device_id", device.ToString("D")), new Claim("workspace_id", ownWorkspace.Id.ToString("D"))], "test"));
        await using var app = CreateHost(registry);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        string Values(string path, Guid? target = null) => RegistryApiRoutes.ForUser(RegistryApiRoutes.Values, target ?? owner) + "?scope=workspace&path=" + Uri.EscapeDataString(path);
        async Task<RegistryEntryDto[]> Read(string path, Guid? target = null) => (await http.GetFromJsonAsync<RegistryEntryDto[]>(Values(path, target), RelaxKonOsJsonOptions.Default))!;
        async Task<HttpResponseMessage> Write(string path, string name, JsonElement value, long revision, Guid? target = null, RegistryValueType type = RegistryValueType.String) =>
            await http.PutAsJsonAsync(Values(path, target), new PutRegistryEntryRequest(RegistryScope.Workspace, path, name, type, value, revision), RelaxKonOsJsonOptions.Default);
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        var changes = 0;
        registry.Changed += _ => Interlocked.Increment(ref changes);
        var cold = registry.List(owner).Count;
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var definition in RegistrySchema.Definitions)
            {
                var fields = definition.Scope == RegistryScope.Device ? await DeviceRead(definition.Path) : await Read(definition.Path);
                Check(fields.All(x => x.Revision == 0 && x.DesiredUpdatedAt is null), "Unexpected stored default.");
            }
        }
        var documentRoute = AppSettingsApiRoutes.Document.Replace("{appId}", "relaxkonos.explorer").Replace("{scope}", "workspace").Replace("{key}", "view");
        using var projected = await http.GetAsync(documentRoute);
        var view = await projected.Content.ReadFromJsonAsync<AppSettingsDocumentDto>(RelaxKonOsJsonOptions.Default);
        Check(view is { Revision: 0, UpdatedAt: null } && projected.Headers.ETag?.Tag == "\"0\"",
            "Explorer did not expose a conditional default document.");
        async Task<string[]> Children(string scope, string path)
        {
            var route = RegistryApiRoutes.ForUser(RegistryApiRoutes.Keys, owner) + "?scope=" + scope + "&path=" + Uri.EscapeDataString(path);
            return (await http.GetFromJsonAsync<RegistryKeyDto[]>(route, RelaxKonOsJsonOptions.Default))!.Select(x => x.Path).ToArray();
        }
        Check((await Children("workspace", "Workspace")).Distinct().Count() == 5 &&
            (await Children("device", "Device")).SequenceEqual(["Device\\Client"]) &&
            (await Children("device", "Device\\Client")).Distinct().Count() == 3,
            "Schema keys were missing or duplicated in an empty registry.");
        Check((await Read("Workspace\\Unknown")).Length == 0, "Unknown keys acquired synthetic values.");
        var initial = await Read(WorkspaceConfigurationRegistry.DesktopPath);
        var first = registry.List(owner).Count;
        await Read(WorkspaceConfigurationRegistry.DesktopPath);
        var repeat = registry.List(owner).Count;
        await DeviceRead(ClientPresentationPaths.Registry);
        var deviceFirst = registry.List(owner).Count;
        await DeviceRead(ClientPresentationPaths.Registry);
        Console.WriteLine($"Registry sqlite={sqlite} cold={cold} workspace={first}/{repeat} device={deviceFirst}/{registry.List(owner).Count}");
        Check(changes == 0 && cold == 0 && first == 0 && repeat == 0 && deviceFirst == 0 && registry.List(owner).Count == 0,
            "Reading default settings initialized persisted roots.");
        Check(initial.All(field => field is { Revision: 0, AppliedRevision: null, Source: RegistryValueSource.Default,
            DesiredUpdatedAt: null, AppliedAt: null }), "Projected fields reported a stored revision or timestamp.");
        var time = initial.Single(entry => entry.Name == "timeFormat");
        Check(initial.Any(entry => entry.Name == "language") && !initial.Any(entry => entry.Name == "desktopExperience" || entry.Name == "(Default)"), "Desktop settings were not exposed as editable fields.");
        var writes = await Task.WhenAll(
            Write(time.Path, time.Name, JsonSerializer.SerializeToElement("12h"), time.Revision),
            Write(time.Path, "language", JsonSerializer.SerializeToElement("ja-JP"), time.Revision));
        using var firstWrite = writes[0];
        using var secondWrite = writes[1];
        Check(writes.Count(x => x.StatusCode == HttpStatusCode.OK) == 1 &&
            writes.Count(x => x.StatusCode == HttpStatusCode.Conflict) == 1 &&
            registry.List(owner).Single().Revision == 1, "Concurrent first edits must commit exactly one root.");
        Check((await Read(time.Path)).All(field => field is { Revision: 1, Source: RegistryValueSource.Stored, DesiredUpdatedAt: not null }),
            "Committed fields lost their shared revision or audit time.");
        using (var deniedRead = await http.GetAsync(Values(time.Path, other))) Check(deniedRead.StatusCode == HttpStatusCode.Forbidden, "Cross-user read bypassed elevation.");
        using (var deniedWrite = await Write(time.Path, time.Name, JsonSerializer.SerializeToElement("12h"), 1, other)) Check(deniedWrite.StatusCode == HttpStatusCode.Forbidden, "Cross-user write bypassed elevation.");
        Check(registry.List(other).Count == 0, "Rejected cross-user write had side effects.");
        store.Grant(Principal(), HostElevationCapability.RegistryManage, "registry/users/" + other.ToString("D"), false, "test-admin-password");
        var elevated = (await Read(time.Path, other)).Single(entry => entry.Name == "timeFormat");
        using (var allowed = await Write(time.Path, time.Name, JsonSerializer.SerializeToElement("12h"), elevated.Revision, other)) Check(allowed.IsSuccessStatusCode, "Target-specific elevation did not allow the write.");
        Check(registry.Find(other, RegistryScope.Workspace, otherWorkspace.Id, time.Path, "(Default)")!.DesiredUpdatedBy == owner.ToString("D"), "Audit recorded the target user instead of the actor.");
        using (var thirdRead = await http.GetAsync(Values(time.Path, third))) Check(thirdRead.StatusCode == HttpStatusCode.Forbidden, "One user's grant authorized another user.");
        using (var stale = await Write(time.Path, time.Name, JsonSerializer.SerializeToElement("24h"), elevated.Revision, other)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Field writes did not use the canonical document revision.");
        var revision = (await Read(time.Path, other)).Single(entry => entry.Name == "timeFormat").Revision;
        using (var invalid = await Write(time.Path, time.Name, JsonSerializer.SerializeToElement("invalid"), revision, other)) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Field writes bypassed preferences validation.");
        var nested = await Read(time.Path + "\\desktopDisplay", other);
        Check(nested.Any(entry => entry.Name == "showWindowShadows"), "Nested desktop options are unreachable.");
        using (var malformed = await http.GetAsync(RegistryApiRoutes.Values.Replace("{userId:guid}", "invalid") + "?scope=workspace&path=Workspace")) Check(malformed.StatusCode == HttpStatusCode.NotFound, "Invalid owner silently selected the caller.");
        async Task<HttpResponseMessage> RenameValue(string path, string name, string newName, long revision, Guid? target = null) =>
            await http.PostAsJsonAsync(RegistryApiRoutes.ForUser(RegistryApiRoutes.RenameValue, target ?? owner),
                new RenameRegistryEntryRequest(RegistryScope.Workspace, path, name, newName, revision), RelaxKonOsJsonOptions.Default);
        using (var created = await Write("Workspace\\Custom", "Alpha", JsonSerializer.SerializeToElement("one"), 0))
            Check(created.IsSuccessStatusCode, "A custom workspace value could not be created.");
        var custom = (await Read("Workspace\\Custom")).Single(x => x.Name == "Alpha");
        Check(custom.Schema is { CanRename: true, CanDelete: true }, "A custom value must be renameable and deletable.");
        using (var renamed = await RenameValue("Workspace\\Custom", "Alpha", "Beta", custom.Revision))
            Check(renamed.IsSuccessStatusCode, "A custom value could not be renamed.");
        var renamedValue = (await Read("Workspace\\Custom")).Single();
        Check(renamedValue.Name == "Beta" && renamedValue.Revision == custom.Revision + 1 && renamedValue.DesiredValue.GetString() == "one",
            "Rename must move the value in place without touching its content.");
        using (var managed = await RenameValue(time.Path, time.Name, "renamed", time.Revision))
            Check(managed.StatusCode == HttpStatusCode.Conflict, "A managed field name must not be renameable.");
        using (var carrier = await RenameValue(WorkspaceConfigurationRegistry.DesktopPath, "(Default)", "document", renamedValue.Revision))
            Check(carrier.StatusCode == HttpStatusCode.BadRequest || carrier.StatusCode == HttpStatusCode.Conflict, "The internal document carrier must not be renameable.");
        using (var stale = await RenameValue("Workspace\\Custom", "Beta", "Gamma", custom.Revision))
            Check(stale.StatusCode == HttpStatusCode.Conflict, "Rename did not honour the expected revision.");
        using (var second = await Write("Workspace\\Custom", "Gamma", JsonSerializer.SerializeToElement("two"), 0))
            Check(second.IsSuccessStatusCode, "A second custom value could not be created.");
        using (var collision = await RenameValue("Workspace\\Custom", "Beta", "Gamma", renamedValue.Revision))
            Check(collision.StatusCode == HttpStatusCode.Conflict, "Rename onto an existing name must conflict.");
        using (var cross = await RenameValue("Workspace\\Custom", "Beta", "Delta", renamedValue.Revision, third))
            Check(cross.StatusCode == HttpStatusCode.Forbidden, "Cross-user rename bypassed elevation.");
        privileges.Level = HostAccountPrivilege.HostAdministrator;
        var automatic = (await Read(time.Path, third)).Single(entry => entry.Name == "language");
        using (var adminWrite = await Write(automatic.Path, automatic.Name, JsonSerializer.SerializeToElement("en-US"), automatic.Revision, third)) Check(adminWrite.IsSuccessStatusCode, "Administrator was not automatically authorized.");
        Check((await http.GetFromJsonAsync<RegistryUserDto[]>(RegistryApiRoutes.Users, RelaxKonOsJsonOptions.Default))!.Length == 3, "Privileged user hive discovery failed.");
        var explorer = (await Read(WorkspaceConfigurationRegistry.ExplorerPath)).Single(entry => entry.Name == "FileListCacheEnabled");
        using (var saved = await Write(explorer.Path, explorer.Name, JsonSerializer.SerializeToElement(true), explorer.Revision, type: RegistryValueType.Boolean)) Check(saved.IsSuccessStatusCode, "Explorer cache option was not registry-editable.");
        var document = (await http.GetFromJsonAsync<AppSettingsDocumentDto>(documentRoute, RelaxKonOsJsonOptions.Default))!;
        Check(document.SchemaVersion == 3 && document.Value.GetProperty("FileListCacheEnabled").GetBoolean(), "Explorer settings API did not read the same canonical registry value.");
        var context = (await http.GetFromJsonAsync<RegistryContextDto>(RegistryApiRoutes.Context, RelaxKonOsJsonOptions.Default))!;
        Check(context.DeviceId == device, "Registry context must expose the authenticated client's device.");
        string DeviceValues(string path, Guid? user = null) => RegistryApiRoutes.ForUser(RegistryApiRoutes.Values, user ?? owner) + "?scope=device&path=" + Uri.EscapeDataString(path);
        async Task<RegistryEntryDto[]> DeviceRead(string path) => (await http.GetFromJsonAsync<RegistryEntryDto[]>(DeviceValues(path), RelaxKonOsJsonOptions.Default))!;
        var appearance = await DeviceRead(ClientPresentationPaths.Registry);
        var thickness = appearance.Single(field => field.Name == "scrollbarThickness");
        Check(appearance.Length == 5 && thickness.DesiredValue.GetInt32() == 6 && thickness.Address.ScopeId == device
            && thickness.Schema.Editor == RegistryEditorKind.Integer && thickness.Schema.Minimum == 4 && thickness.Schema.Maximum == 12
            && thickness.Schema.DefaultValue!.Value.GetInt32() == 6 && !thickness.Schema.CanDelete && !thickness.Schema.CanRename,
            "Device appearance defaults, bounds or managed permissions are incorrect.");
        async Task<HttpResponseMessage> DeviceWrite(int value, long revision) => await http.PutAsJsonAsync(DeviceValues(thickness.Path),
            new PutRegistryEntryRequest(RegistryScope.Device, thickness.Path, thickness.Name, RegistryValueType.Number, JsonSerializer.SerializeToElement(value), revision), RelaxKonOsJsonOptions.Default);
        using (var invalid = await DeviceWrite(3, thickness.Revision)) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Device appearance must reject out-of-range values.");
        using (var saved = await DeviceWrite(9, thickness.Revision)) Check(saved.IsSuccessStatusCode, "Device appearance field must be editable.");
        using (var stale = await DeviceWrite(7, thickness.Revision)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Device appearance writes require a current revision.");
        var savedAppearance = await DeviceRead(thickness.Path);
        Check(savedAppearance.Single(field => field.Name == "iconSize").DesiredValue.GetInt32() == 16, "Device writes must preserve sibling fields.");
        var firstDevice = device;
        device = Guid.NewGuid();
        Check((await DeviceRead(thickness.Path)).Single(field => field.Name == thickness.Name).DesiredValue.GetInt32() == 6,
            "Another client device inherited geometry settings.");
        device = firstDevice;
        Check((await DeviceRead(thickness.Path)).Single(field => field.Name == thickness.Name).DesiredValue.GetInt32() == 9,
            "Device switching lost the original settings.");
        using (var cross = await http.GetAsync(DeviceValues(thickness.Path, other))) Check(cross.StatusCode == HttpStatusCode.BadRequest, "Administrator authorization must not map another user's device to the caller's device.");
        var padding = await DeviceRead(ClientPresentationPaths.Terminal);
        Check(padding.Single(field => field.Name == "paddingTop").DesiredValue.GetInt32() == 8, "Terminal device padding defaults are missing.");
        var terminalFields = await Read(WorkspaceConfigurationRegistry.TerminalPath);
        Check(terminalFields.Any(field => field.Name == "scrollbackLines" && field.Schema.Maximum == 100000)
            && terminalFields.Single(field => field.Name == "cursorStyle").Schema.Choices.Count == 3,
            "Workspace terminal rendering preferences are missing.");
        var cursor = terminalFields.Single(field => field.Name == "cursorStyle");
        using (var saved = await Write(cursor.Path, cursor.Name, JsonSerializer.SerializeToElement("bar"), cursor.Revision)) Check(saved.IsSuccessStatusCode, "Cursor style must be registry-editable.");
        var scrollback = (await Read(cursor.Path)).Single(field => field.Name == "scrollbackLines");
        using (var saved = await Write(scrollback.Path, scrollback.Name, JsonSerializer.SerializeToElement(0), scrollback.Revision, type: RegistryValueType.Number)) Check(saved.IsSuccessStatusCode, "Zero scrollback is a valid preference.");
        using (var invalid = await Write(scrollback.Path, scrollback.Name, JsonSerializer.SerializeToElement(1.5), scrollback.Revision, type: RegistryValueType.Number)) Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Scrollback must be an integer.");
        var damaged = registry.Upsert(new RegistryEntry
        {
            UserId = third, Scope = RegistryScope.Workspace, ScopeId = thirdWorkspace.Id,
            Path = explorer.Path, Name = "(Default)", ValueType = RegistryValueType.Json, ValueJson = "{",
            DesiredUpdatedAt = DateTimeOffset.UtcNow, DesiredUpdatedBy = "test",
        });
        using var invalidRead = await http.GetAsync(Values(explorer.Path, third));
        using var invalidEdit = await Write(explorer.Path, explorer.Name, JsonSerializer.SerializeToElement(false),
            damaged.Revision, third, RegistryValueType.Boolean);
        Check(invalidRead.StatusCode == HttpStatusCode.Conflict && invalidEdit.StatusCode == HttpStatusCode.Conflict &&
            registry.Find(third, damaged.Scope, thirdWorkspace.Id, damaged.Path, damaged.Name)!.ValueJson == "{",
            "Damaged roots must not become defaults or be overwritten.");
        await app.StopAsync();
        if (factory is not null && desktopRunner is not null && archive is not null)
        {
            privileges.Level = HostAccountPrivilege.StandardUser;
            await using var restarted = CreateHost(new CachedSqliteRegistryRepository(factory));
            await restarted.StartAsync();
            await EventAlertChecks.RunDesktopPackageAsync(desktopRunner, archive, "RK_TEST_REGISTRY_PORT", new Uri(restarted.Urls.Single()).Port,
                new("RK_TEST_REGISTRY_USER", owner.ToString("D")));
            await restarted.StopAsync();
            await using var verified = CreateHost(new CachedSqliteRegistryRepository(factory));
            await verified.StartAsync();
            using var afterDesktop = new HttpClient { BaseAddress = new Uri(verified.Urls.Single()) };
            var persisted = await afterDesktop.GetFromJsonAsync<RegistryEntryDto[]>(Values(time.Path), RelaxKonOsJsonOptions.Default);
            Check(persisted?.Single(entry => entry.Name == "timeFormat").DesiredValue.GetString() == "24h",
                "The packaged Registry's reset did not survive reopening SQLite.");
            await verified.StopAsync();
            Console.WriteLine("PASS: the packaged Registry's default-value write survived reopening SQLite.");
        }
        Console.WriteLine("PASS: registry fields, nested options, canonical Explorer settings, cross-user elevation, administrator authorization, audit, revision conflicts and custom-value rename.");

        WebApplication CreateHost(IRegistryRepository repository)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton(new RelaxKonOS.Server.Settings.ServerRuntimeSettingsStore(Path.Combine(root, "settings.json")));
            builder.Services.AddAuthorization(options =>
                RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
            builder.Services.AddSingleton<IUserRepository>(users);
            builder.Services.AddSingleton<IWorkspaceRepository>(workspaces);
            builder.Services.AddSingleton(repository);
            if (repository is CachedSqliteRegistryRepository cache) builder.Services.AddHostedService(_ => cache);
            builder.Services.AddSingleton<IHostElevationSessionStore>(store);
            builder.Services.AddSingleton<IAppSettingsRepository, InMemoryAppSettingsRepository>();
            builder.Services.ConfigureHttpJsonOptions(options => { foreach (var converter in RelaxKonOsJsonOptions.Default.Converters) options.SerializerOptions.Converters.Add(converter); });
            var host = builder.Build();
            host.Use((request, next) => { request.User = Principal(); return next(request); });
            host.UseAuthorization();
            host.MapRegistryEndpoints();
            host.MapAppSettingsEndpoints();
            return host;
        }
    }
}
