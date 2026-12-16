using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Explorer;

public sealed class ExplorerPackageApp : IExternalRemoteApplication, IExternalAppActivationHandler
{
    private static readonly AppId Id = new("relaxkonos.explorer");
    private WeakReference<ManagedWindow>? _activationWindow;
    private bool _activationNeedsLogin;

    public ApplicationManifest Manifest { get; } = new(Id, "RemoteExplorer", "1.0.25", "📁", "Remote file manager",
        [AppPermissions.ServerFilesRead, AppPermissions.ServerFilesWrite]);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var workspace = RequireWorkspace(context);
        var window = OpenWorkspace(context, workspace, null);
        _activationNeedsLogin = window is null;
        _activationWindow = new WeakReference<ManagedWindow>(window ?? ShowLoginPrompt(context, workspace));
        return Task.CompletedTask;
    }

    public bool CanHandleActivation(Uri uri) => RelaxKonOsActivationUris.TryReadExplorerPath(uri, out _);

    public Task HandleActivationAsync(IExternalAppContext context, Uri uri, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!RelaxKonOsActivationUris.TryReadExplorerPath(uri, out var path)) return Task.CompletedTask;
        var workspace = RequireWorkspace(context);
        var activationWindow = _activationWindow;
        var needsLogin = _activationNeedsLogin;
        _activationWindow = null;
        _activationNeedsLogin = false;
        if (activationWindow?.TryGetTarget(out var window) == true && (needsLogin || workspace.TryNavigate(window, path)))
            return Task.CompletedTask;

        if (OpenWorkspace(context, workspace, path) is null)
            ShowLoginPrompt(context, workspace);
        return Task.CompletedTask;
    }

    private ManagedWindow? OpenWorkspace(IExternalAppContext context, IExplorerPackageWorkspace workspace, string? path) =>
        workspace.Open(path, new ExplorerPackageViews(
            model => new ExplorerMainView { DataContext = model },
            (source, archivePath) => new ArchiveBrowserView(source, archivePath, workspace.Localize),
            isRoot => new ExplorerTabs(workspace.Localize, isRoot),
            (providerName, formatBytes) => new CloudBrowserView(context.SystemLanguage, workspace.Localize, providerName, formatBytes)),
            (title, presentation) =>
        {
            var view = new ExplorerWorkspaceView(presentation);
            var window = context.Windows.ShowWindow(title, view,
                new Rect(80, 60, 960, 640), Manifest.IconGlyph).Window;
            view.Attach(window);
            return window;
        });

    private ManagedWindow ShowLoginPrompt(IExternalAppContext context, IExplorerPackageWorkspace workspace) =>
        context.Windows.ShowWindow(
            workspace.Localize("application.relaxkonos.explorer.display_name"),
            new ExplorerLoginRequiredView(workspace.Localize("explorer.login_required")),
            new Rect(200, 160, 460, 180), Manifest.IconGlyph,
            canResize: false, canMinimize: false, canMaximize: false).Window;

    private static IExplorerPackageWorkspace RequireWorkspace(IExternalAppContext context) =>
        context.AppId == Id && context is IExplorerPackageContext { ExplorerWorkspace: { } workspace }
            ? workspace
            : throw new InvalidOperationException("Explorer requires its official desktop workspace capability.");
}
