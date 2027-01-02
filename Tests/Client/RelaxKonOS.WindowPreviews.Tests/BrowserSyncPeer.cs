using System.Reflection;
using RelaxKonOS.App.Browser.ViewModels;
using RelaxKonOS.Client.Apps.Browser;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Workspace;

// Only synthetic, short-lived tokens from the loopback Server test. No desktop account store.
public class BrowserSyncPeer : DispatchProxy
{
    private UserDto user = null!;
    private WorkspaceDto workspace = null!;
    private SessionDto login = null!;
    private DeviceDto device = null!;
    private string address = "", token = "";
    private DeviceRole role;

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_CurrentUser" => user,
        "get_CurrentSession" => login,
        "get_CurrentDevice" => device,
        "get_CurrentWorkspace" => workspace,
        "get_AssignedRole" => role,
        "get_State" => AuthSessionState.Authenticated,
        "get_EffectiveBaseUrl" or "get_ServiceId" => address,
        "GetAccessTokenAsync" => Task.FromResult(token),
        _ => throw new NotSupportedException(method?.Name)
    };

    internal static async Task<int> RunAsync()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 64;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        async Task<string> Read() => await Console.In.ReadLineAsync(ct) ?? throw new EndOfStreamException();
        var auth = DispatchProxy.Create<IAuthSession, BrowserSyncPeer>();
        var peer = (BrowserSyncPeer)(object)auth;
        var now = DateTimeOffset.UtcNow;
        var address = new Uri(await Read());
        if (address.Scheme != "http" || address.Host != "127.0.0.1" || address.Port < 1024 ||
            address.UserInfo.Length != 0 || address.PathAndQuery != "/" || address.Fragment.Length != 0) return 64;
        peer.address = address.AbsoluteUri;
        peer.user = new(Guid.Parse(await Read()), "owner", HostPlatformKind.Windows, "fixture", now, null);
        peer.workspace = new(Guid.Parse(await Read()), peer.user.Id, "test", WorkspaceState.Running, now, null);
        peer.device = new(Guid.Parse(await Read()), "test", "windows", "1", null);
        peer.login = new(Guid.Parse(await Read()), peer.workspace.Id, peer.device.Id, now, now, SessionStatus.Active, peer.user.Id, "fixture", now);
        peer.token = await Read();
        var writer = await Read() == "writer";
        peer.role = writer ? DeviceRole.Controller : DeviceRole.Observer;

        using var http = new HttpClient(new AuthenticatedHttpHandler(auth)
        {
            InnerHandler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }
        });
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"browser-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(auth));
        var sdk = new ExternalBrowserData(new BrowserClient(http, auth), connection);
        var model = new BrowserViewModel(sdk);
        Task Refresh() => model.RefreshWorkspaceAsync(() => connection.IsCurrent, ct);
        const string url = "https://sync.example/item";
        const string home = "https://sync.example/";
        await model.LoadAsync();
        if (model.Bookmarks.Count != 0 || model.History.Count != 0) return 71;
        Console.WriteLine("loaded");
        if (writer)
        {
            if (await Read() != "publish") return 72;
            var item = await sdk.AddBookmarkAsync("Cross-device", url, ct);
            await sdk.RecordVisitAsync("Visit", url, ct);
            await sdk.SaveSettingsAsync(new(home, BrowserLinkOpenTarget.HostBrowser, false), ct);
            var editor = model.CreateSettingsEditor(_ => { }, () => connection.IsCurrent, ct);
            BrowserBackup? backup = null;
            await editor.TransferAsync(file => { backup = file; return Task.FromResult(true); }, null);
            if (backup is null || editor.HasError) return 73;
            await sdk.DeleteBookmarkAsync(item.Id, ct);
            if (await sdk.FindBookmarkAsync(url, ct) != null) return 84;
            await editor.TransferAsync(null, () => Task.FromResult<BrowserBackup?>(backup));
            if (editor.HasError || model.Bookmarks.Count != 1 || model.Bookmarks[0].Id == item.Id) return 73;
            await Refresh();
            if (model.Bookmarks.Count != 1 || model.History.Count != 1) return 74;
            Console.WriteLine("published");
            if (await Read() != "revoked") return 75;
            try { await sdk.BackupBookmarksAsync(ct); return 76; }
            catch (RelaxKonOsAuthException e) when (e.Status == 403) { }
            peer.role = DeviceRole.Observer;
            await Refresh();
            if (model.Bookmarks.Count != 0 || model.History.Count != 0 || model.HomePage?.AbsoluteUri != "https://second.example/") return 77;
        }
        else
        {
            if (await Read() != "observe") return 78;
            await Refresh();
            if (model.Bookmarks is not [{ Url: url } bookmark] || model.History is not [{ Url: url } visit] ||
                model.HomePage?.AbsoluteUri != home || model.LinkOpenTarget != BrowserLinkOpenTarget.HostBrowser) return 79;
            if ((await sdk.FindBookmarkAsync(url, ct))?.Id != bookmark.Id) return 85;
            try { await sdk.DeleteBookmarkAsync(bookmark.Id, ct); return 80; }
            catch (WorkspaceSessionException) { }
            Console.WriteLine("observed");
            if (await Read() != "takeover") return 81;
            peer.role = DeviceRole.Controller;
            await sdk.DeleteBookmarkAsync(bookmark.Id, ct);
            await sdk.DeleteHistoryAsync(visit.Id, ct);
            await sdk.SaveSettingsAsync(new("https://second.example/"), ct);
        }
        Console.WriteLine("done");
        return 0;
    }
}
