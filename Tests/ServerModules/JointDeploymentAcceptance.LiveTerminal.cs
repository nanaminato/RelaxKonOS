extern alias modulehelper;

using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Tailscale;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Modules;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.DesktopRestore;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Deployment;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Runtime;
using RelaxKonOS.Server.Certificate;
using ApplicationArchiveExecution = RelaxKonOS.Server.ApplicationDeployments.ApplicationArchiveExecution;
using ApplicationDeploymentOptions = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentOptions;
using ApplicationSourceKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationSourceKind;
using ApplicationWorkloadKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationWorkloadKind;
using ArchiveDeploymentPlan = RelaxKonOS.Server.ApplicationDeployments.DeploymentPlan;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

internal static partial class JointDeploymentAcceptance
{
    private static async Task VerifyTerminalCatalogReviewAsync(RelaxKonOS.WindowManager.WindowManager windows,
        AppPackageInstallerService installer, JointAppDeploymentService deployment, AppPackageCandidate candidate, string phase)
    {
        using var review = new AppInstallerViewModel(installer)
        {
            AllowPackageSelection = false,
            JointDeployment = deployment,
            CurrentPackage = candidate,
        };
        var owner = windows.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(new("fixture.component-center"),
            "Component catalog", new Avalonia.Controls.TextBlock(), new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 600)));
        RelaxKonOS.WindowManager.ModalDialog<bool>? catalog = null;
        var opened = windows.ShowDialogAsync<bool>(owner, "Catalog package", dialog =>
            RelaxKonOS.Client.Apps.AppInstaller.AppInstallerApp.CreateCatalogReview(catalog = dialog, review));
        try
        {
            var install = review.InstallCommand.ExecuteAsync(null);
            if (phase == "start")
            {
                var optional = await WaitForChildAsync("app_installer.deployment.optional");
                var choices = Controls<Avalonia.Controls.ItemsControl>(optional).Single().ItemsSource!.Cast<Avalonia.Controls.CheckBox>().ToArray();
                Require(choices is [{ IsChecked: true }] && Equals(choices[0].Content, RelaxKonOS.Server.Startup.ServerModules.TerminalId),
                    "the catalog installer defaults to the signed Terminal module");
                Click(optional, "common.ok");
            }
            Click(await WaitForChildAsync("app_installer.deployment.review"), "common.install");
            if (phase != "resume")
            {
                var message = await WaitForChildAsync("app_installer.error.install_title");
                Require(review.Status.Resolve().Contains(LocalizedText.Get("app_installer.deployment.restart_pending"), StringComparison.Ordinal),
                    "the installer announces the pending Core restart");
                Click(message, "common.ok");
            }
            await install.WaitAsync(TimeSpan.FromSeconds(35));
        }
        finally
        {
            catalog!.Close(true);
            await opened;
            windows.ForceClose(owner);
        }

        async Task<Avalonia.Controls.Control> WaitForChildAsync(string key)
        {
            var deadline = DateTime.UtcNow.AddSeconds(35);
            while (DateTime.UtcNow < deadline)
            {
                if (windows.Windows.SingleOrDefault(window => window.Title == LocalizedText.Get(key))
                        ?.View.Content is Avalonia.Controls.Control content)
                    return content;
                await Task.Delay(50);
            }
            throw new InvalidOperationException($"The catalog installer did not open {key}. Status: {review.Status.Resolve()}");
        }

        static IEnumerable<T> Controls<T>(Avalonia.Controls.Control view) =>
            Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(view).OfType<T>();

        static void Click(Avalonia.Controls.Control view, string key) =>
            Controls<Avalonia.Controls.Button>(view).Single(button => Equals(button.Content, LocalizedText.Get(key)))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    }

    private static async Task VerifyTerminalSessionRecoveryAsync(Uri server, IAuthSession auth,
        TerminalDesktopRestoreParticipant participant, RelaxKonOS.WindowManager.IWindowManager windows)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var cancellation = timeout.Token;
        HubConnection Connect() => new HubConnectionBuilder()
            .WithUrl(new Uri(server, "/hubs/terminals"), options =>
                options.AccessTokenProvider = () => auth.GetAccessTokenAsync(TimeSpan.FromSeconds(30), ct: cancellation))
            .Build();

        var nonce = Guid.NewGuid().ToString("N");
        var marker = "rk_recovery_" + nonce;
        string sessionId;
        await using (var first = Connect())
        {
            var output = ObserveTerminalMarker(first, marker);
            await first.StartAsync(cancellation);
            var started = await first.InvokeAsync<AttachTerminalResponse>("Start",
                new StartTerminalRequest(80, 24, 0, 0, null, null), null, cancellation);
            Require(started.Created && !string.IsNullOrWhiteSpace(started.SessionId), "the signed module creates a real PTY session");
            sessionId = started.SessionId;
            byte[] input = Encoding.UTF8.GetBytes($"printf '%s%s\\n' rk_recovery_ {nonce}\n");
            await first.InvokeAsync("Input", input, cancellation);
            await output.WaitAsync(cancellation);
        }

        var desktop = new DesktopRestoreContext(Guid.NewGuid(), auth);
        await participant.RestoreAsync(desktop, cancellation);
        Require(windows.Windows is [{ Info.OwnerAppId.Value: "relaxkonos.terminal" }],
            "the installed Terminal package opens a window for the real disconnected session");
        await participant.RestoreAsync(desktop, cancellation);
        Require(windows.Windows.Count == 1, "repeated desktop restore does not duplicate the Terminal window");

        await using var resumed = Connect();
        var replay = ObserveTerminalMarker(resumed, marker);
        await resumed.StartAsync(cancellation);
        var sessions = await resumed.InvokeAsync<List<TerminalSessionInfo>>("ListSessions", cancellation);
        Require(sessions.Any(session => session.SessionId == sessionId && !session.HasExited),
            "disconnect preserves the same live PTY session");
        var attached = await resumed.InvokeAsync<AttachTerminalResponse>("AttachExisting", sessionId, cancellation);
        Require(attached.SessionId == sessionId && !attached.Created, "the second connection attaches to the original PTY");
        await replay.WaitAsync(cancellation);
        await resumed.StopAsync(cancellation);

        var restored = windows.Windows.Single();
        var workspace = (Avalonia.Controls.Control)restored.View.Content!;
        restored.View.Content = null;
        var host = new Avalonia.Controls.Window { Width = 900, Height = 600, Content = workspace };
        host.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        host.Show();
        try
        {
            var view = workspace.GetVisualDescendants().OfType<Avalonia.Controls.UserControl>()
                .Single(control => control.GetType().FullName == "RelaxKonOS.App.Terminal.TerminalView");
            var model = view.DataContext!;
            var surfaceProperty = model.GetType().GetProperty("Surface")!;
            try
            {
                while (surfaceProperty.GetValue(model) is not BuiltInTerminalSurface { Control.Screen: not null })
                    await Task.Delay(50, cancellation);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                var status = model.GetType().GetProperty("StatusText")?.GetValue(model);
                throw new InvalidOperationException($"The restored terminal view did not start its native screen. Status: {status}");
            }
            Require(surfaceProperty.GetValue(model) is BuiltInTerminalSurface
                { Control.VtProcessorPreference: RoyalTerminal.Terminal.VtProcessorPreference.Native },
                "the restored view mounts a native terminal screen");
            await using var cleanup = Connect();
            await cleanup.StartAsync(cancellation);
            var live = await cleanup.InvokeAsync<List<TerminalSessionInfo>>("ListSessions", cancellation);
            Require(live is [{ HasExited: false }] && live[0].SessionId == sessionId,
                "the loaded workspace reuses the original PTY without starting another");
            host.Content = null;
            while ((await cleanup.InvokeAsync<List<TerminalSessionInfo>>("ListSessions", cancellation)).Count != 0)
                await Task.Delay(50, cancellation);
            Console.WriteLine("PASS: unloading the installed Terminal view closes its original PTY");
        }
        finally
        {
            host.Close();
            windows.ForceClose(restored);
        }
    }

    private static Task ObserveTerminalMarker(HubConnection connection, string marker)
    {
        var output = new StringBuilder();
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.On<byte[]>("OnOutput", bytes =>
        {
            lock (output)
            {
                output.Append(Encoding.UTF8.GetString(bytes));
                if (output.ToString().Contains(marker, StringComparison.Ordinal))
                    seen.TrySetResult();
            }
        });
        return seen.Task;
    }
}
