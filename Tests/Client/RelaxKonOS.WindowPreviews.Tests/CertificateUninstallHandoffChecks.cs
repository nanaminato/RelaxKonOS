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
    internal static async Task<int> RunAsync(string address, ShellSettings settings, ISystemLanguage language, bool remote)
    {
        if (!OperatingSystem.IsWindows() || !Console.IsInputRedirected || !Console.IsOutputRedirected ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Port < 1024 ||
            uri.Host != "127.0.0.1" || uri.PathAndQuery != "/" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return 64;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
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
            if (account == null || password == null) return 64;
            var validLogin = account == "rktest"
                ? remote && Regex.IsMatch(password, @"\A[A-Za-z0-9_-]{43}\z")
                : Regex.IsMatch(account, @"\Arkbook[a-f0-9]{12}\z") && (remote
                    ? Regex.IsMatch(password, @"\AAa1![0-9a-f]{60}\z")
                    : password.Length == 44 && password.StartsWith("Aa1!", StringComparison.Ordinal));
            if (!validLogin) return 64;
            var targets = rawId?.Split(',');
            if (pin is not { Length: 64 } || !pin.All(char.IsAsciiHexDigitUpper) ||
                targets is not { Length: 1 or 2 } || targets.Any(v => !Guid.TryParseExact(v, "D", out var g) || g == Guid.Empty))
                return 64;
            var ids = targets.Select(Guid.Parse).ToArray();
            if (ids.Distinct().Count() != ids.Length) return 64;
            var id = ids.Last();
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
            if (remote) Console.WriteLine("LOGIN");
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
                vm.Certificates.Count != ids.Length + 1) return 176;
            var leaf = vm.Certificates.Single(row => row.Id == id);
            if (leaf.FingerprintSha256?.Replace(":", "") != pin || leaf.PrimaryDomain != "localhost") return 177;
            if (remote) Console.WriteLine("INVENTORY");
            vm.SelectedCertificate = leaf;
            vm.PickUninstallCertificatesAsync = (rows, current) =>
            {
                CertificateDto[]? selected = null;
                var picker = CertificatePackageApp.UninstallPicker(rows, key => CertificateLocalization.Resolve(language, key),
                    current, value => selected = value, () => { });
                RecordUninstallHandoffChecks.Choose(picker,
                    ids.Select(target => Array.FindIndex(rows, row => row.Id == target)).ToArray(), rows.Length);
                return Task.FromResult(selected);
            };
            var plans = new List<string>();
            var cancel = true;
            vm.ConfirmCertificateActionAsync = (_, message, _) =>
            {
                var plan = Regex.Match(message, "uplan-[0-9a-f]{32}").Value;
                var row = vm.Certificates.Single(c => c.Id == ids[plans.Count]);
                if (!message.Contains(row.PrimaryDomain) || !message.Contains(row.FingerprintSha256!) ||
                    !message.Contains(CertificateLocalization.Resolve(language, row.Id == id
                        ? "certificates.delete.default" : "certificates.delete.unbound")) ||
                    !BrowserApiRoutes.IsRemovalPlanId(plan) || plans.Contains(plan)) return Task.FromResult(false);
                plans.Add(plan);
                return Task.FromResult(!cancel || plans.Count < ids.Length);
            };
            stage = 178;
            var command = vm.AuthorizeUninstallCommand;
            if (!command.CanExecute(null)) return stage;
            await command.ExecuteAsync(null).WaitAsync(ct);
            if (plans.Count != ids.Length || windows.Windows.Count != 1) return 179;
            cancel = false;
            string? revoked = null;
            for (var attempt = 2; attempt <= 3; attempt++)
            {
                stage = attempt == 2 ? 180 : 190;
                plans.Clear();
                var issuing = command.ExecuteAsync(null);
                var prompts = new HashSet<StackPanel>();
                while (!issuing.IsCompleted)
                {
                    await Task.Delay(40, ct);
                    if (windows.Windows.Count != 2) continue;
                    var content = windows.Windows.Single(w => w.IsModalDialog).View.Content;
                    if (content is Grid) break;
                    if (!remote || content is not StackPanel prompt || !prompts.Add(prompt)) continue;
                    if (prompts.Count > ids.Length || prompt.Children.OfType<TextBox>().ToArray() is not [var user, var secret] ||
                        secret.PasswordChar == '\0') return stage;
                    user.Text = account;
                    secret.Text = password;
                    prompt.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.Classes.Contains("primary"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                if (plans.Count != ids.Length || issuing.IsCompleted || windows.Windows.Count != 2 || vm.DeleteCommand.CanExecute(null)) return stage;
                stage++;
                host.UpdateLayout();
                var view = (Control)windows.Windows.Single(w => w.IsModalDialog).View.Content!;
                var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
                if (!texts.Any(t => t?.Contains("--certificate-authorizations") == true && t.Contains("-CertificateAuthorizations")) ||
                    plans.Where((plan, i) => !texts.Any(t => t?.Contains(plan) == true && t.Contains(ids[i].ToString("D")))).Any())
                    return stage;
                stage++;
                var field = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                if (field.IsVisible || !string.IsNullOrEmpty(field.Text)) return stage;
                view.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                var code = field.Text!;
                var codes = code?.Split(',');
                if (!field.IsVisible || codes == null || codes.Length != ids.Length ||
                    codes.Where((c, i) => !CertificateApiRoutes.IsUninstallAuthorization(c) || c[4..36] != ids[i].ToString("N")).Any())
                    return stage;
                if (attempt == 3)
                {
                    if (revoked == null || revoked.Split(',').Intersect(codes).Any()) return 193;
                    foreach (var receipt in plans)
                        if (await context.Certificates.GetUninstallReceiptAsync(receipt, ct) != null) return 193;
                    var plan = string.Join(",", plans);
                    if (remote) Console.WriteLine($"{plan} {revoked} {code}");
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
                    foreach (var item in codes)
                        if (await context.Certificates.RevokeUninstallAsync(new(item), ct)) return 187;
                    revoked = code;
                    if (remote) Console.WriteLine("REVOKED");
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
