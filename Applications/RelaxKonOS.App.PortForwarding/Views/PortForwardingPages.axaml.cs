using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;

namespace RelaxKonOS.App.PortForwarding.Views;

public partial class PortForwardingForwardsView : UserControl
{
    private IDisposable? _copyLabel;
    private PortForwardingViewModel? _observed;

    private void Observe(PortForwardingViewModel? model)
    {
        if (_observed is not null) _observed.PropertyChanging -= BeforeRowsChange;
        _observed = model;
        if (model is not null) model.PropertyChanging += BeforeRowsChange;
    }

    private void BeforeRowsChange(object? sender, System.ComponentModel.PropertyChangingEventArgs e)
    {
        if (e.PropertyName != nameof(PortForwardingViewModel.VisibleForwards) ||
            !ForwardList.IsKeyboardFocusWithin) return;
        var top = TopLevel.GetTopLevel(this);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(sender, _observed) || !ForwardList.IsEffectivelyVisible ||
                !ForwardList.IsEffectivelyEnabled || top is null || TopLevel.GetTopLevel(this) != top) return;
            // A user may have started editing or moved to another command during refresh.
            if (!ForwardList.IsKeyboardFocusWithin && top.FocusManager?.GetFocusedElement() is not null) return;
            FocusResultOrSearch();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void FocusResultOrSearch()
    {
        if (ForwardList.SelectedIndex >= 0)
        {
            ForwardList.ScrollIntoView(ForwardList.SelectedIndex);
            ForwardList.UpdateLayout();
            if (ForwardList.ContainerFromIndex(ForwardList.SelectedIndex)?.Focus() == true) return;
        }
        ForwardSearch.Focus();
    }

    public PortForwardingForwardsView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Height < 230;
            ForwardLayout.Classes.Set("short-list", compact);
            ForwardLayout.RowSpacing = compact ? 4 : 12;
        };
        Loaded += (_, _) =>
        {
            Observe(DataContext as PortForwardingViewModel);
            if (ForwardList.SelectedIndex >= 0 || _observed?.HasFilter == true) FocusResultOrSearch();
            else NewButton.Focus();
        };
        Unloaded += (_, _) => Observe(null);
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded) Observe(DataContext as PortForwardingViewModel);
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
                FocusResultOrSearch();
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
