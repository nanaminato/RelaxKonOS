using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.App.ProxyManager;
using RelaxKonOS.App.ProxyManager.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Proxy;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

// Only called by the isolated Windows fixture. Both streams are private,
// redirected pipes. Never send login material or approvals to a test log.
internal static class ProxyUninstallHandoffChecks
{
    private sealed record Prior(Guid Id, string Plan);
    internal static async Task<int> RunAsync(string address, ISystemLanguage language, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !Console.IsOutputRedirected || !Console.IsInputRedirected) return 64;
        var account = await Console.In.ReadLineAsync(ct);
        var password = await Console.In.ReadLineAsync(ct);
        if (account == null || !Regex.IsMatch(account, "^rkbook[a-f0-9]{12}$") ||
            password is not { Length: 44 } || !password.StartsWith("Aa1!", StringComparison.Ordinal)) return 64;
        var prior = JsonSerializer.Deserialize<Prior[]>(await Console.In.ReadLineAsync(ct) ?? "");
        if (prior is not { Length: 0 or 2 }) return 64;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var session = new AuthSession(new RelaxKonOsClient(client), null!, null!);
        await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
            new(account, password, ClientPlatformKind.Windows, "proxy-desktop", "1.0.1"), false, false, ct);
        var app = new AppId("relaxkonos.proxy");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerProxyRead);
        permissions.Granted.Add(AppPermissions.ServerProxyManage);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"proxy-{Guid.NewGuid():N}.json"));
        var connection = new ExternalServerConnection(memory.Capture(session));
        IServerProxy sdk = new ServerProxyCapability(app, permissions, connection,
            () => new RemoteProxyRepository(client, session, new HostElevationBroker(client, session, null!, memory)), ct);
        if ((await sdk.ListProfilesAsync(ct)).Count != 0 || (await sdk.ListSubscriptionsAsync(ct)).Count != 0) return 110;
        foreach (var row in prior)
        {
            var receipt = await sdk.GetProfileRemovalReceiptAsync(row.Plan, ct);
            if (receipt.ProfileId != row.Id || receipt.PlanId != row.Plan || receipt.Revision != 1) return 111;
        }

        var model = new ProxyManagerViewModel(sdk,
            (key, fallback) => ProxyManagerLocalization.Resolve(language, key, fallback), true, false);
        foreach (var name in new[] { "Fixture A", "Fixture B" })
        {
            var profile = await sdk.CreateProfileAsync(name, "mihomo", ct);
            if (profile.IsActive || profile.Revision != 1) return 112;
            model.Profiles.Add(profile);
        }
        var expected = model.Profiles.Reverse().Select(p => p.Id).ToArray();
        bool Current() => connection.IsCurrent && connection.IsController && !ct.IsCancellationRequested;
        model.SelectUninstallAsync = items =>
        {
            ProxyUninstallItem[]? selection = null;
            var picker = ProxyUninstallDialogs.Picker(items, model.Labels, Current, rows => selection = rows, () => { });
            var window = new Window { Width = 610, Height = 460, Content = picker };
            window.Show();
            try
            {
                window.UpdateLayout();
                foreach (var box in picker.GetVisualDescendants().OfType<CheckBox>().Reverse()) box.IsChecked = true;
                picker.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return Task.FromResult(selection);
            }
            finally { window.Close(); }
        };
        model.ConfirmUninstallAsync = rows => Task.FromResult(Current() && rows.Select(row => row.Id).SequenceEqual(expected));
        var submitted = false;
        model.ShowAuthorizationsAsync = async grants =>
        {
            if (!grants.Select(g => g.RecordId).SequenceEqual(expected)) return;
            var view = ProxyUninstallDialogs.Codes(grants, model.Labels, Current, () => { });
            var window = new Window { Width = 610, Height = 472, Content = view };
            window.Show();
            try
            {
                window.UpdateLayout();
                var field = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                if (!string.IsNullOrEmpty(field.Text)) return;
                view.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                if (field.Text != string.Join(",", grants.Select(g => g.AuthorizationId))) return;
                // Read only from the actual control, never reconstruct the
                // command argument from a separate server response.
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    Codes = field.Text, Rows = grants.Select(g => new Prior(g.RecordId, g.PlanId)).ToArray()
                }));
                Console.Out.Flush();
                submitted = await Task.Run(() => Console.ReadLine(), ct).WaitAsync(ct) == "completed";
            }
            finally { window.Close(); }
        };
        await model.PrepareUninstallCommand.ExecuteAsync(null);
        model.InvalidateSession();
        return submitted ? 0 : 113;
    }
}
