using Avalonia.Controls;
using Avalonia.Threading;

namespace RelaxKonOS.App.Tailscale.Views;

public partial class TailscaleRecoveryView : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public TailscaleRecoveryView()
    {
        InitializeComponent();
        timer.Tick += (_, _) => (DataContext as TailscaleRecoveryViewModel)?.Refresh();
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            (DataContext as TailscaleRecoveryViewModel)?.Dispose();
        };
    }
}
