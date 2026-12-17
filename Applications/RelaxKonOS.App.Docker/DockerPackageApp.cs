using Avalonia.Controls;
using Avalonia.Threading;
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
        "0.3.5", "🐳", "Manage the local Docker Engine on the RelaxKonOS Server",
        [AppPermissions.ServerDockerRead, AppPermissions.ServerDockerManage, AppPermissions.ServerComponentsRead],
        ServerRequirements: new ApplicationServerRequirements(Capabilities: [ServerCapabilities.Docker]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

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
        _ = model.StartAsync();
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
