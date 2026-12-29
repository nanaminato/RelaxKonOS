using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RelaxKonOS.App.ApplicationDeployments.ViewModels;
using RelaxKonOS.App.ApplicationDeployments.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Protocol.Common;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.App.ApplicationDeployments;

public sealed class ApplicationDeploymentsPackageApp : IExternalRemoteApplication
{
    private const string TitleKey = "application.relaxkonos.application-deployments.display_name";
    private static readonly string[] ArchivePatterns = ["*.zip", "*.jar", "*.tar", "*.gz", "*.tgz"];

    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.application-deployments"),
        "Application Deployments", "1.0.3", "📦", "Deploy and manage containerized applications on the RelaxKonOS Server",
        [AppPermissions.ServerApplicationDeploymentsRead, AppPermissions.ServerApplicationDeploymentsManage, AppPermissions.ServerFilesRead],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.ApplicationDeployments]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public async Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var connection = context.ServerConnection;
        if (!context.HasAuthenticatedServer || !connection.IsCurrent || context.ServerFiles.IsSshSession)
        {
            ShowNotice(context, context.ServerFiles.IsSshSession ? "ssh" :
                context.HasAuthenticatedServer ? "session_changed" : "login_required");
            return;
        }
        if (!connection.Capabilities.Contains(ServerCapabilities.ApplicationDeployments))
        {
            ShowNotice(context, "status.endpoint_unavailable");
            return;
        }

        var permissions = context.Permissions;
        if (permissions.GetStatus(AppPermissions.ServerApplicationDeploymentsRead) == AppPermissionStatus.Undecided)
            await permissions.RequestAsync(AppPermissions.ServerApplicationDeploymentsRead, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!connection.IsCurrent) { ShowNotice(context, "session_changed"); return; }
        if (!permissions.IsGranted(AppPermissions.ServerApplicationDeploymentsRead))
        {
            ShowNotice(context, "access.read", permissions: true);
            return;
        }
        await OpenWorkspaceAsync(context, null, cancellationToken);
    }

    private void ShowNotice(IExternalAppContext context, string reason, bool permissions = false)
    {
        var language = context.SystemLanguage;
        string Title() => ApplicationDeploymentsLocalization.Resolve(language, TitleKey, TitleKey);
        var notice = new ApplicationDeploymentsLoginRequiredView();
        var owner = context.Windows.ShowWindow(Title(), notice, permissions
            ? new Rect(60, 50, 1220, 780) : new Rect(180, 160, 480, 230), Manifest.IconGlyph);
        var closed = owner.Closed;
        void Refresh(object? sender, SystemLanguageChangedEventArgs args) => Dispatch(closed, () =>
        {
            owner.Window.Title = Title();
            notice.RefreshLanguage();
        });
        language.LanguageChanged += Refresh;
        var cleanup = closed.Register(() => language.LanguageChanged -= Refresh);
        notice.Configure(context, owner, reason, permissions, async () =>
        {
            await OpenWorkspaceAsync(context, owner, closed);
            if (owner.Window.View.Content != notice)
            {
                language.LanguageChanged -= Refresh;
                cleanup.Dispose();
            }
        });
    }

    internal static Control BackupPicker(DefinitionBackupRow[] rows, Func<string, string> label, Func<bool> current,
        Action<DefinitionBackupRow[]> submit, Action cancel) =>
        Shared.UninstallDialogs.Picker(rows, row => row.ToString(),
            key => label("application_deployments." + key), current, submit, cancel);

    internal static Control BackupGrantDialog(IReadOnlyList<DefinitionBackupUninstallAuthorization> grants,
        Func<string, string> label, Func<bool> current, Action close) =>
        Shared.UninstallDialogs.Codes(grants.Min(g => g.ExpiresAt), "Linux    --backup-authorizations\nWindows    -BackupAuthorizations",
            grants.Select((g, i) => $"{i + 1}.  {g.BackupId:D}\n{g.PlanId}"),
            () => string.Join(",", grants.Select(g => g.AuthorizationId)),
            key => label("application_deployments." + key), current, close);

    internal static Control VolumeDialog(IReadOnlyList<RetainedVolumeDto> rows, Func<string, string> label,
        Action<RetainedVolumeDto?> close)
    {
        string Text(string key) => label("application_deployments.volumes." + key);
        var list = new StackPanel { Spacing = 16 };
        foreach (var row in rows)
        {
            var item = new StackPanel { Spacing = 4 };
            item.Children.Add(new TextBlock { Text = row.Name, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                FontWeight = Avalonia.Media.FontWeight.SemiBold });
            item.Children.Add(new TextBlock { Text = row.ApplicationId.ToString("D") });
            if (row.LastAttempt is { } receipt)
            {
                var key = receipt.Outcome switch
                {
                    RetainedVolumeOutcome.Removed => "done",
                    RetainedVolumeOutcome.Rejected => "rejected",
                    _ => "unknown"
                };
                item.Children.Add(new TextBlock { Text = Text(key) + "\n" + receipt.PlanId,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap });
            }
            if (row.LastAttempt == null || row.LastAttempt.Outcome == RetainedVolumeOutcome.Rejected)
            {
                var review = new Button { Content = Text("review") };
                review.Click += (_, _) => close(row);
                item.Children.Add(review);
            }
            list.Children.Add(item);
        }
        var cancel = new Button { Content = label("common.cancel"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        cancel.Click += (_, _) => close(null);
        var panel = new DockPanel { Margin = new Avalonia.Thickness(16) };
        DockPanel.SetDock(cancel, Dock.Bottom);
        panel.Children.Add(cancel);
        panel.Children.Add(new ScrollViewer { Content = list, Margin = new Avalonia.Thickness(0, 0, 0, 12) });
        return panel;
    }

    internal static Control CatalogGrantDialog(CatalogUninstallAuthorization grant,
        Func<string, string> label, Func<bool> current, Action close) =>
        Shared.UninstallDialogs.Codes(grant.ExpiresAt, "Linux    --deployment-authorization\nWindows    -DeploymentAuthorization",
            [$"{grant.ApplicationId:D}\n{grant.PlanId}"], () => grant.AuthorizationId,
            key => label("application_deployments." + key), current, close);

    private async Task OpenWorkspaceAsync(IExternalAppContext context, IExternalAppWindowHandle? existing,
        CancellationToken cancellationToken)
    {
        var language = context.SystemLanguage;
        string Label(string key) => ApplicationDeploymentsLocalization.Resolve(language, key, key);
        var connection = context.ServerConnection;
        var permissions = context.Permissions;
        if (permissions.GetStatus(AppPermissions.ServerApplicationDeploymentsManage) == AppPermissionStatus.Undecided)
            await permissions.RequestAsync(AppPermissions.ServerApplicationDeploymentsManage, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!connection.IsCurrent || !permissions.IsGranted(AppPermissions.ServerApplicationDeploymentsRead))
        {
            if (existing is null) ShowNotice(context, connection.IsCurrent ? "access.read" : "session_changed", connection.IsCurrent);
            return;
        }

        var client = context.ApplicationDeployments;
        var model = new ApplicationDeploymentsViewModel(client, permissions, Label) { TimelineActivation = context.Activations };
        var view = ApplicationDeploymentsWorkspace.Create(model);
        var window = existing ?? context.Windows.ShowWindow(Label(TitleKey), view, new Rect(60, 50, 1220, 780), Manifest.IconGlyph);
        if (existing is not null) window.Window.View.Content = view;
        view.AttachWindowHeader(window.Window);

        model.ConfirmAsync = message => window.ConfirmAsync(Label("common.confirm"), message.Resolve(), Label("common.confirm"));
        model.CanTransferDescriptor = () => !window.Closed.IsCancellationRequested && connection.IsCurrent &&
            connection.IsController && model.CanRead && model.CanManage;
        model.ShowCatalogGrantAsync = async (grant, current) =>
        {
            if (!current()) throw new OperationCanceledException();
            await window.ShowDialogAsync<bool>(Label("application_deployments.catalog.uninstall_grant"), dialog =>
                CatalogGrantDialog(grant, Label, current, () => dialog.Close(false)), new Size(610, 472));
        };
        model.PickBackupsAsync = (rows, current) => window.ShowDialogAsync<DefinitionBackupRow[]>(
            Label("application_deployments.backup_uninstall"), dialog =>
                BackupPicker(rows, Label, current, dialog.Close, dialog.Cancel), new Size(620, 490));
        model.ShowBackupGrantAsync = async (grants, current) =>
        {
            if (!current()) throw new OperationCanceledException();
            await window.ShowDialogAsync<bool>(Label("application_deployments.backup_uninstall"), dialog =>
                BackupGrantDialog(grants, Label, current, () => dialog.Close(false)), new Size(610, 472));
        };
        var descriptor = new FilePickerFileType("RelaxKonOS") { Patterns = ["*.rkdeploy"] };
        model.SaveDescriptorFile = async (id, data) =>
        {
            var top = TopLevel.GetTopLevel(view) ?? throw new InvalidOperationException();
            using var file = await top.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = Label("application_deployments.descriptor_export"), SuggestedFileName = $"{id:D}.rkdeploy",
                DefaultExtension = "rkdeploy", FileTypeChoices = [descriptor], ShowOverwritePrompt = true
            });
            if (file == null || !model.CanTransferDescriptor() || model.SelectedApplication?.Id != id) return false;
            await using var output = await file.OpenWriteAsync();
            if (!model.CanTransferDescriptor() || model.SelectedApplication?.Id != id) return false;
            if (output.CanSeek) output.SetLength(0);
            await output.WriteAsync(data, window.Closed);
            return true;
        };
        model.OpenDescriptorFile = async () =>
        {
            var top = TopLevel.GetTopLevel(view) ?? throw new InvalidOperationException();
            using var file = (await top.StorageProvider.OpenFilePickerAsync(new()
                { Title = Label("application_deployments.descriptor_restore"), FileTypeFilter = [descriptor] })).SingleOrDefault();
            if (file == null || !model.CanTransferDescriptor()) return null;
            if (!file.Name.EndsWith(".rkdeploy", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            await using var input = await file.OpenReadAsync();
            var data = new byte[DeploymentDescriptorBackup.MaximumBytes + 1];
            var count = await input.ReadAtLeastAsync(data, data.Length, false, window.Closed);
            return data[..count];
        };
        model.ShowWizardAsync = async wizard =>
        {
            void Update(object? sender, SystemLanguageChangedEventArgs args) =>
                Dispatch(window.Closed, () => wizard.OnLanguageChanged(sender, args));
            language.LanguageChanged += Update;
            try
            {
                await window.ShowDialogAsync<bool>(Label("application_deployments.wizard.title"),
                    dialog => new DeploymentWizardView(wizard, dialog), new Size(780, 740));
            }
            finally
            {
                language.LanguageChanged -= Update;
                wizard.StopObserving();
            }
        };
        model.SelectRetainedVolumeAsync = rows => window.ShowDialogAsync<RetainedVolumeDto?>(
            Label("application_deployments.volumes.title"),
            dialog => VolumeDialog(rows, Label, row => dialog.Close(row)), new Size(620, 456));
        model.ShowCatalogAsync = releases => window.ShowDialogAsync<CatalogApplicationInstallDto?>(
            Label("application_deployments.catalog.title"), dialog =>
            {
                var descriptor = connection.Platform is { } platform ? new ServerDescriptorDto(platform, connection.Capabilities) : null;
                return new ApplicationCatalogView(client, releases, descriptor, dialog, Label, language);
            }, new Size(600, 680));
        model.ShowCatalogUpgradeAsync = (application, releases) => window.ShowDialogAsync<DeploymentOperationDto?>(
            Label("application_deployments.catalog.upgrade"),
            dialog => new ApplicationCatalogUpgradeView(client, application, releases, dialog, Label), new Size(680, 520));

        model.CopyToClipboardAsync = async address =>
        {
            if (TopLevel.GetTopLevel(view)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(address);
        };
        model.OpenInBrowserAsync = async address =>
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp
                || TopLevel.GetTopLevel(view)?.Launcher is not { } launcher || !await launcher.LaunchUriAsync(uri))
                throw new System.ComponentModel.Win32Exception();
        };

        model.PickLocalArchiveAsync = async () =>
        {
            if (TopLevel.GetTopLevel(view)?.StorageProvider is not { } storage) return null;
            var selected = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Label("application_deployments.wizard.choose_local_archive"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Label("application_deployments.wizard.archive_file_type")) { Patterns = ArchivePatterns }],
            });
            var file = selected.FirstOrDefault();
            return file is null || window.Closed.IsCancellationRequested ? null : new LocalDeploymentArchive(file.Name, file.OpenReadAsync);
        };

        model.PickServerArchiveAsync = async () =>
        {
            if (permissions.GetStatus(AppPermissions.ServerFilesRead) == AppPermissionStatus.Undecided)
                await permissions.RequestAsync(AppPermissions.ServerFilesRead, window.Closed);
            if (!connection.IsCurrent || !permissions.IsGranted(AppPermissions.ServerFilesRead)) return null;
            var picked = await context.ServerFiles.PickAsync(window,
                new ServerFilePickerOptions(Label("application_deployments.wizard.choose_server_archive"), ServerFilePickerMode.OpenFile));
            return picked.Status == AppCapabilityResult.Succeeded ? picked.Path : null;
        };

        void Refresh(object? sender, SystemLanguageChangedEventArgs args) => Dispatch(window.Closed, () =>
        {
            window.Window.Title = Label(TitleKey);
            model.OnLanguageChanged(sender, args);
        });

        language.LanguageChanged += Refresh;
        var observation = connection.ObserveInvalidation(() => Dispatch(window.Closed, model.StopObserving));
        window.Closed.Register(() =>
        {
            language.LanguageChanged -= Refresh;
            observation.Dispose();
            if (Dispatcher.UIThread.CheckAccess()) model.StopObserving();
            else Dispatcher.UIThread.Post(model.StopObserving);
        });
        await model.StartAsync();
    }

    private static void Dispatch(CancellationToken closed, Action action)
    {
        void Apply() { if (!closed.IsCancellationRequested) action(); }
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }
}
