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
        "Web Server Manager", "1.2.3", "🌐", "Manage web servers on the RelaxKonOS Server",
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
        bool CanRead() => !owner.Closed.IsCancellationRequested && connection.IsCurrent
            && context.Permissions.IsGranted(AppPermissions.ServerWebServersRead);
        bool CanManage() => CanRead() && connection.IsController
            && context.Permissions.IsGranted(AppPermissions.ServerWebServersManage);
        NativeSitesViewModel? native = null;
        if (context.NativeWebSites is { } createNative)
        {
            native = new NativeSitesViewModel(context.SystemLanguage, CanRead,
                CanManage,
                createNative(owner), TimeProvider.System);
            workspace.AttachNativeSites(native);
            context.SystemLanguage.LanguageChanged += UpdateLanguage;
        }
        void UpdateLanguage(object? sender, SystemLanguageChangedEventArgs args) => native?.RefreshLanguage();

        model.Reopen = () => Relaunch(context, owner);
        model.ConfirmSiteDeletionAsync = (title, message) => owner.ConfirmAsync(title, message, Text("webservers.site.delete"));
        model.ConfirmServiceActionAsync = (action, message) => owner.ConfirmAsync(action, message, action);
        model.ShowRetentionGrantAsync = async (grant, current) =>
        {
            bool Allowed() => current() && !owner.Closed.IsCancellationRequested && context.HasAuthenticatedServer;
            if (!Allowed()) throw new OperationCanceledException();
            await owner.ShowDialogAsync<bool>(Text("webservers.retained.issue"), dialog =>
                Shared.UninstallDialogs.Codes(grant.ExpiresAt, model.IsLinuxServer
                    ? "Linux    --nginx-retention-authorization" : "Windows    -NginxRetentionAuthorization",
                    [model.RetentionDescription, grant.PlanId, model.RetentionPlan], () => grant.AuthorizationId,
                    key => Text("webservers.retained." + key), Allowed, () => dialog.Close(false)), new Size(640, 490));
        };
        model.TryOpenFileBrowser = path =>
            context.Activations.Activate(RelaxKonOsActivationUris.ExplorerPath(path)).IsAccepted;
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
            if (!CanRead()) native?.Clear();
            else if (!CanManage() && native?.Editor != null)
                native.RefreshLanguage();
            if (refreshing || !connection.IsCurrent) return;
            refreshing = true;
            try { await model.SynchronizeCurrentNginxAsync(); }
            finally { refreshing = false; }
        };
        owner.Closed.Register(() =>
        {
            timer.Stop();
            context.SystemLanguage.LanguageChanged -= UpdateLanguage;
            native?.Dispose();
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
                    model.ConfirmPublicationAsync = message => owner.ConfirmNestedAsync(dialog,
                        Text("webservers.site.publication_title"), message, Text("webservers.site.dialog.save_apply"));
                    model.CloseSiteEditorAsync = () => { dialog.Close(true); return Task.CompletedTask; };
                    model.ShowSiteSaveErrorAsync = message => dialog.ShowDialogAsync<bool>(
                        Text("webservers.site.save_error.title"), error => new WebServerSiteSaveErrorDialogView(context.SystemLanguage, message, () => error.Close(true)),
                        new Size(480, 260));
                    return new WebServerSiteDialogView(model, dialog, AttachDraftGuard);
                }, new Size(640, 670));
            }
            finally
            {
                model.EndSiteEditing();
                model.ConfirmPublicationAsync = null;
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
