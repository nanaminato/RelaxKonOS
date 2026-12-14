using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Examples.ServerMonitor.Services;
using RelaxKonOS.Examples.ServerMonitor.ViewModels;
using RelaxKonOS.Examples.ServerMonitor.Views;
using RemoteRect = RelaxKonOS.Core.Primitives.Rect;

namespace RelaxKonOS.Examples.ServerMonitor;

/// <summary>
/// Composition root for the Server Monitor development application.
/// </summary>
public sealed class ServerMonitorApp : IExternalRemoteApplication
{
    public ApplicationManifest Manifest { get; } = new(
        new AppId("com.relaxkonos.example.server-monitor"),
        "Server Monitor",
        "0.2.11-dev",
        "📊",
        "A lightweight performance dashboard for a RelaxKonOS server",
        [AppPermissions.ServerMetricsRead]);

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default)
    {
        var settingsStore = new MonitorSettingsStore();
        var viewModel = new ServerMonitorViewModel(context.ServerMonitor, context.ServerConnection, settingsStore.Load(), settingsStore,
            context.SystemLanguage.CurrentLanguage, context.Permissions.OpenSettingsAsync);
        var view = new ServerMonitorMainView { DataContext = viewModel };
        var window = context.Windows.ShowWindow(viewModel.Labels.Title, view,
            new RemoteRect(120, 80, 1080, 760), Manifest.IconGlyph);
        void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs change)
        {
            viewModel.SelectLanguage(change.CurrentLanguage);
            window.Window.Title = viewModel.Labels.Title;
        }
        context.SystemLanguage.LanguageChanged += OnLanguageChanged;
        window.Closed.Register(() => context.SystemLanguage.LanguageChanged -= OnLanguageChanged);
        _ = viewModel.StartAsync(window.Closed);
        return Task.CompletedTask;
    }
}
