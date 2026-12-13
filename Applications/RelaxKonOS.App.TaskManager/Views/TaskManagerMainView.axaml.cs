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

    public TaskManagerMainView()
    {
        InitializeComponent();
        FilterBox.AddHandler(KeyDownEvent, FilterBox_KeyDown, RoutingStrategies.Tunnel);
        ProcessToolbar.AddHandler(KeyDownEvent, Match_KeyDown, RoutingStrategies.Tunnel);
        ProcessesGrid.AddHandler(KeyDownEvent, Match_KeyDown, RoutingStrategies.Tunnel);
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

    private void ObserveModel(TaskManagerViewModel? model)
    {
        if (_observedModel is not null)
        {
            _observedModel.PropertyChanged -= OnModelChanged;
            _observedModel.PropertyChanging -= OnModelChanging;
        }
        _observedModel = model;
        if (_observedModel is not null)
        {
            _observedModel.PropertyChanged += OnModelChanged;
            _observedModel.PropertyChanging += OnModelChanging;
        }
        UpdateSortIndicator();
    }

    private void OnModelChanging(object? sender, PropertyChangingEventArgs args)
    {
        if (args.PropertyName == nameof(TaskManagerViewModel.HasMultipleProcessMatches) &&
            (PreviousMatch.IsFocused || NextMatch.IsFocused) && FilterBox.IsEffectivelyEnabled)
            FilterBox.Focus(NavigationMethod.Directional);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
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

    private void Match_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            e.Handled = FocusMatch(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
    }

    private bool FocusMatch(int direction)
    {
        if (ViewModel is not { CanInteract: true } model || model.VisibleMatch(direction) is not { } match) return false;
        ProcessesGrid.SelectedItem = match;
        ProcessesGrid.ScrollIntoView(match, null);
        return ProcessesGrid.Focus(NavigationMethod.Directional);
    }

    private void FilterBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = FocusMatch(0);
            return;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && ViewModel is { ProcessFilter.Length: > 0 })
        {
            ViewModel.ProcessFilter = string.Empty;
            e.Handled = true;
        }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        // 窗口关闭/卸载时停止定时器，避免对已关闭视图继续刷新
        ViewModel?.Stop();
    }
}
