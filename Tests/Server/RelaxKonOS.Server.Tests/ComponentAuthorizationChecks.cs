using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.UserExecution;

internal sealed class ComponentAuthorizationChecks : IComponentLifecycleAdapter, IRuntimeDownloadProxyProvider
{
    private Action during = () => { };
    private int calls;
    public string ComponentId => ComponentIds.Nginx;
    private static ComponentSourceMode Mode => OperatingSystem.IsWindows()
        ? ComponentSourceMode.ManagedArchive : ComponentSourceMode.SystemPackage;
    public IReadOnlyList<ComponentModeSupport> Modes => [new(Mode, OperatingSystem.IsWindows() ? "windows" : "linux", true, null)];

    public Task<ComponentObservationFacts> ReadFactsAsync(CancellationToken ct)
    {
        calls++;
        during();
        return Task.FromResult(new ComponentObservationFacts(ComponentId, null, Modes, []).From("native"));
    }

    public Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct)
    {
        calls++;
        during();
        return Task.FromResult(new ComponentPlanResult(request, null, null, [ComponentProblemCodes.RequestInvalid], []));
    }

    public Task<ComponentExecutionResult> ExecuteAsync(ComponentExecuteRequest frozen, CancellationToken ct) =>
        throw new Exception("Observation must not install anything.");

    public Task<RuntimeDownloadProxy?> ResolveAsync(CancellationToken ct)
    {
        calls++;
        during();
        throw new IOException("Release index unavailable");
    }

    internal static async Task RunAsync(ClaimsPrincipal principal, SessionValidityService validity, IUserExecutionContextResolver users)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        var control = true;
        var live = true;
        var handoff = false;
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options,
            (_, manage) =>
            {
                if (!manage) return live;
                var allowed = live && control;
                if (handoff) control = false;
                return allowed;
            }));
        var probe = new ComponentAuthorizationChecks();
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton(validity);
        builder.Services.AddSingleton(users);
        builder.Services.AddScoped<ObservationScopeFactory>();
        builder.Services.AddScoped<ComponentObservationService>();
        builder.Services.AddSingleton(new ComponentLifecycleRegistry([probe]));
        builder.Services.AddSingleton<IRuntimeDownloadProxyProvider>(probe);
        var ledger = Directory.CreateTempSubdirectory("rk-component-receipts-");
        try { await ExerciseAsync(); }
        finally { ledger.Delete(true); }

        async Task ExerciseAsync()
        {
            var store = new InstallationOperationStore(new TestHostEnvironment(ledger.FullName));
            builder.Services.AddSingleton(store);
            builder.Services.AddSingleton<InstallationFileReferenceStore>(_ => throw new InvalidOperationException());
            builder.Services.AddSingleton<IHostElevationSessionStore>(_ => throw new InvalidOperationException());
            builder.Services.AddSingleton<InstallationCoordinator>();
            builder.Services.AddHttpContextAccessor();
            await using var app = builder.Build();
            app.UseAuthentication();
            app.Use((http, next) =>
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                http.User = new ClaimsPrincipal(identity);
                return next(http);
            });
            app.UseAuthorization();
            app.MapComponentEndpoints();
            app.MapInstallationEndpoints();
            await app.StartAsync();
            var accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
            var state = ComponentRoutes.State(probe.ComponentId);
            var plan = ComponentRoutes.Plan(probe.ComponentId);
            var releases = ComponentRoutes.Releases(ComponentIds.Tailscale);
            async Task Check(string route, Action change, HttpStatusCode expected)
            {
                live = control = true;
                probe.during = change;
                var before = probe.calls;
                using var reply = route == plan ? await client.PostAsJsonAsync(plan,
                    new ComponentPlanRequest(probe.ComponentId, "host", RuntimeChange.Update, 12, Mode,
                        "source", 5, 6, "release-next", null, false, "original-key")) : await client.GetAsync(route);
                var body = await reply.Content.ReadAsStringAsync();
                TestAssert.Assert(reply.StatusCode == expected && probe.calls == before + 1 &&
                    (expected == HttpStatusCode.Forbidden ? body.Length == 0 : reply.Headers.CacheControl?.NoStore == true),
                    $"Component {route}: expected {expected}, received {reply.StatusCode}, calls {probe.calls - before}");
            }

            foreach (var route in new[] { state, plan, releases })
            {
                await Check(route, () => { }, route == releases ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
                await Check(route, () => live = false, HttpStatusCode.Forbidden);
                await Check(route, () =>
                {
                    var http = accessor.HttpContext!;
                    http.User = new ClaimsPrincipal(new ClaimsIdentity(http.User.Identity!));
                }, HttpStatusCode.Forbidden);
                if (route != releases) await Check(route, () => control = false, HttpStatusCode.Forbidden);
            }
            Console.WriteLine("PASS component HTTP state, plan and release error: late principal replacement, revocation and controller handoff.");
            var foreign = store.Create(InstallationServiceId.Git, InstallationOperationKind.Install, "another",
                "test", InstallationOperationStore.Reference("request"), ["git"], out _);
            live = true;
            foreach (var route in new[] { InstallationApiRoutes.Active(InstallationServiceId.Git),
                InstallationApiRoutes.Operation(foreign.Operation.OperationId) })
            {
                foreach (var expected in new[] { HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.NotFound })
                {
                    handoff = expected == HttpStatusCode.Forbidden;
                    control = expected != HttpStatusCode.NotFound;
                    using var response = await client.GetAsync(route);
                    var body = await response.Content.ReadAsStringAsync();
                    TestAssert.Assert(response.StatusCode == expected &&
                        (expected == HttpStatusCode.OK ? response.Headers.CacheControl?.NoStore == true &&
                            body.Contains(foreign.Operation.OperationId.ToString()) : body.Length == 0),
                        $"Installation receipt expected {expected}, got {response.StatusCode}");
                }
            }
            Console.WriteLine("PASS installation HTTP active and ID reads: control, in-flight handoff, observer isolation.");
        }
    }
}
