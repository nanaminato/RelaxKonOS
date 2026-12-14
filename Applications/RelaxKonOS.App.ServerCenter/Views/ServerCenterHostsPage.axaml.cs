using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Data.Converters;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.App.ServerCenter.Views;
public partial class ServerCenterHostsPage : UserControl
{
    public static readonly IValueConverter HasAlias = new FuncValueConverter<ServerHostTarget, bool>(target =>
        target is not null && target.DisplayName != ServerHostTargetRules.EndpointIdentity(target.SshHost, target.SshPort));

    public static readonly IValueConverter LoginAddress = new FuncValueConverter<ServerHostTarget, string>(Address);

    private static string Address(ServerHostTarget? target)
    {
        if (target is null) return string.Empty;
        var host = target.SshHost.Contains(':') ? $"[{target.SshHost}]" : target.SshHost;
        return FormattableString.Invariant($"{target.SshUserName}@{host}:{target.SshPort}");
    }

    private void SelectMatch(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ServerHostTarget host }) SelectHost(host);
    }

    private void SelectHost(ServerHostTarget host)
    {
        if (DataContext is not IServerCenterHostsPresentation { IsBusy: false } model || !model.Hosts.Contains(host)) return;
        model.SelectedHost = host;
        HostSearch.Text = string.Empty;
        HostsList.ScrollIntoView(host);
        HostsList.Focus();
    }

    private void FilterHosts()
    {
        if (DataContext is not IServerCenterHostsPresentation model) return;
        var hosts = model.Hosts.ToArray();
        var hadSearchFocus = SearchRow.IsKeyboardFocusWithin || MatchScroll.IsKeyboardFocusWithin;
        SearchRow.IsVisible = hosts.Length >= 5;
        if (!SearchRow.IsVisible) HostSearch.Text = string.Empty;
        ClearSearch.IsVisible = !string.IsNullOrEmpty(HostSearch.Text);
        var terms = (HostSearch.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var searching = terms.Length > 0;
        HostsList.IsVisible = hosts.Length > 0 && !searching;
        ActionBody.IsVisible = !searching;
        var results = searching ? hosts.Where(host => terms.All(term =>
            host.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            Address(host).Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray() : [];
        if (!Matches.Items.OfType<ServerHostTarget>().SequenceEqual(results))
        {
            if (MatchScroll.IsKeyboardFocusWithin && SearchRow.IsVisible) HostSearch.Focus();
            Matches.ItemsSource = results;
            MatchScroll.Offset = default;
        }
        MatchScroll.IsVisible = results.Length > 0;
        if (hadSearchFocus && !SearchRow.IsVisible && !model.IsBusy)
        {
            if (hosts.Length == 0 || !HostsList.Focus()) HostInput.Focus();
        }
        NoMatches.IsVisible = searching && results.Length == 0;
    }

    public ServerCenterHostsPage(IServerCenterHostsPresentation presentation)
    {
        InitializeComponent();
        DataContext = presentation;
        // The host reloads the collection with Clear followed by Add for each row.
        // Filter the final inventory once so a transient empty list cannot erase the query.
        var refreshPending = false;
        void InventoryChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (refreshPending) return;
            refreshPending = true;
            Dispatcher.UIThread.Post(() =>
            {
                refreshPending = false;
                if (this.IsAttachedToVisualTree()) FilterHosts();
            });
        }
        AttachedToVisualTree += (_, _) =>
        {
            if (presentation.Hosts is INotifyCollectionChanged hosts) hosts.CollectionChanged += InventoryChanged;
            FilterHosts();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (presentation.Hosts is INotifyCollectionChanged hosts) hosts.CollectionChanged -= InventoryChanged;
        };
        HostSearch.TextChanging += (_, _) => FilterHosts();
        ClearSearch.Click += (_, _) => { HostSearch.Text = string.Empty; HostSearch.Focus(); };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!SearchRow.IsVisible || presentation.IsBusy) return;
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                HostSearch.Focus();
                HostSearch.SelectAll();
            }
            else if (e.KeyModifiers != KeyModifiers.None ||
                     (!SearchRow.IsKeyboardFocusWithin && !MatchScroll.IsKeyboardFocusWithin)) return;
            else if (e.Key == Key.Escape && ClearSearch.IsVisible)
            {
                HostSearch.Text = string.Empty;
                HostSearch.Focus();
            }
            else if (HostSearch.IsFocused && e.Key == Key.Enter && Matches.Items.OfType<ServerHostTarget>().FirstOrDefault() is { } first)
                SelectHost(first);
            else if (e.Key is Key.Down or Key.Up && MatchScroll.IsVisible)
            {
                var buttons = Matches.GetVisualDescendants().OfType<Button>().ToArray();
                var index = Array.FindIndex(buttons, button => button.IsFocused);
                if (index < 0 && (!HostSearch.IsFocused || e.Key == Key.Up)) return;
                var next = index + (e.Key == Key.Down ? 1 : -1);
                if (next < 0) HostSearch.Focus();
                else if (next < buttons.Length) buttons[next].Focus(NavigationMethod.Directional);
            }
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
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
