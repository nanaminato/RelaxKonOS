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
using RelaxKonOS.Protocol.Firewall;

internal static class FirewallObservationCapabilityChecks
{
    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.firewall");
        var grants = new Permission();
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var session = (EventAlertsAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "firewall-observation.json"));
        using var transport = new Reader();
        using var http = new HttpClient(transport);
        using var lifetime = new CancellationTokenSource();
        IServerFirewallObservation client = new ServerFirewallObservationCapability(id, grants,
            new ExternalServerConnection(memory.Capture(auth)), http, lifetime.Token);
        async Task Reject<T>() where T : Exception
        {
            try { await client.ObserveRulesAsync(); }
            catch (T) { return; }
            throw new Exception($"Expected {typeof(T).Name}");
        }
        await Reject<UnauthorizedAccessException>();
        grants.Read = true;
        var snapshot = await client.ObserveRulesAsync();
        if (transport.Calls != 1 || snapshot.Rules.Items.Single().Value.Ufw?.Port != "443")
            throw new Exception("Read-only permission or rule projection was lost");
        transport.ArrayResponse = true;
        await Reject<JsonException>();
        transport.ArrayResponse = false;
        transport.BeforeReturn = () => grants.Revision++;
        await Reject<UnauthorizedAccessException>();
        transport.BeforeReturn = () => session.ServiceId = "https://replacement.invalid";
        await Reject<InvalidOperationException>();
        await Reject<InvalidOperationException>();
        lifetime.Cancel();
        await Reject<OperationCanceledException>();
        if (transport.Calls != 4) throw new Exception("Denied call reached the network or old response was retried");
        Console.WriteLine("PASS Firewall SDK read scope, strict contract, revision change and stale connection.");
    }

    private sealed class Reader : HttpMessageHandler
    {
        internal int Calls;
        internal bool ArrayResponse;
        internal Action? BeforeReturn;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.Method != HttpMethod.Get || request.RequestUri?.Host != "fixture.invalid" ||
                request.RequestUri.PathAndQuery != FirewallApiRoutes.Rules || request.Content != null ||
                request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" })
                throw new Exception("Unexpected firewall request");
            BeforeReturn?.Invoke();
            var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("firewall.ufw", ObservationSourceStatus.Succeeded, [])]);
            var data = new FirewallRuleSet(new string('A', 64), new(summary, [
                new("firewall.ufw", new string('B', 64), "native", new string('C', 64),
                    new(1, null, "allow", "in", false, new("IPv4", "Anywhere", "Anywhere", "443", "tcp", null, null), null),
                    [new("update", ActionAvailability.Denied, "read_only"), new("remove", ActionAvailability.Denied, "read_only")])
            ]));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = ArrayResponse ? JsonContent.Create(Array.Empty<FirewallRuleDto>()) :
                    JsonContent.Create(data, options: RelaxKonOsJsonOptions.Default)
            });
        }
    }

    private sealed class Permission : IAppPermissionManager
    {
        internal long Revision;
        internal bool Read;
        public bool IsGranted(AppId id, string permission) =>
            id.Value == "relaxkonos.firewall" && permission == AppPermissions.ServerFirewallRead && Read;
        public long GetRevision(AppId id, string permission) => Revision;
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
    }
}
