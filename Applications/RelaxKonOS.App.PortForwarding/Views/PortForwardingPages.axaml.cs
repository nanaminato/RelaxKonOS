using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;

namespace RelaxKonOS.App.PortForwarding.Views;

public partial class PortForwardingForwardsView : UserControl
{
    private IDisposable? _copyLabel;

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
        void ClearSearch()
        {
            ForwardSearch.Clear();
            ForwardSearch.Focus();
        }
        ClearFilter.Click += (_, _) => ClearSearch();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!ForwardSearch.IsEffectivelyEnabled) return;
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                ForwardSearch.Focus();
                ForwardSearch.SelectAll();
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && !string.IsNullOrEmpty(ForwardSearch.Text))
                ClearSearch();
            else if (ForwardSearch.IsFocused && e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && ForwardList.ItemCount > 0)
            {
                if (ForwardList.SelectedIndex < 0) ForwardList.SelectedIndex = 0;
                ForwardList.ScrollIntoView(ForwardList.SelectedIndex);
                ForwardList.UpdateLayout();
                ForwardList.ContainerFromIndex(ForwardList.SelectedIndex)?.Focus();
            }
            else return;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        CopyAddress.Click += async (_, _) => await CopyAddressAsync();
        ForwardList.SelectionChanged += (_, _) => CopyFeedback.IsVisible = false;
        ForwardList.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                e.Handled = true;
                _ = CopyAddressAsync();
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None || e.Key != Key.Enter || DataContext is not PortForwardingViewModel { IsBusy: false } model ||
                !model.OpenEditForwardCommand.CanExecute(null)) return;
            e.Handled = true;
            model.OpenEditForwardCommand.Execute(null);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private async Task CopyAddressAsync()
    {
        if (DataContext is not PortForwardingViewModel { IsBusy: false, SelectedForward: { } selected } model ||
            !ReferenceEquals(ForwardList.SelectedItem, selected) || !CopyAddress.IsEffectivelyVisible) return;
        var copied = false;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(selected.LocalUri.AbsoluteUri);
                copied = true;
            }
        }
        catch (Exception) { /* Clipboard access may be unavailable on the host. */ }
        if (!ReferenceEquals(DataContext, model) || !ReferenceEquals(model.SelectedForward, selected) || !IsEffectivelyVisible) return;
        _copyLabel?.Dispose();
        _copyLabel = CopyFeedback.Bind(TextBlock.TextProperty,
            LocExtension.CreateBinding(this, copied ? "port_forwarding.copied" : "port_forwarding.copy_failed"));
        CopyFeedback.IsVisible = true;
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
