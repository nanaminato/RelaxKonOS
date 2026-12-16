using RelaxKonOS.App.TaskManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.ComponentModel;

namespace RelaxKonOS.App.TaskManager.Views;

/// <summary>TaskManagerMainView 的 code-behind。处理进程筛选和结果导航与卸载时停止定时刷新。
/// 主要逻辑在 <see cref="TaskManagerViewModel"/>；此处仅做轻量 UI 事件桥接。</summary>
public partial class TaskManagerMainView : UserControl
{
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        if (ReferenceEquals(window.View.HeaderCenter, HeaderCenter)) return;
        HeaderLeading.DataContext = HeaderCenter.DataContext = DataContext;
        HeaderHost.Children.Clear();
        window.View.HeaderLeading = HeaderLeading;
        window.View.HeaderCenter = HeaderCenter;
        window.View.HeaderTrailing = null;
        window.View.HeaderTabs = window.View.HeaderToolbar = null;
    }

    private void Workspace_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var top = e.NewSize.Width < 916;
        NavigationPanel.Width = top ? double.NaN : 196;
        NavigationPanel.BorderThickness = top ? new Thickness(0) : new Thickness(0, 0, 1, 0);
        NavigationPanel.Padding = top ? new Thickness(8, 4) : new Thickness(10, 16);
        NavigationActions.Orientation = top ? Avalonia.Layout.Orientation.Horizontal : Avalonia.Layout.Orientation.Vertical;
        var inline = top && e.NewSize.Width >= 440;
        ProcessIcon.IsVisible = PerformanceIcon.IsVisible = e.NewSize.Width >= 320;
        PageHeading.IsVisible = !top;
        Grid.SetRow(NavigationPanel, top ? 0 : 1);
        Grid.SetRowSpan(NavigationPanel, top ? 1 : 2);
        Grid.SetColumnSpan(NavigationPanel, top && !inline ? 2 : 1);
        Grid.SetRow(WorkspaceCommands, inline ? 0 : 1);
        Grid.SetColumn(WorkspaceCommands, top && !inline ? 0 : 1);
        Grid.SetColumnSpan(WorkspaceCommands, top && !inline ? 2 : 1);
        WorkspaceCommands.Margin = top ? new Thickness(8, 4) : new Thickness(18, 8, 18, 6);
        Grid.SetColumn(WorkspaceBody, top ? 0 : 1);
        Grid.SetColumnSpan(WorkspaceBody, top ? 2 : 1);
    }

    private void Performance_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 720;
        var restorePicker = compact && ResourceList.IsKeyboardFocusWithin;
        var restoreList = !compact && (ResourcePicker.IsKeyboardFocusWithin || ResourcePicker.IsDropDownOpen);
        if (!compact) ResourcePicker.IsDropDownOpen = false;
        ResourceSidebar.IsVisible = !compact;
        ResourcePicker.IsVisible = compact;
        ResourceTitle.IsVisible = !compact;
        Grid.SetColumn(ResourceMetric, compact ? 0 : 1);
        Grid.SetRow(ResourceMetric, compact ? 1 : 0);
        ResourceMetric.Margin = compact ? new Thickness(0, 4) : new Thickness(12, 0, 0, 2);
        PerformanceContent.Margin = compact ? new Thickness(12, 4, 12, 16) : new Thickness(26, 16, 24, 22);
        PlotArea.Height = Math.Clamp(e.NewSize.Height * 0.45, 128, 270);

        var stack = e.NewSize.Width - (compact ? 0 : 236) < 640;
        ArrangeDetails(CpuDetails, 280);
        ArrangeDetails(MemoryDetails, 270);
        void ArrangeDetails(Grid details, double width)
        {
            details.ColumnDefinitions[0].Width = stack ? GridLength.Star : new GridLength(width);
            details.ColumnDefinitions[1].Width = stack ? new GridLength(0) : GridLength.Star;
            Grid.SetColumn(details.Children[1], stack ? 0 : 1);
            Grid.SetRow(details.Children[1], stack ? 1 : 0);
        }

        if (restorePicker) ResourcePicker.Focus(NavigationMethod.Directional);
        if (restoreList)
        {
            if (ResourceList.SelectedIndex < 0) return;
            ResourceList.ScrollIntoView(ResourceList.SelectedIndex);
            ResourceList.UpdateLayout();
            (ResourceList.ContainerFromIndex(ResourceList.SelectedIndex) ?? ResourceList).Focus(NavigationMethod.Directional);
        }
    }

    public TaskManagerMainView()
    {
        InitializeComponent();
        FilterBox.AddHandler(KeyDownEvent, FilterBox_KeyDown, RoutingStrategies.Tunnel);
        ProcessToolbar.AddHandler(KeyDownEvent, Match_KeyDown, RoutingStrategies.Tunnel);
        ProcessesGrid.AddHandler(KeyDownEvent, Match_KeyDown, RoutingStrategies.Tunnel);
        ProcessesGrid.AddHandler(TextInputEvent, (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl) || !ResumeFilter()) return;
            FilterBox.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = e.Text });
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ProcessesGrid.LayoutUpdated += (_, _) =>
        {
            // Column dragging changes the usable width without resizing the grid.
            if (!ProcessesGrid.IsEffectivelyVisible || ProcessesGrid.Columns.Count < 2) return;
            // Leave room for a metric column and the vertical scrollbar.
            const double minimumScrollableWidth = 160;
            var available = ProcessesGrid.Bounds.Width - ProcessesGrid.Columns[0].ActualWidth;
            var frozen = available < minimumScrollableWidth ? 0
                : available - ProcessesGrid.Columns[1].ActualWidth < minimumScrollableWidth ? 1 : 2;
            if (ProcessesGrid.FrozenColumnCount != frozen) ProcessesGrid.FrozenColumnCount = frozen;
        };
        ProcessesGrid.AddHandler(PointerPressedEvent, SortHeaderPressed, RoutingStrategies.Tunnel);
        ProcessesGrid.AddHandler(PointerReleasedEvent, SortHeaderReleased, RoutingStrategies.Tunnel);
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => ObserveModel(this.IsAttachedToVisualTree() ? ViewModel : null);
        AttachedToVisualTree += (_, _) => ObserveModel(ViewModel);
        DetachedFromVisualTree += (_, _) => ObserveModel(null);
    }

    /// <summary>Moves keyboard focus to the process filter field.</summary>
    public void FocusProcessFilter()
    {
        if (ViewModel is not { CanInteract: true } model) return;
        model.SwitchToProcessesCommand.Execute(null);
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    private TaskManagerViewModel? ViewModel => DataContext as TaskManagerViewModel;
    private TaskManagerViewModel? _observedModel;
    private ProcessTreeItemViewModel? _beforeSearch;
    private (PerformanceResourceKind Kind, string Id)? _displayedResource;

    private void ObserveModel(TaskManagerViewModel? model)
    {
        if (_observedModel is not null)
        {
            _observedModel.PropertyChanged -= OnModelChanged;
            _observedModel.PropertyChanging -= OnModelChanging;
        }
        _beforeSearch = null;
        _observedModel = model;
        _displayedResource = model?.SelectedPerformanceItem is { } item ? (item.Kind, item.Id) : null;
        if (_observedModel is not null)
        {
            _observedModel.PropertyChanged += OnModelChanged;
            _observedModel.PropertyChanging += OnModelChanging;
        }
        UpdateSortIndicator();
    }

    private void OnModelChanging(object? sender, PropertyChangingEventArgs args)
    {
        if (args.PropertyName == nameof(TaskManagerViewModel.ProcessFilter) &&
            sender is TaskManagerViewModel model && string.IsNullOrWhiteSpace(model.ProcessFilter))
        {
            // Keep the row object, not a PID that could be reused by a different process.
            _beforeSearch = null;
            var bottom = 0d;
            foreach (var row in ProcessesGrid.GetVisualDescendants().OfType<DataGridRow>())
            {
                if (!row.IsEffectivelyVisible || row.DataContext is not ProcessTreeItemViewModel item ||
                    row.TranslatePoint(default, ProcessesGrid) is not { } point || point.Y < bottom ||
                    row.Bounds.Height <= 0 || point.Y + row.Bounds.Height > ProcessesGrid.Bounds.Height) continue;
                bottom = point.Y;
                _beforeSearch = item;
            }
        }
        if (args.PropertyName == nameof(TaskManagerViewModel.HasMultipleProcessMatches) &&
            (PreviousMatch.IsFocused || NextMatch.IsFocused) && FilterBox.IsEffectivelyEnabled)
            FilterBox.Focus(NavigationMethod.Directional);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        // Refreshing the catalog can briefly clear selection and replace the same device object.
        if (args.PropertyName == nameof(TaskManagerViewModel.SelectedPerformanceItem) &&
            _observedModel?.SelectedPerformanceItem is { } item)
        {
            var identity = (item.Kind, item.Id);
            if (_displayedResource != identity) PerformanceScroll.ScrollToHome();
            _displayedResource = identity;
        }
        if (args.PropertyName == nameof(TaskManagerViewModel.ProcessFilter) &&
            sender is TaskManagerViewModel model && string.IsNullOrWhiteSpace(model.ProcessFilter))
        {
            var target = model.SelectedProcess ?? _beforeSearch;
            _beforeSearch = null;
            if (target != null && ProcessesGrid.IsEffectivelyVisible && model.FilteredProcesses.Contains(target))
                ProcessesGrid.ScrollIntoView(target, null);
        }
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(TaskManagerViewModel.Labels))
            UpdateSortIndicator();
    }

    private void ProcessIcon_DataContextChanged(object? sender, EventArgs e) => LoadVisibleProcessIcon(sender);

    private void ProcessIcon_AttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e) => LoadVisibleProcessIcon(sender);

    private void LoadVisibleProcessIcon(object? sender)
    {
        if (sender is Image { DataContext: ProcessTreeItemViewModel row })
            _ = ViewModel?.LoadProcessIconAsync(row);
    }

    private DataGridColumnHeader? _pressedSortHeader;
    private Point _sortPressPosition;
    private double _sortPressWidth;

    private static DataGridColumnHeader? FindSortHeader(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
            if (visual is DataGridColumnHeader header) return header;
        return null;
    }

    private void SortHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedSortHeader = null;
        if (!e.GetCurrentPoint(ProcessesGrid).Properties.IsLeftButtonPressed) return;
        if (FindSortHeader(e.Source) is not { } header) return;
        var position = e.GetPosition(header);
        // Leave divider gestures entirely to the DataGrid's column resizer.
        if (position.X < 6 || position.X > header.Bounds.Width - 6) return;
        _pressedSortHeader = header;
        _sortPressWidth = header.Bounds.Width;
        _sortPressPosition = e.GetPosition(ProcessesGrid);
    }

    private void SortHeaderReleased(object? sender, PointerReleasedEventArgs e)
    {
        var header = _pressedSortHeader;
        _pressedSortHeader = null;
        if (e.InitialPressMouseButton != MouseButton.Left || header is null
            || !ReferenceEquals(header, FindSortHeader(e.Source))) return;
        if (Math.Abs(header.Bounds.Width - _sortPressWidth) >= 0.1
            || Math.Abs(e.GetPosition(ProcessesGrid).X - _sortPressPosition.X) > 4
            || Math.Abs(e.GetPosition(ProcessesGrid).Y - _sortPressPosition.Y) > 4) return;
        var column = ProcessesGrid.Columns.FirstOrDefault(column => Equals(column.Header, header.Content));
        if (column is null || ViewModel is not { } vm) return;
        vm.SortProcesses(column.SortMemberPath);
        UpdateSortIndicator();
    }

    private void UpdateSortIndicator()
    {
        if (ViewModel is not { } vm) return;
        foreach (var column in ProcessesGrid.Columns)
        {
            var title = column.SortMemberPath switch
            {
                "Name" => vm.Labels.Get("common.name"),
                "MemoryBytes" => vm.Labels.Get("task_manager.memory"),
                "UserName" => vm.Labels.Get("task_manager.user"),
                "ThreadCount" => vm.Labels.Get("task_manager.threads"),
                "CpuPercent" => "CPU",
                _ => "PID",
            };
            column.Header = title + (column.SortMemberPath == vm.ProcessSortColumn
                ? vm.ProcessSortDescending ? " ▼" : " ▲" : string.Empty);
        }
    }

    private void ProcessToolbar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 680;
        Grid.SetColumn(ProcessOptions, narrow ? 0 : 1);
        Grid.SetColumnSpan(ProcessOptions, narrow ? 2 : 1);
        Grid.SetRow(ProcessOptions, narrow ? 1 : 0);
        ProcessToolbar.RowSpacing = narrow ? 6 : 0;
    }

    private void ClearFilter_Click(object? sender, RoutedEventArgs e) => FilterBox.Focus();

    private void Match_Click(object? sender, RoutedEventArgs e) =>
        FocusMatch(sender == PreviousMatch ? -1 : 1);

    private bool ResumeFilter()
    {
        if (!ProcessesGrid.IsKeyboardFocusWithin || ViewModel is not { CanInteract: true } ||
            FilterBox.Text is not { Length: > 0 } query || !FilterBox.Focus(NavigationMethod.Directional)) return false;
        FilterBox.SelectionStart = FilterBox.SelectionEnd = FilterBox.CaretIndex = query.Length;
        return true;
    }

    private void Match_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
            ViewModel is { CanInteract: true, ProcessFilter.Length: > 0 } model)
        {
            FilterBox.Focus(NavigationMethod.Directional);
            model.ClearFilterCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Back && (e.KeyModifiers == KeyModifiers.None ||
                 e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control)) && ResumeFilter())
        {
            FilterBox.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers });
            e.Handled = true;
        }
        else if (((e.Key == Key.V && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) ||
                  (e.Key == Key.Insert && e.KeyModifiers == KeyModifiers.Shift)) && ResumeFilter())
        {
            FilterBox.Paste();
            e.Handled = true;
        }
        else if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            e.Handled = FocusMatch(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
    }

    private bool FocusMatch(int direction, bool fromEdge = false)
    {
        if (ViewModel is not { CanInteract: true } model || model.VisibleMatch(direction, fromEdge) is not { } match) return false;
        ProcessesGrid.SelectedItem = match;
        ProcessesGrid.ScrollIntoView(match, ProcessesGrid.FrozenColumnCount == 0 ? ProcessesGrid.Columns[0] : null);
        return ProcessesGrid.Focus(NavigationMethod.Directional);
    }

    private void FilterBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Down or Key.Up or Key.Enter)) return;
        e.Handled = FocusMatch(e.Key == Key.Up ? -1 : 1, fromEdge: true);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        // 窗口关闭/卸载时停止定时器，避免对已关闭视图继续刷新
        ViewModel?.Stop();
    }
}
