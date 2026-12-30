using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.App.CodeEditor;
using RelaxKonOS.App.Git.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.WindowManager;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.App.Git;

public sealed class GitPackageApp : IExternalRemoteApplication
{
    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.git"), "Project Editor", "0.3.21", "💻",
        "Edit project files and manage Git repositories on the RelaxKonOS Server",
        [AppPermissions.ServerGitRead, AppPermissions.ServerGitManage, AppPermissions.ServerFilesRead,
            AppPermissions.ServerFilesWrite, AppPermissions.ServerComponentsRead],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.Git]),
        InstancePolicy: ApplicationInstancePolicy.MultiWindow);

    public async Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var language = context.SystemLanguage;
        string Label(string key) => GitLocalization.Resolve(language, key);
        if (!context.HasAuthenticatedServer || context.ServerFiles.IsSshSession || !context.ServerConnection.IsCurrent)
        {
            ShowAccessNotice(context, context.ServerFiles.IsSshSession ? "git.access.ssh" : "git.login_required.message");
            return;
        }
        if (!context.ServerConnection.Capabilities.Contains(ServerCapabilities.Git))
        {
            ShowAccessNotice(context, "git.access.unavailable");
            return;
        }

        if (context.Permissions.GetStatus(AppPermissions.ServerGitRead) == AppPermissionStatus.Undecided)
            await context.Permissions.RequestAsync(AppPermissions.ServerGitRead, cancellationToken);
        if (!context.Permissions.IsGranted(AppPermissions.ServerGitRead))
        {
            ShowAccessNotice(context, "git.access.read", permissions: true);
            return;
        }
        if (context.Permissions.GetStatus(AppPermissions.ServerGitManage) == AppPermissionStatus.Undecided)
            await context.Permissions.RequestAsync(AppPermissions.ServerGitManage, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (!context.ServerConnection.IsCurrent)
        {
            ShowAccessNotice(context, "git.login_required.message");
            return;
        }

        var files = new SdkEditorWorkspaceFiles(context.ServerFiles, Label, context.Permissions);
        var vm = new GitClientViewModel(context.Git, Label);
        var project = new ProjectEditorViewModel(vm, context.Git, files, context.ServerFiles.IsPathCaseSensitive,
            context.TextEditorPreferences?.DefaultEncoding ?? "UTF-8", files.PathExistsAsync);
        var view = GitClientWorkspace.Create(vm, project);
        IExternalAppWindowHandle owner;
        try
        {
            owner = context.Windows.ShowWindow(Label("git.title"), view, new Rect(70, 55, 1180, 760), Manifest.IconGlyph);
        }
        catch
        {
            project.Dispose();
            throw;
        }

        var closed = owner.Closed;
        var dialogs = new GitClientDialogs(new PackageDialogPresenter(owner), Label);
        view.BindWindow(owner.Window);
        vm.BuildUninstallLifetime = closed;
        vm.CanManageBuildUninstall = () => !closed.IsCancellationRequested && context.ServerConnection.IsCurrent &&
            context.Permissions.IsGranted(AppPermissions.ServerGitRead) && context.Permissions.IsGranted(AppPermissions.ServerGitManage);
        dialogs.Configure(owner.Window, vm);
        CodeEditorPackageApp.ConfigureEditorDialogs(context, owner, project.Editor, files, Label);
        vm.RequestOpenHostingUriAsync = uri =>
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return Task.CompletedTask;
        };
        vm.ShowRemotePathPickerAsync = async () =>
        {
            if (context.Permissions.GetStatus(AppPermissions.ServerFilesRead) == AppPermissionStatus.Undecided)
                await context.Permissions.RequestAsync(AppPermissions.ServerFilesRead, closed);
            var result = await context.ServerFiles.PickAsync(owner,
                new ServerFilePickerOptions(Label("git.dialog.select_folder.title"), ServerFilePickerMode.SelectFolder));
            return result.Status == AppCapabilityResult.Succeeded ? result.Path : null;
        };
        project.RequestDraftActionAsync = documents => owner.ShowDialogAsync<EditorDraftAction>(
            Label("git.editor.drafts_title"), dialog => new ProjectDraftDialog(
                documents.Select(item => item.Path ?? item.DisplayName).ToArray(), dialog.Close, Label), new Size(540, 360));
        project.Editor.RequestCloseDocumentAsync = async document =>
        {
            var snapshot = (document.Revision, document.Path, document.EncodingName, document.Version);
            var action = await project.RequestDraftActionAsync([document]);
            if (closed.IsCancellationRequested || !project.Editor.OpenDocuments.Contains(document) ||
                snapshot != (document.Revision, document.Path, document.EncodingName, document.Version)) return false;
            return action == EditorDraftAction.Discard
                || action == EditorDraftAction.Save && await project.Editor.SaveDocumentAsync(document);
        };

        if (context.ComponentDependencies is { } dependencies)
            view.OpenSettings = () => _ = owner.ShowDialogAsync<bool>(Label("common.settings"),
                _ => dependencies.CreateSettingsView(owner) ?? new ContentControl(), new Size(620, 440));

        void RefreshLanguage(object? sender, SystemLanguageChangedEventArgs args)
        {
            void Apply()
            {
                if (closed.IsCancellationRequested) return;
                owner.Window.Title = Label("git.title");
                project.RefreshLocalization();
            }

            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
        }

        language.LanguageChanged += RefreshLanguage;
        closed.Register(() =>
        {
            language.LanguageChanged -= RefreshLanguage;
            view.DisposeGitDock();
            project.Dispose();
        });
        await vm.StartAsync();
    }

    private void ShowAccessNotice(IExternalAppContext context, string messageKey, bool permissions = false)
    {
        var language = context.SystemLanguage;
        string Label(string key) => GitLocalization.Resolve(language, key);
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var settings = new Button { IsVisible = permissions };
        var retry = new Button();
        var close = new Button();
        (permissions ? settings : retry).Classes.Add("primary");
        var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { settings, retry, close } };
        var content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = { message, actions } };
        var notice = new ScrollViewer
        {
            Content = content,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        notice.Classes.Add("builtin-app");
        var owner = context.Windows.ShowWindow(Label("git.title"), notice,
            new Rect(180, 160, 480, 230), Manifest.IconGlyph, canMaximize: false);
        var closed = owner.Closed;

        void Refresh()
        {
            if (closed.IsCancellationRequested) return;
            owner.Window.Title = Label("git.title");
            message.Text = Label(messageKey);
            settings.Content = Label("git.access.permissions");
            retry.Content = Label("git.log.retry");
            close.Content = Label("common.close");
        }
        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
        {
            if (Dispatcher.UIThread.CheckAccess()) Refresh();
            else Dispatcher.UIThread.Post(Refresh);
        }
        language.LanguageChanged += LanguageChanged;
        closed.Register(() => language.LanguageChanged -= LanguageChanged);
        Refresh();

        settings.Click += async (_, _) =>
        {
            settings.IsEnabled = false;
            try { await context.Permissions.OpenSettingsAsync(); }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { }
            catch (Exception) { messageKey = "git.access.settings_failed"; Refresh(); }
            finally { settings.IsEnabled = true; }
        };
        close.Click += (_, _) => owner.Window.CloseCommand.Execute(null);
        retry.Click += (_, _) =>
        {
            if (closed.IsCancellationRequested) return;
            if (permissions && context.ServerConnection.IsCurrent &&
                !context.Permissions.IsGranted(AppPermissions.ServerGitRead))
            {
                messageKey = "git.access.read";
                Refresh();
                settings.Focus();
                return;
            }

            // A package context belongs to one server session. Re-enter through the Shell after sign-in.
            if (context.Activations.Activate(RelaxKonOsActivationUris.LaunchApplication(Manifest.Id)).IsAccepted)
                owner.Window.CloseCommand.Execute(null);
            else
            {
                messageKey = "git.access.retry_failed";
                Refresh();
            }
        };
        notice.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape) return;
            e.Handled = true;
            owner.Window.CloseCommand.Execute(null);
        };
    }

    private sealed class PackageDialogPresenter(IExternalAppWindowHandle window) : IGitDialogPresenter
    {
        public Task<TResult?> ShowDialogAsync<TResult>(ManagedWindow owner, string title,
            Func<ModalDialog<TResult>, Control> content, Size preferredSize) =>
            window.ShowOwnedDialogAsync(owner, title, content, preferredSize);
    }
}
