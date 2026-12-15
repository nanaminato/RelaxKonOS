using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Privileged;

internal static class FirewallObservationHttpChecks
{
    internal static async Task RunAsync(ObservationScopeFactory factory, ClaimsPrincipal principal)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(AuthenticationServiceRegistration.AddFirewallObservationPolicy);
        builder.Services.AddSingleton(factory);
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        var transport = new Reader();
        builder.Services.AddSingleton<IPrivilegedOperationTransport>(transport);
        var runtime = new FirewallModuleRuntimeFactory();
        var ids = new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.FirewallId };
        var module = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory")
            with { Platform = HostPlatformKind.Linux };
        builder.Services.AddSingleton(sp => new ModuleResidencyCoordinator([runtime],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), sp, module, sp.GetRequiredService<ILogger<ModuleResidencyCoordinator>>()));
        builder.Services.AddFirewallObservation();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((context, next) =>
        {
            if (context.User.IsInRole("observer")) context.User = principal;
            return next(context);
        });
        app.UseAuthorization();
        var generation = Guid.NewGuid();
        var selected = false;
        app.MapFirewallObservation((scope, _) => Task.FromResult<FirewallReadGrant?>(selected
            ? new(scope, generation, HostPlatformKind.Linux) : null));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        async Task<HttpResponseMessage> Read(string? role, string query = "")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, FirewallApiRoutes.Rules + query);
            if (role != null) request.Headers.Add("X-Test-Role", role);
            return await http.SendAsync(request);
        }

        using var anonymous = await Read(null);
        using var denied = await Read("unrelated");
        using var absent = await Read("observer");
        selected = true;
        using var mixed = await Read("observer", "?number=1");
        TestAssert.Assert(anonymous.StatusCode == HttpStatusCode.Unauthorized && denied.StatusCode == HttpStatusCode.Forbidden &&
            absent.StatusCode == HttpStatusCode.Forbidden && mixed.StatusCode == HttpStatusCode.BadRequest && transport.Calls == 0 && runtime.LastCodeReference == null,
            "Denied or mixed observation reached the provider");
        using var success = await Read("observer");
        var rules = await success.Content.ReadFromJsonAsync<FirewallRuleSet>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(success.IsSuccessStatusCode && success.Headers.CacheControl?.NoStore == true &&
            rules is { RuleSetRevision: not null, Rules.Items.Count: 2 } && transport.Calls == 4 &&
            !(await success.Content.ReadAsStringAsync()).Contains("private"), "Physical rule projection lost data or leaked a comment");

        transport.Extra = "unparsed";
        using var partial = await Read("observer");
        var incomplete = await partial.Content.ReadFromJsonAsync<FirewallRuleSet>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(incomplete is { RuleSetRevision: null, Rules.Items.Count: 2,
            Rules.Summary.Outcome: ObservationOutcome.Partial }, "Partial HTTP observation lost visible rules");
        transport.Extra = "";
        transport.Rotate = () => generation = Guid.NewGuid();
        using var late = await Read("observer");
        TestAssert.Assert(late.StatusCode == HttpStatusCode.Forbidden && (await late.Content.ReadAsByteArrayAsync()).Length == 0,
            "Late native response escaped its grant");
        using var write = await http.DeleteAsync(FirewallApiRoutes.Rules + "/1");
        TestAssert.Assert(write.StatusCode == HttpStatusCode.NotFound, "Numbered mutation route exposed on the pilot");
        Console.WriteLine("PASS Firewall HTTP authorization, physical rules, private evidence, partial and late connection.");
    }

    private sealed class Reader : IPrivilegedOperationTransport
    {
        internal int Calls;
        internal string Extra = "";
        internal Action? Rotate;
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken ct = default)
        {
            Calls++;
            TestAssert.Assert(request.Operation == PrivilegedOperationKind.FirewallUfwStatus, "Observation invoked mutation");
            Rotate?.Invoke();
            var output = request.FirewallNumberedStatus == true
                ? "Status: active\n[ 1] 443/tcp ALLOW IN Anywhere # private\n[ 2] 443/tcp (v6) ALLOW IN Anywhere (v6)\n" + Extra
                : "Status: active\nDefault: deny (incoming), allow (outgoing)\n";
            return Task.FromResult(new PrivilegedOperationResult(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes(output))));
        }
    }
}
