using RelaxKonOS.Protocol.Common;
using System.Net.Http.Json;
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
        await data.ReviewHistoryRemovalAsync();
        var pending = data.ListHistoryAsync();
        session.ServiceId = "https://replacement.invalid";
        fixture.Pending.SetResult([]);
        await RejectAsync(() => pending);
        await RejectAsync(() => data.ReviewHistoryRemovalAsync());
        if (fixture.Requests != 2) throw new InvalidOperationException("The old Browser contacted the replacement server.");
        Console.WriteLine("Browser SDK rejects stale reads and writes after a server change.");
        await VerifyTransportAsync();
        await WorkspaceRecoveryChecks.RunAsync();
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
        var plan = $"uplan-{Guid.NewGuid():N}";
        await RejectAsync(() => browser.GetBookmarkRemovalReceiptAsync(plan));
        var history = new HistoryRemovalReview(plan, HistoryRemovalReview.Target, 3, DateTimeOffset.UtcNow.AddMinutes(1), "proof");
        var request = new HistoryRemovalRequest(history, history.DataId);
        await RejectAsync(() => browser.ReviewHistoryRemovalAsync());
        await RejectAsync(() => browser.RemoveHistoryAsync(request));
        await RejectAsync(() => browser.GetHistoryRemovalReceiptAsync(plan));
        var visits = "hst-" + new string('c', 64);
        await RejectAsync(() => browser.ReviewHistoryUninstallAsync());
        await RejectAsync(() => browser.AuthorizeHistoryUninstallAsync(request));
        await RejectAsync(() => browser.RevokeHistoryUninstallAsync(visits));
        var selection = "bkm-" + new string('b', 64);
        var review = new BookmarkRemovalReview(plan, BookmarkRemovalReview.Target, 7, DateTimeOffset.UtcNow.AddMinutes(2), "proof");
        var confirmation = new BookmarkRemovalRequest(review, BookmarkRemovalReview.Target);
        await RejectAsync(() => browser.ReviewBookmarkUninstallAsync());
        await RejectAsync(() => browser.AuthorizeBookmarkUninstallAsync(confirmation));
        await RejectAsync(() => browser.RevokeBookmarkUninstallAsync(selection));
        await RejectAsync(() => browser.ReviewBookmarkRemovalAsync());
        await RejectAsync(() => browser.RemoveBookmarksAsync(new(new("x", BookmarkRemovalReview.Target,
            1, DateTimeOffset.UtcNow.AddMinutes(1), "proof"), BookmarkRemovalReview.Target)));
        await RejectAsync(() => browser.BackupBookmarksAsync());
        await RejectAsync(() => browser.RestoreBookmarksAsync(new BrowserBackup([1])));
        if (wire.Requests != 1) throw new InvalidOperationException("Observer request reached the network.");

        session.Role = DeviceRole.Controller;
        session.OnToken = () => session.Address = "https://new.invalid";
        await RejectAsync(() => browser.RemoveHistoryAsync(request));
        if (wire.Requests != 1) throw new InvalidOperationException("Request followed a replaced transport.");

        session.Address = session.ServiceId;
        wire.Next = HttpStatusCode.Unauthorized;
        session.OnRefresh = () => session.Role = DeviceRole.Observer;
        await RejectAsync(() => browser.RemoveHistoryAsync(request));
        if (wire.Requests != 2) throw new InvalidOperationException("Replay bypassed updated browser authority.");

        session.Role = DeviceRole.Controller;
        wire.OnSend = () => session.Login = session.Login! with { Id = Guid.NewGuid() };
        await RejectAsync(() => browser.ListHistoryAsync());
        if (wire.Requests != 3) throw new InvalidOperationException("Unexpected stale response retry.");
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.HistoryRemovalReview, history);
        if (await browser.ReviewHistoryRemovalAsync() != history) throw new InvalidOperationException();
        if (wire.Requests != 4) throw new InvalidOperationException("Fresh session was not usable.");
        wire.OnSend = () => session.Role = DeviceRole.Observer;
        await RejectAsync(() => browser.GetBookmarkRemovalReceiptAsync(plan));
        if (wire.Requests != 5) throw new InvalidOperationException("Invalid management read count.");
        session.Role = DeviceRole.Controller;
        wire.Receipt = new(plan, BookmarkRemovalReview.Target, 7);
        if (await browser.GetBookmarkRemovalReceiptAsync(plan) != wire.Receipt || wire.Requests != 6)
            throw new InvalidOperationException("Receipt lookup lost its binding.");
        wire.Receipt = null;
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.UninstallReview, review);
        if (await browser.ReviewBookmarkUninstallAsync() != review) throw new InvalidOperationException();
        var authorization = new BookmarkUninstallAuthorization(plan, selection, review.Count, review.ExpiresAt);
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.UninstallAuthorize, authorization);
        if (await browser.AuthorizeBookmarkUninstallAsync(confirmation) != authorization ||
            authorization.ToString().Contains(selection)) throw new InvalidOperationException();
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.UninstallRevoke, null);
        await browser.RevokeBookmarkUninstallAsync(selection);
        try { await browser.RevokeBookmarkUninstallAsync(selection + "/other"); throw new InvalidOperationException(); }
        catch (ArgumentException) { }
        if (wire.Requests != 9) throw new InvalidOperationException("Unexpected authorization request count.");
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.HistoryUninstallReview, history);
        if (await browser.ReviewHistoryUninstallAsync() != history) throw new InvalidOperationException();
        var historyGrant = new HistoryUninstallAuthorization(plan, visits, history.Count, history.ExpiresAt);
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.HistoryUninstallAuthorize, historyGrant);
        if (await browser.AuthorizeHistoryUninstallAsync(request) != historyGrant ||
            historyGrant.ToString().Contains(visits)) throw new InvalidOperationException();
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.HistoryUninstallRevoke, null);
        await browser.RevokeHistoryUninstallAsync(visits);
        try { await browser.RevokeHistoryUninstallAsync(selection); throw new InvalidOperationException(); }
        catch (ArgumentException) { }
        if (wire.Requests != 12) throw new InvalidOperationException("Unexpected history authorization request count.");
        var cleared = new HistoryRemovalReceipt(plan, history.DataId, history.Count);
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.HistoryRemovalApply, cleared);
        if (await browser.RemoveHistoryAsync(request) != cleared) throw new InvalidOperationException();
        wire.Expect = (HttpMethod.Get, BrowserApiRoutes.HistoryRemovalReceipt.Replace("{planId}", plan), cleared);
        if (await browser.GetHistoryRemovalReceiptAsync(plan) != cleared) throw new InvalidOperationException();
        wire.NoReferrer = false;
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.HistoryRemovalReview, history);
        try { await browser.ReviewHistoryRemovalAsync(); throw new InvalidOperationException(); }
        catch (InvalidDataException) { }
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.UninstallRevoke, null);
        try { await browser.RevokeBookmarkUninstallAsync(selection); throw new InvalidOperationException(); }
        catch (InvalidDataException) { }
        session.Role = DeviceRole.Observer;
        const string unsafeAddress = "https://user:password@fixture.invalid/";
        foreach (Func<Task> operation in new Func<Task>[]
        {
            () => browser.FindBookmarkAsync(unsafeAddress),
            () => browser.AddBookmarkAsync("unsafe", unsafeAddress),
            () => browser.RecordVisitAsync("unsafe", unsafeAddress),
            () => browser.SaveSettingsAsync(BrowserSettingsDto.Default with { HomePage = unsafeAddress })
        })
        {
            try { await operation(); throw new InvalidOperationException("Credential URL accepted."); }
            catch (ArgumentException) { }
        }
        const string exact = "https://fixture.invalid/page%20one?private=value#part";
        var found = new BookmarkDto(Guid.NewGuid(), auth.CurrentUser!.Id, "one", exact, DateTimeOffset.UtcNow);
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.BookmarkLookup, new BookmarkLookupResult(found));
        if (await browser.FindBookmarkAsync(exact) != found) throw new InvalidOperationException("Lookup failed.");
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.BookmarkLookup, new BookmarkLookupResult(null));
        if (await browser.FindBookmarkAsync(exact) != null) throw new InvalidOperationException("Missing lookup returned an item.");
        wire.Expect = (HttpMethod.Post, BrowserApiRoutes.BookmarkLookup, new BookmarkLookupResult(found with { Url = "https://other.invalid/" }));
        try { await browser.FindBookmarkAsync(exact); throw new InvalidOperationException("Mismatched lookup accepted."); }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS Browser observer exact lookup uses body only, handles missing and rejects mismatched result.");
        Console.WriteLine("PASS Browser uninstall scoped POST revocation in body only, observer and missing policy rejected.");
        Console.WriteLine("Browser HTTP verified scoped receipt GET, rejected observer access, endpoint drift and stale responses.");
    }

    private sealed class BrowserWire : HttpMessageHandler
    {
        internal (HttpMethod Method, string Route, object? Result)? Expect;
        internal BookmarkRemovalReceipt? Receipt;
        internal bool NoReferrer = true;
        internal int Requests;
        internal Action? OnSend;
        internal HttpStatusCode Next = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host != "fixture.invalid" || request.Headers.Authorization?.Parameter != "fixture-token")
                throw new Exception("Unexpected browser transport binding.");
            Requests++;
            if (Expect is { } step)
            {
                Expect = null;
                if (request.Method != step.Method || request.RequestUri.PathAndQuery != step.Route ||
                    (request.Content != null) != (step.Route is BrowserApiRoutes.BookmarkLookup or BrowserApiRoutes.UninstallAuthorize or BrowserApiRoutes.UninstallRevoke or
                        BrowserApiRoutes.HistoryUninstallAuthorize or BrowserApiRoutes.HistoryUninstallRevoke or BrowserApiRoutes.HistoryRemovalApply))
                    throw new InvalidOperationException("Unexpected uninstall request.");
                if (step.Route == BrowserApiRoutes.BookmarkLookup)
                {
                    var lookup = await request.Content!.ReadFromJsonAsync<BookmarkLookupRequest>(ct);
                    if (lookup?.Url != "https://fixture.invalid/page%20one?private=value#part" || lookup.ToString().Contains("private"))
                        throw new InvalidOperationException("Lookup body or diagnostics changed.");
                }
                if (step.Route is BrowserApiRoutes.UninstallRevoke or BrowserApiRoutes.HistoryUninstallRevoke)
                {
                    var body = await request.Content!.ReadFromJsonAsync<RevokeUninstallRequest>(ct);
                    var expectedId = step.Route == BrowserApiRoutes.UninstallRevoke
                        ? "bkm-" + new string('b', 64) : "hst-" + new string('c', 64);
                    if (body?.AuthorizationId != expectedId || body.ToString().Contains(body.AuthorizationId))
                        throw new InvalidOperationException("Wrong revocation body.");
                }
                var response = step.Result == null ? new HttpResponseMessage(HttpStatusCode.NoContent) :
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(step.Result) };
                response.Headers.CacheControl = new() { NoStore = true };
                if (NoReferrer) response.Headers.Add("Referrer-Policy", "no-referrer");
                return response;
            }
            if (Receipt is { } receipt)
            {
                if (request.Method != HttpMethod.Get || request.Content != null ||
                    request.RequestUri.AbsolutePath != BrowserApiRoutes.RemovalReceipt.Replace("{planId}", receipt.PlanId))
                    throw new InvalidOperationException("Unexpected receipt request.");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(receipt) };
            }
            var status = Next;
            Next = HttpStatusCode.OK;
            OnSend?.Invoke();
            OnSend = null;
            return new HttpResponseMessage(status) { Content = new StringContent("[]") };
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
            nameof(IBrowserData.ReviewHistoryRemovalAsync) => Task.FromResult(new HistoryRemovalReview(
                $"uplan-{Guid.NewGuid():N}", HistoryRemovalReview.Target, 1, DateTimeOffset.UtcNow.AddMinutes(1), "proof")),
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
    internal string AccessToken = "fixture-token";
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
                return Task.FromResult<string?>(AccessToken);
            default: return base.Invoke(method, args);
        }
    }
}
