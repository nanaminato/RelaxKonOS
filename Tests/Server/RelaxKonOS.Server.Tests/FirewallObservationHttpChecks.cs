using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Storage.Sqlite;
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
        var directory = Directory.CreateTempSubdirectory("firewall-reference-");
        try { await CheckAsync(factory, principal, directory.FullName); }
        finally { directory.Delete(true); }
    }

    private static async Task CheckAsync(ObservationScopeFactory factory, ClaimsPrincipal principal, string root)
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
            if (context.User.IsInRole("controller"))
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                context.User = new ClaimsPrincipal(identity);
            }
            return next(context);
        });
        app.UseAuthorization();
        var generation = Guid.NewGuid();
        var selected = false;
        var path = Path.Combine(root, "firewall.db");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = path }).Build();
        var references = new FirewallReferenceLedger(config, new TestHostEnvironment(root), new EphemeralDataProtectionProvider());
        var binding = new FirewallBinding(Environment.MachineName, HostPlatformKind.Linux, "private-policy", "private-id");
        var native = new FirewallNativeState(binding, new string('A', 64),
            new("allow", "in", "tcp", "any", "any", "443"), null);
        app.MapFirewallObservation((scope, _) => Task.FromResult<FirewallReadGrant?>(selected
            ? new(scope, generation, HostPlatformKind.Linux) : null),
            references, (_, change, _) => Task.FromResult<FirewallInspection?>(new(new(change.ExpectedRuleSetRevision!, null,
                "private-target", "private-references", false, false, true, true, "private-path", "private-console",
                "private-recovery", DateTimeOffset.UtcNow.AddMinutes(3)), [new(change.RuleRef, binding, native)])));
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

        async Task<HttpResponseMessage> Preview(object body, string role = "controller")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, FirewallApiRoutes.RulePreview)
                { Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default) };
            request.Headers.Add("X-Test-Role", role);
            return await http.SendAsync(request);
        }
        var row = rules!.Rules.Items[0];
        var remove = new FirewallRuleChange(FirewallRuleChangeKind.Remove, rules.RuleSetRevision,
            row.ResourceKey, row.Revision, null);
        using var forbidden = await Preview(remove, "observer");
        using var missing = await Preview(remove with { ExpectedRevision = null });
        using var injected = await Preview(new { remove.Kind, remove.RuleRef, remove.ExpectedRevision,
            remove.ExpectedRuleSetRevision, number = 1, independentConsole = true });
        TestAssert.Assert(forbidden.StatusCode == HttpStatusCode.Forbidden &&
            (int)missing.StatusCode == 428 && injected.StatusCode == HttpStatusCode.BadRequest && transport.Calls == 4,
            "Observer, missing revision or caller safety assertion reached inspection");
        using var conflict = await Preview(remove with { ExpectedRevision = new string('A', 64) });
        using var missingStore = await Preview(remove);
        TestAssert.Assert((await missingStore.Content.ReadFromJsonAsync<FirewallRulePreview>(RelaxKonOsJsonOptions.Default))
            is { ReviewId: null, Blockers: ["references_unresolved"] } && !File.Exists(path),
            "Missing reference ledger was initialized or granted a preview");
        await HostGlobalMigrationRunner.MigrateAsync(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString(), default);
        using var approved = await Preview(remove);
        var preview = await approved.Content.ReadFromJsonAsync<FirewallRulePreview>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(conflict.StatusCode == HttpStatusCode.Conflict && approved.Headers.CacheControl?.NoStore == true &&
            preview is { ReviewId: not null, Affected.Count: 1 } && preview.Change == remove &&
            !(await approved.Content.ReadAsStringAsync()).Contains("private"), "Preview leaked safety evidence or changed scope");
        TestAssert.Assert(await references.RecordAsync(Guid.NewGuid(), new(Guid.NewGuid(), "app"), native, native, default),
            "External reuse could not be recorded");
        using var protectedRule = await Preview(remove);
        TestAssert.Assert((await protectedRule.Content.ReadFromJsonAsync<FirewallRulePreview>(RelaxKonOsJsonOptions.Default))
            is { ReviewId: null, Blockers: ["references_unresolved"] }, "Active deployment reference escaped HTTP review");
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
