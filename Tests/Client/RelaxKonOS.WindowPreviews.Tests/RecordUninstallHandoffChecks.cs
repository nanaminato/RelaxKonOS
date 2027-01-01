using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.App.ApplicationDeployments;
using RelaxKonOS.Client.Apps.ApplicationDeployments;
using RelaxKonOS.App.ProxyManager;
using RelaxKonOS.App.ProxyManager.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.App.Browser.ViewModels;
using RelaxKonOS.App.Browser.Views;
using RelaxKonOS.Client.Apps.Browser;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.App.Tunnels;
using RelaxKonOS.App.Tunnels.Views;
using RelaxKonOS.Client.Apps.Tunnels;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Client.Apps.Proxy;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

// Only called by isolated installation fixtures. Both streams are private,
// redirected pipes. Never send login material or approvals to a test log.
internal static class RecordUninstallHandoffChecks
{
    private sealed record Prior(Guid Id, string Plan);
    internal static async Task<int> NativeHistoryAsync(string address, string scenario, ISystemLanguage language)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.Host != "127.0.0.1" || uri.Port < 1024 || uri.PathAndQuery != "/" ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return 64;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(85));
        try
        {
            return scenario == "--linux-history-uninstall-handoff"
                ? await LinuxBrowserAsync(address, language, timeout.Token, history: true)
                : await RunAsync(address, scenario, language, timeout.Token);
        }
        catch (Exception) { return 149; } // Private pipe. Never print connection or approval details.
    }

    internal static async Task<int> RunAsync(string address, string scenario, ISystemLanguage language, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !Console.IsOutputRedirected || !Console.IsInputRedirected) return 64;
        var account = await Console.In.ReadLineAsync(ct);
        var password = await Console.In.ReadLineAsync(ct);
        if (account == null || !Regex.IsMatch(account, "^rkbook[a-f0-9]{12}$") ||
            password is not { Length: 44 } || !password.StartsWith("Aa1!", StringComparison.Ordinal)) return 64;
        var prior = JsonSerializer.Deserialize<Prior[]>(await Console.In.ReadLineAsync(ct) ?? "");
        var history = scenario == "--history-uninstall-handoff";
        var browser = history || scenario == "--bookmark-uninstall-handoff";
        var backups = scenario == "--backup-uninstall-handoff";
        var tunnels = scenario == "--tunnel-uninstall-handoff";
        if (browser ? prior is not { Length: 0 or 1 } : backups ? prior is not [{ Plan: "backup" }] : prior is not { Length: 0 or 2 }) return 64;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var session = new AuthSession(new RelaxKonOsClient(client), null!, null!);
        await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
            new(account, password, ClientPlatformKind.Windows, browser ? "browser-desktop" : backups ? "backup-desktop" : tunnels ? "tunnels-desktop" : "proxy-desktop", "1.0.1"), false, false, ct);
        if (browser) return await BrowserAsync(session, language, prior, ct, history);
        if (backups) return await BackupAsync(client, session, language, [prior[0].Id], ct);
        if (tunnels) return await TunnelsAsync(client, session, language, prior, ct);

        return await ProxyAsync(client, session, language, prior, ct);
    }

    internal static async Task<int> LinuxProxyAsync(string address, ISystemLanguage language, CancellationToken ct)
    {
        if (!Console.IsOutputRedirected || !Console.IsInputRedirected) return 64;
        var targets = (await Console.In.ReadLineAsync(ct))?.Split(' ');
        var secret = await Console.In.ReadLineAsync(ct);
        if (targets is not { Length: 2 } || !Guid.TryParseExact(targets[0], "D", out var profile) ||
            !Guid.TryParseExact(targets[1], "D", out var orphan) || profile == orphan || secret == null ||
            !Regex.IsMatch(secret, "^[A-Za-z0-9_-]{43}$")) return 64;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
        await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
            new("rktest", secret, ClientPlatformKind.Windows, "proxy-desktop", "1.0.1"), false, false, ct);
        Console.WriteLine("LOGIN");
        return await ProxyAsync(http, session, language, [], ct, [orphan, profile]);
    }

    private static async Task<int> ProxyAsync(HttpClient client, AuthSession session, ISystemLanguage language,
        Prior[] prior, CancellationToken ct, Guid[]? linuxTargets = null)
    {
        var app = new AppId("relaxkonos.proxy");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerProxyRead);
        permissions.Granted.Add(AppPermissions.ServerProxyManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"proxy-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(session));
        IServerProxy sdk = new ServerProxyCapability(app, permissions, connection,
            () => new RemoteProxyRepository(client, session, new HostElevationBroker(client, session, null!, memory)), ct);
        var profiles = await sdk.ListProfilesAsync(ct);
        if (linuxTargets == null && profiles.Count != 0 || (await sdk.ListSubscriptionsAsync(ct)).Count != 0) return 110;
        foreach (var row in prior)
        {
            var receipt = await sdk.GetProfileRemovalReceiptAsync(row.Plan, ct);
            if (receipt.ProfileId != row.Id || receipt.PlanId != row.Plan || receipt.Revision != 1) return 111;
        }

        var model = new ProxyManagerViewModel(sdk,
            (key, fallback) => ProxyManagerLocalization.Resolve(language, key, fallback), true, false);
        if (linuxTargets != null)
        {
            foreach (var row in profiles) model.Profiles.Add(row);
            if (profiles.Count != 2 || profiles.Any(p => p.IsActive) ||
                profiles.Single(p => p.Id == linuxTargets[1]).Name != "Selected") return 114;
            await model.CheckOrphansCommand.ExecuteAsync(null);
            if (model.OrphanedSubscriptions.Single().SubscriptionId != linuxTargets[0]) return 115;
            Console.WriteLine("INVENTORY");
        }
        else
        {
            foreach (var name in new[] { "Fixture A", "Fixture B" })
            {
                var profile = await sdk.CreateProfileAsync(name, "mihomo", ct);
                if (profile.IsActive || profile.Revision != 1) return 112;
                model.Profiles.Add(profile);
            }
        }
        var expected = linuxTargets ?? model.Profiles.Reverse().Select(p => p.Id).ToArray();
        bool Current() => connection.IsCurrent && connection.IsController && !ct.IsCancellationRequested;
        model.SelectUninstallAsync = items =>
        {
            ProxyUninstallItem[]? selection = null;
            var picker = ProxyUninstallDialogs.Picker(items, model.Labels, Current, rows => selection = rows, () => { });
            if (linuxTargets == null) Choose(picker);
            else Choose(picker, linuxTargets.Select(id => Array.FindIndex(items, item => item.Id == id)).ToArray());
            return Task.FromResult(selection);
        };
        model.ConfirmUninstallAsync = rows => Task.FromResult(Current() && rows.Select(row => row.Id).SequenceEqual(expected));
        string[]? revoked = null;
        if (linuxTargets != null)
        {
            model.ShowAuthorizationsAsync = grants =>
            {
                if (grants.Select(g => g.RecordId).SequenceEqual(expected))
                    revoked = grants.Select(g => g.AuthorizationId).ToArray();
                return Task.CompletedTask;
            };
            await model.PrepareUninstallCommand.ExecuteAsync(null);
            if (revoked == null || model.StatusText.Resolve() != model.Labels("proxy.uninstall_closed")) return 116;
            Console.WriteLine("REVOKED");
        }
        var submitted = false;
        model.ShowAuthorizationsAsync = async grants =>
        {
            if (!grants.Select(g => g.RecordId).SequenceEqual(expected)) return;
            var view = ProxyUninstallDialogs.Codes(grants, model.Labels, Current, () => { });
            submitted = await SubmitAsync(view, grants.Select(g => g.AuthorizationId),
                grants.Select(g => new Prior(g.RecordId, g.PlanId)), ct, linuxProxyRevoked: revoked);
        };
        await model.PrepareUninstallCommand.ExecuteAsync(null);
        if (linuxTargets != null && submitted)
        {
            if (model.StatusText.Resolve() != model.Labels("proxy.uninstall_uncertain")) return 117;
            Console.WriteLine("CLOSED");
        }
        model.InvalidateSession();
        return submitted ? 0 : 113;
    }

    internal static async Task<int> LinuxBrowserAsync(string address, ISystemLanguage language, CancellationToken ct, bool history)
    {
        if (!Console.IsOutputRedirected || !Console.IsInputRedirected ||
            await Console.In.ReadLineAsync(ct) != (history ? HistoryRemovalReview.Target : BookmarkRemovalReview.Target)) return 64;
        var secret = await Console.In.ReadLineAsync(ct);
        if (secret == null || !Regex.IsMatch(secret, "^[A-Za-z0-9_-]{43}$")) return 64;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
        await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
            new("rktest", secret, ClientPlatformKind.Windows, "browser-desktop", "1.0.1"), false, false, ct);
        Console.WriteLine("LOGIN");
        return await BrowserAsync(session, language, [], ct, history, linux: true);
    }

    private static async Task<int> BrowserAsync(AuthSession session, ISystemLanguage language, Prior[] prior, CancellationToken ct, bool history, bool linux = false)
    {
        using var http = new HttpClient(new AuthenticatedHttpHandler(session)
            { InnerHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false } });
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"browser-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(session));
        IBrowserData sdk = new ExternalBrowserData(new BrowserClient(http, session), connection);
        bool Current() => connection.IsCurrent && connection.IsController && !ct.IsCancellationRequested;
        var model = new BrowserViewModel(sdk, language);
        var retainedId = Guid.Empty;
        if (history)
        {
            model.SwitchToHistoryCommand.Execute(null);
            if (!Current() || (await sdk.ListHistoryAsync(ct: ct)).Count != 0) return 150;
            var bookmarks = await sdk.ListBookmarksAsync(ct: ct);
            const string neighbour = "https://retained.example/";
            if (prior.Length == 1)
            {
                var receipt = await sdk.GetHistoryRemovalReceiptAsync(prior[0].Plan, ct);
                if (receipt != new HistoryRemovalReceipt(prior[0].Plan, HistoryRemovalReview.Target, 2) ||
                    bookmarks is not [{ Url: neighbour, Title: "Retained" } keep] ||
                    keep.Id != prior[0].Id || keep.Id == Guid.Empty) return 151;
                await sdk.DeleteBookmarkAsync(keep.Id, ct);
                if ((await sdk.ListBookmarksAsync(ct: ct)).Count != 0) return 152;
            }
            else
            {
                if (bookmarks.Count != 0) return 153;
                retainedId = (await sdk.AddBookmarkAsync("Retained", neighbour, ct)).Id;
                if (retainedId == Guid.Empty) return 154;
            }
            foreach (var name in new[] { "first", "second" })
                model.History.Add(await sdk.RecordVisitAsync(name, $"https://{name}.example/", ct));
            // A second visit while the confirmation is open must not delete either entry.
            var revisited = false;
            model.ConfirmClearAsync = async (title, message, _) =>
            {
                if (!Current() || title != model.Text.Get("browser.clear_history") ||
                    message != model.Text.Format("browser.confirm_clear_history", 2)) return false;
                var entry = await sdk.RecordVisitAsync("first", "https://first.example/", ct);
                revisited = entry.Id == model.History[0].Id && entry.VisitCount == 2;
                return true;
            };
            await model.ClearHistoryCommand.ExecuteAsync(null);
            var saved = await sdk.ListHistoryAsync(ct: ct);
            if (!revisited || saved.Count != 2 || saved.Single(x => x.Id == model.History[0].Id).VisitCount != 2 ||
                model.StatusText.Resolve() != model.Text.Get("browser.status.history_clear_failed")) return 155;
        }
        else
        {
            if (!Current() || (await sdk.ListBookmarksAsync(ct: ct)).Count != 0) return 140;
            if (prior.Length == 1)
            {
                var result = await sdk.GetBookmarkRemovalReceiptAsync(prior[0].Plan, ct);
                if (result.PlanId != prior[0].Plan || result.Removed != 2 || result.DataId != BookmarkRemovalReview.Target) return 141;
            }

            foreach (var name in new[] { "first", "second" })
                model.Bookmarks.Add(await sdk.AddBookmarkAsync(name, $"https://{name}.example/", ct));
            var expected = model.Bookmarks.Select(row => row.Id).ToHashSet();
            if (expected.Count != 2 || !expected.SetEquals((await sdk.ListBookmarksAsync(ct: ct)).Select(row => row.Id))) return 142;
        }
        if (linux) Console.WriteLine("INVENTORY");
        var confirmations = 0;
        string? submittedPlan = null;
        model.ConfirmClearAsync = (title, message, action) => Task.FromResult(Current() &&
            (!history || title == model.Text.Get("browser.uninstall.history_title") &&
                message == model.Text.Format("browser.uninstall.history_confirm", 2) &&
                action == model.Text.Get("browser.uninstall.authorize")) && ++confirmations > 1);
        string? cancelled = null;
        var submitted = false;
        model.ShowUninstallAuthorizationAsync = async grant =>
        {
            if (!Current() || grant.Count != 2 || history != (grant is HistoryUninstallAuthorization)) return;
            // Prevent the one-time approval from appearing on the operator's screen.
            var window = new Window { Width = 610, Height = 472, ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
            var view = new BrowserAuthorizationView(grant, () => window.Close(), () => true) { DataContext = model };
            window.Content = view;
            window.Show();
            try
            {
                window.UpdateLayout();
                if (history && (window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle ||
                    handle.Handle == 0 || view.FindControl<SelectableTextBlock>("LinuxOption")!.Text != "--history-authorization" ||
                    view.FindControl<SelectableTextBlock>("WindowsOption")!.Text != "-HistoryAuthorization")) return;
                var field = view.FindControl<TextBox>("Code")!;
                if (!field.IsReadOnly || field.IsVisible || !string.IsNullOrEmpty(field.Text)) return;
                view.FindControl<CheckBox>("Reveal")!.IsChecked = true;
                if (!field.IsVisible || field.Text != grant.AuthorizationId) return;
                if (confirmations == 2)
                {
                    var value = field.Text;
                    view.FindControl<Button>("Revoke")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (!window.IsVisible && string.IsNullOrEmpty(field.Text)) cancelled = value;
                    return;
                }
                if (confirmations != 3 || cancelled == null || cancelled == field.Text || !Current()) return;
                submittedPlan = grant.PlanId;
                if (linux)
                {
                    var retained = history ? retainedId.ToString("N") + " " : "";
                    Console.WriteLine(retained + grant.PlanId + " " + cancelled + " " + field.Text);
                    Console.Out.Flush();
                    submitted = await Task.Run(() => Console.ReadLine(), ct).WaitAsync(ct) == "REMOVED";
                    return;
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    Codes = field.Text, Revoked = history ? cancelled : null, Rows = new[] { new Prior(retainedId, grant.PlanId) }
                }));
                Console.Out.Flush();
                submitted = await Task.Run(() => Console.ReadLine(), ct).WaitAsync(ct) == "completed";
            }
            finally { if (window.IsVisible) window.Close(); }
        };
        var command = history ? model.AuthorizeHistoryUninstallCommand : model.AuthorizeBookmarkUninstallCommand;
        await command.ExecuteAsync(null);
        if (confirmations != 1 || cancelled != null) return 143;
        await command.ExecuteAsync(null);
        if (cancelled == null) return 144;
        try
        {
            if (history) await sdk.RevokeHistoryUninstallAsync(cancelled, ct);
            else await sdk.RevokeBookmarkUninstallAsync(cancelled, ct);
            return 145;
        }
        catch (RelaxKonOsAuthException error) when (error.Status == 404) { }
        if (linux) Console.WriteLine("REVOKED");
        await command.ExecuteAsync(null);
        if ((linux || history) && submitted)
        {
            if (submittedPlan == null || model.StatusText.Resolve() != model.Text.Format("browser.uninstall.revoke_unconfirmed", submittedPlan))
                return 147;
            if (linux) Console.WriteLine("CLOSED");
        }
        return submitted ? 0 : 146;
    }

    internal static async Task<int> LinuxDeploymentAsync(string address, ISystemLanguage language, CancellationToken ct, bool volumes)
    {
        if (!Console.IsOutputRedirected || !Console.IsInputRedirected || !new Uri(address).IsLoopback) return 64;
        if (!Guid.TryParseExact(await Console.In.ReadLineAsync(ct), "D", out var expected)) return 64;
        var secret = await Console.In.ReadLineAsync(ct);
        if (secret == null || !Regex.IsMatch(secret, "^[A-Za-z0-9_-]{43}$")) return 64;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
        await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
            new("rktest", secret, ClientPlatformKind.Windows, "deployment-desktop", "1.0.1"), false, false, ct);
        Console.WriteLine("LOGIN");
        var app = new AppId("relaxkonos.application-deployments");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsRead);
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"deployment-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(session));
        IServerApplicationDeployments sdk = new ServerApplicationDeploymentsCapability(app, permissions, connection,
            new RemoteApplicationDeploymentClient(http, session), ct);
        bool Current() => connection.IsCurrent && connection.IsController && !ct.IsCancellationRequested;
        string Label(string key) => ApplicationDeploymentsLocalization.Resolve(language, key, key);
        var model = new ApplicationDeploymentsViewModel(sdk, new DeploymentTestPermissions(), Label)
            { CanTransferDescriptor = Current };
        await model.StartAsync();
        if (volumes)
        {
            if (!Current() || model.SelectedApplication != null || model.Applications.Count != 0) return 146;
            var name = (await sdk.ListRetainedVolumesAsync(ct)).Single().Name;
            if (name != "relaxkonos-ad-" + expected.ToString("N")[..12] + "-content" &&
                name != $"relaxkonos-ca-{expected:N}_content") return 146;
            var choices = 0;
            model.SelectRetainedVolumeAsync = rows =>
            {
                var row = rows.Single();
                if (row.ApplicationId != expected || row.Key != "content" || row.Name != name || row.LastAttempt != null) throw new InvalidDataException();
                RetainedVolumeDto? picked = null;
                var view = ApplicationDeploymentsPackageApp.VolumeDialog(rows, Label, item => picked = item);
                var window = new Window { Width = 620, Height = 456, Content = view };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    var items = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
                    if (!items.Contains(name) || !items.Contains(expected.ToString("D"))) throw new InvalidDataException();
                    view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Label("application_deployments.volumes.review")))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally { window.Close(); }
                if (picked != row) throw new InvalidDataException();
                if (++choices == 1) Console.WriteLine("INVENTORY");
                return Task.FromResult<RetainedVolumeDto?>(picked);
            };
            var prompts = 0;
            model.ConfirmAsync = message => Task.FromResult(Current() && message.Resolve().Contains(expected.ToString("D"))
                && message.Resolve().Contains(name) && ++prompts == 2);
            await model.ManageRetainedVolumesCommand.ExecuteAsync(null);
            if (model.HasError || prompts != 1 || (await sdk.ListRetainedVolumesAsync(ct)).Single().LastAttempt != null) return 147;
            Console.WriteLine("CANCELLED");
            await model.ManageRetainedVolumesCommand.ExecuteAsync(null);
            if (model.HasError || prompts != 2 || !model.StatusText.Resolve().Contains(name)) return 148;
            var result = (await sdk.ListRetainedVolumesAsync(ct)).Single().LastAttempt;
            if (result?.Outcome != RetainedVolumeOutcome.Removed || result.ApplicationId != expected ||
                result != await sdk.GetRetainedVolumeReceiptAsync(expected, "content", result.PlanId, ct)) return 149;
            Console.WriteLine(result.PlanId);
            return 0;
        }
        if (!Current() || model.SelectedApplication?.Id != expected || !model.ShowReinstallAction ||
            model.SelectedApplication.Name != "probe-template") return 141;
        Console.WriteLine("INVENTORY");
        model.ConfirmAsync = message => Task.FromResult(Current() && message.Resolve().Contains(expected.ToString("D"))
            && message.Resolve().Contains("probe-template"));
        string? cancelled = null;
        model.ShowCatalogGrantAsync = (grant, _) =>
        {
            cancelled = grant.AuthorizationId;
            return Task.CompletedTask;
        };
        await model.AuthorizeCatalogUninstallCommand.ExecuteAsync(null);
        if (cancelled == null) return 142;
        try { await sdk.RevokeCatalogUninstallAsync(cancelled, ct); return 143; }
        catch (ApplicationDeploymentClientException error) when (error.StatusCode == 404) { }
        Console.WriteLine("REVOKED");

        var submitted = false;
        model.ShowCatalogGrantAsync = async (grant, allowed) =>
        {
            if (grant.ApplicationId != expected || grant.AuthorizationId == cancelled || !allowed()) return;
            var view = ApplicationDeploymentsPackageApp.CatalogGrantDialog(grant, Label, allowed, () => { });
            submitted = await SubmitAsync(view, [grant.AuthorizationId], [new Prior(expected, grant.PlanId)], ct,
                includeRemotePlans: true);
        };
        await model.AuthorizeCatalogUninstallCommand.ExecuteAsync(null);
        if (!submitted) return 144;
        if (model.ErrorText.Resolve() != Label("application_deployments.uninstall_uncertain")) return 145;
        Console.WriteLine("CLOSED");
        return 0;
    }

    internal static async Task<int> RemoteBackupAsync(string address, ISystemLanguage language, CancellationToken ct)
    {
        if (!Console.IsOutputRedirected || !Console.IsInputRedirected) return 64;
        var target = (await Console.In.ReadLineAsync(ct))?.Split(' ');
        var secret = await Console.In.ReadLineAsync(ct);
        if (target is not { Length: 3 } || !Guid.TryParseExact(target[1], "D", out var application) ||
            secret == null || !(target[0] == "rktest" && Regex.IsMatch(secret, "^[A-Za-z0-9_-]{43}$") ||
                Regex.IsMatch(target[0], "^rkbook[a-f0-9]{12}$") && Regex.IsMatch(secret, "^Aa1![a-f0-9]{60}$"))) return 64;
        var ids = target[2].Split(',');
        if (ids.Length is not (1 or 2) || ids.Any(id => !Guid.TryParseExact(id, "D", out _))) return 64;
        var backups = ids.Select(Guid.Parse).ToArray();
        if (backups.Distinct().Count() != backups.Length) return 64;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
        await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
            new(target[0], secret, ClientPlatformKind.Windows, "backup-desktop", "1.0.1"), false, false, ct);
        Console.WriteLine("LOGIN");
        return await BackupAsync(http, session, language, backups, ct, application);
    }

    private static async Task<int> BackupAsync(HttpClient http, AuthSession session, ISystemLanguage language,
        Guid[] expected, CancellationToken ct, Guid? remoteApplication = null)
    {
        var app = new AppId("relaxkonos.application-deployments");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsRead);
        permissions.Granted.Add(AppPermissions.ServerApplicationDeploymentsManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"backup-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(session));
        IServerApplicationDeployments sdk = new ServerApplicationDeploymentsCapability(app, permissions, connection,
            new RemoteApplicationDeploymentClient(http, session), ct);
        bool Current() => connection.IsCurrent && connection.IsController && !ct.IsCancellationRequested;
        if (!Current()) return 130;
        string Label(string key) => ApplicationDeploymentsLocalization.Resolve(language, key, key);
        var model = new ApplicationDeploymentsViewModel(sdk, new DeploymentTestPermissions(), Label)
            { CanTransferDescriptor = Current };
        await model.StartAsync();
        if (model.SelectedApplication?.Model.Name != "backup-fixture") return 131;
        await model.RefreshDefinitionBackupsCommand.ExecuteAsync(null);
        if (expected.Any(id => model.DefinitionBackups.Count(item => item.Id == id) != 1) ||
            !remoteApplication.HasValue && model.DefinitionBackups.Count != 1 ||
            expected.Length == 2 && model.DefinitionBackups.Count != 3) return 132;
        if (remoteApplication.HasValue)
        {
            if (model.SelectedApplication.Id != remoteApplication.Value) return 136;
            Console.WriteLine("INVENTORY");
        }
        if (model.DefinitionBackups.Count == 1) model.SelectedBackup = model.DefinitionBackups.Single();
        model.PickBackupsAsync = (items, current) =>
        {
            DefinitionBackupRow[]? selection = null;
            var picker = ApplicationDeploymentsPackageApp.BackupPicker(items, Label, current, rows => selection = rows, () => { });
            Choose(picker, expected.Select(id => Array.FindIndex(items, row => row.Id == id)).ToArray(), items.Length);
            return Task.FromResult(selection);
        };
        var reviewed = 0;
        model.ConfirmAsync = message => Task.FromResult(Current() && reviewed < expected.Length &&
            message.Resolve().Contains(expected[reviewed++].ToString("D")));

        string[]? cancelled = null;
        model.ShowBackupGrantAsync = (grants, allowed) =>
        {
            if (allowed() && grants.Select(g => g.BackupId).SequenceEqual(expected))
                cancelled = grants.Select(g => g.AuthorizationId).ToArray();
            return Task.CompletedTask;
        };
        await model.AuthorizeBackupUninstallCommand.ExecuteAsync(null);
        if (cancelled == null || reviewed != expected.Length) return 133;
        foreach (var code in cancelled)
        {
            try { await sdk.RevokeDefinitionBackupUninstallAsync(code, ct); return 134; }
            catch (ApplicationDeploymentClientException error) when (error.StatusCode == 404) { }
        }
        if (remoteApplication.HasValue) Console.WriteLine("REVOKED");

        var submitted = false;
        reviewed = 0;
        model.ShowBackupGrantAsync = async (grants, allowed) =>
        {
            if (reviewed != expected.Length || !grants.Select(g => g.BackupId).SequenceEqual(expected) ||
                grants.Any(g => cancelled.Contains(g.AuthorizationId)) || !allowed()) return;
            var view = ApplicationDeploymentsPackageApp.BackupGrantDialog(grants, Label, allowed, () => { });
            submitted = await SubmitAsync(view, grants.Select(g => g.AuthorizationId).ToArray(),
                grants.Select(g => new Prior(g.BackupId, g.PlanId)).ToArray(), ct, remoteApplication.HasValue);
        };
        await model.AuthorizeBackupUninstallCommand.ExecuteAsync(null);
        if (!submitted) return 135;
        if (remoteApplication.HasValue)
        {
            if (model.ErrorText.Resolve() != Label("application_deployments.uninstall_uncertain")) return 137;
            Console.WriteLine("CLOSED");
        }
        return 0;
    }

    private static async Task<int> TunnelsAsync(HttpClient http, AuthSession session, ISystemLanguage language,
        Prior[] prior, CancellationToken ct)
    {
        var app = new AppId("relaxkonos.tunnels");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerTunnelsRead);
        permissions.Granted.Add(AppPermissions.ServerTunnelsManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"tunnels-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(session));
        using var authenticated = new HttpClient(new AuthenticatedHttpHandler(session)
        {
            InnerHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }
        });
        var transport = new RemoteTunnelClient(authenticated, session, new HostElevationBroker(http, session, null!, memory));
        IServerTunnels sdk = new ServerTunnelsCapability(app, permissions, connection, transport, ct);
        if ((await sdk.ListProfilesAsync(ct)).Count != 0 || (await sdk.ListAsync(ct)).Count != 0) return 120;
        foreach (var row in prior)
        {
            var operation = Guid.ParseExact(row.Plan, "D");
            var receipt = await sdk.GetRemovalReceiptAsync(operation, ct);
            if (receipt != new TunnelRemovalReceipt(operation, TunnelRemovalReview.Profile, row.Id, 2)) return 121;
        }
        var ids = new HashSet<Guid>();
        foreach (var name in new[] { "Fixture-A", "Fixture-B" })
        {
            var profile = await sdk.CreateProfileAsync(new(name, "127.0.0.1", 17099 + ids.Count, TunnelAuthKind.Token,
                TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null), ct);
            await sdk.SetProfileTokenAsync(profile.Id, new(Guid.NewGuid().ToString("N"), profile.Revision), ct);
            ids.Add(profile.Id);
        }

        bool Current() => connection.IsCurrent && connection.IsController && !ct.IsCancellationRequested;
        string Label(string key) => TunnelsLocalization.Resolve(language, key, key);
        using var model = new TunnelManagerViewModel(sdk, true, Label);
        await model.RefreshCommand.ExecuteAsync(null);
        if (model.Profiles.Count != 2 || model.Profiles.Any(p => !ids.Contains(p.Id) ||
            p.Revision != 2 || !p.TokenConfigured || p.Token != null)) return 122;
        var expected = model.Profiles.Reverse().Select(p => p.Id).ToArray();
        var stage = 123;
        model.SelectUninstallAsync = items =>
        {
            stage = 124;
            TunnelUninstallItem[]? selection = null;
            Choose(TunnelUninstallDialogs.Picker(items, Label, Current, rows => selection = rows, () => { }));
            return Task.FromResult(selection);
        };
        model.ConfirmUninstallAsync = rows =>
        {
            stage = 125;
            return Task.FromResult(Current() && rows.All(row => row.Target.DataId == TunnelRemovalReview.Profile) &&
                rows.Select(row => row.Target.RecordId).SequenceEqual(expected));
        };
        model.ShowAuthorizationsAsync = async grants =>
        {
            stage = 126;
            if (!grants.Select(g => g.RecordId).SequenceEqual(expected)) return;
            var view = TunnelUninstallDialogs.Codes(grants, Label, Current, () => { });
            if (await SubmitAsync(view, grants.Select(g => g.AuthorizationId),
                grants.Select(g => new Prior(g.RecordId, g.OperationId.ToString("D"))), ct)) stage = 0;
        };
        await model.PrepareUninstallCommand.ExecuteAsync(null);
        return stage;
    }

    internal static void Choose(Control picker, int[]? selected = null, int? expectedCount = null)
    {
        var window = new Window { Width = 610, Height = 460, Content = picker };
        window.Show();
        try
        {
            window.UpdateLayout();
            var boxes = picker.GetVisualDescendants().OfType<CheckBox>().ToArray();
            if (boxes.Length != (expectedCount ?? (selected == null ? 2 : 3)) || boxes.Any(box => box.IsChecked == true)) throw new InvalidDataException();
            foreach (var index in selected ?? [1, 0]) boxes[index].IsChecked = true;
            picker.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally { window.Close(); }
    }

    private static async Task<bool> SubmitAsync(Control view, IEnumerable<string> codes, IEnumerable<Prior> rows, CancellationToken ct,
        bool includeRemotePlans = false, string[]? linuxProxyRevoked = null)
    {
        var window = new Window { Width = 610, Height = 472, Content = view };
        window.Show();
        try
        {
            window.UpdateLayout();
            var field = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            if (!string.IsNullOrEmpty(field.Text)) return false;
            view.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            if (field.Text != string.Join(",", codes)) return false;
            // Read only from the actual control, never reconstruct the
            // command argument from a separate server response.
            if (linuxProxyRevoked != null)
            {
                Console.WriteLine(string.Join(" ", rows.Select(row => row.Plan).Concat(linuxProxyRevoked)) + " " +
                    field.Text!.Replace(',', ' '));
                Console.Out.Flush();
                return await Task.Run(() => Console.ReadLine(), ct).WaitAsync(ct) == "REMOVED";
            }
            if (includeRemotePlans)
            {
                Console.WriteLine(string.Join(",", rows.Select(row => row.Plan)) + " " + field.Text);
                Console.Out.Flush();
                return await Task.Run(() => Console.ReadLine(), ct).WaitAsync(ct) == "REMOVED";
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Codes = field.Text, Rows = rows.ToArray()
            }));
            Console.Out.Flush();
            return await Task.Run(() => Console.ReadLine(), ct).WaitAsync(ct) == "completed";
        }
        finally { window.Close(); }
    }
}
