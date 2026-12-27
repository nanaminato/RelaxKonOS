using RelaxKonOS.App.WebServers;
using RelaxKonOS.AppSDK;
using System.Reflection;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.WebServers;

internal static class WebSiteReadRecoveryChecks
{
    public static void Run()
    {
        var client = DispatchProxy.Create<IServerWebServers, SiteEditorClient>();
        var stub = (SiteEditorClient)(object)client;
        var session = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        var vm = new WebServerManagerViewModel(client, null!, new WebServerWindowConnection(session), session.CurrentServer?.Platform, new FirewallTestPermissions(),
            new WebServerAuthorization(DispatchProxy.Create<IHostElevationBroker, SiteEditorElevation>()), CurrentNginxChecks.Language);
        var server = new WebServerDto("first", "nginx", WebServerType.Nginx, WebServerManagementMode.Integrated,
            "/nginx", "/nginx.conf", "test", DateTimeOffset.UtcNow, new(true, true, true));
        vm.ConfirmPublicationAsync = _ => Task.FromResult(true);
        VerifyDeletion(vm, stub, server);
        vm.SelectedServer = server;
        var original = Site("original", "first");
        vm.Sites.Add(original);
        vm.SiteName = "draft";
        vm.SiteRootPath = "/var/www";
        vm.SiteBindings.Add(new("example.test", 80));
        vm.BeginSiteEditing();
        stub.ReadSites = _ => Task.FromException<IReadOnlyList<WebServerSiteDto>?>(new IOException("Read failed"));
        vm.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.Sites.Contains(original) && vm.SiteName == "draft" && !vm.SiteFactsAvailable,
            "A failed site read retains the last list and draft while invalidating write facts.");
        Check(!vm.SaveSiteCommand.CanExecute(null) && !vm.DeleteSiteCommand.CanExecute(null),
            "Unavailable site facts disable writes.");
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>(null);
        vm.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.Sites.Contains(original) && vm.SiteStatusText.Resolve() == LocalizedText.Get("webservers.site.list_failed"),
            "A missing response is a read failure, not an empty list.");
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([original]);
        vm.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.SiteFactsAvailable && vm.SaveSiteCommand.CanExecute(null) && vm.SiteName == "draft",
            "Explicit refresh restores facts without replacing the draft.");

        var closed = 0;
        vm.CloseSiteEditorAsync = () => { closed++; return Task.CompletedTask; };
        stub.ReadSites = _ => Task.FromException<IReadOnlyList<WebServerSiteDto>?>(new IOException("Read failed"));
        var saving = vm.SaveSiteCommand.ExecuteAsync(null);
        var saved = Site("saved", "first") with { Name = "draft" };
        stub.Pending.SetResult(saved);
        PumpUntil(() => saving.IsCompleted);
        saving.GetAwaiter().GetResult();
        Check(closed == 1 && vm.Sites.Contains(saved) && vm.Sites.Contains(original)
            && vm.SelectedSite == saved && !vm.SiteFactsAvailable,
            "A successful receipt remains authoritative when the following refresh fails.");
        Check(vm.SiteStatusText.Resolve() == LocalizedText.Get("webservers.site.save_refresh_failed"),
            "Saved-but-refresh-failed feedback is preserved.");
        vm.SaveSiteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.Calls == 1, "A refresh failure cannot replay the confirmed save.");

        var delayed = new TaskCompletionSource<IReadOnlyList<WebServerSiteDto>?>();
        var second = Site("second-site", "second");
        stub.ReadSites = id => id == "first" ? delayed.Task : Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([second]);
        var reading = vm.RefreshSitesCommand.ExecuteAsync(null);
        vm.SelectedServer = server with { Id = "second" };
        delayed.SetResult([original]);
        PumpUntil(() => reading.IsCompleted);
        Check(vm.Sites.SequenceEqual([second]) && vm.SiteFactsAvailable,
            "A late read from the old instance cannot overwrite the new instance's facts.");
        VerifyUncertainSave();
        Console.WriteLine("Website read recovery checks passed.");
    }
    private static void VerifyUncertainSave()
    {
        var client = DispatchProxy.Create<IServerWebServers, SiteEditorClient>();
        var stub = (SiteEditorClient)(object)client;
        var auth = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        using var vm = new WebServerManagerViewModel(client, null!, new WebServerWindowConnection(auth), auth.CurrentServer?.Platform,
            new FirewallTestPermissions(), new WebServerAuthorization(DispatchProxy.Create<IHostElevationBroker, SiteEditorElevation>()),
            CurrentNginxChecks.Language);
        vm.ConfirmPublicationAsync = _ => Task.FromResult(true);
        vm.SelectedServer = new("first", "nginx", WebServerType.Nginx, WebServerManagementMode.Integrated,
            "/nginx", "/nginx.conf", "test", DateTimeOffset.UtcNow, new(true, true, true));
        vm.SiteName = "draft";
        vm.SiteRootPath = "/srv/draft";
        vm.SiteBindings.Add(new("draft.test", 80));
        vm.BeginSiteEditing();
        stub.Pending.SetException(new IOException());
        void Save() => vm.SaveSiteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        void Refresh() => vm.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Save();
        Save();
        Check(stub.Calls == 1 && !vm.SaveSiteCommand.CanExecute(null) && vm.HasSaveNotice &&
            vm.SiteName == "draft" && vm.SiteRootPath == "/srv/draft", "Lost response blocks duplicate writes and retains the draft.");
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>(null);
        Refresh();
        Check(!vm.SaveSiteCommand.CanExecute(null), "Failed reconciliation leaves save disabled.");
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([Site("created", "first") with { Name = "draft" }]);
        Refresh();
        Save();
        Check(stub.Calls == 1 && !vm.SaveSiteCommand.CanExecute(null) && vm.SiteName == "draft",
            "A matching remote site prevents a duplicate creation.");
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([]);
        Refresh();
        Check(stub.Calls == 1 && vm.SaveSiteCommand.CanExecute(null), "A clean read permits only an explicit retry.");
        stub.Pending = new();
        stub.Pending.SetResult(Site("wrong", "second"));
        Save();
        Check(stub.Calls == 2 && !vm.SaveSiteCommand.CanExecute(null) && vm.Sites.Count == 0,
            "A receipt for another server cannot confirm a save.");
        Refresh();
        vm.EndSiteEditing();
        var prior = Site("prior", "first");
        vm.SelectedSite = prior;
        vm.BeginSiteEditing();
        vm.SiteName = "draft";
        stub.Pending = new();
        stub.Pending.SetResult(null);
        Save();
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([prior with { UpdatedAt = prior.UpdatedAt.AddSeconds(1) }]);
        Refresh();
        Check(!vm.SaveSiteCommand.CanExecute(null) && vm.SiteName == "draft" && vm.SelectedSite?.Id == "prior",
            "A new remote revision cannot be overwritten after an empty save receipt.");
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([prior]);
        Refresh();
        stub.CurrentServerId = "second";
        Save();
        Check(stub.Calls == 3 && vm.SiteEditorTargetChanged && vm.SiteName == "draft",
            "A changed current Nginx prevents dispatch and leaves the draft readable.");
    }

    private static void VerifyDeletion(WebServerManagerViewModel vm, SiteEditorClient stub, WebServerDto server)
    {
        var site = Site("example", server.Id);
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([site]);
        vm.SelectedServer = server;
        vm.SelectedSite = site;
        var calls = 0;
        stub.Delete = (instance, id, request) =>
        {
            calls++;
            Check(instance == server.Id && id == site.Id && request.ExpectedUpdatedAt == site.UpdatedAt,
                "Deletion targets the confirmed revision.");
            return calls == 1 ? Task.FromException(new IOException()) : Task.CompletedTask;
        };
        string? prompt = null;
        vm.ConfirmSiteDeletionAsync = (_, message) => { prompt = message; return Task.FromResult(false); };
        Task Delete() => vm.DeleteSiteCommand.ExecuteAsync(null);
        Delete().GetAwaiter().GetResult();
        Check(prompt?.Contains("example.test") == true && prompt.Contains("/nginx") && calls == 0, "Cancel preserves the site.");
        var pending = new TaskCompletionSource<bool>();
        vm.ConfirmSiteDeletionAsync = (_, _) => pending.Task;
        var deleting = Delete();
        vm.SelectedSite = null;
        vm.SelectedSite = site;
        pending.SetResult(true);
        PumpUntil(() => deleting.IsCompleted);
        Check(calls == 0, "Reselecting invalidates the confirmation.");
        vm.ConfirmSiteDeletionAsync = (_, _) => Task.FromResult(true);
        stub.CurrentServerId = "other";
        Delete().GetAwaiter().GetResult();
        Check(calls == 0 && vm.SelectedServer is null, "Host selection changes prevent deletion.");
        stub.CurrentServerId = server.Id;
        vm.SelectedServer = server;
        vm.SelectedSite = site;
        Delete().GetAwaiter().GetResult();
        Check(calls == 1 && stub.ReceiptReads == 1 && !vm.DeleteSiteCommand.CanExecute(null) && vm.Sites.Contains(site), "Unknown result requires refresh.");
        vm.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        stub.ReadSites = _ => Task.FromException<IReadOnlyList<WebServerSiteDto>?>(new IOException());
        Delete().GetAwaiter().GetResult();
        Check(calls == 2 && !vm.SiteFactsAvailable && !vm.Sites.Contains(site)
            && vm.SiteStatusText.Resolve() == WebServerLocalization.Resolve(CurrentNginxChecks.Language, "webservers.site.delete_refresh_failed"),
            "Confirmed deletion survives a failed refresh.");
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([site]);
        vm.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.SelectedSite = site;
        stub.Delete = (_, _, _) =>
        {
            calls++;
            stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([]);
            return Task.FromException(new HttpRequestException());
        };
        stub.Lookup = id => Task.FromResult<NginxPublicationReceipt?>(new(id, "committed", true, null));
        Delete().GetAwaiter().GetResult();
        Check(calls == 3 && stub.ReceiptReads == 2 && vm.SiteFactsAvailable && !vm.Sites.Contains(site)
            && vm.SiteStatusText.Resolve() == WebServerLocalization.Resolve(CurrentNginxChecks.Language, "webservers.site.delete_succeeded"),
            "Lost withdrawal response is confirmed by the exact receipt and fresh absence without another write.");
        vm.SelectedServer = null;
        stub.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([]);
    }

    private static WebServerSiteDto Site(string id, string server)
        => new(id, server, id, [new("example.test", 80)], "/var/www", true, [], null, false, true, false, DateTimeOffset.UtcNow);
    private static void PumpUntil(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return condition(); }, 2000))
            throw new Exception("Site read recovery did not complete.");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
