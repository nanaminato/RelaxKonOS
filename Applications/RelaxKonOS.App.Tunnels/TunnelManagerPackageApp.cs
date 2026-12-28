using Avalonia.Threading;
using RelaxKonOS.App.Tunnels.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.App.Tunnels;

public sealed class TunnelManagerPackageApp : IExternalRemoteApplication
{
    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.tunnels"),
        "Tunnel Manager", "1.1.2", "↔", "Manage FRP tunnel desired state and runtime status",
        [AppPermissions.ServerTunnelsRead, AppPermissions.ServerTunnelsManage, AppPermissions.ServerComponentsRead],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.Tunnels]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public async Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var language = context.SystemLanguage;
        string Label(string key) => TunnelsLocalization.Resolve(language, key, key);
        var connection = context.ServerConnection;
        void ShowNotice(string key)
        {
            IExternalAppWindowHandle? notice = null;
            var activation = context.Activations;
            var uri = RelaxKonOsActivationUris.LaunchApplication(context.AppId);
            void Dismiss(bool reopen)
            {
                if (notice == null || notice.Closed.IsCancellationRequested) return;
                var closed = notice.Closed;
                notice.Window.CloseCommand.Execute(null);
                if (reopen && closed.IsCancellationRequested) activation.Activate(uri);
            }
            var page = new TunnelLoginRequiredView(Label, language, key, Dismiss,
                key == "tunnels.read_required" ? context.Permissions.OpenSettingsAsync : null);
            notice = context.Windows.ShowWindow(Label("tunnels.title"), page,
                new Rect(180, 160, 470, 210), Manifest.IconGlyph, false, false, false);
            var subscription = ObserveLanguage(null, notice.Closed, () => notice.Window.Title = Label("tunnels.title"));
            notice.Closed.Register(subscription.Dispose);
        }

        bool CheckConnection()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!context.HasAuthenticatedServer || !connection.IsCurrent)
                ShowNotice("tunnels.login_required");
            else if (!connection.Capabilities.Contains(ServerCapabilities.Tunnels, StringComparer.OrdinalIgnoreCase))
                ShowNotice("tunnels.unavailable");
            else return true;
            return false;
        }

        if (!CheckConnection()) return;
        var permissions = context.Permissions;
        if (permissions.GetStatus(AppPermissions.ServerTunnelsRead) == AppPermissionStatus.Undecided)
            await permissions.RequestAsync(AppPermissions.ServerTunnelsRead, cancellationToken);
        if (!CheckConnection()) return;
        if (!permissions.IsGranted(AppPermissions.ServerTunnelsRead))
        {
            ShowNotice("tunnels.read_required");
            return;
        }
        if (permissions.GetStatus(AppPermissions.ServerTunnelsManage) == AppPermissionStatus.Undecided)
            await permissions.RequestAsync(AppPermissions.ServerTunnelsManage, cancellationToken);
        if (!CheckConnection()) return;
        if (permissions.GetStatus(AppPermissions.ServerComponentsRead) == AppPermissionStatus.Undecided)
            await permissions.RequestAsync(AppPermissions.ServerComponentsRead, cancellationToken);
        if (!CheckConnection()) return;

        var client = context.Tunnels;
        var vm = new TunnelManagerViewModel(client, permissions.IsGranted(AppPermissions.ServerTunnelsManage), Label)
        {
            OpenComponent = context.ComponentDependencies is { } components ? components.OpenManagement : null
        };
        IExternalAppWindowHandle? owner = null;
        Avalonia.Controls.Control? settings = null;
        FrpcObservationViewModel? nativeVm = context.FrpcObservation is { } frpcObs
            ? new FrpcObservationViewModel(frpcObs, language)
            : null;
        var view = new TunnelManagerView
        {
            DataContext = vm,
            CreateDependencySettings = context.ComponentDependencies is { } dependencies
                ? () => owner is null ? null : settings ??= dependencies.CreateSettingsView(owner)
                : null,
            CreateNativeObservation = nativeVm is null
                ? null
                : () => new FrpcObservationView { DataContext = nativeVm }
        };
        var window = context.Windows.ShowWindow(Label("tunnels.title"), view, new Rect(90, 65, 1040, 680), Manifest.IconGlyph);
        if (nativeVm is not null) window.Closed.Register(nativeVm.Dispose);
        owner = window;
        TunnelUninstallDialogs.Connect(window, vm, Label, () => vm.IsConnected && connection.IsCurrent && connection.IsController &&
            !window.Closed.IsCancellationRequested && permissions.IsGranted(AppPermissions.ServerTunnelsRead) &&
            permissions.IsGranted(AppPermissions.ServerTunnelsManage));
        view.AttachWindowHeader(window.Window);

        Task<bool> ConfirmAsync(string title, string message, string confirmLabel) =>
            window.ConfirmAsync(title, message, confirmLabel);

        vm.RequestConfirmationAsync = (title, message) => ConfirmAsync(title, message, title);
        vm.ShowManagedFrpsConfigurationAsync = async editor =>
        {
            using var observation = ObserveLanguage(editor, window.Closed);
            await window.ShowDialogAsync<bool?>(Label("tunnels.frps.configuration"), dialog =>
            {
                dialog.CanCancelAsync = editor.CanCancelAsync;
                return new TunnelManagedFrpsConfigurationView { DataContext = editor, CloseAction = dialog.Cancel };
            }, new Size(720, 690));
        };
        vm.ShowManagedFrpsDiagnosticsAsync = async diagnostics =>
        {
            using var observation = ObserveLanguage(diagnostics, window.Closed);
            await window.ShowDialogAsync<bool?>(Label("tunnels.frps.diagnostics"), dialog =>
                new TunnelManagedFrpsDiagnosticsView { DataContext = diagnostics, CloseAction = dialog.Cancel }, new Size(720, 600));
        };
        vm.OpenProfileEditorAsync = async profile =>
        {
            var editor = new TunnelProfileEditorViewModel(client, profile, Label, vm.Lifetime)
            {
                SavedAsync = vm.RefreshAfterChildAsync,
                RequestDiscardAsync = () => ConfirmAsync(Label("tunnels.server.edit_title"), Label("tunnels.tunnel.discard_prompt"), Label("tunnels.tunnel.discard")),
                ConfirmRemoveTokenAsync = () => ConfirmAsync(Label("common.save"), Label("tunnels.server.remove_token"), Label("common.save")),
                RequestDeletionConfirmationAsync = message => ConfirmAsync(Label("common.delete"), message, Label("common.delete")),
            };
            using var invalidation = vm.Lifetime.Register(editor.Invalidate);
            using var observation = ObserveLanguage(editor, window.Closed);
            await window.ShowDialogAsync<bool?>(
                Label(profile is null ? "tunnels.server.new_title" : "tunnels.server.edit_title"), dialog =>
                {
                    dialog.CanCancelAsync = editor.CanCancelAsync;
                    editor.Complete = () => dialog.Close(true);
                    editor.Cancel = dialog.Cancel;
                    return new TunnelProfileEditorView { DataContext = editor };
                }, new Size(620, 540));
        };
        vm.OpenTunnelEditorAsync = async tunnel =>
        {
            var editor = new TunnelDefinitionEditorViewModel(client, vm.Profiles, tunnel, Label)
            {
                SavedAsync = vm.RefreshAfterChildAsync,
            };
            using var observation = ObserveLanguage(editor, window.Closed);
            await window.ShowDialogAsync<bool?>(
                Label(tunnel is null ? "tunnels.tunnel.new_title" : "tunnels.tunnel.edit_title"), dialog =>
                {
                    dialog.CanCancelAsync = () => Task.FromResult(editor.CanCancel());
                    editor.RequestClose = () => dialog.Close(true);
                    return new TunnelDefinitionEditorView { DataContext = editor };
                }, new Size(650, 520));
        };
        vm.OpenLogsWindowAsync = profile =>
        {
            var logViewModel = new TunnelLogViewModel(client, profile, Label);
            var logWindow = context.Windows.ShowWindow(string.Format(System.Globalization.CultureInfo.CurrentCulture, Label("tunnels.logs.title_format"), profile.Name),
                new TunnelLogWindowView { DataContext = logViewModel }, new Rect(270, 175, 720, 510), Manifest.IconGlyph);
            var observation = ObserveLanguage(logViewModel, logWindow.Closed, () =>
                logWindow.Window.Title = string.Format(System.Globalization.CultureInfo.CurrentCulture, Label("tunnels.logs.title_format"), profile.Name));
            var connectionSubscription = connection.ObserveInvalidation(() => DisposeOnUiThread(logViewModel));
            logWindow.Closed.Register(() =>
            {
                observation.Dispose();
                connectionSubscription.Dispose();
                DisposeOnUiThread(logViewModel);
            });
            _ = logViewModel.StartAsync();
            return Task.CompletedTask;
        };
        var languageObservation = ObserveLanguage(vm, window.Closed, () => window.Window.Title = Label("tunnels.title"));
        var connectionObservation = connection.ObserveInvalidation(() => DisposeOnUiThread(vm));
        window.Closed.Register(() =>
        {
            languageObservation.Dispose();
            connectionObservation.Dispose();
            DisposeOnUiThread(vm);
        });
        await vm.StartAsync();

        IDisposable ObserveLanguage(TunnelObservableObject? model, CancellationToken closed, Action? updateTitle = null)
        {
            var subscription = new LanguageSubscription();
            void Refresh(object? sender, SystemLanguageChangedEventArgs args)
            {
                void Apply()
                {
                    if (closed.IsCancellationRequested || subscription.IsDisposed) return;
                    updateTitle?.Invoke();
                    model?.OnLanguageChanged(sender, args);
                }
                if (Dispatcher.UIThread.CheckAccess()) Apply();
                else Dispatcher.UIThread.Post(Apply);
            }

            subscription.Unsubscribe = () => language.LanguageChanged -= Refresh;
            language.LanguageChanged += Refresh;
            return subscription;
        }
    }

    private sealed class LanguageSubscription : IDisposable
    {
        public Action? Unsubscribe;
        public bool IsDisposed => Volatile.Read(ref Unsubscribe) is null;
        public void Dispose() => Interlocked.Exchange(ref Unsubscribe, null)?.Invoke();
    }
    private static void DisposeOnUiThread(IDisposable model)
    {
        if (Dispatcher.UIThread.CheckAccess()) model.Dispose();
        else Dispatcher.UIThread.Post(model.Dispose);
    }
}
