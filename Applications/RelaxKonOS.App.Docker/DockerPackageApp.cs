using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.App.Docker.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.App.Docker;

public sealed class DockerPackageApp : IExternalRemoteApplication
{
    private const string TitleKey = "application.relaxkonos.docker.display_name";

    public ApplicationManifest Manifest { get; } = new(new AppId("relaxkonos.docker"), "Docker Manager",
        "0.3.7", "🐳", "Manage the local Docker Engine on the RelaxKonOS Server",
        [AppPermissions.ServerDockerRead, AppPermissions.ServerDockerManage, AppPermissions.ServerComponentsRead, AppPermissions.ServerFilesRead],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.Docker]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    internal static Control SourceGrantDialog(IReadOnlyList<DockerSourceUninstallAuthorization> grants, DockerText text,
        Func<bool> current, Action close) =>
        Shared.UninstallDialogs.Codes(grants.Min(g => g.ExpiresAt), "Linux    --compose-authorizations\nWindows    -ComposeAuthorizations",
            grants.Select((g, i) => $"{i + 1}.  {g.ProjectName}\n{g.PlanId}"),
            () => string.Join(",", grants.Select(g => g.AuthorizationId)),
            key => text.Get("docker." + key), current, close);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var language = context.SystemLanguage;
        var text = DockerLocalization.ForLanguage(language);
        if (!context.HasAuthenticatedServer)
        {
            var notice = new DockerLoginRequiredView(text, language);
            var signInWindow = context.Windows.ShowWindow(text.Get(TitleKey), notice,
                new Rect(180, 160, 470, 210), Manifest.IconGlyph, false, false, false);
            var activation = context.Activations;
            var uri = RelaxKonOsActivationUris.LaunchApplication(context.AppId);
            notice.AttachActions(signInWindow, () => activation.Activate(uri));
            ObserveLanguage(signInWindow, language, text, () => { });
            return Task.CompletedTask;
        }

        var model = new DockerManagerViewModel(context.DockerResources, text) { TimelineActivation = context.Activations };
        var proxy = new DockerProxyStatusViewModel(context.DockerResources, text);
        var mirrors = new DockerImageMirrorsViewModel(context.DockerImageMirrors, text);
        IExternalAppWindowHandle? owner = null;
        Control? settings = null;
        var dependencies = context.ComponentDependencies;
        var workspace = new DockerManagerWorkspace(model, proxy, mirrors,
            () => DockerManagerDialogs.ShowCreateContainerAsync(owner!, model),
            () => DockerManagerDialogs.ShowDeployStackAsync(owner!, model),
            () => DockerManagerDialogs.ShowPullImageAsync(owner!, model),
            () => DockerManagerDialogs.ShowCreateNetworkAsync(owner!, model),
            () => DockerManagerDialogs.ShowCreateVolumeAsync(owner!, model),
            dependencies is null ? null : () => settings ??= dependencies.CreateSettingsView(owner!),
            () => new DockerNativeInventoryView(context.DockerResources, language, context.ServerFiles, owner));
        owner = context.Windows.ShowWindow(text.Get(TitleKey), workspace, new Rect(70, 55, 1180, 760), Manifest.IconGlyph);
        workspace.AttachWindowHeader(owner.Window);
        var connection = context.ServerConnection;
        var permissions = context.Permissions;
        var tar = new FilePickerFileType("Docker tar") { Patterns = ["*.tar"] };
        model.WorkspaceLifetime = owner.Closed;
        model.ManagementAccess = () => !owner.Closed.IsCancellationRequested && connection.IsCurrent &&
            connection.IsController && permissions.IsGranted(AppPermissions.ServerDockerRead) &&
            permissions.IsGranted(AppPermissions.ServerDockerManage);
        model.ConfirmArchive = (message, action) => owner.ConfirmAsync(text.Get("docker.images"), message, action);
        model.PickArchive = async title =>
        {
            var top = TopLevel.GetTopLevel(workspace) ?? throw new InvalidOperationException();
            using var file = (await top.StorageProvider.OpenFilePickerAsync(new()
            {
                Title = title, FileTypeFilter = [tar], AllowMultiple = false
            })).SingleOrDefault();
            if (file == null || !model.ManagementAccess()) return null;
            await using var input = await file.OpenReadAsync();
            var bytes = new byte[DockerImportArchive.MaxBytes + 1];
            var count = await input.ReadAtLeastAsync(bytes, bytes.Length, false, owner.Closed);
            if (count == bytes.Length) throw new InvalidDataException();
            return bytes[..count];
        };
        model.SaveArchive = async (imageId, data, current) =>
        {
            var top = TopLevel.GetTopLevel(workspace) ?? throw new InvalidOperationException();
            using var file = await top.StorageProvider.SaveFilePickerAsync(new()
            {
                Title = text.Get("docker.archive.export"), SuggestedFileName = $"image-{imageId[7..19]}.tar",
                DefaultExtension = "tar", FileTypeChoices = [tar], ShowOverwritePrompt = true
            });
            if (file == null || !current()) return false;
            await using var output = await file.OpenWriteAsync();
            if (!current()) return false;
            if (output.CanSeek) output.SetLength(0);
            await output.WriteAsync(data, owner.Closed);
            return true;
        };
        ObserveLanguage(owner, language, text, () =>
        {
            model.RefreshLocalization();
            proxy.RefreshLocalization();
            mirrors.RefreshLocalization();
        });

        mirrors.ConfirmRemovalAsync = message =>
            owner.ConfirmAsync(text.Get("common.delete"), message, text.Get("common.delete"));
        model.RequestStackConfirmationAsync = (message, action) =>
            owner.ConfirmAsync(text.Get("docker.stacks"), message, action);
        model.ShowSourceAuthorizationAsync = async (grants, current) =>
        {
            if (!current()) throw new OperationCanceledException();
            await owner.ShowDialogAsync<bool>(text.Get("docker.uninstall_source"), dialog =>
                SourceGrantDialog(grants, text, current, () => dialog.Close(false)), new Size(610, 472));
        };
        model.RequestResolutionConfirmationAsync = (message, action) =>
            owner.ConfirmAsync(text.Get("docker.resolution.review"), message, action);
        model.RequestContainerConfirmationAsync = (message, action) =>
            owner.ConfirmAsync(text.Get("docker.containers"), message, action);
        model.RequestEngineConfirmationAsync = (message, action) =>
            owner.ConfirmAsync(text.Get("docker.engine.control"), message, action);
        model.ShowDockerUnavailableAsync = () => DockerManagerDialogs.ShowDockerUnavailableAsync(owner, model);
        model.ShowEditContainerAsync = () => DockerManagerDialogs.ShowEditContainerAsync(owner, model);
        model.ShowEditStackAsync = () => DockerManagerDialogs.ShowEditStackAsync(owner, model);
        model.ShowContainerDetailsAsync = () => DockerManagerDialogs.ShowContainerDetailsAsync(owner, model);
        model.ShowResourceDetailsAsync = () => DockerManagerDialogs.ShowResourceDetailsAsync(owner, model);
        model.ShowErrorDialogAsync = message => DockerManagerDialogs.ShowErrorDialogAsync(owner, text, message);
        model.RequestDeletionConfirmationAsync = message =>
            owner.ConfirmAsync(text.Get("common.delete"), message, text.Get("common.delete"));
        model.TryOpenFileBrowser = path =>
            context.Activations.Activate(RelaxKonOsActivationUris.ExplorerPath(path)).IsAccepted;
        var subscription = connection.ObserveInvalidation(() =>
        {
            void Close()
            {
                if (!owner.Closed.IsCancellationRequested) owner.Window.CloseCommand.Execute(null);
            }
            if (Dispatcher.UIThread.CheckAccess()) Close();
            else Dispatcher.UIThread.Post(Close);
        });
        owner.Closed.Register(subscription.Dispose);
        if (!owner.Closed.IsCancellationRequested && connection.IsCurrent) _ = model.StartAsync();
        return Task.CompletedTask;
    }

    private static void ObserveLanguage(IExternalAppWindowHandle owner, ISystemLanguage language, DockerText text, Action refresh)
    {
        var closed = owner.Closed;
        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
        {
            void Apply()
            {
                if (closed.IsCancellationRequested) return;
                owner.Window.Title = text.Get(TitleKey);
                refresh();
            }

            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);
        }

        language.LanguageChanged += LanguageChanged;
        closed.Register(() => language.LanguageChanged -= LanguageChanged);
    }
}
