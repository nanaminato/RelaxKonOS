using RelaxKonOS.AppSDK;
using RelaxKonOS.App.ServerCenter.Views;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;

namespace RelaxKonOS.App.ServerCenter;

public sealed class ServerCenterPackageApp : IExternalRemoteApplication
{
    private static readonly AppId Id = new("relaxkonos.server-center");

    public ApplicationManifest Manifest { get; } = new(
        Id, "Install or manage server", "1.0.0", "🖧", "SSH hosts and RelaxKonOS installation",
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.AppId != Id || context is not IServerCenterPackageContext { ServerCenterWorkspace: { } workspace })
            throw new InvalidOperationException("Server Center requires its official desktop workspace capability.");

        workspace.Open(presentation =>
        {
            var content = new ServerCenterWorkspace(presentation);
            var host = context.Windows.ShowWindow(presentation.Title, content,
                new Rect(70, 50, 1120, 760), Manifest.IconGlyph);
            presentation.Hosts.ConfirmRemoveHostAsync = host.ConfirmAsync;
            presentation.History.ConfirmClearHistoryAsync = host.ConfirmAsync;
            var window = host.Window;
            content.AttachWindowHeader(window);
            return window;
        }, (review, dialog, localize) => new ServerRollbackConfirmationView(review, dialog, localize),
            (presentation, section, close, browse) => new ServerCenterManagementDialog(presentation, section, close, browse),
            (addresses, closeText, close) => new ServerHostAddressesView(addresses, closeText, close));
        return Task.CompletedTask;
    }
}
