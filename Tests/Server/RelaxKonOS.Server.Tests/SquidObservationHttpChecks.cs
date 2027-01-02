using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Startup;

internal sealed class SquidObservationHttpChecks : IPrivilegedOperationTransport, IServerModeResolver
{
    public ServerMode Mode { get; private set; } = ServerMode.System;
    public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
    public bool Supports(ServerHostFeature feature) => true;
    private int calls, validations, publications, queries;
    private string? receiptOwner;
    private Guid? published;
    private bool wrongReceipt;
    private Action? duringValidation;
    private Action? during;
    private SquidNativeSample? sample;
    private SquidRuntimeSample? runtime;

    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken)
    {
        if (request.Operation is PrivilegedOperationKind.SquidPublishListener or PrivilegedOperationKind.SquidListenerReceipt)
        {
            if (request.OperationId is not Guid id || request.SquidPublication is not { } command ||
                request != new PrivilegedOperationRequest(request.Operation, OperationId: id, SquidPublication: command))
                throw new Exception("Unexpected Squid publication fields");
            command.OnDeserialized();
            if (request.Operation == PrivilegedOperationKind.SquidPublishListener)
            {
                if (command.Check is not { Order: 1, DesiredPort: 12345 } check || check.Instance != sample?.Instance ||
                    check.Revision != sample.Revision || command.CandidateHash != new string('F', 64) ||
                    command.ExpiresAt <= DateTimeOffset.UtcNow) throw new Exception("Publication binding");
                receiptOwner = command.Scope;
                published = id;
                publications++;
            }
            else
            {
                if (command.Scope != receiptOwner || command.Check != null || published != id)
                    throw new Exception("Unscoped receipt");
                queries++;
            }
            return Task.FromResult(new PrivilegedOperationResult(true, SquidListenerReceipt: new(
                wrongReceipt ? Guid.NewGuid() : id, new(SquidCommitState.Published, SquidPublishOutcome.ConfigurationOnly))));
        }
        if (request.Operation == PrivilegedOperationKind.SquidValidateListener)
        {
            if (request.SquidListener is not { Order: 1, DesiredPort: 12345 } check ||
                check.Instance != sample?.Instance || check.Revision != sample.Revision ||
                request != new PrivilegedOperationRequest(PrivilegedOperationKind.SquidValidateListener,
                    OperationId: request.OperationId, SquidListener: check)) throw new Exception("Unexpected Squid validation");
            validations++;
            duringValidation?.Invoke();
            return Task.FromResult(new PrivilegedOperationResult(true, SquidListenerResult: new(
                wrongReceipt ? check with { DesiredPort = 54321 } : check, SquidParseOutcome.Accepted, new('F', 64))));
        }
        if (request.OperationId != null && request == new PrivilegedOperationRequest(
            PrivilegedOperationKind.SquidObserveRuntime, OperationId: request.OperationId))
        {
            calls++;
            during?.Invoke();
            return Task.FromResult(new PrivilegedOperationResult(runtime != null, SquidRuntime: runtime));
        }
        if (request.OperationId == null || request != new PrivilegedOperationRequest(
                PrivilegedOperationKind.SquidObserveConfiguration, OperationId: request.OperationId))
            throw new Exception("Unexpected Squid request");
        calls++;
        during?.Invoke();
        return Task.FromResult(new PrivilegedOperationResult(sample != null, SquidNative: sample));
    }

    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
        var host = new SquidObservationHttpChecks();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true);
        });
        builder.Services.AddSingleton(scopes);
        builder.Services.AddSingleton(new SquidNativeReader(host, host, TimeProvider.System));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((http, next) =>
        {
            if (http.User.IsInRole("observer")) http.User = principal;
            else if (http.User.IsInRole("controller"))
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                http.User = new ClaimsPrincipal(identity);
            }
            return next(http);
        });
        app.UseAuthorization();
        Guid? generation = null;
        var replaceBefore = false;
        var replaceDuring = false;
        app.MapSquidObservation((_, _) => Task.FromResult(generation),
            async (context, execute) =>
            {
                if (replaceBefore) context.User = new ClaimsPrincipal(context.User);
                if (replaceDuring) host.during = () => context.User = new ClaimsPrincipal(context.User);
                await (await execute(context.RequestServices, context.RequestAborted)).ExecuteAsync(context);
            });
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var instance = new string('B', 64);
        var revision = new string('C', 64);
        async Task<SquidConfigurationObservation?> Read(HttpStatusCode status, string? role = "observer", string query = "")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GatewayProxyRoutes.NativeConfiguration + query);
            if (role != null) request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != status || body.Contains(instance) || body.Contains(revision) || body.Contains("private") ||
                response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true)
                throw new Exception($"Unexpected Squid observation {response.StatusCode}, expected {status}");
            return response.IsSuccessStatusCode
                ? JsonSerializer.Deserialize<SquidConfigurationObservation>(body, RelaxKonOsJsonOptions.Default) : null;
        }

        async Task<SquidRuntimeObservation?> Status(HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GatewayProxyRoutes.NativeStatus);
            request.Headers.Add("X-Test-Role", "observer");
            using var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != expected || body.Contains(instance) || body.Contains(revision) ||
                response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true)
                throw new Exception("Invalid Squid runtime observation");
            return response.IsSuccessStatusCode ?
                JsonSerializer.Deserialize<SquidRuntimeObservation>(body, RelaxKonOsJsonOptions.Default) : null;
        }
        await Read(HttpStatusCode.Unauthorized, null);
        await Read(HttpStatusCode.Forbidden, "guest");
        await Read(HttpStatusCode.Forbidden);
        generation = Guid.NewGuid();
        await Read(HttpStatusCode.BadRequest, query: "?path=/etc/squid/other.conf");
        host.Mode = ServerMode.User;
        await Read(HttpStatusCode.Forbidden);
        await Status(HttpStatusCode.Forbidden);
        host.Mode = ServerMode.System;
        replaceBefore = true;
        await Read(HttpStatusCode.Forbidden);
        await Status(HttpStatusCode.Forbidden);
        replaceBefore = false;
        if (host.calls != 0) throw new Exception("Denied observation reached the system Helper");
        var valid = new SquidNativeSample(SquidServiceState.Stopped, SquidAuthenticationSource.Undeclared,
            [new(1, 1, 1, SquidDirectiveKind.Listener, "http_port", 3128),
             new(2, 1, 2, SquidDirectiveKind.Access, "deny", Conditions: [new(1, false, "all")])], [], instance, revision);
        host.sample = valid;
        var first = (await Read(HttpStatusCode.OK))!;
        var second = (await Read(HttpStatusCode.OK))!;
        var clear = new SquidRecoveryEvidence(SquidJournalState.NoRecords, SquidMarkerState.Missing);
        var publication = new SquidRecoveryEvidence(SquidJournalState.Pending, SquidMarkerState.Present);
        var inventory = new SquidRecoveryInventory(publication, clear, clear, SquidPublicationMatch.Diverged, SquidMarkerState.Missing);
        host.runtime = new(SquidServiceState.Stopped, instance, inventory, false);
        var status = (await Status(HttpStatusCode.OK))!;
        if (status.InstanceRef != first.InstanceRef || status.Summary.Outcome != ObservationOutcome.Complete ||
            status.Recovery != inventory || status.Validation != "not_observed" || status.ProxyRequests != "not_observed")
            throw new Exception("Runtime and configuration scopes or evidence disagree");
        foreach (var bad in new[] { status with { Recovery = null }, status with { PackagePending = null },
            status with { ProxyRequests = "success" }, status with { Validation = "passed" } })
        {
            try { bad.OnDeserialized(); throw new Exception("Inconsistent Squid status accepted"); }
            catch (JsonException) { }
        }
        host.runtime = new(SquidServiceState.Unknown, Recovery: inventory);
        if (await Status(HttpStatusCode.OK) is not { Summary.Outcome: ObservationOutcome.Partial,
            InstanceRef: null, Recovery.Publication.Marker: SquidMarkerState.Present })
            throw new Exception("Service failure erased pending recovery");
        host.runtime = new(SquidServiceState.Running, "invalid", inventory);
        if (await Status(HttpStatusCode.OK) is not { Summary.Outcome: ObservationOutcome.Unavailable, Recovery: null })
            throw new Exception("Malformed runtime accepted");
        host.runtime = new(SquidServiceState.Unsupported);
        if ((await Status(HttpStatusCode.OK))?.Summary.Outcome != ObservationOutcome.Unsupported)
            throw new Exception("Unsupported runtime promoted");
        host.runtime = new(SquidServiceState.Running, instance, inventory with { CurrentFile = SquidPublicationMatch.Unknown }, false);
        if ((await Status(HttpStatusCode.OK))?.Summary.Outcome != ObservationOutcome.Partial)
            throw new Exception("Unknown active file hidden");
        if (first.Service != SquidServiceState.Stopped || first.Directives.Summary.Outcome != ObservationOutcome.Complete ||
            first.Directives.Items.Count != 2 || first.Directives.Items[0].Value.Port != 3128 ||
            first.Directives.Items[0].ResourceKey != second.Directives.Items[0].ResourceKey ||
            first.Directives.Items.Any(i => i.Actions.Single().Availability != ActionAvailability.Denied))
            throw new Exception("Stopped Squid configuration was lost or editable");
        generation = Guid.NewGuid();
        var fresh = (await Read(HttpStatusCode.OK))!;
        if (fresh.InstanceRef == first.InstanceRef || fresh.Revision == first.Revision ||
            fresh.Directives.Items[0].ResourceKey == first.Directives.Items[0].ResourceKey)
            throw new Exception("Squid references survived a generation change");
        async Task<string> Post(string path, object body, HttpStatusCode expected, string role = "controller")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
                { Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default) };
            request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var json = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != expected || json.Contains(instance) || json.Contains(revision) ||
                json.Contains(new string('F', 64)) || response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true)
                throw new Exception($"Unexpected Squid review {response.StatusCode}, expected {expected}");
            return json;
        }
        var intent = new SquidListenerIntent(fresh.InstanceRef!, fresh.Directives.Items[0].ResourceKey, fresh.Revision!, 12345);
        var count = host.calls;
        await Post(GatewayProxyRoutes.ListenerPreview, intent, HttpStatusCode.Forbidden, "observer");
        await Post(GatewayProxyRoutes.ListenerPreview, new SquidConfiguration(), HttpStatusCode.BadRequest);
        await Post(GatewayProxyRoutes.ListenerPreview, intent with { DesiredPort = 80 }, HttpStatusCode.BadRequest);
        if (host.calls != count) throw new Exception("Rejected review invoked Helper");
        await Post(GatewayProxyRoutes.ListenerPreview, intent, HttpStatusCode.Conflict);
        host.sample = valid with { PreviewOrder = 1 };
        var management = (await Read(HttpStatusCode.OK, "controller"))!;
        if (management.Directives.Items[0].Actions is not [_, { Action: "preview", Availability: ActionAvailability.Allowed }] ||
            management.Directives.Items[1].Actions.Count != 1) throw new Exception("Preview action escaped the listener");
        await Post(GatewayProxyRoutes.ListenerPreview, intent with { ResourceKey = fresh.Directives.Items[1].ResourceKey }, HttpStatusCode.Conflict);
        var review = JsonSerializer.Deserialize<SquidListenerReview>(
            await Post(GatewayProxyRoutes.ListenerPreview, intent, HttpStatusCode.OK), RelaxKonOsJsonOptions.Default)!;
        if (review.Intent != intent || review.PreviousPort != 3128 || review.Running || host.validations != 0)
            throw new Exception("Incorrect Squid preview or eager validation");
        await Post(GatewayProxyRoutes.ListenerValidate, review, HttpStatusCode.Forbidden, "observer");
        await Post(GatewayProxyRoutes.ListenerValidate, review with { Running = true }, HttpStatusCode.Conflict);
        await Post(GatewayProxyRoutes.ListenerValidate, review with { Intent = intent with { DesiredPort = 54321 } }, HttpStatusCode.Conflict);
        await Post(GatewayProxyRoutes.ListenerValidate, review with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, HttpStatusCode.Conflict);
        host.sample = host.sample with { Revision = new('E', 64) };
        await Post(GatewayProxyRoutes.ListenerValidate, review, HttpStatusCode.Conflict);
        host.sample = valid with { PreviewOrder = 1 };
        if (host.validations != 0) throw new Exception("Stale or tampered plan reached native validation");
        var report = JsonSerializer.Deserialize<SquidListenerReport>(
            await Post(GatewayProxyRoutes.ListenerValidate, review, HttpStatusCode.OK), RelaxKonOsJsonOptions.Default);
        if (report is not { Outcome: SquidParseOutcome.Accepted, ValidationId.Length: 64 } ||
            report.Review != review || host.validations != 1) throw new Exception("Missing scoped validation");
        host.wrongReceipt = true;
        var invalid = JsonSerializer.Deserialize<SquidListenerReport>(
            await Post(GatewayProxyRoutes.ListenerValidate, review, HttpStatusCode.OK), RelaxKonOsJsonOptions.Default);
        if (invalid is not { Outcome: SquidParseOutcome.Unavailable, ValidationId: null }) throw new Exception("Wrong candidate receipt");
        host.wrongReceipt = false;
        var submission = new SquidListenerSubmission(report, true);
        const string apply = GatewayProxyRoutes.ListenerApply, lookup = GatewayProxyRoutes.ListenerReceipt;
        var query = new SquidListenerQuery(submission.OperationId);
        await Post(apply, submission, HttpStatusCode.Forbidden, "observer");
        await Post(lookup, query, HttpStatusCode.Forbidden, "observer");
        await Post(apply, submission with { Confirmed = false }, HttpStatusCode.BadRequest);
        await Post(apply, new { report, confirmed = true, path = "/etc/squid/squid.conf" }, HttpStatusCode.BadRequest);
        await Post(apply, submission with { Report = report with { ValidationId = new('A',64) } }, HttpStatusCode.Conflict);
        await Post(lookup, new SquidListenerQuery(Guid.Empty), HttpStatusCode.BadRequest);
        if (host.publications != 0 || host.queries != 0) throw new Exception("Unconfirmed write reached Helper");
        var receipt = JsonSerializer.Deserialize<SquidListenerReceipt>(await Post(apply, submission, HttpStatusCode.OK),
            RelaxKonOsJsonOptions.Default);
        if (receipt?.OperationId != submission.OperationId || receipt.Result.Outcome != SquidPublishOutcome.ConfigurationOnly ||
            host.publications != 1) throw new Exception("Publication result mismatch");
        host.wrongReceipt = true;
        await Post(lookup, query, HttpStatusCode.ServiceUnavailable);
        host.wrongReceipt = false;
        host.duringValidation = () => generation = Guid.NewGuid();
        await Post(GatewayProxyRoutes.ListenerValidate, review, HttpStatusCode.Forbidden);
        host.duringValidation = null;
        await Post(apply, submission, HttpStatusCode.Conflict);
        if (JsonSerializer.Deserialize<SquidListenerReceipt>(await Post(lookup, query, HttpStatusCode.OK),
                RelaxKonOsJsonOptions.Default) != receipt || host.publications != 1 || host.queries != 2)
            throw new Exception("Receipt unavailable after generation change");
        Console.WriteLine("PASS Squid authenticated listener submission, explicit confirmation, immutable receipt after generation change.");
        await Post(GatewayProxyRoutes.ListenerValidate, review, HttpStatusCode.Conflict);
        Console.WriteLine("PASS Squid scoped preview and validation, change detection, receipt binding and late revocation.");
        replaceDuring = true;
        await Read(HttpStatusCode.Forbidden);
        await Status(HttpStatusCode.Forbidden);
        replaceDuring = false;
        Console.WriteLine("PASS Squid principal replacement denied before Helper dispatch and after native read.");
        host.during = () => generation = Guid.NewGuid();
        await Read(HttpStatusCode.Forbidden);
        await Status(HttpStatusCode.Forbidden);
        host.during = null;
        host.sample = valid with { Revision = null, Authentication = SquidAuthenticationSource.Unknown, Gaps = ["denied"] };
        var partial = (await Read(HttpStatusCode.OK))!;
        if (partial.Directives.Summary.Outcome != ObservationOutcome.Partial || partial.Directives.Items.Count != 2 ||
            partial.Revision != null) throw new Exception("Squid graph gaps hidden");
        foreach (var (sample, expected) in new (SquidNativeSample?, ObservationOutcome)[]
        {
            (null, ObservationOutcome.Unavailable),
            (valid with { Gaps = ["private"] }, ObservationOutcome.Unavailable),
            (new(SquidServiceState.Unknown, SquidAuthenticationSource.Unknown, [], ["instance_changed"]), ObservationOutcome.Unavailable),
            (new(SquidServiceState.Unsupported, SquidAuthenticationSource.Unknown, [], []), ObservationOutcome.Unsupported),
            (new(SquidServiceState.Absent, SquidAuthenticationSource.Unknown, [], []), ObservationOutcome.Complete)
        })
        {
            host.sample = sample;
            var response = (await Read(HttpStatusCode.OK))!;
            if (response.Directives.Summary.Outcome != expected || response.InstanceRef != null || response.Directives.Items.Count != 0)
                throw new Exception("Squid absence, failure or unsupported platform confused");
        }
        Console.WriteLine("PASS Squid isolated HTTP observation without snapshots, authorization, partial coverage and late invalidation.");
    }
}
