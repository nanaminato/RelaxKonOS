using Avalonia.Controls;
using Avalonia.Input;

namespace RelaxKonOS.App.PortForwarding.Views;

public partial class PortForwardingForwardsView : UserControl
{
    public PortForwardingForwardsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (ForwardList.SelectedItem is { } selected)
            {
                ForwardList.ScrollIntoView(selected);
                ForwardList.ContainerFromIndex(ForwardList.SelectedIndex)?.Focus();
            }
            else NewButton.Focus();
        };
        ForwardList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || DataContext is not PortForwardingViewModel { IsBusy: false } model ||
                !model.OpenEditForwardCommand.CanExecute(null)) return;
            e.Handled = true;
            model.OpenEditForwardCommand.Execute(null);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }
}

public partial class PortForwardingConnectionView : UserControl
{
    public PortForwardingConnectionView()
    {
        InitializeComponent();
        Loaded += (_, _) => HostInput.Focus();
        var compact = false;
        UserPortGrid.SizeChanged += (_, e) =>
        {
            var stack = e.NewSize.Width < 380;
            if (stack == compact) return;
            compact = stack;
            UserPortGrid.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,110");
            UserPortGrid.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
            Grid.SetColumn(PortField, stack ? 0 : 1);
            Grid.SetRow(PortField, stack ? 1 : 0);
        };
        UserPortGrid.KeyDown += SaveOnEnter;
        HostInput.KeyDown += SaveOnEnter;
    }

    private void SaveOnEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not PortForwardingViewModel model) return;
        e.Handled = true;
        if (model.HasInvalidSshPort) PortInput.Focus();
        else if (model.SaveConnectionSettingsCommand.CanExecute(null)) model.SaveConnectionSettingsCommand.Execute(null);
    }
}
