using RelaxKonOS.App.ProxyManager;
using Avalonia.Controls;
using Avalonia.Threading;
namespace RelaxKonOS.App.ProxyManager.Views;
internal partial class ProxyConnectionsView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    public ProxyConnectionsView()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) =>
        {
            if (DataContext is ProxyManagerViewModel { AutoRefreshConnections: true, IsBusy: false } model)
                await model.RefreshConnectionsAsync();
        };
        AttachedToVisualTree += async (_, _) => { _timer.Start(); await RefreshAsync(); };
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }
    private Task RefreshAsync() => DataContext is ProxyManagerViewModel model ? model.RefreshConnectionsAsync() : Task.CompletedTask;
}
