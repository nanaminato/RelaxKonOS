using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.App.ProxyServer;
using RelaxKonOS.App.ProxyServer.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.ProxyServer;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

internal static class InboundUninstallHandoffChecks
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
            if (account == null || password == null || (linux
                ? account != "rktest" || !Regex.IsMatch(password, @"\A[A-Za-z0-9_-]{43}\z")
                : !Regex.IsMatch(account, @"\Arkbook[a-f0-9]{12}\z") ||
                    password.Length != 44 || !password.StartsWith("Aa1!", StringComparison.Ordinal))) return 64;
            var retirement = rawId == "retire:1";
            var deferred = rawId == "retire-uninstall:1";
            var id = Guid.Empty;
            if (pin is not { Length: 64 } || !pin.All(char.IsAsciiHexDigitUpper) ||
                !retirement && !deferred && (!Guid.TryParseExact(rawId, "D", out id) || id == Guid.Empty)) return 64;
            using var http = new HttpClient(new HttpClientHandler
            {
                UseProxy = false, AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.GetCertHashString(HashAlgorithmName.SHA256) == pin
            }) { Timeout = TimeSpan.FromSeconds(20) };
            var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
            stage = 171;
            await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
                new(account, password, ClientPlatformKind.Windows, "inbound-desktop", "1.0.4"), false, false, ct);
            var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"inbound-{Guid.NewGuid():N}.json"));
            if (!new ExternalServerConnection(memory.Capture(session)).IsController) return 172;
            if (linux) Console.WriteLine("LOGIN");
            stage = 173;
            var permissions = new CertificateCapabilityChecks.Permission("relaxkonos.proxy-server");
            permissions.Granted.UnionWith([AppPermissions.ServerProxyServerRead, AppPermissions.ServerProxyServerManage]);
            var navigation = new PackageNavigationProbe(permissions) { Accept = true };
            var windows = new RelaxKonOS.WindowManager.WindowManager();
            windows.Attach(canvas);
            host.Show();
            if (host.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle || handle.Handle == 0) return 174;
            var factory = new ExternalAppContextFactory(permissions, navigation, language, settings, null!, session,
                null!, windows, null!, new ExplorerClient(http, session, memory), new SshDesktopSession(null!, settings), null!, null!, null!,
                null!, navigation, memory, null!, null!, null!, null!, createProxyServerClient: () => new RemoteProxyServerClient(http, session));
            var entry = new ProxyServerPackageApp();
            var context = factory.Create(entry.Manifest);
            stage = 175;
            await entry.ActivateAsync(context, ct);
            host.UpdateLayout();
            if (windows.Windows.Single().View.Content is not ProxyServerWorkspace { DataContext: ProxyServerViewModel vm }) return 176;
            if (retirement)
            {
                var workspace = (ProxyServerWorkspace)windows.Windows.Single().View.Content!;
                var action = workspace.FindControl<Button>("RetireLedger");
                if (vm.Snapshot?.Configuration.Revision != 1) return 210;
                if (!vm.IsSupported || vm.IsRecoveryRequired) return 211;
                if (!vm.CanManage || vm.HasEditorConflict || vm.HasEditorChanges) return 212;
                if (!vm.ShowRetirement) return 213;
                if (action is null || action.Command != vm.RetireLedgerCommand) return 214;
                if (!action.IsVisible) return 215;
                if (!action.IsEnabled) return 216;
                if (linux) Console.WriteLine("INVENTORY");
                string? cancelled = null;
                foreach (var accept in new[] { false, true })
                {
                    stage = accept ? 204 : 197;
                    if (!action.Command!.CanExecute(null)) return stage;
                    action.Command.Execute(null);
                    while (vm.IsBusy && windows.Windows.Count == 1) await Task.Delay(40, ct);
                    if (windows.Windows.Count != 2 || !vm.IsBusy) return stage;
                    host.UpdateLayout();
                    stage++;
                    var dialog = windows.Windows.Single(w => w.IsModalDialog).View.Content as UserControl;
                    var message = dialog!.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text!;
                    var reviewed = Regex.Match(message, @"uplan-[a-f0-9]{32}").Value;
                    var template = ProxyServerLocalization.Resolve(language, "proxy_server.retire_confirm", "");
                    if (!BrowserApiRoutes.IsRemovalPlanId(reviewed) || reviewed == cancelled ||
                        message != string.Format(template, 1, 1, reviewed)) return stage;
                    stage++;
                    var button = dialog.FindControl<Button>(accept ? "Confirm" : "Cancel")!;
                    if (!button.IsVisible || button.Command?.CanExecute(null) != true) return stage;
                    button.Command.Execute(null);
                    while (vm.IsBusy) await Task.Delay(40, ct);
                    if (windows.Windows.Count != 1) return stage;
                    stage++;
                    if (!accept)
                    {
                        if (vm.Snapshot?.Configuration.Revision != 1 || !vm.ShowRetirement || !action.IsEnabled) return stage;
                        cancelled = reviewed;
                        if (linux) Console.WriteLine("CANCELLED");
                    }
                    else
                    {
                        var done = ProxyServerLocalization.Resolve(language, "proxy_server.retire_done", "");
                        if (vm.Snapshot?.Configuration.Revision != 2 || vm.ShowRetirement ||
                            vm.OutcomeText.Resolve() != string.Format(done, 2, 1)) return stage;
                        Console.WriteLine(linux ? $"{cancelled} {reviewed}" : JsonSerializer.Serialize(new { Cancelled = cancelled, Plan = reviewed }));
                        Console.Out.Flush();
                    }
                }
                return 0;
            }
            if (vm.Credentials.Count != (deferred ? 0 : 2)) return 176;
            var principal = vm.Principals.SingleOrDefault(row => row.Id == id);
            var subscription = vm.Subscriptions.SingleOrDefault(row => row.Id == id);
            var draft = vm.Inbounds.SingleOrDefault(row => row.Id == id);
            if (deferred)
            {
                var workspace = (ProxyServerWorkspace)windows.Windows.Single().View.Content!;
                var action = workspace.FindControl<Button>("RetirementHandoff");
                if (action is not { IsEnabled: true, IsVisible: true } || action.Command != vm.AuthorizeRetirementUninstallCommand ||
                    !vm.ShowRetirement || vm.Snapshot?.Configuration.Revision != 1 || vm.Inbounds.Count != 0) return 177;
            }
            else if (draft != null)
            {
                vm.SelectedInbound = draft;
                host.UpdateLayout();
                var workspace = (ProxyServerWorkspace)windows.Windows.Single().View.Content!;
                var action = workspace.FindControl<Button>("DraftHandoff");
                if (action is not { IsEnabled: true } || action.Command != vm.AuthorizeDraftUninstallCommand ||
                    !vm.CanHandOffDraft || draft.Name != "Retired" || draft.CertificateId == null ||
                    vm.Inbounds.Count != 2 || vm.Credentials.Any(c => c.InboundIds.Contains(id))) return 177;
            }
            else if (subscription != null)
            {
                vm.SelectedSubscription = subscription;
                if (!vm.CanHandOffSubscription || principal != null || vm.Credentials.Any(row => row.Id == id) ||
                    vm.Credentials.Single(row => row.Id == subscription.CredentialId).Name != "retained") return 177;
            }
            else if (principal != null)
            {
                vm.SelectedPrincipal = principal;
                if (principal.DisplayName != "Offline" || principal.RelaxKonOSUserId != "linked" ||
                    !vm.CanHandOffPrincipal || vm.Credentials.Any(row => row.Id == id)) return 177;
            }
            else
            {
                vm.SelectedCredential = vm.Credentials.Single(row => row.Id == id);
                if (vm.SelectedCredential.Name != "offline" || !vm.CanHandOffCredential) return 177;
            }
            if (linux) Console.WriteLine("INVENTORY");
            var count = 0;
            string? plan = null;
            vm.ConfirmAsync = (_, prompt) =>
            {
                var message = prompt.Resolve();
                plan = Regex.Match(message, "uplan-[0-9a-f]{32}").Value;
                if (deferred)
                {
                    if (!BrowserApiRoutes.IsRemovalPlanId(plan) || !Guid.TryParseExact(plan.AsSpan(6), "N", out id) ||
                        message != string.Format(ProxyServerLocalization.Resolve(language, "proxy_server.retire_handoff_confirm", ""), 1, 1, plan))
                        return Task.FromResult(false);
                    return Task.FromResult(++count > 1);
                }
                if (!message.Contains(draft?.Name ?? subscription?.CredentialId.ToString("D") ?? principal?.DisplayName ?? "offline") || !message.Contains(id.ToString("D")) ||
                    principal != null && !message.Contains("linked") ||
                    draft != null && !message.Contains(draft.CertificateId!.Value.ToString("D")) ||
                    !BrowserApiRoutes.IsRemovalPlanId(plan)) return Task.FromResult(false);
                return Task.FromResult(++count > 1);
            };
            stage = 178;
            var command = deferred ? vm.AuthorizeRetirementUninstallCommand : draft != null ? vm.AuthorizeDraftUninstallCommand : subscription != null ? vm.AuthorizeSubscriptionUninstallCommand :
                principal == null ? vm.AuthorizeCredentialUninstallCommand : vm.AuthorizePrincipalUninstallCommand;
            if (!command.CanExecute(null)) return stage;
            await command.ExecuteAsync(null).WaitAsync(ct);
            if (count != 1 || windows.Windows.Count != 1) return 179;
            string? revoked = null;
            for (var attempt = 2; attempt <= 3; attempt++)
            {
                stage = attempt == 2 ? 180 : 190;
                var issuing = command.ExecuteAsync(null);
                while (!issuing.IsCompleted && windows.Windows.Count == 1) await Task.Delay(40, ct);
                if (count != attempt || issuing.IsCompleted || windows.Windows.Count != 2 ||
                    (vm.CanHandOffDraft || vm.CanHandOffSubscription || vm.CanHandOffCredential || vm.CanHandOffPrincipal)) return stage;
                stage++;
                host.UpdateLayout();
                var view = (Control)windows.Windows.Single(w => w.IsModalDialog).View.Content!;
                var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
                if (!texts.Any(t => t?.Contains("--inbound-authorization") == true && t.Contains("-InboundAuthorization")) ||
                    !texts.Any(t => t?.Contains(plan!) == true && t.Contains(id.ToString("D")))) return stage;
                stage++;
                var field = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                if (field.IsVisible || !string.IsNullOrEmpty(field.Text)) return stage;
                view.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                var code = field.Text;
                if (!field.IsVisible || !(deferred ? ProxyServerRoutes.IsRetirementAuthorization(code)
                    : draft != null ? ProxyServerRoutes.IsDraftAuthorization(code)
                    : subscription != null ? ProxyServerRoutes.IsSubscriptionAuthorization(code)
                    : principal == null ? ProxyServerRoutes.IsCredentialAuthorization(code)
                    : ProxyServerRoutes.IsPrincipalAuthorization(code)) || code![4..36] != id.ToString("N")) return stage;
                if (attempt == 3)
                {
                    if (revoked == null || revoked == code) return 193;
                    if (linux) Console.WriteLine($"{plan} {revoked} {code}");
                    else Console.WriteLine(JsonSerializer.Serialize(new { Code = code, Revoked = revoked, Plan = plan }));
                    Console.Out.Flush();
                    if (await Task.Run(Console.ReadLine, ct).WaitAsync(ct) != "REMOVED") return 194;
                }
                stage += 3;
                view.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!string.IsNullOrEmpty(field.Text)) return stage;
                await issuing.WaitAsync(ct);
                var expected = attempt == 2 ? "proxy_server.uninstall_closed" : "proxy_server.uninstall_uncertain";
                if (windows.Windows.Count != 1 || vm.IsBusy || vm.OutcomeText.Resolve() != ProxyServerLocalization.Resolve(language, expected, expected))
                    return stage + 1;
                if (attempt == 2)
                {
                    revoked = code;
                    if (linux) Console.WriteLine("REVOKED");
                }
            }
            Console.WriteLine("CLOSED");
            Console.Out.Flush();
            return 0;
        }
        catch (Exception) { return stage; }
        finally { host.Close(); }
    }
}
