using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.App.WebServers;
using RelaxKonOS.App.WebServers.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

internal static class NginxRemovalHandoffChecks
{
    // All secrets and selections travel over inherited private pipes. Return only stage numbers on failure.
    internal static async Task<int> RunAsync(string address, ShellSettings settings, ISystemLanguage language, bool linux)
    {
        if (!OperatingSystem.IsWindows() || !Console.IsInputRedirected || !Console.IsOutputRedirected ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port < 1024 ||
            uri.Host != "127.0.0.1" || uri.PathAndQuery != "/" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return 64;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var stage = 170;
        var canvas = new Canvas { Width = 1280, Height = 900 };
        var host = new Window { Content = canvas, Width = 1280, Height = 900, ShowInTaskbar = false, ShowActivated = false, Opacity = 0 };
        try
        {
            var account = await Console.In.ReadLineAsync(ct);
            var password = await Console.In.ReadLineAsync(ct);
            var pin = await Console.In.ReadLineAsync(ct);
            var rawId = await Console.In.ReadLineAsync(ct);
            var parts = rawId?.Split('|');
            if (account == null || password == null) return 64;
            if (linux ? account != "rktest" || !Regex.IsMatch(password, @"\A[A-Za-z0-9_-]{43}\z")
                      : !Regex.IsMatch(account, @"\Arkbook[a-f0-9]{12}\z") || password.Length != 44 ||
                        !password.StartsWith("Aa1!", StringComparison.Ordinal)) return 64;
            if (parts is not { Length: 1 or 3 } || !Guid.TryParseExact(parts[0], "D", out var id) || id == Guid.Empty ||
                pin is not { Length: 64 } || !pin.All(char.IsAsciiHexDigitUpper)) return 64;
            using var http = new HttpClient(new HttpClientHandler
            {
                UseProxy = false, AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.GetCertHashString(HashAlgorithmName.SHA256) == pin
            }) { Timeout = TimeSpan.FromSeconds(20) };
            var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
            stage = 171;
            await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
                new(account, password, ClientPlatformKind.Windows, "nginx-retained-desktop", "1.0.4"), false, false, ct);
            var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"nginx-retained-{Guid.NewGuid():N}.json"));
            if (!new ExternalServerConnection(memory.Capture(session)).IsController) return 172;
            if (linux) Console.WriteLine("LOGIN");
            stage = 173;
            var permissions = new CertificateCapabilityChecks.Permission("relaxkonos.webservers");
            permissions.Granted.UnionWith([AppPermissions.ServerWebServersRead, AppPermissions.ServerWebServersManage]);
            var navigation = new PackageNavigationProbe(permissions) { Accept = true };
            var windows = new RelaxKonOS.WindowManager.WindowManager();
            windows.Attach(canvas);
            host.Show();
            if (host.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle || handle.Handle == 0) return 174;
            var factory = new ExternalAppContextFactory(permissions, navigation, language, settings, null!, session,
                null!, windows, null!, new ExplorerClient(http, session, memory), new SshDesktopSession(null!, settings), null!, null!, null!,
                null!, navigation, memory, null!, null!, null!, null!, webServers: new RemoteWebServerClient(http, session));
            var entry = new WebServerPackageApp();
            var context = factory.Create(entry.Manifest);
            stage = 175;
            await entry.ActivateAsync(context, ct);
            host.UpdateLayout();
            if (windows.Windows.Single().View.Content is not WebServerManagerWorkspace { DataContext: WebServerManagerViewModel vm } workspace ||
                !vm.ShowRetention || vm.IsLinuxServer != linux) return 176;
            var panel = workspace.GetVisualDescendants().OfType<Expander>().Single(e => e.IsVisible);
            panel.IsExpanded = true;
            host.UpdateLayout();
            Button Action(object command) => panel.GetVisualDescendants().OfType<Button>().Single(b => b.Command == command);
            stage = 177;
            if (!Action(vm.LoadRetainedCommand).IsEnabled || !Action(vm.CheckRetentionReceiptCommand).IsEnabled) return stage;
            await vm.LoadRetainedCommand.ExecuteAsync(null).WaitAsync(ct);
            if (parts.Length == 3)
            {
                if (vm.RetainedTrees.Count != 0 || !BrowserApiRoutes.IsRemovalPlanId(parts[1])) return 198;
                if (linux && !Regex.IsMatch(parts[2], @"\A[A-F0-9]{64}\z")) return 198;
                vm.RetentionPlan = parts[1];
                await vm.CheckRetentionReceiptCommand.ExecuteAsync(null).WaitAsync(ct);
                if (!vm.RetentionNotice.Contains(parts[0]) || !vm.RetentionNotice.Contains(parts[2])) return 199;
                Console.WriteLine(linux ? "VERIFIED" : "{\"Verified\":true}");
                Console.Out.Flush();
                return 0;
            }
            var tree = vm.RetainedTrees.Single();
            if (tree.Id != id || tree.Recovery != null || vm.RetainedTree != null) return 178;
            if (linux) Console.WriteLine("INVENTORY");
            var picker = panel.GetVisualDescendants().OfType<ComboBox>().Single();
            picker.SelectedIndex = 0;
            host.UpdateLayout();
            if (vm.RetainedTree != tree || !Action(vm.HandoffRetentionCommand).IsEnabled) return 179;
            int confirmations = 0;
            vm.ConfirmServiceActionAsync = (_, message) =>
            {
                if (!message.Contains(tree.Revision) || !message.Contains(parts[0])) throw new InvalidDataException();
                return Task.FromResult(++confirmations != 1);
            };
            var command = vm.HandoffRetentionCommand;
            await command.ExecuteAsync(null).WaitAsync(ct);
            if (confirmations != 1 || windows.Windows.Count != 1 || vm.RetentionPlan.Length != 0) return 180;
            string? revoked = null;
            for (var attempt = 2; attempt <= 3; attempt++)
            {
                stage = attempt == 2 ? 181 : 191;
                var issuing = command.ExecuteAsync(null);
                while (!issuing.IsCompleted && windows.Windows.Count == 1) await Task.Delay(40, ct);
                if (confirmations != attempt || issuing.IsCompleted || windows.Windows.Count != 2 ||
                    !BrowserApiRoutes.IsRemovalPlanId(vm.RetentionPlan)) return stage;
                stage++;
                host.UpdateLayout();
                var view = (Control)windows.Windows.Single(w => w.IsModalDialog).View.Content!;
                var labels = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
                var option = vm.IsLinuxServer ? "--nginx-retention-authorization" : "-NginxRetentionAuthorization";
                if (!labels.Any(t => t?.Contains(option) == true) ||
                    !labels.Any(t => t?.Contains(tree.Revision) == true) ||
                    !labels.Any(t => t?.Contains(vm.RetentionPlan) == true)) return stage;
                var field = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                if (field.IsVisible || !string.IsNullOrEmpty(field.Text)) return stage;
                view.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                var code = field.Text;
                if (!field.IsVisible || !WebServerApiRoutes.IsRetainedAuthorization(code) || code![4..36] != id.ToString("N")) return stage;
                if (attempt == 3)
                {
                    if (revoked == null || revoked == code) return 193;
                    Console.WriteLine(linux ? $"{vm.RetentionPlan} {revoked} {code}"
                        : JsonSerializer.Serialize(new { Code = code, Revoked = revoked, Plan = vm.RetentionPlan, tree.Revision }));
                    Console.Out.Flush();
                    if (await Task.Run(Console.ReadLine, ct).WaitAsync(ct) != "REMOVED") return 194;
                }
                stage++;
                view.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!string.IsNullOrEmpty(field.Text)) return stage;
                await issuing.WaitAsync(ct);
                var key = attempt == 2 ? "webservers.retained.revoked" : "webservers.retained.uncertain";
                if (windows.Windows.Count != 1 || vm.RetentionNotice != WebServerLocalization.Resolve(language, key)) return stage + 1;
                if (linux && attempt == 2) Console.WriteLine("REVOKED");
                revoked = code;
            }
            Console.WriteLine("CLOSED");
            Console.Out.Flush();
            return 0;
        }
        catch (Exception) { return stage; }
        finally { host.Close(); }
    }
}
