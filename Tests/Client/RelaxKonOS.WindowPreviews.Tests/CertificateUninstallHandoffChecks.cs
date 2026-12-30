using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.App.Certificates;
using RelaxKonOS.App.Certificates.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Certificates;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

internal static class CertificateUninstallHandoffChecks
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
            if (pin is not { Length: 64 } || !pin.All(char.IsAsciiHexDigitUpper) ||
                !Guid.TryParseExact(rawId, "D", out var id) || id == Guid.Empty) return 64;
            using var http = new HttpClient(new HttpClientHandler
            {
                UseProxy = false, AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.GetCertHashString(HashAlgorithmName.SHA256) == pin
            }) { Timeout = TimeSpan.FromSeconds(20) };
            var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
            stage = 171;
            await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
                new(account, password, ClientPlatformKind.Windows, "certificate-desktop", "1.0.4"), false, false, ct);
            var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"certificate-{Guid.NewGuid():N}.json"));
            if (!new ExternalServerConnection(memory.Capture(session)).IsController) return 172;
            if (linux) Console.WriteLine("LOGIN");
            stage = 173;
            var permissions = new CertificateCapabilityChecks.Permission();
            permissions.Granted.UnionWith([AppPermissions.ServerCertificatesRead, AppPermissions.ServerCertificatesManage]);
            var navigation = new PackageNavigationProbe(permissions) { Accept = true };
            var windows = new RelaxKonOS.WindowManager.WindowManager();
            windows.Attach(canvas);
            host.Show();
            if (host.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle || handle.Handle == 0) return 174;
            var client = new RemoteCertificateClient(http, session, new HostElevationBroker(http, session, windows, memory));
            var factory = new ExternalAppContextFactory(permissions, navigation, language, settings, null!, session,
                null!, windows, null!, new ExplorerClient(http, session, memory), new SshDesktopSession(null!, settings), null!, null!, null!,
                null!, navigation, memory, null!, null!, null!, null!, certificates: client);
            var entry = new CertificatePackageApp();
            var context = factory.Create(entry.Manifest);
            stage = 175;
            await entry.ActivateAsync(context, ct);
            host.UpdateLayout();
            if (windows.Windows.Single().View.Content is not CertificateManagerWorkspace { DataContext: CertificateManagerViewModel vm } ||
                vm.Certificates.Count != 2) return 176;
            var leaf = vm.Certificates.Single(row => row.Id == id);
            if (leaf.FingerprintSha256?.Replace(":", "") != pin || leaf.PrimaryDomain != "localhost") return 177;
            if (linux) Console.WriteLine("INVENTORY");
            vm.SelectedCertificate = leaf;
            vm.PickUninstallCertificatesAsync = (rows, current) =>
            {
                CertificateDto[]? selected = null;
                var picker = CertificatePackageApp.UninstallPicker(rows, key => CertificateLocalization.Resolve(language, key),
                    current, value => selected = value, () => { });
                RecordUninstallHandoffChecks.Choose(picker, [Array.IndexOf(rows, leaf)], rows.Length);
                return Task.FromResult(selected);
            };
            var count = 0;
            string? plan = null;
            vm.ConfirmCertificateActionAsync = (_, message, _) =>
            {
                plan = Regex.Match(message, "uplan-[0-9a-f]{32}").Value;
                if (!message.Contains(leaf.PrimaryDomain) || !message.Contains(leaf.FingerprintSha256) ||
                    !message.Contains(CertificateLocalization.Resolve(language, "certificates.delete.default")) ||
                    !BrowserApiRoutes.IsRemovalPlanId(plan)) return Task.FromResult(false);
                return Task.FromResult(++count > 1);
            };
            stage = 178;
            var command = vm.AuthorizeUninstallCommand;
            if (!command.CanExecute(null)) return stage;
            await command.ExecuteAsync(null).WaitAsync(ct);
            if (count != 1 || windows.Windows.Count != 1) return 179;
            string? revoked = null;
            for (var attempt = 2; attempt <= 3; attempt++)
            {
                stage = attempt == 2 ? 180 : 190;
                var issuing = command.ExecuteAsync(null);
                while (!issuing.IsCompleted && windows.Windows.Count == 1) await Task.Delay(40, ct);
                if (linux && !issuing.IsCompleted && windows.Windows.Count == 2 &&
                    windows.Windows.Single(w => w.IsModalDialog).View.Content is StackPanel prompt &&
                    prompt.Children.OfType<TextBox>().ToArray() is [var user, var secret] && secret.PasswordChar != '\0')
                {
                    user.Text = account;
                    secret.Text = password;
                    prompt.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.Classes.Contains("primary"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (!issuing.IsCompleted && windows.Windows.All(w => !w.IsModalDialog || w.View.Content is not Grid))
                        await Task.Delay(40, ct);
                }
                if (count != attempt || issuing.IsCompleted || windows.Windows.Count != 2 || vm.DeleteCommand.CanExecute(null)) return stage;
                stage++;
                host.UpdateLayout();
                var view = (Control)windows.Windows.Single(w => w.IsModalDialog).View.Content!;
                var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
                if (!texts.Any(t => t?.Contains("--certificate-authorizations") == true && t.Contains("-CertificateAuthorizations")) ||
                    !texts.Any(t => t?.Contains(plan!) == true && t.Contains(id.ToString("D")))) return stage;
                stage++;
                var field = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                if (field.IsVisible || !string.IsNullOrEmpty(field.Text)) return stage;
                view.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                var code = field.Text;
                if (!field.IsVisible || !CertificateApiRoutes.IsUninstallAuthorization(code) || code![4..36] != id.ToString("N")) return stage;
                if (attempt == 3)
                {
                    if (revoked == null || revoked == code || await context.Certificates.GetUninstallReceiptAsync(plan!, ct) != null) return 193;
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
                var expected = attempt == 2 ? "certificates.uninstall_closed" : "certificates.uninstall_uncertain";
                if (windows.Windows.Count != 1 || vm.IsLoading || vm.StatusText.Resolve() != CertificateLocalization.Resolve(language, expected))
                    return stage + 1;
                if (attempt == 2)
                {
                    if (await context.Certificates.RevokeUninstallAsync(new(code), ct)) return 187;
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
