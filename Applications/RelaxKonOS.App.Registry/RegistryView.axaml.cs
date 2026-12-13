using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.Registry;

public partial class RegistryView : UserControl
{
    private readonly Avalonia.Threading.DispatcherTimer _accessCheck = new() { Interval = TimeSpan.FromSeconds(1) };

    public RegistryView()
    {
        InitializeComponent();
        _accessCheck.Tick += async (_, _) =>
        {
            if (DataContext is RegistryViewModel model) await model.CheckVisibleAccessAsync();
        };
        AddHandler(KeyDownEvent, Registry_KeyDown);
        RegistryTree.AddHandler(TreeViewItem.ExpandedEvent, TreeItemExpanded);
        SizeChanged += (_, _) => ApplyAppearance();
    }
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        _accessCheck.Start();
        if (DataContext is RegistryViewModel vm)
        {
            vm.PropertyChanged += OnViewModelChanged;
            vm.StartAppearanceUpdates();
            ApplyAppearance();
        }
    }
    protected override void OnUnloaded(RoutedEventArgs e)
    {
        if (DataContext is RegistryViewModel vm)
        {
            vm.PropertyChanged -= OnViewModelChanged;
            vm.StopAppearanceUpdates();
        }
        _accessCheck.Stop();
        base.OnUnloaded(e);
    }
    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RegistryViewModel.Appearance)) ApplyAppearance();
    }
    private bool _stacked;

    private void ApplyAppearance()
    {
        if (DataContext is not RegistryViewModel vm) return;
        var appearance = vm.Appearance;
        Resources["RegistryScrollbarThickness"] = (double)appearance.ScrollbarThickness;
        Resources["RegistryTreeRowHeight"] = (double)appearance.TreeRowHeight;
        Resources["RegistryValueRowHeight"] = (double)appearance.ValueRowHeight;
        Resources["RegistryIconSize"] = (double)appearance.IconSize;
        var stacked = Bounds.Width is > 0 and < 650;
        if (_stacked != stacked)
        {
            _stacked = stacked;
            RegistryPanes.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : "280,5,*");
            RegistryPanes.RowDefinitions = new RowDefinitions(stacked ? "2*,5,3*" : "*");
            Grid.SetRow(SidebarDivider, stacked ? 1 : 0);
            Grid.SetColumn(SidebarDivider, stacked ? 0 : 1);
            Grid.SetRow(EntriesGrid, stacked ? 2 : 0);
            Grid.SetColumn(EntriesGrid, stacked ? 0 : 2);
            SidebarDivider.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        }
        if (stacked) return;
        var sidebar = RegistryPanes.ColumnDefinitions[0];
        sidebar.MinWidth = 180;
        sidebar.MaxWidth = Bounds.Width > 0 ? Math.Max(180, Bounds.Width - 340) : 600;
        sidebar.Width = new GridLength(Math.Min(appearance.SidebarWidth, sidebar.MaxWidth));
    }

    private async void Sidebar_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        if (_stacked || DataContext is not RegistryViewModel vm) return;
        try { await vm.SaveSidebarWidthAsync((int)Math.Round(RegistryPanes.ColumnDefinitions[0].ActualWidth)); }
        catch (Exception error)
        {
            vm.StatusText = vm.Text.RefWithFallback("registry.status.save_failed", "Could not save value: {0}", error.Message);
            ApplyAppearance();
        }
    }
    private void Registry_KeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not RegistryViewModel vm) return;
        switch (e.Key)
        {
            case Key.L when e.KeyModifiers == KeyModifiers.Control:
                AddressBox.Focus(); AddressBox.SelectAll();
                break;
            case Key.F5:
                vm.RefreshCommand.Execute(null);
                break;
            case Key.F2 when EntriesGrid.IsKeyboardFocusWithin && vm.CanRenameValue:
                vm.RenameSelectedCommand.Execute(null);
                break;
            case Key.Left when e.KeyModifiers == KeyModifiers.Alt:
                vm.MoveHistory(-1);
                break;
            case Key.Right when e.KeyModifiers == KeyModifiers.Alt:
                vm.MoveHistory(1);
                break;
            default:
            {
                if (EntriesGrid.IsKeyboardFocusWithin && e.Key == Key.Enter && vm.CanEditValue) vm.EditSelectedCommand.Execute(null);
                else if (EntriesGrid.IsKeyboardFocusWithin && e.Key == Key.Delete && vm.CanDeleteValue) vm.DeleteCommand.Execute(null);
                else return;
                break;
            }
        }
        e.Handled = true;
    }
    private void EntriesGrid_DoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Avalonia.Visual visual || DataContext is not RegistryViewModel vm) return;
        var row = visual as DataGridRow ?? visual.FindAncestorOfType<DataGridRow>();
        if (row?.DataContext is RegistryEntryRow entry && ReferenceEquals(entry, vm.SelectedEntry) && vm.CanEditValue)
            vm.EditSelectedCommand.Execute(null);
    }
    private void NewValue_Click(object? sender, RoutedEventArgs e) => (DataContext as RegistryViewModel)?.NewValueCommand.Execute(null);
    private void ModifyValue_Click(object? sender, RoutedEventArgs e) => (DataContext as RegistryViewModel)?.EditSelectedCommand.Execute(null);
    private void RenameValue_Click(object? sender, RoutedEventArgs e) => (DataContext as RegistryViewModel)?.RenameSelectedCommand.Execute(null);
    private void ResetValue_Click(object? sender, RoutedEventArgs e) => (DataContext as RegistryViewModel)?.ResetSelectedCommand.Execute(null);
    private void DeleteValue_Click(object? sender, RoutedEventArgs e) => (DataContext as RegistryViewModel)?.DeleteCommand.Execute(null);
    private void NavigationPath_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is RegistryViewModel vm)
        {
            vm.CancelAddressEdit();
            EntriesGrid.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        (DataContext as RegistryViewModel)?.NavigateCommand.Execute(null);
        e.Handled = true;
    }
    private async void TreeItemExpanded(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TreeViewItem { DataContext: RegistryKeyNode key })
        {
            try { await ((DataContext as RegistryViewModel)?.LoadChildrenAsync(key) ?? Task.CompletedTask); }
            catch (Exception error)
            {
                if (DataContext is RegistryViewModel vm && ReferenceEquals(vm.SelectedKey, key))
                    vm.StatusText = vm.Text.RefWithFallback("registry.status.unavailable", "Registry unavailable: {0}", error.Message);
            }
        }
    }
}
