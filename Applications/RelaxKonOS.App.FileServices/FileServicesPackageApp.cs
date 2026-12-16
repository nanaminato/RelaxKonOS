using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.App.FileServices.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.WindowManager;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.App.FileServices;

public sealed class FileServicesPackageApp : IExternalRemoteApplication
{
    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.file-services"), "File Services", "1.0.1", "🗄",
        "Manage the host SMB control plane",
        [AppPermissions.ServerFileServicesRead, AppPermissions.ServerFileServicesManage,
            AppPermissions.ServerComponentsRead, AppPermissions.ServerFilesRead],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.FileServices]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public async Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var language = context.SystemLanguage;
        string Label(string key) => FileServicesLocalization.Resolve(language, key);
        var connection = context.ServerConnection;
        if (!context.HasAuthenticatedServer || !connection.IsCurrent || context.ServerFiles.IsSshSession)
        {
            var reason = context.ServerFiles.IsSshSession ? "file_services.ssh_unavailable"
                : !context.HasAuthenticatedServer ? "file_services.login_required" : "file_services.session_changed";
            var message = new TextBlock { Text = Label(reason), TextWrapping = TextWrapping.Wrap };
            var reopen = new Button
            {
                Name = "ReopenButton", Content = Label("file_services.reopen"),
                IsVisible = !context.ServerFiles.IsSshSession, Classes = { "primary" }
            };
            var close = new Button { Name = "CloseButton", Content = Label("common.close") };
            var actions = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                Spacing = 8, Children = { reopen, close }
            };
            var body = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = message
            };
            Grid.SetRow(actions, 1);
            var panel = new Grid
            {
                Margin = new Thickness(16), RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8,
                Children = { body, actions }
            };
            panel.Classes.Add("builtin-app");
            var notice = context.Windows.ShowWindow(Label("file_services.title"), panel,
                new Rect(180, 160, 440, 200), Manifest.IconGlyph, false, false, false);
            var noticeClosed = notice.Closed;
            if (reopen.IsVisible)
            {
                var activation = context.Activations;
                var uri = RelaxKonOsActivationUris.LaunchApplication(context.AppId);
                reopen.Click += (_, _) =>
                {
                    if (noticeClosed.IsCancellationRequested) return;
                    notice.Window.CloseCommand.Execute(null);
                    if (noticeClosed.IsCancellationRequested) activation.Activate(uri);
                };
            }
            close.Click += (_, _) => notice.Window.CloseCommand.Execute(null);
            panel.Loaded += (_, _) => (reopen.IsVisible ? reopen : close).Focus();
            panel.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = true;
                notice.Window.CloseCommand.Execute(null);
            };
            void UpdateNotice(object? sender, SystemLanguageChangedEventArgs args) =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (noticeClosed.IsCancellationRequested) return;
                    notice.Window.Title = Label("file_services.title");
                    message.Text = Label(reason);
                    reopen.Content = Label("file_services.reopen");
                    close.Content = Label("common.close");
                });
            language.LanguageChanged += UpdateNotice;
            noticeClosed.Register(() => language.LanguageChanged -= UpdateNotice);
            return;
        }

        if (context.Permissions.GetStatus(AppPermissions.ServerFileServicesRead) == AppPermissionStatus.Undecided)
            await context.Permissions.RequestAsync(AppPermissions.ServerFileServicesRead, cancellationToken);
        if (context.Permissions.IsGranted(AppPermissions.ServerFileServicesRead)
            && context.Permissions.GetStatus(AppPermissions.ServerFileServicesManage) == AppPermissionStatus.Undecided)
            await context.Permissions.RequestAsync(AppPermissions.ServerFileServicesManage, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var model = new FileServicesViewModel(context.FileServices, context.Permissions, () => connection.IsCurrent, Label);
        IExternalAppWindowHandle? handle = null;
        var workspace = new FileServicesWorkspace(model,
            () => context.ComponentDependencies?.CreateSettingsView(handle!) ?? new ContentControl());
        var owner = context.Windows.ShowWindow(Label("file_services.title"), workspace, new Rect(90, 80, 960, 720), Manifest.IconGlyph);
        handle = owner;
        var closed = owner.Closed;
        workspace.AttachWindowHeader(owner.Window);

        if (context.FileServicesAdministratorPrompt is { } prompt)
            model.RequestHostAdministratorCredentialsAsync = error => prompt.RequestAsync(owner, error);
        model.RequestSambaPasswordAsync = () => owner.ShowDialogAsync<string?>(Label("file_services.samba_password"),
            dialog => new FileServicesPasswordDialogView(dialog, Label, Label("file_services.samba_password"),
                Label("file_services.password_rules"), validate: FileServicesViewModel.ValidSambaPassword), new Size(460, 210));
        model.ConfirmPatchAsync = summary => owner.ShowDialogAsync<bool>(Label("file_services.patch_submit"),
            dialog => FileServicesConfirmationView.ApplyPatch(summary, dialog, Label), new Size(560, 360));
        model.ShowShareEditorAsync = ShowShareEditorAsync;

        void Dispatch(Action action)
        {
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
            void Apply() { if (!closed.IsCancellationRequested) action(); }
        }

        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args) => Dispatch(() =>
        {
            owner.Window.Title = Label("file_services.title");
            model.RefreshLocalization();
        });

        language.LanguageChanged += LanguageChanged;
        var observation = connection.ObserveInvalidation(() => Dispatch(model.InvalidateWindowSession));
        closed.Register(() =>
        {
            observation.Dispose();
            language.LanguageChanged -= LanguageChanged;
        });
        await model.StartAsync();

        async Task ShowShareEditorAsync(bool editing)
        {
            var confirmPatch = model.ConfirmPatchAsync;
            try
            {
                var title = Label(editing ? "file_services.share_edit_title" : "file_services.share_new_title");
                await owner.ShowDialogAsync<bool>(title, dialog =>
                {
                    model.ConfirmPatchAsync = summary => dialog.ShowDialogAsync<bool>(Label("file_services.patch_submit"),
                            review => FileServicesConfirmationView.ApplyPatch(summary, review, Label), new Size(560, 360));
                    model.ConfirmSharePathAsync = path => dialog.ShowDialogAsync<bool>(Label("file_services.path_warning_title"),
                        warning => FileServicesConfirmationView.ShareOutsideRoot(path, warning, Label), new Size(480, 260));
                    model.ShowSharePathPickerAsync = async () =>
                    {
                        if (context.Permissions.GetStatus(AppPermissions.ServerFilesRead) == AppPermissionStatus.Undecided)
                            await context.Permissions.RequestAsync(AppPermissions.ServerFilesRead, closed);
                        if (dialog.Window is not { } modal) return null;
                        var picked = await context.ServerFiles.PickAsync(owner,
                            new ServerFilePickerOptions(Label("file_services.select_folder"), ServerFilePickerMode.SelectFolder), modal);
                        return picked.Status == AppCapabilityResult.Succeeded ? picked.Path : null;
                    };
                    return new FileServicesShareDialogView(model, dialog, editing, (draft, busy, changed) =>
                        draft.CanCancelAsync = async () =>
                        {
                            if (busy()) return false;
                            if (!changed()) return true;
                            return await owner.ConfirmNestedAsync(draft, Label("common.discard_title"),
                                Label("common.discard_message"), Label("common.discard")) && !busy();
                        });
                }, new Size(720, 700));
            }
            finally
            {
                model.ConfirmPatchAsync = confirmPatch;
                model.ConfirmSharePathAsync = null;
                model.ShowSharePathPickerAsync = null;
            }
        }
    }
}
