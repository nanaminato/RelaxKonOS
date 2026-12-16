using Avalonia.Controls;
using Avalonia.Threading;

namespace RelaxKonOS.App.Tunnels.Views;

public partial class FrpcObservationView : UserControl
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public FrpcObservationView()
    {
        InitializeComponent();
        timer.Tick += (_, _) => (DataContext as FrpcObservationViewModel)?.CheckScope();
        AttachedToVisualTree += (_, _) =>
        {
            timer.Start();
            if (DataContext is FrpcObservationViewModel model) model.RefreshCommand.Execute(null);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            timer.Stop();
            (DataContext as FrpcObservationViewModel)?.Dispose();
        };
    }
}
