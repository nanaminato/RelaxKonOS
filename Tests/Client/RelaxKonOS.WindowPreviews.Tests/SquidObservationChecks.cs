using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Workspace;

internal sealed class SquidObservationChecks : HttpMessageHandler
{
    private static readonly string Instance = new('A', 64), Revision = new('B', 64);
    private int requests;
    private bool mixed, cacheable, malformed;
    private HttpStatusCode configCode = HttpStatusCode.OK, runtimeCode = HttpStatusCode.OK;
    private Action? during;
    private TaskCompletionSource? pause;
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static SquidConfigurationObservation Configuration()
    {
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("squid.service", ObservationSourceStatus.Succeeded, []),
            new("squid.configuration", ObservationSourceStatus.Succeeded, [])]);
        SquidDirectiveItem[] rows = [new(1, 1, 4, SquidDirectiveKind.Listener, "http_port", 3128),
            new(2, 2, 5, SquidDirectiveKind.Acl, "src", Group: 1),
            new(3, 1, 8, SquidDirectiveKind.Access, "deny", Conditions: [new(1, true)]),
            new(4, 1, 9, SquidDirectiveKind.Other, "access_log")];
        return new(SquidServiceState.Stopped, SquidAuthenticationSource.Undeclared,
            new(summary, rows.Select(row => new ObservedResource<SquidDirectiveItem>("squid.native",
                new string((char)('B' + row.Order), 64), "native", Revision, row,
                [new("edit", ActionAvailability.Denied, "read_only")])).ToArray()), Instance, Revision);
    }

    internal static SquidRuntimeObservation Runtime()
    {
        var empty = new SquidRecoveryEvidence(SquidJournalState.NoRecords, SquidMarkerState.Missing);
        var evidence = new SquidRecoveryInventory(new(SquidJournalState.Pending, SquidMarkerState.Present),
            empty, empty, SquidPublicationMatch.Diverged);
        var sample = new SquidRuntimeSample(SquidServiceState.Stopped, Instance, evidence, false);
        return new(SquidRuntimeObservation.Summarize(sample, DateTimeOffset.UtcNow), sample.Service,
            "not_observed", "not_observed", Instance, evidence, false);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Get || request.RequestUri?.Host != "fixture.invalid" ||
            request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" } || request.Content != null)
            throw new Exception("Unexpected Squid transport");
        requests++;
        var config = request.RequestUri.PathAndQuery == GatewayProxyRoutes.Configuration;
        if (!config && request.RequestUri.PathAndQuery != GatewayProxyRoutes.Status) throw new Exception("Unexpected route");
        if (!config && pause is { } wait)
        {
            started.TrySetResult();
            await wait.Task.WaitAsync(ct);
        }
        if (!config) during?.Invoke();
        var result = new HttpResponseMessage(config ? configCode : runtimeCode);
        if (!cacheable) result.Headers.CacheControl = new() { NoStore = true };
        result.Content = config ? JsonContent.Create(Configuration(), options: RelaxKonOsJsonOptions.Default) :
            JsonContent.Create(Runtime() with { InstanceRef = mixed ? Revision : Instance,
                Validation = malformed ? "passed" : "not_observed" }, options: RelaxKonOsJsonOptions.Default);
        return result;
    }

    internal static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.squid");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, TailscaleScopeAuthFixture>();
        var auth = (TailscaleScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "squid-observe.json"));
        using var handler = new SquidObservationChecks();
        using var http = new HttpClient(handler);
        using var lifetime = new CancellationTokenSource();
        IServerSquidObservation client = new ServerSquidObservationCapability(id, permissions,
            new ExternalServerConnection(memory.Capture(session)), http, lifetime.Token);
        Task<SquidWorkspaceObservation> Read() => client.ObserveAsync(default);
        async Task Reject<T>(Task task) where T : Exception
        {
            try { await task; }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        permissions.Granted.Add(AppPermissions.ServerProxyRead);
        await Reject<UnauthorizedAccessException>(Read());
        if (handler.requests != 0) throw new Exception("Proxy permission reached Squid");
        permissions.Granted.Add(AppPermissions.ServerSquidRead);
        var first = await Read();
        if (!client.IsCurrent(first) || client.IsCurrent(first with { }) || first.Configuration?.Directives.Items.Count != 4 ||
            first.Runtime?.Recovery?.CurrentFile != SquidPublicationMatch.Diverged)
            throw new Exception("Missing Squid observation");
        handler.mixed = true;
        await Reject<InvalidOperationException>(Read());
        if (client.IsCurrent(first)) throw new Exception("Old observation retained");
        handler.mixed = false;
        handler.cacheable = true;
        await Reject<JsonException>(Read());
        handler.cacheable = false;
        handler.malformed = true;
        await Reject<JsonException>(Read());
        handler.malformed = false;
        handler.runtimeCode = HttpStatusCode.Forbidden;
        await Reject<UnauthorizedAccessException>(Read());
        handler.runtimeCode = HttpStatusCode.ServiceUnavailable;
        if (await Read() is not { Runtime: null, Configuration: not null }) throw new Exception("Lost configuration");
        handler.runtimeCode = HttpStatusCode.OK;
        handler.configCode = HttpStatusCode.GatewayTimeout;
        if (await Read() is not { Runtime: not null, Configuration: null }) throw new Exception("Lost recovery evidence");
        handler.configCode = HttpStatusCode.OK;
        var pause = handler.pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = Read();
        await handler.started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        handler.pause = null;
        var latest = await Read();
        pause.SetResult();
        await Reject<InvalidOperationException>(late);
        if (!client.IsCurrent(latest)) throw new Exception("Late reply displaced latest Squid observation");
        handler.during = () => auth.Role = DeviceRole.Observer;
        await Reject<InvalidOperationException>(Read());
        handler.during = () => permissions.Granted.Remove(AppPermissions.ServerSquidRead);
        await Reject<InvalidOperationException>(Read());
        lifetime.Cancel();
        await Reject<OperationCanceledException>(Read());
        Console.WriteLine("PASS Squid desktop scoped reads, mixed instance rejection, partial evidence and supersession.");
    }
}
