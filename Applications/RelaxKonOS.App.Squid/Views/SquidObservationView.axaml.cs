using Avalonia.Controls;
using Avalonia.Threading;

namespace RelaxKonOS.App.Squid.Views;

public partial class SquidObservationView : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public SquidObservationView()
    {
        InitializeComponent();
        timer.Tick += (_, _) => (DataContext as SquidObservationViewModel)?.CheckScope();
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            (DataContext as SquidObservationViewModel)?.Dispose();
        };
    }
}
