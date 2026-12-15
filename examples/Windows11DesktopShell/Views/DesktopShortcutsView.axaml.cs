using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;
using RelaxKonOS.Shell;

namespace RelaxKonOS.Example.Windows11DesktopShell.Views;

public partial class DesktopShortcutsView : UserControl
{
    private readonly DesktopSelectionRange<ShellDesktopEntry> _selectionRange = new();

    private readonly DesktopIconNavigation _navigation;

    internal void ResetSelectionRange() => _selectionRange.Reset();

    public DesktopShortcutsView()
    {
        InitializeComponent();
        _navigation = new DesktopIconNavigation(this);
        // Button consumes Enter before a bubbling handler can open the desktop item.
        AddHandler(KeyDownEvent, DesktopShortcut_OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, _selectionRange.HandleKeyUp, RoutingStrategies.Tunnel);
    }

    private void DesktopShortcut_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (!(properties.IsLeftButtonPressed || properties.IsRightButtonPressed)
            || sender is not Control { DataContext: ShellDesktopEntry entry }
            || DataContext is not Windows11ShellViewModel viewModel) return;
        if (properties.IsRightButtonPressed && entry.IsSelected) return;
        var additive = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && properties.IsLeftButtonPressed)
        {
            var span = _selectionRange.ExtendTo(viewModel.DesktopEntries, entry, item => item.IsSelected, additive);
            viewModel.SetDesktopSelection(span.Select(item => item.Id));
        }
        else if (additive && properties.IsLeftButtonPressed)
            ToggleSelection(viewModel, entry);
        else
        {
            _selectionRange.Reset(entry);
            viewModel.SelectDesktopEntry(entry);
        }
    }

    private void ToggleSelection(Windows11ShellViewModel vm, ShellDesktopEntry entry)
    {
        _selectionRange.Reset(entry.IsSelected ? null : entry);
        var selected = vm.DesktopEntries.Where(item => item.IsSelected).Select(item => item.Id);
        vm.SetDesktopSelection(entry.IsSelected ? selected.Except([entry.Id]) : selected.Append(entry.Id));
    }

    private void DesktopShortcut_OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is Control { DataContext: ShellDesktopEntry entry } control
            && DataContext is Windows11ShellViewModel viewModel)
        {
            control.ContextMenu = new DesktopIconMenu(() => CreateContextMenu(viewModel, entry).ItemsSource);
            control.RemoveHandler(PointerPressedEvent, DesktopShortcut_OnPointerPressed);
            control.AddHandler(PointerPressedEvent, DesktopShortcut_OnPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        }
    }

    private async void DesktopShortcut_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0) return;
        if (sender is not Control { DataContext: ShellDesktopEntry entry }
            || DataContext is not Windows11ShellViewModel viewModel) return;
        if (e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            ShowProperties(viewModel, entry);
            return;
        }
        await viewModel.OpenDesktopEntryAsync(entry);
    }

    internal static void ShowSelectedProperties(Windows11ShellViewModel vm)
    {
        var selection = vm.DesktopEntries.Where(item => item.IsSelected).Take(2).ToArray();
        if (selection is [var selected]) ShowProperties(vm, selected);
    }

    private static void ShowProperties(Windows11ShellViewModel vm, ShellDesktopEntry selected)
    {
        if (selected.Kind is ShellDesktopEntryKind.File or ShellDesktopEntryKind.Folder or ShellDesktopEntryKind.Application)
            vm.ShowDesktopEntryPropertiesCommand.Execute(selected);
    }

    private async void DesktopShortcut_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not Button { DataContext: ShellDesktopEntry entry } source ||
            DataContext is not Windows11ShellViewModel vm) return;
        if (DesktopIconMenu.TryOpen(e, this, source,
                candidate => candidate.DataContext is ShellDesktopEntry { IsSelected: true },
                () => vm.SelectDesktopEntry(entry))) return;
        var appendRange = e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);
        var extend = appendRange || e.KeyModifiers == KeyModifiers.Shift;
        _selectionRange.HandleKeyDown(e);
        var focusOnly = e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            ShowSelectedProperties(vm);
            return;
        }
        if (focusOnly && e.Key == Key.Space)
        {
            e.Handled = true;
            ToggleSelection(vm, entry);
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None && ((!extend && !focusOnly) || e.Key is Key.Enter or Key.Space)) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await vm.OpenDesktopEntryAsync(entry);
            return;
        }
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            vm.SelectDesktopEntry(entry);
            return;
        }
        if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
        e.Handled = true;
        if (source.FindAncestorOfType<WrapPanel>() is not { } panel) return;
        var index = _navigation.Move(panel, vm.DesktopEntries.IndexOf(entry), e.Key);
        if (index >= 0 && index < vm.DesktopEntries.Count)
        {
            var next = vm.DesktopEntries[index];
            if (extend)
            {
                var span = _selectionRange.Extend(vm.DesktopEntries, entry, next, item => item.IsSelected, appendRange);
                vm.SetDesktopSelection(span.Select(item => item.Id));
            }
            else if (!focusOnly) vm.SelectDesktopEntry(next);
        }
    }

    private static ContextMenu CreateContextMenu(Windows11ShellViewModel viewModel, ShellDesktopEntry entry)
    {
        var selected = viewModel.SelectionFor(entry);
        if (selected.Length > 1)
        {
            var batch = new List<object>();
            if (selected.All(item => item.Kind is ShellDesktopEntryKind.File or ShellDesktopEntryKind.Folder))
            {
                batch.Add(new MenuItem { Header = viewModel.Copy, InputGesture = new KeyGesture(Key.C, KeyModifiers.Control), Command = viewModel.CopyDesktopEntryCommand, CommandParameter = entry });
                batch.Add(new MenuItem { Header = viewModel.Cut, InputGesture = new KeyGesture(Key.X, KeyModifiers.Control), Command = viewModel.CutDesktopEntryCommand, CommandParameter = entry });
                batch.Add(new Separator());
            }
            batch.Add(new MenuItem { Header = selected.All(item => item.IsShortcut) ? viewModel.RemoveFromDesktop : viewModel.Delete, InputGesture = new KeyGesture(Key.Delete), Command = viewModel.DeleteDesktopEntryCommand, CommandParameter = entry });
            return new ContextMenu { ItemsSource = batch };
        }
        var items = new List<object>
        {
            new MenuItem { Header = viewModel.Open, Command = viewModel.OpenDesktopEntryCommand, CommandParameter = entry },
        };
        if (entry.Kind is ShellDesktopEntryKind.File)
            items.Add(new MenuItem { Header = viewModel.OpenWith, Command = viewModel.OpenDesktopEntryWithCommand, CommandParameter = entry });
        if (entry.Kind is ShellDesktopEntryKind.File or ShellDesktopEntryKind.Folder)
        {
            items.Add(new Separator());
            items.Add(new MenuItem { Header = viewModel.Copy, InputGesture = new KeyGesture(Key.C, KeyModifiers.Control), Command = viewModel.CopyDesktopEntryCommand, CommandParameter = entry });
            items.Add(new MenuItem { Header = viewModel.Cut, InputGesture = new KeyGesture(Key.X, KeyModifiers.Control), Command = viewModel.CutDesktopEntryCommand, CommandParameter = entry });
            if (viewModel.IsWorkspaceDesktop && entry.Kind == ShellDesktopEntryKind.Folder)
                items.Add(new MenuItem { Header = viewModel.Paste, InputGesture = new KeyGesture(Key.V, KeyModifiers.Control), Command = viewModel.PasteDesktopEntryCommand, CommandParameter = entry });
            items.Add(new Separator());
            if (viewModel.IsWorkspaceDesktop)
                items.Add(new MenuItem { Header = viewModel.Rename, Command = viewModel.RenameDesktopEntryCommand, CommandParameter = entry, InputGesture = new KeyGesture(Key.F2) });
            items.Add(new MenuItem { Header = viewModel.ShowInExplorer, Command = viewModel.ShowDesktopEntryInExplorerCommand, CommandParameter = entry });
            items.Add(new MenuItem { Header = viewModel.Properties, InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Alt), Command = viewModel.ShowDesktopEntryPropertiesCommand, CommandParameter = entry });
            items.Add(new Separator());
            items.Add(new MenuItem { Header = viewModel.Delete, InputGesture = new KeyGesture(Key.Delete), Command = viewModel.DeleteDesktopEntryCommand, CommandParameter = entry });
        }
        else if (entry.Kind == ShellDesktopEntryKind.Application)
        {
            items.Add(new Separator());
            items.Add(new MenuItem { Header = viewModel.AppDetails, InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Alt), Command = viewModel.ShowDesktopEntryPropertiesCommand, CommandParameter = entry });
        }
        if (entry.IsShortcut)
        {
            items.Add(new Separator());
            if (entry.ApplicationId is not null)
                items.Add(new MenuItem { Header = entry.IsTaskbarPinned ? viewModel.UnpinFromTaskbar : viewModel.PinToTaskbar,
                    Command = entry.IsTaskbarPinned ? viewModel.UnpinDesktopEntryCommand : viewModel.PinDesktopEntryCommand, CommandParameter = entry });
            items.Add(new MenuItem { Header = viewModel.RemoveFromDesktop, InputGesture = new KeyGesture(Key.Delete), Command = viewModel.DeleteDesktopEntryCommand, CommandParameter = entry });
        }
        return new ContextMenu { ItemsSource = items };
    }
}
