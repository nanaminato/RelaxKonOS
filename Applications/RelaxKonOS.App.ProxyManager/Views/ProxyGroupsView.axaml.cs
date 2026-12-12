using Avalonia;
using Avalonia.Controls;

namespace RelaxKonOS.App.ProxyManager.Views;

internal partial class ProxyGroupsView : UserControl
{
    public static readonly StyledProperty<double> NodeWidthProperty =
        AvaloniaProperty.Register<ProxyGroupsView, double>(nameof(NodeWidth), 252);

    public double NodeWidth
    {
        get => GetValue(NodeWidthProperty);
        private set => SetValue(NodeWidthProperty, value);
    }

    public ProxyGroupsView()
    {
        InitializeComponent();
        // Reserve the nested panel padding, tile spacing and vertical scrollbar.
        SizeChanged += (_, e) => NodeWidth = Math.Clamp(e.NewSize.Width - 56, 120, 252);
    }
}
