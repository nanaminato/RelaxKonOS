using System.Security.Claims;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.WebsitePublishing;
using RelaxKonOS.Server.WebsitePublishing;
using RelaxKonOS.ServerModule.WebServer.Contracts;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;

internal sealed class NginxManagementChecks : IUserExecutionContextResolver
{
    private static readonly Guid Account = Guid.Parse("6008cc45-5d60-48b0-a03c-02b338b7fe47");
    private static readonly Guid Workspace = Guid.Parse("74171fde-90bd-4241-8753-ed3379175604");
    internal static string Owner => ObservationRequestAccess.Owner(new(Environment.MachineName, Account, Workspace,
        Guid.Empty, null, null, ObservationPolicy.WebServers, null));
    private readonly InMemoryUserRepository users = new();
    private readonly InMemorySessionRepository sessions = new();

    public UserExecutionContext Resolve(ClaimsPrincipal principal) => throw new InvalidOperationException();

    internal ClaimsPrincipal Register(IServiceCollection services)
    {
        services.AddSingleton<IUserRepository>(users);
        services.AddSingleton<ISessionRepository>(sessions);
        services.AddSingleton<IUserExecutionContextResolver>(this);
        services.AddSingleton<SessionValidityService>();
        services.AddScoped<ObservationScopeFactory>();
        users.Add(new() { Id = Account, SecurityVersion = 1 });
        return Login(Account, Workspace);
    }

    internal async Task RunAsync(string root)
    {
        var environment = new TestHostEnvironment(root);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
        using var store = new WebServerOperationStore(environment, new HostOperationJournal(environment, configuration),
            NullLogger<WebServerOperationStore>.Instance, new TestResidentBackgroundLeases());
        await store.StartAsync(default);
        var receipt = await store.StartAsync("private-key", "nginx", "reload", new(Owner, static () => Task.FromResult(true)),
            _ => Task.FromResult(WebServerOperationResult.Success), default);
        var keys = new EphemeralDataProtectionProvider();
        var publications = new WebsitePublicationStore(environment, keys);
        var request = new PublishWebsiteRequest(Guid.NewGuid(), "nginx", "private.example", Guid.NewGuid(), Confirmed: true);
        var published = publications.Start(request, Owner, "publish", () => { }, out _);
        publications.Update(published.OperationId, operation => operation with { SiteId = "private-site" });
        var ledger = Path.Combine(root, "data", "website-publications.json");
        var original = File.ReadAllBytes(ledger);
        var text = Encoding.UTF8.GetString(original);
        TestAssert.Assert(!text.Contains(request.Domain) && !text.Contains("private-site")
            && !text.Contains(published.OperationId.ToString()), "Publication ledger exposed business data.");
        void RejectLedger(IDataProtectionProvider provider)
        {
            var before = File.ReadAllBytes(ledger);
            var unreadable = new WebsitePublicationStore(environment, provider);
            try { unreadable.Pending(); throw new InvalidOperationException("Unreadable ledger looked empty."); }
            catch (WebsitePublicationException error) when (error.StatusCode == 503) { }
            try
            {
                unreadable.Start(request, Owner, "changed", () => { }, out _);
                throw new InvalidOperationException("Unreadable ledger was overwritten.");
            }
            catch (WebsitePublicationException error) when (error.StatusCode == 503) { }
            TestAssert.Assert(File.ReadAllBytes(ledger).SequenceEqual(before), "Ledger changed on failed recovery.");
        }
        var guard = new RelaxKonOS.Server.Startup.Modules.WebServerModule();
        var guardBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        guardBuilder.Logging.ClearProviders();
        guardBuilder.Services.AddSingleton<IDataProtectionProvider>(keys);
        await using var disabled = guardBuilder.Build();
        var moduleContext = RelaxKonOS.Server.Startup.ServerModuleContext.Create(configuration, disabled.Environment, "memory");
        var pending = await guard.InspectOrphanedWorkAsync(disabled.Services, moduleContext, default);
        TestAssert.Assert(pending.Any(item => item.Description.Contains(published.OperationId.ToString()))
            && pending.All(item => !item.Description.Contains(request.Domain))
            && File.ReadAllBytes(ledger).SequenceEqual(original), "Deactivation guard leaked a domain or lost pending work.");
        RejectLedger(new EphemeralDataProtectionProvider());
        File.WriteAllText(ledger, "[]");
        RejectLedger(keys);
        using var envelope = JsonDocument.Parse(original);
        var ciphertext = envelope.RootElement.GetProperty("ciphertext").GetBytesFromBase64();
        ciphertext[^1] ^= 1;
        File.WriteAllBytes(ledger, JsonSerializer.SerializeToUtf8Bytes(new { ciphertext }));
        RejectLedger(keys);
        var blocked = await guard.InspectOrphanedWorkAsync(disabled.Services, moduleContext, default);
        TestAssert.Assert(blocked.Single().Description.Contains("ledger cannot be read"),
            "Unreadable publication ledger must block disabling WebServer.");
        Console.WriteLine("PASS disabled WebServer inspection retains encrypted pending work, redacts domain and blocks damaged ledger");
        File.WriteAllBytes(ledger, original);
        var stale = publications;
        publications = new WebsitePublicationStore(environment, keys);
        TestAssert.Assert(publications.Pending().Single().OperationId == published.OperationId
            && File.ReadAllBytes(ledger).SequenceEqual(original), "Read-only inspection failed to retain pending publication.");
        using var coordinator = WebsitePublicationTestScopes.Create(publications, null!, null!, null!, null!, null!, null!,
            new TestApplicationLifetime(), NullLogger<WebsitePublicationCoordinator>.Instance, new TestResidentBackgroundLeases());
        await coordinator.StartAsync(default);
        var recovered = File.ReadAllBytes(ledger);
        try { stale.InterruptActive(); throw new InvalidOperationException("Stale ledger overwrite accepted."); }
        catch (WebsitePublicationException error) when (error.StatusCode == 503) { }
        TestAssert.Assert(File.ReadAllBytes(ledger).SequenceEqual(recovered) && !original.SequenceEqual(recovered),
            "Stale writer replaced recovery state.");
        Console.WriteLine("PASS protected publication ledger, pending inspection, wrong key, corruption, plaintext and stale writer rejection");
        try
        {
            await coordinator.StartAsync(request, new(Owner, static () => Task.FromResult(false)), "publish");
            throw new InvalidOperationException("Revoked admission returned a publication receipt.");
        }
        catch (WebsitePublicationException error) when (error.StatusCode == 403) { }
        TestAssert.Assert(publications.HistoryForSite("private-site", 10, Owner).Single().OperationId == published.OperationId
            && publications.HistoryForSite("private-site", 10, "other").Count == 0, "Site timeline leaked publication history.");
        var provider = new FakeWebServerProvider();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var principal = Register(builder.Services);
        var member = true;
        var controls = true;
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthorization(options =>
            RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options,
                (_, control) => member && (!control || controls)));
        builder.Services.AddSingleton<RelaxKonOS.Server.HostMode.IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(coordinator);
        builder.Services.AddSingleton<IWebServerManager>(new WebServerManager([provider]));
        builder.Services.AddSingleton<NginxWebServerManager>(_ => throw new InvalidOperationException());
        builder.Services.AddSingleton<WebServerMetadataRepository>(_ => throw new InvalidOperationException());
        builder.Services.AddSingleton<IHostElevationSessionStore>(new HostElevationSessionStore(
            new TestHostAccountPrivilegeService(), new ProgressTestMode(), new HostElevationSessionState()));
        await using var app = builder.Build();
        app.Use(async (context, next) => { context.User = principal; await next(context); });
        app.UseAuthorization();
        app.MapWebServerEndpoints();
        app.MapWebsitePublicationEndpoints();
        await app.StartAsync();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())
        };
        const string collection = WebServerApiRoutes.WebServers;
        var path = $"{collection}/operations/{receipt.OperationId}";
        async Task Check(Task<HttpResponseMessage> send, int status, string? marker = null)
        {
            using var response = await send;
            var body = await response.Content.ReadAsStringAsync();
            TestAssert.Assert((int)response.StatusCode == status && response.Headers.CacheControl?.NoStore == true
                && (marker == null ? body.Length == 0 : body.Contains(marker)),
                $"Expected {status} no-store on {response.RequestMessage!.RequestUri}, got {(int)response.StatusCode}, length {body.Length}.");
        }
        var publication = WebsitePublicationApiRoutes.Operation.Replace("{operationId}", published.OperationId.ToString());
        var history = WebsitePublicationApiRoutes.ByApplication.Replace("{applicationId}", published.ApplicationId.ToString());
        async Task ForeignPublicationAsync()
        {
            await Check(client.GetAsync(publication), 404);
            await Check(client.GetAsync(history), 200, "[]");
            await Check(client.PostAsync(publication + "/cleanup-bootstrap", null), 404);
            await Check(client.PostAsync(publication + "/resume-bootstrap", null), 404);
        }
        await Check(client.GetAsync(publication), 200, published.OperationId.ToString());
        await Check(client.GetAsync(collection), 200, provider.Instance.Id);
        await Check(client.GetAsync(path), 200, receipt.OperationId.ToString());
        principal = Login(Account, Guid.NewGuid());
        await ForeignPublicationAsync();
        await Check(client.GetAsync(path), 404);
        var other = Guid.NewGuid();
        users.Add(new() { Id = other, SecurityVersion = 1 });
        principal = Login(other, Workspace);
        await ForeignPublicationAsync();
        await Check(client.GetAsync(path), 404);
        foreach (var suffix in new[] { "cancel", "compensate-integration", "compensate-webroot" })
            await Check(client.PostAsJsonAsync($"{path}/{suffix}", new { confirmed = true }), 404);
        principal = Login(Account, Workspace);
        await Check(client.GetAsync(history), 200, published.OperationId.ToString());
        await Check(client.GetAsync(publication), 200, published.OperationId.ToString());
        await Check(client.GetAsync(path), 200, receipt.OperationId.ToString());
        provider.DuringDiscovery = () => member = false;
        await Check(client.GetAsync(collection), 403);
        member = true;
        provider.DuringDiscovery = () => controls = false;
        await Check(client.PostAsync(WebServerApiRoutes.TestConfiguration.Replace("{id}", provider.Instance.Id), null), 403);
        TestAssert.Assert(provider.ConfigurationTests == 0, "Control loss during discovery must prevent config execution.");
        controls = true;
        provider.DuringDiscovery = () => app.Services.GetRequiredService<IHttpContextAccessor>().HttpContext!.User =
            new ClaimsPrincipal(principal);
        await Check(client.GetAsync(collection), 403);
        provider.DuringDiscovery = () => app.Services.GetRequiredService<SessionValidityService>().ExpireSession(principal);
        await Check(client.GetAsync(collection), 403);
        await Check(client.GetAsync(path), 403);
        await Check(client.GetAsync(publication), 403);
        await Check(client.GetAsync(history), 403);
        await app.StopAsync();
        await coordinator.StopAsync(default);
        Console.WriteLine("PASS publication owner, history, timeline, cleanup, resume, revocation and reconnect");
        await store.StopAsync(default);
    }

    private ClaimsPrincipal Login(Guid account, Guid workspace)
    {
        var login = sessions.Add(new() { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), WorkspaceId = workspace, UserId = account,
            AuthenticationMethod = "alias", Status = SessionStatus.Active });
        return new(new ClaimsIdentity([new("sub", account.ToString()), new("name", "nginx-live-fixture"),
            new("role", "controller"), new("jti", Guid.NewGuid().ToString()), new("amr", "alias"),
            new("workspace_id", workspace.ToString()), new("device_id", login.DeviceId.ToString()),
            new("security_version", "1"), new("auth_time", "1"), new("sid", login.Id.ToString())], "Fixture"));
    }
}
