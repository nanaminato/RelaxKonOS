using Avalonia.Controls;
using Avalonia.Threading;
using RelaxKonOS.App.WebServers.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.WebServers;

public sealed class WebServerPackageApp : IExternalRemoteApplication
{
    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.webservers"),
        "Web Server Manager", "1.0.0", "🌐", "Manage web servers on the RelaxKonOS Server",
        [AppPermissions.ServerWebServersRead, AppPermissions.ServerWebServersManage, AppPermissions.ServerComponentsRead,
            AppPermissions.ServerCertificatesRead, AppPermissions.ServerFilesRead],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.WebServer]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public async Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var title = Text("webservers.title");
        var connection = context.ServerConnection;
        var permissions = context.Permissions;
        string Text(string key) => WebServerLocalization.Resolve(context.SystemLanguage, key);

        string? ConnectionProblem() =>
            !context.HasAuthenticatedServer ? "webservers.login_required" :
            !connection.IsCurrent ? "webservers.access.changed" :
            !connection.Capabilities.Contains(ServerCapabilities.WebServer) ? "webservers.access.unsupported" : null;

        async Task<string?> CheckAccessAsync(CancellationToken token)
        {
            if (ConnectionProblem() is { } problem) return problem;
            foreach (var permission in new[] { AppPermissions.ServerWebServersRead, AppPermissions.ServerWebServersManage })
            {
                if (permissions.GetStatus(permission) == AppPermissionStatus.Undecided)
                    await permissions.RequestAsync(permission, token);
                token.ThrowIfCancellationRequested();
                if (ConnectionProblem() is { } changed) return changed;
                if (!permissions.IsGranted(AppPermissions.ServerWebServersRead)) return "webservers.permission.read_required";
            }
            return null;
        }

        if (await CheckAccessAsync(cancellationToken) is not { } reason)
        {
            await OpenWorkspaceAsync(context, null);
            return;
        }

        var notice = new WebServerLoginRequiredView(context.SystemLanguage, reason);
        var window = context.Windows.ShowWindow(title, notice, reason == "webservers.permission.read_required"
            ? new Rect(70, 55, 1080, 680) : new Rect(180, 160, 500, 230), Manifest.IconGlyph);
        var closed = window.Closed;
        notice.Configure(context.Permissions, window, async () =>
        {
            if (ConnectionProblem() is not null)
            {
                Relaunch(context, window);
                return;
            }
            if (await CheckAccessAsync(closed) is { } next)
            {
                notice.ShowReason(next);
                return;
            }
            if (!closed.IsCancellationRequested) await OpenWorkspaceAsync(context, window);
        });
    }

    private static void Relaunch(IExternalAppContext context, IExternalAppWindowHandle owner)
    {
        var activation = context.Activations;
        var uri = RelaxKonOsActivationUris.LaunchApplication(context.AppId);
        var closed = owner.Closed;
        owner.Window.CloseCommand.Execute(null);
        if (closed.IsCancellationRequested) activation.Activate(uri);
    }

    private async Task OpenWorkspaceAsync(IExternalAppContext context, IExternalAppWindowHandle? existing)
    {
        var title = Text("webservers.title");
        var connection = context.ServerConnection;
        var model = new WebServerManagerViewModel(context.WebServers, context.Certificates, connection,
            connection.Platform, context.Permissions, new CapabilityAuthorization(), context.SystemLanguage)
        { TimelineActivation = context.Activations };
        IExternalAppWindowHandle owner = null!;
        var workspace = WebServerManagerWorkspace.Create(model, context.ComponentDependencies is { } dependencies
            ? () => dependencies.CreateSettingsView(owner) : null);
        owner = existing ?? context.Windows.ShowWindow(title, workspace, new Rect(70, 55, 1080, 680), Manifest.IconGlyph);
        if (existing is not null) owner.Window.View.Content = workspace;
        workspace.AttachWindowHeader(owner.Window);
        model.Reopen = () => Relaunch(context, owner);
        model.ConfirmServiceActionAsync = (action, message) => owner.ConfirmAsync(action, message, action);
        model.OpenFileBrowserAtPathAsync = path =>
        {
            if (!context.Activations.Activate(RelaxKonOsActivationUris.ExplorerPath(path)).IsAccepted)
                model.SiteStatusText = Text("webservers.site.file_browser_failed");
            return Task.CompletedTask;
        };
        model.RequestSiteRootDirectoryAsync = () => PickAsync(new ServerFilePickerOptions(Text("webservers.site.dialog.choose_static_root"),
            ServerFilePickerMode.SelectFolder));
        model.RequestServerCertificateFileAsync = privateKey => PickAsync(new ServerFilePickerOptions(
            Text(privateKey ? "webservers.site.dialog.choose_private_key" : "webservers.site.dialog.choose_certificate"),
            ServerFilePickerMode.OpenFile,
            [privateKey
                ? new ServerFilePickerFilter(Text("webservers.site.dialog.private_key_filter"), ["*.pem", "*.key"])
                : new ServerFilePickerFilter(Text("webservers.site.dialog.certificate_filter"), ["*.pem", "*.crt", "*.cer"])]));
        model.ShowSiteEditorAsync = ShowEditorAsync;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        var refreshing = false;
        timer.Tick += async (_, _) =>
        {
            if (refreshing || !connection.IsCurrent) return;
            refreshing = true;
            try { await model.SynchronizeCurrentNginxAsync(); }
            finally { refreshing = false; }
        };
        owner.Closed.Register(() =>
        {
            timer.Stop();
            model.Dispose();
        });
        timer.Start();
        await model.StartAsync();

        string Text(string key) => WebServerLocalization.Resolve(context.SystemLanguage, key);

        async Task<string?> PickAsync(ServerFilePickerOptions options)
        {
            if (!context.Permissions.IsGranted(AppPermissions.ServerFilesRead)
                && await context.Permissions.RequestAsync(AppPermissions.ServerFilesRead, owner.Closed) != AppPermissionStatus.Granted)
                return null;
            var result = await context.ServerFiles.PickAsync(owner, options);
            return result.Status == AppCapabilityResult.Succeeded ? result.Path : null;
        }

        async Task ShowEditorAsync(bool edit)
        {
            try
            {
                await owner.ShowDialogAsync<bool>(Text(edit ? "webservers.site.edit" : "webservers.site.new"), dialog =>
                {
                    model.CloseSiteEditorAsync = () => { dialog.Close(true); return Task.CompletedTask; };
                    model.ShowSiteSaveErrorAsync = message => dialog.ShowDialogAsync<bool>(
                        Text("webservers.site.save_error.title"), error => CreateErrorContent(message, error));
                    return new WebServerSiteDialogView(model, dialog, AttachDraftGuard);
                }, new Size(640, 670));
            }
            finally
            {
                model.EndSiteEditing();
                model.CloseSiteEditorAsync = null;
                model.ShowSiteSaveErrorAsync = null;
            }
        }

        void AttachDraftGuard(ModalDialog<bool> dialog, Func<bool> busy, Func<bool> changed)
        {
            dialog.CanCancelAsync = async () =>
            {
                if (busy()) return false;
                if (!changed()) return true;
                var discard = await owner.ConfirmNestedAsync(dialog, Text("webservers.discard_title"),
                    Text("webservers.discard_message"), Text("webservers.discard"));
                return discard && !busy();
            };
        }

        Control CreateErrorContent(string message, ModalDialog<bool> dialog)
        {
            var close = new Button { Content = Text("webservers.site.save_error.acknowledge"), Classes = { "primary" } };
            close.Click += (_, _) => dialog.Close(true);
            return new StackPanel
            {
                Margin = new Avalonia.Thickness(20), Spacing = 12,
                Children = { new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, close },
            };
        }
    }

    // The scoped SDK client performs the host elevation at dispatch time.
    private sealed class CapabilityAuthorization : IWebServerAuthorization
    {
        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return operation();
        }
    }
}
