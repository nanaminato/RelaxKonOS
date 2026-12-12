using Avalonia.Controls;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ServerCenter.Views;
public partial class ServerCenterHostsPage : UserControl
{
    public ServerCenterHostsPage(IServerCenterHostsPresentation presentation)
    {
        InitializeComponent();
        DataContext = presentation;
        void ArrangeKeys()
        {
            var stacked = HostScroll.Bounds.Width < 530;
            Grid.SetRow(ObservedKey, stacked && PinnedKey.IsVisible ? 1 : 0);
            Grid.SetColumn(ObservedKey, !stacked && PinnedKey.IsVisible ? 1 : 0);
            Grid.SetColumnSpan(ObservedKey, !stacked && !PinnedKey.IsVisible ? 2 : 1);
        }
        PinnedKey.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) ArrangeKeys();
        };
        var compact = false;
        AttachedToVisualTree += (_, _) => ArrangeKeys();
        HostScroll.SizeChanged += (_, e) =>
        {
            var stack = e.NewSize.Width < 530;
            if (stack == compact) return;
            compact = stack;
            HostFields.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,92,*");
            HostFields.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto,Auto,Auto,Auto" : "Auto,Auto,Auto");
            Grid.SetColumn(PortField, stack ? 0 : 1);
            Grid.SetRow(PortField, stack ? 1 : 0);
            Grid.SetColumn(UserField, stack ? 0 : 2);
            Grid.SetRow(UserField, stack ? 2 : 0);
            Grid.SetRow(DisplayField, stack ? 3 : 1);
            Grid.SetRow(PasswordField, stack ? 4 : 2);
            Grid.SetColumnSpan(DisplayField, stack ? 1 : 3);
            Grid.SetColumnSpan(PasswordField, stack ? 1 : 3);
            Fingerprints.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,*");
            Fingerprints.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
            ArrangeKeys();
        };
    }
}
