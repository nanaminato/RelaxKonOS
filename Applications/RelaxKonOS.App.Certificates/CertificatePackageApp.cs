using Avalonia.Threading;
using RelaxKonOS.App.Certificates.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Certificates;

public sealed class CertificatePackageApp : IExternalRemoteApplication
{
    internal static Avalonia.Controls.Control UninstallPicker(CertificateDto[] rows, Func<string, string> label,
        Func<bool> current, Action<CertificateDto[]> submit, Action cancel) =>
        Shared.UninstallDialogs.Picker(rows, row => $"{row.PrimaryDomain}\n{row.FingerprintSha256}\n{row.Id:D}",
            key => label("certificates." + key), current, submit, cancel);

    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.certificates"),
        "Certificate Manager", "1.0.4", "🔐", "Manage TLS certificates on the RelaxKonOS Server",
        [AppPermissions.ServerCertificatesRead, AppPermissions.ServerCertificatesManage],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.Certificates]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public async Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var server = context.ServerConnection;
        var permissions = context.Permissions;
        var title = CertificateLocalization.Resolve(context.SystemLanguage, "certificates.title");
        string? Unavailable() =>
            context.ServerFiles.IsSshSession ? "certificates.access.ssh" :
            !context.HasAuthenticatedServer ? "certificates.login_required" :
            !server.IsCurrent ? "certificates.access.changed" :
            !server.Capabilities.Contains(ServerCapabilities.Certificates) ? "certificates.access.unsupported" : null;

        async Task<string?> CheckAccessAsync(CancellationToken token)
        {
            if (Unavailable() is { } reason) return reason;
            foreach (var permission in new[] { AppPermissions.ServerCertificatesRead, AppPermissions.ServerCertificatesManage })
            {
                if (permissions.GetStatus(permission) == AppPermissionStatus.Undecided)
                    await permissions.RequestAsync(permission, token);
                token.ThrowIfCancellationRequested();
                if (Unavailable() is { } changed) return changed;
                if (!permissions.IsGranted(AppPermissions.ServerCertificatesRead)) return "certificates.permission.read_required";
            }
            return null;
        }

        if (await CheckAccessAsync(cancellationToken) is not { } reason)
        {
            await OpenWorkspaceAsync(context, null);
            return;
        }

        var notice = new CertificateLoginRequiredView(context.SystemLanguage);
        notice.ShowReason(reason);
        var canResume = reason == "certificates.permission.read_required";
        var owner = context.Windows.ShowWindow(title, notice, canResume
            ? new Rect(60, 50, 1180, 780) : new Rect(180, 160, 480, 230), Manifest.IconGlyph);
        var closed = owner.Closed;
        notice.Configure(context, owner, async () =>
        {
            if (!canResume || !server.IsCurrent)
            {
                // A single-window relaunch needs a fresh connection and activation context.
                var activation = context.Activations;
                var uri = RelaxKonOsActivationUris.LaunchApplication(context.AppId);
                owner.Window.CloseCommand.Execute(null);
                if (closed.IsCancellationRequested) activation.Activate(uri);
                return;
            }
            if (await CheckAccessAsync(closed) is { } next)
            {
                notice.ShowReason(next);
                canResume = next == "certificates.permission.read_required";
                return;
            }
            await OpenWorkspaceAsync(context, owner);
        });
    }

    private async Task OpenWorkspaceAsync(IExternalAppContext context, IExternalAppWindowHandle? existing)
    {
        var title = Text("certificates.title");
        var model = new CertificateManagerViewModel(context.Certificates, context.Permissions, context.SystemLanguage,
            () => context.ServerConnection.IsCurrent && context.HasAuthenticatedServer);
        IExternalAppWindowHandle window = null!;
        var workspace = CertificateManagerWorkspace.Create(model,
            () => window.ShowDialogAsync<bool>(Text("certificates.request.title"),
                dialog => new CertificateRequestDialogView(model, dialog, AttachDraftGuard), new Size(620, 620)),
            () => window.ShowDialogAsync<bool>(Text("certificates.self_signed.title"),
                dialog => new SelfSignedCertificateDialogView(model, dialog, AttachDraftGuard), new Size(560, 430)),
            () =>
            {
                if (model.SelectedCertificate is not { } certificate || window.Closed.IsCancellationRequested ||
                    !context.ServerConnection.IsCurrent || !context.HasAuthenticatedServer) return;
                var history = context.Windows.ShowWindow($"{Text("certificates.renewal.title")} · {certificate.PrimaryDomain}",
                    new CertificateRenewalHistoryView(model, certificate.Id), new Rect(180, 140, 760, 540), Manifest.IconGlyph);
                var lifetime = window.Closed.Register(() => Close(history));
                history.Closed.Register(lifetime.Dispose);
            });
        window = existing ?? context.Windows.ShowWindow(title, workspace, new Rect(60, 50, 1180, 780), Manifest.IconGlyph);
        if (existing is not null) window.Window.View.Content = workspace;
        model.ConfirmCertificateActionAsync = (caption, message, action) => window.ConfirmAsync(caption, message, action);
        model.WorkspaceLifetime = window.Closed;
        model.PickUninstallCertificatesAsync = (rows, current) => window.ShowDialogAsync<CertificateDto[]>(
            Text("certificates.uninstall"), dialog => UninstallPicker(rows, Text,
                () => current() && context.ServerConnection.IsCurrent && context.HasAuthenticatedServer,
                dialog.Close, dialog.Cancel), new Size(620, 490));
        model.ShowUninstallAuthorizationAsync = async (grants, current) =>
        {
            bool Allowed() => current() && context.ServerConnection.IsCurrent && context.HasAuthenticatedServer;
            if (!Allowed()) throw new OperationCanceledException();
            await window.ShowDialogAsync<bool>(Text("certificates.uninstall"), dialog =>
                Shared.UninstallDialogs.Codes(grants.Min(row => row.ExpiresAt), "Linux    --certificate-authorizations\nWindows    -CertificateAuthorizations",
                    grants.Select(row => $"{row.CertificateId:D}\n{row.PlanId}").ToArray(),
                    () => string.Join(",", grants.Select(row => row.AuthorizationId)),
                    key => Text("certificates." + key), Allowed, () => dialog.Close(false)), new Size(610, 472));
        };
        workspace.AttachWindowHeader(window.Window);
        window.Closed.Register(model.RefreshRenewalRunsCommand.Cancel);
        var invalidation = context.ServerConnection.ObserveInvalidation(() => Close(window));
        window.Closed.Register(invalidation.Dispose);
        if (!window.Closed.IsCancellationRequested) await model.StartAsync();

        static void Close(IExternalAppWindowHandle handle)
        {
            void OnUiThread()
            {
                if (!handle.Closed.IsCancellationRequested) handle.Window.CloseCommand.Execute(null);
            }
            if (Dispatcher.UIThread.CheckAccess()) OnUiThread();
            else Dispatcher.UIThread.Post(OnUiThread);
        }

        string Text(string key) => CertificateLocalization.Resolve(context.SystemLanguage, key);

        void AttachDraftGuard(ModalDialog<bool> dialog, Func<bool> isBusy, Func<bool> hasChanges)
        {
            dialog.CanCancelAsync = async () =>
            {
                if (isBusy()) return false;
                if (!hasChanges()) return true;
                var discard = await window.ConfirmNestedAsync(dialog, Text("certificates.discard_title"),
                    Text("certificates.discard_message"), Text("certificates.discard"));
                return discard && !isBusy();
            };
        }
    }
}
