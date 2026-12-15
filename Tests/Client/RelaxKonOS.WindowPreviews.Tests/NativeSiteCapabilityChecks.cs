using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;

internal static class NativeSiteCapabilityChecks
{
    private sealed class Wire : HttpMessageHandler
    {
        internal Func<HttpRequestMessage, HttpResponseMessage> Reply = _ => throw new Exception("Unexpected dispatch.");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != "fixture-token") throw new Exception("Missing authentication.");
            return Task.FromResult(Reply(request));
        }
    }

    private sealed class Broker(string instance) : IHostElevationBroker
    {
        internal int Grants;
        public async Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
            CancellationToken cancellationToken)
        {
            if (target != instance || capability != HostElevationCapability.NginxConfigurationWrite) throw new Exception("Wrong target.");
            try { return await operation(); }
            catch (WebServerApiException error) when (HostElevationBroker.IsGrantRequired(error))
            {
                Grants++;
                return await operation();
            }
        }
        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    internal static void Run()
    {
        static void Reject<T>(Func<Task> task) where T : Exception
        {
            try { task().GetAwaiter().GetResult(); }
            catch (T) { return; }
            throw new Exception(typeof(T).Name + " expected.");
        }
        static HttpResponseMessage Reply(object value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = JsonContent.Create(value, options: RelaxKonOsJsonOptions.Default) };
        var instance = "ni_" + new string('1', 64);
        var site = "ns_" + new string('2', 64);
        var intent = new SiteChangeIntent(SiteChangeKind.Delete, new string('3', 64), site);
        var preview = new SiteChangePreview("nr_" + new string('4', 80), DateTimeOffset.UtcNow.AddMinutes(5),
            intent.ExpectedRevision!, 2, 6, [new("Delete", null, null, true)], true);
        var request = new ApplySiteChangeRequest(Guid.NewGuid(), preview.ReviewId, intent);
        var result = new SiteChangeResult(request.OperationId, SiteChangeOutcome.Verified, "Verified", true, true, true, true, true);
        var app = new AppId("relaxkonos.webservers");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var session = (EventAlertsAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "native-site-memory.json"));
        var wire = new Wire();
        using var http = new HttpClient(wire);
        var broker = new Broker(instance);
        var api = new NativeWebSitesCapability(app, permissions, new ExternalServerConnection(memory.Capture(auth)), http, broker);
        Reject<UnauthorizedAccessException>(() => api.ListSitesAsync(instance, default));
        permissions.Granted.Add(AppPermissions.ServerWebServersRead);
        Reject<UnauthorizedAccessException>(() => api.PreviewSiteChangeAsync(instance, intent, default));
        permissions.Granted.Add(AppPermissions.ServerWebServersManage);
        wire.Reply = _ => Reply(preview with { Differences = [new("Root", "hidden", null, true)] });
        Reject<JsonException>(() => api.PreviewSiteChangeAsync(instance, intent, default));
        wire.Reply = _ => Reply(preview);
        if (api.PreviewSiteChangeAsync(instance, intent, default).GetAwaiter().GetResult().ReviewId != preview.ReviewId)
            throw new Exception("Missing review.");
        Reject<ArgumentException>(() => api.ApplySiteChangeAsync(instance, request, default));
        Reject<ArgumentException>(() => api.DeleteSiteAsync(instance, "other", request, default));
        var calls = 0;
        wire.Reply = message =>
        {
            var sent = message.Content!.ReadFromJsonAsync<ApplySiteChangeRequest>(RelaxKonOsJsonOptions.Default).GetAwaiter().GetResult();
            if (message.Method != HttpMethod.Delete || message.RequestUri!.AbsolutePath != WebServerApiRoutes.SiteById
                .Replace("{id}", instance).Replace("{siteId}", site) || sent != request) throw new Exception("Changed delete intent.");
            return ++calls == 1 ? Reply(new { problemCode = "webserver.elevation_required" }, HttpStatusCode.Forbidden) : Reply(result);
        };
        if (api.DeleteSiteAsync(instance, site, request, default).GetAwaiter().GetResult() != result || broker.Grants != 1 || calls != 2)
            throw new Exception("A scoped elevation must reuse the reviewed operation.");
        wire.Reply = _ => Reply(result with { Outcome = SiteChangeOutcome.Rejected, Switched = false }, HttpStatusCode.Forbidden);
        if (api.DeleteSiteAsync(instance, site, request, default).GetAwaiter().GetResult().Outcome != SiteChangeOutcome.Rejected
            || broker.Grants != 1) throw new Exception("An operation receipt must not trigger an elevation retry.");
        wire.Reply = _ => Reply(result with { ProbePassed = null });
        Reject<JsonException>(() => api.GetSiteChangeAsync(request.OperationId, default));
        wire.Reply = _ => Reply(result with { OperationId = Guid.NewGuid() });
        Reject<InvalidDataException>(() => api.GetSiteChangeAsync(request.OperationId, default));
        wire.Reply = _ => { permissions.Granted.Remove(AppPermissions.ServerWebServersManage); return Reply(preview); };
        Reject<UnauthorizedAccessException>(() => api.PreviewSiteChangeAsync(instance, intent, default));
        wire.Reply = _ => { session.ServiceId = "https://other.invalid"; return Reply(result); };
        Reject<UnauthorizedAccessException>(() => api.GetSiteChangeAsync(request.OperationId, default));
    }
}
