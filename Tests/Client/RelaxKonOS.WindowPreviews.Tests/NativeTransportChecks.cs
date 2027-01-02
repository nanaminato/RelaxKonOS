using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Core.Applications;
using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.FileServices;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Workspace;

internal static class NativeTransportChecks
{
    public static async Task RunAsync()
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (WorkspaceLoginFixture)(object)auth;
        session.Address = "https://fixture.invalid";
        var wire = new Wire();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = wire });
        var nginx = new RemoteWebServerClient(http, auth);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"smb-{Guid.NewGuid():N}.json"));
        var smb = new RemoteFileServicesClient(http, auth, memory);
        var id = Guid.NewGuid();
        var change = new ApplyShareChange(id, "review", new(ShareChangeKind.RemoveDefinition, "share", "revision"));

        static async Task Denied(Func<Task> call)
        {
            try { await call(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Expected denial.");
        }
        session.Role = DeviceRole.Observer;
        await Denied(() => smb.GetShareOperationAsync(id));
        await Denied(() => smb.ListPendingShareOperationsAsync(null));
        await Denied(() => smb.ApplyShareChangeAsync(change));
        await Denied(() => nginx.ListRetainedNginxAsync());
        await Denied(() => nginx.TestConfigurationAsync("instance"));
        await Denied(() => nginx.CancelOperationAsync(id));
        await Denied(() => nginx.GetRetainedNginxReceiptAsync("plan"));
        if (wire.Count != 0) throw new Exception("Observer sent a management request.");
        await nginx.ListAsync();
        if (wire.Last != (HttpMethod.Get, WebServerApiRoutes.WebServers)) throw new Exception("Expected collection GET.");
        await smb.ListUsersAsync();
        wire.Code = HttpStatusCode.NotFound;
        try { await nginx.ListAsync(); throw new Exception("Missing inventory silently became empty."); }
        catch (WebServerApiException e) when (e.StatusCode == HttpStatusCode.NotFound) { }
        wire.OnSend = () => session.Address = "https://replacement.invalid";
        await Denied(() => nginx.GetStatusAsync("instance"));
        wire.OnSend = null;
        session.Address = "https://fixture.invalid";
        session.Role = DeviceRole.Controller;
        var files = new AppId("relaxkonos.file-services");
        var web = new AppId("relaxkonos.webservers");
        var fileGrants = new CertificateCapabilityChecks.Permission(files.Value);
        var webGrants = new CertificateCapabilityChecks.Permission(web.Value);
        var link = new ExternalServerConnection(memory.Capture(auth));
        fileGrants.Granted.UnionWith([AppPermissions.ServerFileServicesRead, AppPermissions.ServerFileServicesManage]);
        webGrants.Granted.UnionWith([AppPermissions.ServerWebServersRead, AppPermissions.ServerWebServersManage]);
        var shares = new ServerFileServicesCapability(files, fileGrants, link, smb, default);
        var sites = new ServerWebServersCapability(web, webGrants, link, nginx, null);
        async Task Revoke(CertificateCapabilityChecks.Permission grants, Func<Task> send)
        {
            session.OnToken = () => grants.Revision++;
            try { await send(); throw new Exception("Changed grant was accepted."); }
            catch (UnauthorizedAccessException) { }
        }
        await Revoke(fileGrants, () => shares.ApplyShareChangeAsync(change, default));
        await Revoke(webGrants, () => sites.ListRetainedNginxAsync(default));
        if (wire.Count != 4) throw new Exception("Stale request reached the network.");
        Console.WriteLine("PASS SMB and Nginx block dispatch after a grant change during token acquisition.");
        session.OnToken = () => session.Role = DeviceRole.Observer;
        await Denied(() => smb.ApplyShareChangeAsync(change));
        if (wire.Count != 4) throw new Exception("Unexpected stale call.");
        Console.WriteLine("PASS observer collection GET and SMB reads, management denials, missing inventory and stale status.");

        session.Role = DeviceRole.Controller;
        wire.Code = HttpStatusCode.Unauthorized;
        var refreshes = 0;
        session.OnRefresh = () => refreshes++;
        async Task Once(Func<Task> call, bool sensitive = false)
        {
            var before = wire.Count;
            var initial = refreshes;
            try { await call(); throw new Exception("Unexpected success."); }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { }
            if (wire.Count != before + 1 || refreshes != initial + 1 || sensitive && !wire.Skipped)
                throw new Exception("Replayed mutation or exposed credential body.");
        }
        await Once(() => smb.ApplyShareChangeAsync(change));
        await Once(() => smb.LifecycleAsync(SmbLifecycleAction.Restart));
        await Once(() => smb.SetSambaPasswordAsync("fixture", new("synthetic")), true);
        await Once(() => smb.ElevateAsync(new("fixture", "synthetic")), true);
        await Once(() => nginx.CancelOperationAsync(id));
        await Once(() => nginx.TestConfigurationAsync("instance"));
        await Once(() => nginx.RevokeRetainedNginxAsync(new("test")));
        if (memory.Capture(auth).Administrator != null) throw new Exception("Rejected elevation changed memory.");
        Console.WriteLine("PASS SMB and Nginx unkeyed writes sent once after 401. Credential capture disabled.");
    }

    private sealed class Wire : HttpMessageHandler
    {
        public int Count;
        public bool Skipped;
        public HttpStatusCode Code = HttpStatusCode.OK;
        public (HttpMethod, string) Last;
        public Action? OnSend;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            Last = (request.Method, request.RequestUri!.AbsolutePath);
            Skipped = request.Options.TryGetValue(NetworkDiagnosticsHandler.SkipRequestBodyCapture, out var skip) && skip;
            OnSend?.Invoke();
            return Task.FromResult(new HttpResponseMessage(Code)
            {
                Content = Code == HttpStatusCode.OK ? JsonContent.Create(Array.Empty<object>()) : JsonContent.Create(new { })
            });
        }
    }
}
