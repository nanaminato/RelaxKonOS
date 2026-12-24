using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RelaxKonOS.App.Firewall.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.WindowManager;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using Size = RelaxKonOS.Core.Primitives.Size;

namespace RelaxKonOS.App.Firewall;

public sealed class FirewallPackageApp : IExternalRemoteApplication
{
    private const string TitleKey = "application.relaxkonos.firewall.display_name";

    public ApplicationManifest Manifest { get; } = new(
        new AppId("relaxkonos.firewall"), "Firewall", "1.0.2", "🧱", "Manage host firewall policies and rules",
        [AppPermissions.ServerFirewallRead, AppPermissions.ServerFirewallManage],
        ServerRequirements: new ApplicationServerRequirements(
            Platforms: [ApplicationPlatformNames.Linux, ApplicationPlatformNames.Windows], Capabilities: [ServerCapabilities.Firewall]),
        InstancePolicy: ApplicationInstancePolicy.SingleWindow);

    public async Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var language = context.SystemLanguage;
        string Localize(string key, string fallback) => FirewallLocalization.Resolve(language, key, fallback);
        string Label(string key) => Localize(key, key);

        var connection = context.ServerConnection;
        if (!context.HasAuthenticatedServer || !connection.IsCurrent)
        {
            context.Windows.ShowWindow(Label(TitleKey),
                new TextBlock { Text = Label("firewall.login_required"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24) },
                new Rect(180, 160, 470, 180), Manifest.IconGlyph, false, false, false);
            return;
        }

        var permissions = context.Permissions;
        if (permissions.GetStatus(AppPermissions.ServerFirewallRead) == AppPermissionStatus.Undecided)
            await permissions.RequestAsync(AppPermissions.ServerFirewallRead, cancellationToken);
        if (permissions.IsGranted(AppPermissions.ServerFirewallRead)
            && permissions.GetStatus(AppPermissions.ServerFirewallManage) == AppPermissionStatus.Undecided)
            await permissions.RequestAsync(AppPermissions.ServerFirewallManage, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var native = context.FirewallObservation ?? throw new InvalidOperationException("Firewall observation is unavailable.");
        var view = new FirewallObservationView(native, language, connection);
        var owner = context.Windows.ShowWindow(Label(TitleKey), view, new Rect(70, 55, 1120, 780), Manifest.IconGlyph);
        void LanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!owner.Closed.IsCancellationRequested) owner.Window.Title = Label(TitleKey);
            });
        }
        language.LanguageChanged += LanguageChanged;
        owner.Closed.Register(() => language.LanguageChanged -= LanguageChanged);
    }
}
