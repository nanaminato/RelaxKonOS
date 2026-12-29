using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.App.Docker;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

internal static class ComposeUninstallLiveChecks
{
    // Only the operator's private pipes may carry the disposable login or rendered authorization.
    internal static async Task<int> RunAsync(string address, ISystemLanguage language, CancellationToken ct)
    {
        if (!Console.IsOutputRedirected || !Console.IsInputRedirected) return 64;
        var fixture = await Console.In.ReadLineAsync(ct);
        var secret = await Console.In.ReadLineAsync(ct);
        if (fixture == null || secret == null) return 64;
        var remote = Regex.IsMatch(fixture, @"\Arkbook[a-f0-9]{12} second,retired\z");
        var local = Regex.IsMatch(fixture, @"\Arkbook[a-f0-9]{12}\z");
        if (remote ? !Regex.IsMatch(secret, @"\AAa1![a-f0-9]{60}\z") :
            local ? !Regex.IsMatch(secret, @"\AAa1![A-Za-z0-9+/]{40}\z") :
            !Regex.IsMatch(fixture, @"\Arkhttp[a-f0-9]{32}(?:,rkhttp[a-f0-9]{32})?\z") || !Regex.IsMatch(secret, @"\A[A-Za-z0-9_-]{43}\z")) return 64;
        var user = remote ? fixture.Split(' ')[0] : local ? fixture : "rktest";
        var project = remote ? "second,retired" : local ? "retired" : fixture;
        var projects = project.Split(',');
        if (projects.Distinct().Count() != projects.Length) return 64;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var session = new AuthSession(new RelaxKonOsClient(http), null!, null!);
        await session.LoginAsync(ServerConnectionIdentityRules.Direct(address),
            new(user, secret, ClientPlatformKind.Windows, "compose-desktop", "1.0"), false, false, ct);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), $"docker-{Guid.NewGuid():N}.json"));
        var scope = memory.Capture(session);
        var connection = new ExternalServerConnection(scope);
        bool Current() => connection.IsCurrent && connection.IsController && !ct.IsCancellationRequested;
        if (!Current()) return 140;
        Console.WriteLine("LOGIN");
        var app = new AppId("relaxkonos.docker");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.Add(AppPermissions.ServerDockerRead);
        permissions.Granted.Add(AppPermissions.ServerDockerManage);
        var sdk = new ServerDockerResourcesCapability(app, permissions, scope, new RemoteDockerClient(http, session),
            new DockerImageMirrorClient(http, session), null);
        var text = DockerLocalization.ForLanguage(language);
        var model = new DockerManagerViewModel(sdk, text) { ManagementAccess = Current, WorkspaceLifetime = ct };
        await model.StartAsync();
        if (!model.InventoryLoaded || !model.IsDockerAvailable || model.InventoryRefreshFailed ||
            model.Stacks.Any(row => projects.Contains(row.Name))) return 141;
        Console.WriteLine("INVENTORY");
        model.DiscardProject = project;
        string? first = null;
        string[]? plans = null;
        var confirmed = 0;
        var cleared = 0;
        var released = false;
        model.RequestStackConfirmationAsync = (message, label) => Task.FromResult(Current() &&
            label == text.Get("docker.uninstall_source") && message.Contains(projects[confirmed++ % projects.Length]) && message.Contains("uplan-"));
        model.ShowSourceAuthorizationAsync = async (grants, current) =>
        {
            if (!grants.Select(g => g.ProjectName).SequenceEqual(projects) || !current() ||
                confirmed != (first == null ? 1 : 2) * projects.Length) return;
            var closed = false;
            var view = DockerPackageApp.SourceGrantDialog(grants, text, current, () => closed = true);
            var window = new Window { Width = 610, Height = 472, Content = view };
            window.Show();
            try
            {
                window.UpdateLayout();
                var field = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                if (!string.IsNullOrEmpty(field.Text)) return;
                view.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                if (field.Text != string.Join(",", grants.Select(g => g.AuthorizationId))) return;
                if (first == null)
                {
                    first = field.Text;
                    plans = grants.Select(g => g.PlanId).ToArray();
                }
                else
                {
                    if (first.Split(',').Intersect(field.Text.Split(',')).Any() ||
                        grants.Any(g => plans!.Contains(g.PlanId))) return;
                    Console.WriteLine(first + " " + field.Text);
                    Console.Out.Flush();
                    if (await Task.Run(Console.ReadLine, ct).WaitAsync(ct) != "REMOVED" || closed) return;
                    released = true;
                }
                view.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("primary"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (closed && string.IsNullOrEmpty(field.Text)) cleared++;
            }
            finally { window.Close(); }
        };
        await model.AuthorizeSourceUninstallCommand.ExecuteAsync(null);
        if (first == null || cleared != 1 || model.StatusText.Resolve() != text.Get("docker.uninstall_closed")) return 142;
        Console.WriteLine("REVOKED");
        await model.AuthorizeSourceUninstallCommand.ExecuteAsync(null);
        if (!released || cleared != 2 || model.StatusText.Resolve() != text.Get("docker.uninstall_uncertain")) return 143;
        Console.WriteLine("CLOSED");
        return 0;
    }
}
