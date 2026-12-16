using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Tailscale;

internal sealed class TailscaleObservationHttpChecks : IPrivilegedOperationTransport, IHostElevationSessionStore
{
    private int calls;
    private bool details;
    private Action? during;
    private TailscaleNodeSample node = new(TailscaleNodeState.Connected, TailscaleServiceState.Running, new string('A', 64),
        new("observed", "1.0", "Running", new("private-id", "private-name", "private-dns", [], true, false),
            [new("private-peer", "peer", "peer-dns", [], false, false)], TailnetName: "private-net",
            Account: new("private-login", "private-owner")), true, false);

    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken)
    {
        if (request.Operation == PrivilegedOperationKind.TailscaleLoginObserve)
            return Task.FromResult(new PrivilegedOperationResult(true,
                TailscaleLoginObservation: new(new string('C', 64), new string('D', 64), "NeedsLogin", true)));
        if (request.Operation == PrivilegedOperationKind.TailscaleControlRead)
            return Task.FromResult(new PrivilegedOperationResult(true, TailscaleControl:
                new(new string('C', 64), true, true, new(true, false), true,
                    Preferences: new(true, false, false, null, false, false, false, false))));
        TestAssert.Assert(request == new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleObserveNode,
            OperationId: request.OperationId) && request.OperationId.HasValue, "Unexpected Tailscale command");
        calls++;
        during?.Invoke();
        return Task.FromResult(new PrivilegedOperationResult(true, TailscaleNode: node));
    }

    public bool IsGranted(ClaimsPrincipal principal, HostElevationCapability capability, string target) =>
        details && capability == HostElevationCapability.HostNetworkChange && target == TailscaleAccess.Resource;
    public DateTimeOffset Grant(ClaimsPrincipal principal, HostElevationCapability capability, string target,
        bool includeDescendants, string authenticationMethod, string? correlationId = null) => throw new NotSupportedException();
    public void Revoke(ClaimsPrincipal principal) => details = false;

    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
        var host = new TailscaleObservationHttpChecks();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(AuthenticationServiceRegistration.AddTailscaleObservationPolicy);
        builder.Services.AddSingleton(scopes);
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<IHostElevationSessionStore>(host);
        builder.Services.AddSingleton<IPrivilegedOperationTransport>(host);
        var runtime = new TailscaleModuleRuntimeFactory(() => throw new Exception("Status woke the control assembly"));
        var ids = new HashSet<string> { runtime.ModuleId };
        var context = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        builder.Services.AddSingleton(sp => new ModuleResidencyCoordinator([runtime],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), sp, context, sp.GetRequiredService<ILogger<ModuleResidencyCoordinator>>()));
        builder.Services.AddTailscaleObservation();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((http, next) =>
        {
            if (http.User.IsInRole("observer")) http.User = principal;
            if (http.User.IsInRole("controller"))
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                http.User = new ClaimsPrincipal(identity);
            }
            return next(http);
        });
        app.UseAuthorization();
        Guid? generation = null;
        app.MapTailscaleObservation((_, _) => Task.FromResult(generation), (_, instance, _) =>
            Task.FromResult<TailscaleAccessEvidence?>(new(instance, "private-path", "private-console", "private-recovery",
                DateTimeOffset.UtcNow.AddMinutes(1))));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        async Task<string> Read(string? role, HttpStatusCode expected = HttpStatusCode.OK, string query = "")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, TailscaleEndpoints.Status + query);
            if (role != null) request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            TestAssert.Assert(response.StatusCode == expected && !text.Contains(host.node.Instance ?? "no-instance") &&
                (expected != HttpStatusCode.OK || response.Headers.CacheControl?.NoStore == true) &&
                (expected == HttpStatusCode.OK || !text.Contains("private-")), $"Unexpected Tailscale response {response.StatusCode}");
            return text;
        }

        static Observation<TailscaleNodeItem> Parse(string json) =>
            JsonSerializer.Deserialize<Observation<TailscaleNodeItem>>(json, RelaxKonOsJsonOptions.Default)!;
        await Read(null, HttpStatusCode.Unauthorized);
        await Read("unrelated", HttpStatusCode.Forbidden);
        await Read("controller", HttpStatusCode.Forbidden);
        generation = Guid.NewGuid();
        await Read("observer", HttpStatusCode.BadRequest, "?login=true");
        TestAssert.Assert(host.calls == 0, "Rejected request woke Tailscale");
        async Task<TailscaleControlView> Control(string role)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, TailscaleEndpoints.Control);
            message.Headers.Add("X-Test-Role", role);
            using var result = await http.SendAsync(message);
            var json = await result.Content.ReadAsStringAsync();
            TestAssert.Assert(result.IsSuccessStatusCode && result.Headers.CacheControl?.NoStore == true &&
                !json.Contains("private-") && !json.Contains(new string('C', 64)) && !json.Contains(host.node.Instance!),
                "Control leaked private evidence or failed");
            return JsonSerializer.Deserialize<TailscaleControlView>(json, RelaxKonOsJsonOptions.Default)!;
        }
        var restricted = await Read("controller");
        host.details = true;
        var observer = await Read("observer");
        TestAssert.Assert(!restricted.Contains("private-") && !observer.Contains("private-") &&
            Parse(observer).Items.Single() is { IdentitiesRestricted: true, Self: null, Peers: null, State: TailscaleNodeState.Connected },
            "Tailscale identities escaped role or elevation");
        var visible = Parse(await Read("controller"));
        TestAssert.Assert(visible.Summary.Outcome == ObservationOutcome.Complete &&
            visible.Items.Single() is { Network: "private-net", Peers.Count: 1, Account.LoginName: "private-login" },
            "Authorized node lost its account or peers");
        var denied = await Control("observer");
        TestAssert.Assert(denied.ScopeRef == null && denied.Preferences == null &&
            denied.Actions.All(a => a.Availability == ActionAvailability.Denied), "Observer obtained control data");
        var control = await Control("controller");
        TestAssert.Assert(control.ScopeRef != null && visible.Items.Single().ScopeRef == control.ScopeRef &&
            control.Actions.Single(a => a.Action == "disconnect").Availability == ActionAvailability.RequiresConfirmation &&
            control.Actions.Single(a => a.Action == "connect").ReasonCode == "already_connected",
            "Control decisions not linked to the observed node");
        host.node = host.node with { PeersComplete = false, Status = host.node.Status! with { Peers = null } };
        var partial = Parse(await Read("controller"));
        TestAssert.Assert(partial.Summary.Outcome == ObservationOutcome.Partial &&
            partial.Items.Single() is { Self.Id: "private-id", Peers: null } &&
            Parse(await Read("observer")).Summary.Outcome == ObservationOutcome.Complete, "Peer gap changed self or disclosed coverage");
        host.during = () => host.details = false;
        await Read("controller", HttpStatusCode.Forbidden);
        host.during = () => generation = Guid.NewGuid();
        await Read("observer", HttpStatusCode.Forbidden);
        TestAssert.Assert(host.calls == 10, "Observation retried");
        host.during = null;
        host.details = true;
        async Task<TailscaleScopedPlan?> Prepare(string url, object body, HttpStatusCode expected, string role = "controller")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
                { Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default) };
            request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var json = await response.Content.ReadAsStringAsync();
            TestAssert.Assert(response.StatusCode == expected && !json.Contains("private-") &&
                !json.Contains(new string('C', 64)) && !json.Contains(host.node.Instance!),
                $"Unexpected preparation reply {response.StatusCode}, expected {expected}");
            if (!response.IsSuccessStatusCode) return null;
            TestAssert.Assert(response.Headers.CacheControl?.NoStore == true, "Plan allowed caching");
            return JsonSerializer.Deserialize<TailscaleScopedPlan>(json, RelaxKonOsJsonOptions.Default);
        }
        var change = new TailscaleScopedPrepare(Guid.NewGuid(), control.ScopeRef!, control.Revision!, "disconnect");
        var url = TailscaleEndpoints.Operations;
        await Prepare(url, change, HttpStatusCode.Forbidden, "observer");
        await Prepare(TailscaleEndpoints.LoginOperations, change, HttpStatusCode.BadRequest);
        await Prepare(url, new { change.OperationId, change.ScopeRef, change.ExpectedRevision, change.Action, raw = "caller" },
            HttpStatusCode.BadRequest);
        await Prepare(url, new { change.OperationId, change.ScopeRef, change.ExpectedRevision, action = "preferences",
            preferences = new { acceptDns = true } }, HttpStatusCode.BadRequest);
        await Prepare(url, change with { ExpectedRevision = "" }, HttpStatusCode.PreconditionRequired);
        TestAssert.Assert(host.calls == 10, "Rejected request invoked the Helper");
        await Prepare(url, change, HttpStatusCode.Conflict);
        var fresh = await Control("controller");
        change = change with { ScopeRef = fresh.ScopeRef!, ExpectedRevision = fresh.Revision! };
        var prepared = await Prepare(url, change, HttpStatusCode.OK);
        TestAssert.Assert(prepared?.Request == change && prepared.Before == TailscaleNodeState.Connected, "Lost reviewed control intent");
        host.during = () => generation = Guid.NewGuid();
        await Prepare(url, change, HttpStatusCode.Forbidden);
        host.during = null;
        host.node = host.node with { State = TailscaleNodeState.NeedsLogin, Status = new("observed", "1.0", "NeedsLogin") };
        var service = await Control("controller");
        var signIn = new TailscaleScopedPrepare(Guid.NewGuid(), service.ScopeRef!, service.Revision!, "login");
        await Prepare(url, signIn, HttpStatusCode.BadRequest);
        var login = await Prepare(TailscaleEndpoints.LoginOperations, signIn, HttpStatusCode.OK);
        TestAssert.Assert(login?.Request == signIn && login.Before == TailscaleNodeState.NeedsLogin, "Service login plan mismatch");
        host.node = host.node with { PendingChallenge = true };
        await Prepare(TailscaleEndpoints.LoginOperations, signIn, HttpStatusCode.Conflict);
        Console.WriteLine("PASS Tailscale stateless HTTP preparation, strict intent shape, stale generation and login isolation.");
        Console.WriteLine("PASS Tailscale HTTP role and grant separation, peer coverage, late revocation and connection change.");
    }
}
