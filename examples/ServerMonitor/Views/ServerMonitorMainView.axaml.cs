using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Examples.ServerMonitor.Controls;
using RelaxKonOS.Examples.ServerMonitor.ViewModels;

namespace RelaxKonOS.Examples.ServerMonitor.Views;

public partial class ServerMonitorMainView : UserControl
{
    public ServerMonitorMainView()
    {
        InitializeComponent();
        var lastChoice = IntervalChoice;
        IntervalChoice.GotFocus += (_, _) => lastChoice = IntervalChoice;
        HistoryChoice.GotFocus += (_, _) => lastChoice = HistoryChoice;
        RetrySave.Click += (_, _) =>
        {
            if (!RetrySave.IsKeyboardFocusWithin || DataContext is not ServerMonitorViewModel model) return;
            // The save command runs after Click and removes the retry button on success.
            Dispatcher.UIThread.Post(() =>
            {
                if (DataContext != model || model.SettingsUnsaved || !lastChoice.IsEffectivelyVisible ||
                    TopLevel.GetTopLevel(this) is not { } host ||
                    host.FocusManager?.GetFocusedElement() is { } current && current != RetrySave) return;
                if (lastChoice.Focus(NavigationMethod.Tab)) lastChoice.BringIntoView();
            }, DispatcherPriority.Loaded);
        };
        void PositionDeviceCommands()
        {
            var stack = Bounds.Width < 320 && DeviceNavigation.IsVisible;
            Grid.SetRow(DeviceCommands, stack ? 1 : 0);
            Grid.SetColumn(DeviceCommands, stack ? 0 : 1);
            Grid.SetColumnSpan(DeviceCommands, stack ? 2 : 1);
        }
        DeviceNavigation.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty) PositionDeviceCommands();
        };
        OpenPermissions.LostFocus += (_, _) =>
        {
            if (DataContext is not ServerMonitorViewModel model) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (model.NeedsPermission || !ReferenceEquals(DataContext, model) ||
                    TopLevel.GetTopLevel(this) is not { } host || host.FocusManager?.GetFocusedElement() is not null) return;
                if (!RefreshMetrics.Focus(NavigationMethod.Directional)) AutoRefreshToggle.Focus(NavigationMethod.Directional);
            }, DispatcherPriority.Input);
        };
        RestartTimeline.Click += (_, _) =>
        {
            // A refresh may have caught up while the button was pressed.
            if (!RestartTimeline.IsEffectivelyVisible ||
                DataContext is not ServerMonitorViewModel { HasOlderSample: true } model ||
                !model.ClearHistoryCommand.CanExecute(null)) return;
            model.ClearHistoryCommand.Execute(null);
            if (!RefreshMetrics.Focus(NavigationMethod.Directional)) AutoRefreshToggle.Focus(NavigationMethod.Directional);
        };
        CpuReading.Click += (_, _) => CpuChart.TogglePeak();
        MemoryReading.Click += (_, _) => MemoryChart.TogglePeak();
        NetworkReading.Click += (_, _) => NetworkChart.TogglePeak();
        void ArrangeDevices(double width) =>
            ArrangeCards(ResourcesGrid, width < 680 || !string.IsNullOrWhiteSpace(DeviceFilter.Text) ? 1 : 2);
        void RevealDevices()
        {
            OverviewScroll.UpdateLayout();
            if (OverviewScroll.Content is Control content && DeviceFilter.TranslatePoint(default, content) is { } point)
                OverviewScroll.Offset = new Vector(0, Math.Max(0, point.Y - 4));
        }
        MetricRow? activeDevice = null;
        DeviceFilter.TextChanged += (_, _) =>
        {
            activeDevice = null;
            ArrangeDevices(Bounds.Width);
            if (DeviceFilter.IsFocused) RevealDevices();
        };
        void ClearFilter()
        {
            DeviceFilter.Focus();
            DeviceFilter.Text = string.Empty;
        }
        ClearDeviceFilter.Click += (_, _) => ClearFilter();
        (Control Control, Vector Offset)? searchOrigin = null;
        bool OnDevice() => ResourcesGrid.IsKeyboardFocusWithin && searchOrigin != null;
        GotFocus += (_, _) =>
        {
            if (DeviceNavigation.IsKeyboardFocusWithin) return;
            if (!ResourcesGrid.IsKeyboardFocusWithin) activeDevice = null;
            if (!DeviceSearch.IsKeyboardFocusWithin && !OnDevice()) searchOrigin = null;
        };
        DetachedFromVisualTree += (_, _) => searchOrigin = null;
        void FindDevices(Control? source)
        {
            if (!DeviceSearch.IsKeyboardFocusWithin && !DeviceNavigation.IsKeyboardFocusWithin && !OnDevice() && source is not null)
                searchOrigin = (source, OverviewScroll.Offset);
            DeviceFilter.Focus(NavigationMethod.Directional);
            DeviceFilter.SelectAll();
            RevealDevices();
        }
        SelectableTextBlock[] VisibleDevices() => ResourcesGrid.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Where(name => name.IsEffectivelyVisible && name.Classes.Contains("device-name")).ToArray();

        static void FocusDevice(SelectableTextBlock name)
        {
            if (name.Focus(NavigationMethod.Directional))
                name.FindAncestorOfType<MetricRowPanel>()?.BringIntoView();
        }

        void CycleDevices(bool backwards)
        {
            if (string.IsNullOrWhiteSpace(DeviceFilter.Text)) return;
            // Toolbar buttons receive focus before Click. Keep the row identity across that handoff.
            var names = VisibleDevices();
            if (names.Length == 0) return;
            var current = Array.FindIndex(names, name => ReferenceEquals(name.DataContext, activeDevice));
            var next = backwards
                ? (current <= 0 ? names.Length - 1 : current - 1)
                : (current + 1) % names.Length;
            FocusDevice(names[next]);
        }

        bool NavigateDevices(KeyEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(DeviceFilter.Text)) return false;
            if (DeviceFilter.IsFocused && e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            {
                var matches = VisibleDevices();
                if (matches.Length == 0) DeviceFilter.SelectAll();
                else FocusDevice(e.KeyModifiers == KeyModifiers.Shift ? matches[^1] : matches[0]);
                return true;
            }
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return false;
            if (DeviceFilter.IsFocused)
            {
                if (e.Key is Key.Home or Key.End) return false;
                CycleDevices(e.Key == Key.Up);
                return true;
            }
            if (e.Source is not SelectableTextBlock { IsFocused: true } row ||
                !row.Classes.Contains("device-name") || !string.IsNullOrEmpty(row.SelectedText)) return false;
            var names = VisibleDevices();
            var index = Array.IndexOf(names, row);
            if (index < 0) return false;
            var target = e.Key switch
            {
                Key.Home => 0,
                Key.End => names.Length - 1,
                Key.Up => index - 1,
                _ => index + 1,
            };
            if (target < 0 || target >= names.Length) FindDevices(null);
            else FocusDevice(names[target]);
            return true;
        }

        DeviceNavigation.LostFocus += (_, _) =>
        {
            // Sampling can hide both arrows while one of them owns keyboard focus.
            var host = TopLevel.GetTopLevel(this);
            var owner = DataContext;
            Dispatcher.UIThread.Post(() =>
            {
                if (host is null || !ReferenceEquals(host, TopLevel.GetTopLevel(this)) ||
                    !ReferenceEquals(owner, DataContext) || host.FocusManager?.GetFocusedElement() != null ||
                    DeviceNavigation.IsVisible || !DeviceFilter.IsEffectivelyVisible || MonitorTabs.SelectedIndex != 0) return;
                FindDevices(null);
            }, DispatcherPriority.Input);
        };
        PreviousDevice.Click += (_, _) => CycleDevices(true);
        NextDevice.Click += (_, _) => CycleDevices(false);
        FindDevicesButton.Click += (_, _) => FindDevices(FindDevicesButton);
        ResourcesGrid.GotFocus += (_, e) =>
        {
            if (e.Source is not SelectableTextBlock { DataContext: MetricRow row } name ||
                TopLevel.GetTopLevel(this) is not { } host) return;
            var owner = DataContext;
            activeDevice = row;
            name.LostFocus += OnDeviceBlur;
            void OnDeviceBlur(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
            {
                name.LostFocus -= OnDeviceBlur;
                // A refreshed list can detach a focused row before its replacement is laid out.
                Dispatcher.UIThread.Post(() =>
                {
                    if (!ReferenceEquals(TopLevel.GetTopLevel(this), host) || !ReferenceEquals(DataContext, owner) ||
                        MonitorTabs.SelectedIndex != 0 || !DeviceFilter.IsEffectivelyVisible ||
                        host.FocusManager?.GetFocusedElement() != null ||
                        (name.IsEffectivelyVisible && ResourcesGrid.IsVisualAncestorOf(name))) return;
                    var replacement = ResourcesGrid.GetVisualDescendants().OfType<SelectableTextBlock>()
                        .FirstOrDefault(item => item.IsEffectivelyVisible && ReferenceEquals(item.DataContext, row));
                    if (replacement?.Focus(NavigationMethod.Directional) == true)
                        replacement.FindAncestorOfType<MetricRowPanel>()?.BringIntoView();
                    else FindDevices(null);
                }, DispatcherPriority.Input);
            }
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (MonitorTabs.SelectedIndex != 0) return;
            if (NavigateDevices(e))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                FindDevices(e.Source as Control);
            }
            else if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
                     (DeviceSearch.IsKeyboardFocusWithin || DeviceNavigation.IsKeyboardFocusWithin || ResourcesGrid.IsKeyboardFocusWithin) &&
                     !string.IsNullOrWhiteSpace(DeviceFilter.Text))
            {
                CycleDevices(e.KeyModifiers == KeyModifiers.Shift);
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                     e.Source is SelectableTextBlock name && name.Classes.Contains("device-name") &&
                     !string.IsNullOrWhiteSpace(DeviceFilter.Text))
            {
                name.ClearSelection();
                FindDevices(null);
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && DeviceNavigation.IsKeyboardFocusWithin)
            {
                FindDevices(null);
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                     DeviceSearch.IsKeyboardFocusWithin)
            {
                if (!string.IsNullOrEmpty(DeviceFilter.Text)) ClearFilter();
                else if (searchOrigin is { Control: { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } origin } saved &&
                         origin.Focus(NavigationMethod.Directional))
                {
                    // Toolbar controls are outside the scroll area. Focusing them alone leaves the
                    // overview at the device list. Charts instead reveal their card after reflow.
                    if (!OverviewScroll.IsVisualAncestorOf(origin))
                    {
                        OverviewScroll.UpdateLayout();
                        OverviewScroll.Offset = saved.Offset;
                    }
                }
                else return;
            }
            else return;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ChartsGrid.LostFocus += (_, _) =>
        {
            // Let the next chart take focus before deciding whether inspection ended.
            if (DataContext is not ServerMonitorViewModel model) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ChartsGrid.IsKeyboardFocusWithin && ReferenceEquals(DataContext, model))
                    model.SampleIndex = -1;
            }, DispatcherPriority.Input);
        };
        ChartsGrid.GotFocus += (_, e) =>
        {
            if (e.Source is not HistoryChart chart || e.NavigationMethod == NavigationMethod.Pointer) return;
            chart.GetVisualAncestors().OfType<Border>().FirstOrDefault(border => border.Classes.Contains("card"))?.BringIntoView();
        };
        ChartsGrid.SizeChanged += (_, change) =>
        {
            if (!change.WidthChanged || !ChartsGrid.IsKeyboardFocusWithin) return;
            // The scroll extent still reflects the previous layout during SizeChanged.
            Dispatcher.UIThread.Post(() =>
                ChartsGrid.Children.FirstOrDefault(card => card.IsKeyboardFocusWithin)?.BringIntoView(),
                DispatcherPriority.Loaded);
        };
        SizeChanged += (_, change) =>
        {
            var compact = change.NewSize.Width < 320;
            Classes.Set("compact", compact);
            PositionDeviceCommands();
            var narrow = change.NewSize.Width < 680;
            ArrangeCards(MetricsGrid, narrow ? 1 : 3);
            ArrangeCards(ChartsGrid, narrow ? 1 : 2);
            ArrangeDevices(change.NewSize.Width);
            ArrangeSetting(RefreshSetting, narrow);
            ArrangeSetting(HistorySetting, narrow);
        };
    }

    private static void ArrangeCards(Grid grid, int columns)
    {
        if (grid.ColumnDefinitions.Count == columns) return;
        grid.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", columns)));
        var rows = (grid.Children.Count + columns - 1) / columns;
        grid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows)));
        for (var i = 0; i < grid.Children.Count; i++)
        {
            Grid.SetColumn(grid.Children[i], i % columns);
            Grid.SetRow(grid.Children[i], i / columns);
        }
    }

    private static void ArrangeSetting(Grid grid, bool narrow)
    {
        if ((grid.ColumnDefinitions.Count == 1) == narrow) return;
        grid.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,Auto");
        grid.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumn(grid.Children[1], narrow ? 0 : 1);
        Grid.SetRow(grid.Children[1], narrow ? 1 : 0);
    }
}
