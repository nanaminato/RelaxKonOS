using System.Net;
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
    private int calls;
    private Action? during;
    private SquidNativeSample? sample;

    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken)
    {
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
        builder.Services.AddAuthorization(AuthenticationServiceRegistration.AddSquidObservationPolicy);
        builder.Services.AddSingleton(scopes);
        builder.Services.AddSingleton(new SquidNativeReader(host, host, TimeProvider.System));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((http, next) =>
        {
            if (http.User.IsInRole("observer")) http.User = principal;
            return next(http);
        });
        app.UseAuthorization();
        Guid? generation = null;
        app.MapSquidObservation((_, _) => Task.FromResult(generation));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var instance = new string('B', 64);
        var revision = new string('C', 64);
        async Task<SquidConfigurationObservation?> Read(HttpStatusCode status, string? role = "observer", string query = "")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GatewayProxyRoutes.Configuration + query);
            if (role != null) request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != status || body.Contains(instance) || body.Contains(revision) || body.Contains("private") ||
                response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true)
                throw new Exception($"Unexpected Squid observation {response.StatusCode}, expected {status}");
            return response.IsSuccessStatusCode
                ? JsonSerializer.Deserialize<SquidConfigurationObservation>(body, RelaxKonOsJsonOptions.Default) : null;
        }

        await Read(HttpStatusCode.Unauthorized, null);
        await Read(HttpStatusCode.Forbidden, "guest");
        await Read(HttpStatusCode.Forbidden);
        generation = Guid.NewGuid();
        await Read(HttpStatusCode.BadRequest, query: "?path=/etc/squid/other.conf");
        host.Mode = ServerMode.User;
        await Read(HttpStatusCode.Forbidden);
        host.Mode = ServerMode.System;
        if (host.calls != 0) throw new Exception("Denied observation reached the system Helper");
        var valid = new SquidNativeSample(SquidServiceState.Stopped, SquidAuthenticationSource.Undeclared,
            [new(1, 1, 1, SquidDirectiveKind.Listener, "http_port", 3128),
             new(2, 1, 2, SquidDirectiveKind.Access, "deny", Conditions: [new(1, false, "all")])], [], instance, revision);
        host.sample = valid;
        var first = (await Read(HttpStatusCode.OK))!;
        var second = (await Read(HttpStatusCode.OK))!;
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
        host.during = () => generation = Guid.NewGuid();
        await Read(HttpStatusCode.Forbidden);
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
