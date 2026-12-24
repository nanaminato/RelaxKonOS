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
        AttachedToVisualTree += async (_, _) =>
        {
            timer.Start();
            if (DataContext is TailscaleObservationViewModel model)
                await model.RefreshCommand.ExecuteAsync(null);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            (DataContext as TailscaleObservationViewModel)?.Dispose();
        };
    }
}
