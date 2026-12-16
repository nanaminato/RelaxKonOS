using Avalonia.Controls;
using Avalonia.Threading;

namespace RelaxKonOS.App.Tailscale.Views;

public partial class TailscaleObservationView : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public TailscaleObservationView()
    {
        InitializeComponent();
        timer.Tick += (_, _) => (DataContext as TailscaleObservationViewModel)?.Tick();
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            (DataContext as TailscaleObservationViewModel)?.Dispose();
        };
    }
}
