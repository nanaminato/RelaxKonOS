using Avalonia.Controls;

namespace RelaxKonOS.App.WebServers.Views;

public partial class NativeSitesView : UserControl
{
    public NativeSitesView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => (DataContext as NativeSitesViewModel)?.Clear();
    }
}
