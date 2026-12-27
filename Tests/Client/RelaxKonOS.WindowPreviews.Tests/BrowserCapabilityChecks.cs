using System.Reflection;
using System.Net;
using RelaxKonOS.Client.Apps.Browser;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Browser;

internal static class BrowserCapabilityChecks
{
    public static async Task RunAsync()
    {
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var session = (EventAlertsAuthFixture)(object)auth;
        var transport = DispatchProxy.Create<IBrowserData, BrowserCapabilityTransport>();
        var fixture = (BrowserCapabilityTransport)(object)transport;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "browser-memory.json"));
        IBrowserData data = new ExternalBrowserData(transport, new ExternalServerConnection(memory.Capture(auth)));
        await data.ClearHistoryAsync();
        var pending = data.ListHistoryAsync();
        session.ServiceId = "https://replacement.invalid";
        fixture.Pending.SetResult([]);
        await RejectAsync(() => pending);
        await RejectAsync(() => data.ClearHistoryAsync());
        if (fixture.Requests != 2) throw new InvalidOperationException("The old Browser contacted the replacement server.");
        Console.WriteLine("Browser SDK rejects stale reads and writes after a server change.");
        await VerifyTransportAsync();
    }

    private static async Task VerifyTransportAsync()
    {
        var auth = DispatchProxy.Create<IAuthSession, WorkspaceLoginFixture>();
        var session = (WorkspaceLoginFixture)(object)auth;
        session.Login = new SessionDto(Guid.NewGuid(), auth.CurrentWorkspace!.Id, session.Hardware.Id,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SessionStatus.Active, auth.CurrentUser!.Id,
            "fixture", DateTimeOffset.UtcNow);
        var wire = new BrowserWire();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = wire });
        var browser = new BrowserClient(http, auth);
        session.Role = DeviceRole.Observer;
        await browser.ListBookmarksAsync();
        await RejectAsync(() => browser.ReviewBookmarkRemovalAsync());
        await RejectAsync(() => browser.RemoveBookmarksAsync(new(new("x", BookmarkRemovalReview.Target,
            1, DateTimeOffset.UtcNow.AddMinutes(1), "proof"), BookmarkRemovalReview.Target)));
        await RejectAsync(() => browser.BackupBookmarksAsync());
        await RejectAsync(() => browser.RestoreBookmarksAsync(new BrowserBackup([1])));
        if (wire.Requests != 1) throw new InvalidOperationException("Observer request reached the network.");

        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Address = "https://new.invalid";
        await RejectAsync(() => browser.ClearHistoryAsync());
        if (wire.Requests != 1) throw new InvalidOperationException("Request followed a replaced transport.");

        session.Address = session.ServiceId;
        wire.Next = HttpStatusCode.Unauthorized;
        session.OnRefresh = () => session.Role = DeviceRole.Observer;
        await RejectAsync(() => browser.ClearHistoryAsync());
        if (wire.Requests != 2) throw new InvalidOperationException("Replay bypassed updated browser authority.");

        session.Role = DeviceRole.Controller;
        wire.OnSend = () => session.Login = session.Login! with { Id = Guid.NewGuid() };
        await RejectAsync(() => browser.ListHistoryAsync());
        if (wire.Requests != 3) throw new InvalidOperationException("Unexpected stale response retry.");
        await browser.ClearHistoryAsync();
        if (wire.Requests != 4) throw new InvalidOperationException("Fresh session was not usable.");
        Console.WriteLine("Browser HTTP rejects observer writes, endpoint drift, stale responses and downgraded retries.");
    }

    private sealed class BrowserWire : HttpMessageHandler
    {
        internal int Requests;
        internal Action? OnSend;
        internal HttpStatusCode Next = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host != "fixture.invalid" || request.Headers.Authorization?.Parameter != "fixture-token")
                throw new Exception("Unexpected browser transport binding.");
            Requests++;
            var status = Next;
            Next = HttpStatusCode.OK;
            OnSend?.Invoke();
            OnSend = null;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("[]") });
        }
    }

    private static async Task RejectAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Expected the Browser connection to be rejected.");
    }
}

public class BrowserCapabilityTransport : DispatchProxy
{
    internal int Requests { get; private set; }
    internal TaskCompletionSource<IReadOnlyList<HistoryEntryDto>> Pending { get; } = new();

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        Requests++;
        return method?.Name switch
        {
            nameof(IBrowserData.ListHistoryAsync) => Pending.Task,
            nameof(IBrowserData.ClearHistoryAsync) => Task.CompletedTask,
            _ => throw new NotSupportedException(method?.Name),
        };
    }
}

public class WorkspaceLoginFixture : EventAlertsAuthFixture
{
    internal DeviceDto Hardware { get; } = new(Guid.NewGuid(), "test", "windows", "1", null);
    internal SessionDto? Login;
    internal DeviceRole Role;
    internal string Address = "http://fixture.invalid";
    internal Action? OnToken;
    internal Action? OnRefresh;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case "get_AssignedRole": return Role;
            case "get_CurrentSession": return Login;
            case "get_CurrentDevice": return Hardware;
            case "get_EffectiveBaseUrl": return Address;
            case "GetAccessTokenAsync":
                if (args![1] != null) OnRefresh?.Invoke();
                OnToken?.Invoke();
                OnToken = null;
                return Task.FromResult<string?>("fixture-token");
            default: return base.Invoke(method, args);
        }
    }
}
