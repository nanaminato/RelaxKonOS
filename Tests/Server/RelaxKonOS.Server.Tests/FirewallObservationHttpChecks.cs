using System.Net;
using RelaxKonOS.Protocol.Privileged;
using System.Text.Json;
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
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        builder.Services.AddSingleton(factory);
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        var executor = new FirewallDeploymentChecks.Host<VerifiedFirewallChange>();
        var policyHost = new FirewallDeploymentChecks.Host<VerifiedFirewallPolicy>();
        builder.Services.AddSingleton<IConditionalFirewallHost<VerifiedFirewallPolicy>>(policyHost);
        var elevation = new Elevation();
        builder.Services.AddSingleton<IHostElevationSessionStore>(elevation);
        builder.Services.AddSingleton<IConditionalFirewallHost<VerifiedFirewallChange>>(executor);
        builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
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
                "private-recovery", DateTimeOffset.UtcNow.AddMinutes(3)), [new(change.RuleRef, binding, native)])),
            (_, intent, _) => Task.FromResult<FirewallPolicyEvidence?>(new(intent.ExpectedRevision, "private-native",
                true, true, "private-management", "private-console", "private-restore", "private-allow", "private-deny",
                DateTimeOffset.UtcNow.AddMinutes(1))));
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

        using var controller = await Read("controller");
        var editable = await controller.Content.ReadFromJsonAsync<FirewallRuleSet>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(rules!.Create.Availability == ActionAvailability.Denied &&
            editable!.Create.Availability == ActionAvailability.RequiresConfirmation &&
            editable.Rules.Items.All(r => r.Actions.All(a => a.Availability == ActionAvailability.RequiresConfirmation)) &&
            editable.RuleSetRevision == rules.RuleSetRevision, "Firewall actions escaped role or changed native revision");
        var beforePreview = transport.Calls;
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
            (int)missing.StatusCode == 428 && injected.StatusCode == HttpStatusCode.BadRequest && transport.Calls == beforePreview,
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
        var operation = new FirewallOperationRequest(Guid.NewGuid(), remove, preview!.ReviewId!);
        async Task<HttpResponseMessage> Submit(FirewallOperationRequest? body, HttpStatusCode expected, string role = "controller")
        {
            using var request = body == null
                ? new HttpRequestMessage(HttpMethod.Get, FirewallApiRoutes.Operation.Replace("{operationId:guid}", operation.OperationId.ToString("D")))
                : new HttpRequestMessage(HttpMethod.Post, FirewallApiRoutes.RuleApply)
                    { Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default) };
            request.Headers.Add("X-Test-Role", role);
            var reply = await http.SendAsync(request);
            TestAssert.Assert(reply.StatusCode == expected, $"Firewall request {request.Method} returned {reply.StatusCode} instead of {expected}");
            return reply;
        }
        using var missingOperation = await Submit(null, HttpStatusCode.NotFound);
        using var observerApply = await Submit(operation, HttpStatusCode.Forbidden, "observer");
        using var observerQuery = await Submit(null, HttpStatusCode.Forbidden, "observer");
        using var invalid = await Submit(operation with { OperationId = Guid.Empty }, HttpStatusCode.BadRequest);
        elevation.Target = (operation with { OperationId = Guid.NewGuid() }).ElevationTarget();
        using var deniedGrant = await Submit(operation, HttpStatusCode.Forbidden);
        TestAssert.Assert(executor.Writes == 0 && FirewallOperationRequest.ValidElevationTarget(operation.ElevationTarget()) &&
            !FirewallOperationRequest.ValidElevationTarget("host/firewall"), "Unscoped elevation admitted");
        elevation.Target = operation.ElevationTarget();
        executor.Mode = "lost";
        using var submitted = await Submit(operation, HttpStatusCode.OK);
        var initial = await submitted.Content.ReadFromJsonAsync<FirewallReceipt>(RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(initial?.Phase == FirewallOperationPhase.Unconfirmed, "Lost reply became success");
        elevation.Target = null;
        var calls = transport.Calls;
        using var altered = await Submit(operation with { ReviewId = "different" }, HttpStatusCode.Conflict);
        using var replay = await Submit(operation, HttpStatusCode.OK);
        using var query = await Submit(null, HttpStatusCode.OK);
        var receipt = await query.Content.ReadFromJsonAsync<FirewallReceipt>(RelaxKonOsJsonOptions.Default);
        var json = await query.Content.ReadAsStringAsync();
        TestAssert.Assert(receipt is { Phase: FirewallOperationPhase.Verified, Checks.Passed: true } &&
            receipt.OperationId == operation.OperationId && query.Headers.CacheControl?.NoStore == true &&
            await replay.Content.ReadFromJsonAsync<FirewallReceipt>(RelaxKonOsJsonOptions.Default) == initial &&
            executor.Writes == 1 && transport.Calls == calls && !json.Contains("nativeRevision") && !json.Contains("private"),
            "Receipt leaked native evidence, repeated submission or required a new grant");
        try
        {
            JsonSerializer.Deserialize<FirewallReceipt>(json.Replace("\"managementPath\":true", "\"managementPath\":false"),
                RelaxKonOsJsonOptions.Default);
            throw new Exception("Inconsistent verified receipt accepted");
        }
        catch (JsonException) { }
        Console.WriteLine("PASS Firewall scoped apply, denied, conflict, lost reply, redaction and GET-only recovery.");
        await PolicyAsync(http, elevation, policyHost, rules.RuleSetRevision!, operation.OperationId);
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

    private static async Task PolicyAsync(HttpClient http, Elevation elevation,
        FirewallDeploymentChecks.Host<VerifiedFirewallPolicy> host, string revision, Guid ruleId)
    {
        async Task<string> Send(string url, object? body = null, HttpStatusCode status = HttpStatusCode.OK,
            string role = "controller")
        {
            using var message = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
            message.Headers.Add("X-Test-Role", role);
            if (body != null) message.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
            using var response = await http.SendAsync(message);
            var json = await response.Content.ReadAsStringAsync();
            TestAssert.Assert(response.StatusCode == status && !json.Contains("private-") &&
                (status != HttpStatusCode.OK || response.Headers.CacheControl?.NoStore == true),
                $"Unexpected policy response for {url}: {response.StatusCode}");
            return json;
        }
        static string Query(Guid id) => FirewallApiRoutes.PolicyOperation.Replace("{operationId:guid}", id.ToString("D"));
        static T Parse<T>(string json) => JsonSerializer.Deserialize<T>(json, RelaxKonOsJsonOptions.Default)!;
        var read = Parse<FirewallPolicyObservation>(await Send(FirewallApiRoutes.Policy, role: "observer"));
        var editable = Parse<FirewallPolicyObservation>(await Send(FirewallApiRoutes.Policy));
        TestAssert.Assert(read is { CanReview: false, Profiles: [{ Profile: "ufw", Enabled: true,
            Incoming: "deny", Outgoing: "allow" }] } && editable.CanReview && editable.Revision == revision,
            "Policy observation lost scope or crossed roles");
        var intent = new FirewallPolicyIntent(FirewallPolicyAction.SetDefaults, revision, null, "deny", "deny");
        await Send(FirewallApiRoutes.PolicyPreview, intent, HttpStatusCode.Forbidden, "observer");
        await Send(FirewallApiRoutes.PolicyPreview, intent with { ExpectedRevision = new string('F', 64) }, HttpStatusCode.Conflict);
        await Send(FirewallApiRoutes.PolicyPreview, intent with { Enabled = true }, HttpStatusCode.BadRequest);
        await Send(FirewallApiRoutes.PolicyPreview, new { intent.Action, intent.ExpectedRevision, recovery = "caller" },
            HttpStatusCode.BadRequest);
        var blocked = Parse<FirewallPolicyReviewResult>(await Send(FirewallApiRoutes.PolicyPreview, intent with { Outgoing = "allow" }));
        var review = Parse<FirewallPolicyReviewResult>(await Send(FirewallApiRoutes.PolicyPreview, intent));
        TestAssert.Assert(blocked is { ReviewId: null, Blockers: ["unchanged"] } && review.ReviewId != null &&
            review.Before.SequenceEqual(read.Profiles) && review.Change == intent, "Policy preview mismatch");
        var request = new FirewallPolicyRequest(Guid.NewGuid(), intent, review.ReviewId!);
        await Send(Query(ruleId), status: HttpStatusCode.Forbidden);
        await Send(Query(request.OperationId), status: HttpStatusCode.NotFound);
        elevation.Target = request.ElevationTarget();
        await Send(FirewallApiRoutes.PolicyApply, request, HttpStatusCode.Forbidden);
        elevation.Capability = request.Capability();
        await Send(FirewallApiRoutes.PolicyApply, request, HttpStatusCode.Forbidden, "observer");
        host.Mode = "lost";
        var initial = Parse<FirewallReceipt>(await Send(FirewallApiRoutes.PolicyApply, request));
        elevation.Target = null;
        await Send(Query(request.OperationId), status: HttpStatusCode.Forbidden, role: "observer");
        var final = Parse<FirewallReceipt>(await Send(Query(request.OperationId)));
        TestAssert.Assert(initial.Phase == FirewallOperationPhase.Unconfirmed && final.OperationId == request.OperationId &&
            final.Phase == FirewallOperationPhase.Verified && host.Writes == 1 && host.Reads == 1, "Policy recovery repeated dispatch");
        Console.WriteLine("PASS Firewall policy HTTP redaction, roles, stale scope, exact grant and GET-only recovery.");
    }

    private sealed class Elevation : IHostElevationSessionStore
    {
        internal string? Target;
        internal HostElevationCapability Capability = HostElevationCapability.FirewallRuleApply;
        public bool IsGranted(ClaimsPrincipal principal, HostElevationCapability capability, string target) =>
            capability == Capability && target == Target;
        public DateTimeOffset Grant(ClaimsPrincipal principal, HostElevationCapability capability, string target,
            bool includeDescendants, string authenticationMethod, string? correlationId = null) => throw new NotSupportedException();
        public void Revoke(ClaimsPrincipal principal) => Target = null;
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
