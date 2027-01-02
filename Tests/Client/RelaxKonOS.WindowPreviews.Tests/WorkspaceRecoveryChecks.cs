using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Browser;
using RelaxKonOS.Client.Apps.ProcessGuardian;
using RelaxKonOS.Client.Apps.Proxy;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Workspace;

internal static class WorkspaceRecoveryChecks
{
    internal static IAuthSession Login()
    {
        var auth = DispatchProxy.Create<IAuthSession, WorkspaceLoginFixture>();
        var session = (WorkspaceLoginFixture)(object)auth;
        session.Role = DeviceRole.Controller;
        session.Login = new SessionDto(Guid.NewGuid(), auth.CurrentWorkspace!.Id, session.Hardware.Id,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SessionStatus.Active, auth.CurrentUser!.Id,
            "fixture", DateTimeOffset.UtcNow);
        return auth;
    }

    internal static async Task RunAsync()
    {
        var auth = Login();
        var session = (WorkspaceLoginFixture)(object)auth;
        var wire = new Wire();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = wire });
        var browser = new BrowserClient(http, auth);
        var guardian = new ProcessGuardianClient(http, auth);
        var proxy = new RemoteProxyRepository(http, auth, null!);
        var refreshes = 0;
        session.OnRefresh = () => refreshes++;
        async Task SingleSend(Func<Task> call)
        {
            var start = (wire.Count, refreshes);
            wire.Reject = true;
            try { await call(); throw new Exception("Unexpected recovery after rejection."); }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { }
            catch (RelaxKonOsAuthException e) when (e.Status == 401) { }
            if (wire.Count != start.Count + 1 || refreshes != start.refreshes + 1)
                throw new Exception("Refresh must not replay a write.");
        }
        await SingleSend(() => browser.RestoreBookmarksAsync(new([1])));
        await SingleSend(() => guardian.RestoreAsync(new([1])));
        await SingleSend(() => proxy.RestoreSubscriptionAsync(new([1], "https://fixture.invalid/", true)));
        await SingleSend(() => proxy.CloseConnectionAsync("item"));
        await SingleSend(() => guardian.ApplyActionAsync("worker", "restart"));
        wire.Reject = true;
        await guardian.ListWorkloadsAsync();
        wire.Reject = true;
        await proxy.RefreshAllSubscriptionsAsync();
        if (wire.Count != 9 || refreshes != 7 || wire.Keys.Count != 2 || wire.Keys[0] != wire.Keys[1])
            throw new Exception("Expected one read retry and an identical idempotency key.");
        Console.WriteLine("PASS Browser, Guardian and subscription restores, restart and close sent once. Reads and keyed refresh retried.");

        async Task Deny(Func<Task> call)
        {
            try { await call(); throw new Exception("Unexpected access."); }
            catch (InvalidOperationException) { }
            catch (ProxyRequestException e) when (e.ProblemCode == "proxy.session_changed") { }
        }
        session.Role = DeviceRole.Observer;
        await Deny(() => guardian.BackupAsync("worker"));
        await Deny(() => proxy.CloseConnectionAsync("item"));
        await Deny(() => proxy.GetSubscriptionDownloadOptionsAsync());
        await Deny(() => proxy.ListOrphanedSubscriptionsAsync());
        await Deny(() => proxy.GetSubscriptionContentAsync(Guid.NewGuid()));
        await Deny(() => proxy.GetSubscriptionRemovalReceiptAsync("plan"));
        await Deny(() => proxy.GetProfileRemovalReceiptAsync("plan"));
        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Role = DeviceRole.Observer;
        await Deny(() => guardian.RestoreAsync(new([1])));
        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Address = "https://other.invalid";
        await Deny(() => proxy.RestoreSubscriptionAsync(new([1], "https://fixture.invalid/", true)));
        session.Address = session.ServiceId;
        if (wire.Count != 9) throw new Exception("Unauthorized request reached the network.");
        session.Role = DeviceRole.Observer;
        await guardian.ListWorkloadsAsync();
        await proxy.ListSubscriptionsAsync();
        wire.OnSend = () => session.Login = session.Login! with { DeviceId = Guid.NewGuid() };
        await Deny(() => proxy.ListProfilesAsync());
        await Deny(() => guardian.ListWorkloadsAsync());
        if (wire.Count != 12) throw new Exception("Unexpected number of observer reads.");
        Console.WriteLine("PASS Guardian and proxy observer reads, privileged reads blocked, changed device, role and endpoint rejected.");
    }

    private sealed class Wire : HttpMessageHandler
    {
        public int Count;
        public bool Reject;
        public Action? OnSend;
        public List<string> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Count++;
            if (request.Headers.TryGetValues("Idempotency-Key", out var values)) Keys.Add(values.Single());
            OnSend?.Invoke();
            var rejected = Reject;
            Reject = false;
            return Task.FromResult(new HttpResponseMessage(rejected ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
            {
                Content = rejected ? JsonContent.Create(new { }) : values != null
                    ? JsonContent.Create(new ProxyOperationAcceptedDto(Guid.NewGuid())) : JsonContent.Create(Array.Empty<object>())
            });
        }
    }
}
