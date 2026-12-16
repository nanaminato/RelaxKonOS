using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.Shell;
using Avalonia.Input;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;

namespace RelaxKonOS.Example.Windows11DesktopShell.Views;

public partial class Windows11ShellView : UserControl
{
    private Button? _panelOpener;

    public Windows11ShellView()
    {
        InitializeComponent();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsEffectivelyEnabledProperty && !IsEffectivelyEnabled &&
                DataContext is Windows11ShellViewModel shell)
                shell.CloseFlyoutsCommand.Execute(null);
        };
        StartLayer.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && StartLayer.IsVisible)
                QuickActionsScroll.Offset = default;
        };
        SwitchLauncherList.Click += (_, _) =>
        {
            AppResults.Offset = default;
            LauncherSearch.Focus(NavigationMethod.Tab);
        };
        LauncherInteraction.AttachClearSearch(LauncherSearch, ClearLauncherSearch, () =>
        {
            if (DataContext is Windows11ShellViewModel vm) vm.SearchQuery = string.Empty;
        });
        LauncherInteraction.PreserveSearchPosition(StartLayer, LauncherSearch, AppResults, () =>
            DataContext is Windows11ShellViewModel { IsAllAppsOpen: true } ? AppResults : QuickActionsScroll);
        LauncherInteraction.AttachSearchShortcut(StartLayer, LauncherSearch,
            () => DataContext is Windows11ShellViewModel { IsStartOpen: true });
        LauncherInteraction.AttachBackNavigation(StartLayer,
            () => DataContext is Windows11ShellViewModel { IsStartOpen: true },
            NavigateStartBack);
        LauncherInteraction.AttachFilterAction(LauncherSearch, ConfigureLauncherFilter);
        LauncherInteraction.Attach(LauncherSearch, AppTiles, AppResults, "start-tile");
        PinnedTiles.ItemsPanel = AppTiles.ItemsPanel;
        PinnedTiles.ItemTemplate = AppTiles.ItemTemplate;
        LauncherInteraction.Attach(LauncherSearch, StartHome, QuickActionsScroll, "start-tile");
        LauncherInteraction.AttachBackNavigation(QuickPanel,
            () => DataContext is Windows11ShellViewModel { IsQuickSettingsOpen: true },
            () => { if (DataContext is Windows11ShellViewModel vm) DismissPanel(vm); });
        QuickPanel.AddHandler(KeyDownEvent, NavigateQuickSettings, RoutingStrategies.Tunnel);
        LauncherInteraction.KeepFocusVisible(QuickPanel, QuickScroll);
        string? focusedIcon = null;
        ShellApplicationEntry? focusedApp = null;
        bool focusedAppInView = false;
        ShellTaskbarEntry? focusedTask = null;
        RelaxKonOS.Core.Applications.AppId? previousActive = null;
        int taskIndex = -1;
        Windows11ShellViewModel? launcher = null;
        DataContextChanged += (_, _) =>
        {
            if (launcher is not null)
            {
                launcher.PropertyChanged -= LauncherChanged;
                launcher.DisplaySettingsOpening -= RestorePanelOpener;
                launcher.WorkspaceActionsHiding -= MoveQuickFocus;
                launcher.SearchChanging -= FocusSearch;
                launcher.LauncherItemsChanging -= RememberApp;
                launcher.LauncherItemsChanged -= RestoreApp;
                launcher.TaskbarChanging -= RememberTask;
                launcher.DesktopIconsChanging -= RememberIcon;
                launcher.DesktopIconsChanged -= RestoreIcon;
                launcher.TaskbarChanged -= RestoreTask;
            }
            launcher = DataContext as Windows11ShellViewModel;
            AlignTaskbar();
            if (launcher is not null)
            {
                launcher.PropertyChanged += LauncherChanged;
                launcher.DisplaySettingsOpening += RestorePanelOpener;
                launcher.WorkspaceActionsHiding += MoveQuickFocus;
                launcher.SearchChanging += FocusSearch;
                launcher.LauncherItemsChanging += RememberApp;
                launcher.LauncherItemsChanged += RestoreApp;
                launcher.TaskbarChanging += RememberTask;
                launcher.DesktopIconsChanging += RememberIcon;
                launcher.DesktopIconsChanged += RestoreIcon;
                launcher.TaskbarChanged += RestoreTask;
            }
            UpdateFooter();
        };

        void LauncherChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Windows11ShellViewModel.HasConnectionUser)) UpdateFooter();
        }

        void UpdateFooter()
        {
            var visible = Bounds.Height >= 470 && launcher?.HasConnectionUser == true;
            if (!visible && StartFooter.IsKeyboardFocusWithin && LauncherSearch.IsEffectivelyVisible)
                LauncherSearch.Focus(NavigationMethod.Directional);
            StartFooter.IsVisible = visible;
        }

        void RememberIcon()
        {
            focusedIcon = DesktopShortcuts.IsKeyboardFocusWithin &&
                TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Button { DataContext: ShellDesktopEntry entry }
                ? entry.Id : null;
        }

        void RestoreIcon()
        {
            if (focusedIcon is not { } id) return;
            focusedIcon = null;
            // Selection-only publications must not undo deliberate scrolling or steal focus.
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() != null) return;
            DesktopShortcuts.UpdateLayout();
            var target = DesktopShortcuts.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.DataContext is ShellDesktopEntry entry && entry.Id == id);
            if (target?.Focus(NavigationMethod.Directional) == true) target.BringIntoView();
        }

        void RememberTask()
        {
            previousActive = launcher?.TaskbarEntries.FirstOrDefault(entry => entry.IsActive)?.Id;
            focusedTask = TaskbarApplications.IsKeyboardFocusWithin
                ? TaskbarApplications.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsFocused)?.DataContext as ShellTaskbarEntry
                : null;
            if (focusedTask is not null) taskIndex = launcher!.TaskbarEntries.IndexOf(focusedTask);
        }

        void RevealActive() => LauncherInteraction.RevealActiveTask(TaskbarApplications,
            button => button.DataContext is ShellTaskbarEntry { IsActive: true });
        TaskbarApplications.AttachedToVisualTree += (_, _) => RevealActive();

        void RestoreTask()
        {
            AlignTaskbar();
            if (launcher?.TaskbarEntries.FirstOrDefault(entry => entry.IsActive) is { } active &&
                active.Id != previousActive)
                RevealActive();
            if (focusedTask is not { } previous) return;
            focusedTask = null;
            TaskbarApplications.UpdateLayout();
            var buttons = TaskbarApplications.GetVisualDescendants().OfType<Button>()
                .Where(b => b.DataContext is ShellTaskbarEntry).ToArray();
            var next = buttons.FirstOrDefault(b => b.DataContext is ShellTaskbarEntry task && task.Id == previous.Id)
                ?? (buttons.Length == 0 ? StartButton : buttons[Math.Clamp(taskIndex, 0, buttons.Length - 1)]);
            if (next.IsFocused || next.Focus(NavigationMethod.Directional)) next.BringIntoView();
        }

        void MoveQuickFocus()
        {
            // Once the binding hides the button, Avalonia has already dropped its focus.
            if (QuickDisplaySettings.IsFocused) QuickPersonalization.Focus(NavigationMethod.Directional);
            else if (QuickTimeLanguage.IsFocused) QuickOpenSettings.Focus(NavigationMethod.Directional);
        }

        void FocusSearch()
        {
            if (AppTiles.IsKeyboardFocusWithin && LauncherSearch.IsEffectivelyVisible)
                LauncherSearch.Focus(NavigationMethod.Directional);
        }

        void RememberApp(bool pinned)
        {
            var items = pinned ? PinnedTiles : AppTiles;
            var tile = items.IsKeyboardFocusWithin
                ? items.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsFocused)
                : null;
            focusedApp = tile?.DataContext as ShellApplicationEntry;
            var scroll = pinned ? QuickActionsScroll : AppResults;
            focusedAppInView = tile != null && tile.TranslatePoint(default, scroll) is { } point &&
                point.Y < scroll.Viewport.Height && point.Y + tile.Bounds.Height > 0;
        }

        void RestoreApp(bool pinned)
        {
            if (focusedApp is not { } previous) return;
            focusedApp = null;
            if (!LauncherSearch.IsEffectivelyVisible) return;
            var items = pinned ? PinnedTiles : AppTiles;
            items.UpdateLayout();
            var target = items.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.DataContext is ShellApplicationEntry app && app.Id == previous.Id);
            // A catalog notification must not undo scrolling away from the focused tile.
            if (target?.IsFocused == true && !focusedAppInView) return;
            if (target != null && (target.IsFocused || target.Focus(NavigationMethod.Directional)))
                target.BringIntoView();
            else if (LauncherSearch.Focus(NavigationMethod.Directional))
                LauncherSearch.SelectAll();
        }

        LauncherSearch.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key != Key.Enter || DataContext is not Windows11ShellViewModel { IsSearching: true } vm) return;
            if (vm.IsSearchEmpty)
            {
                LauncherSearch.SelectAll();
                e.Handled = true;
                return;
            }
            if (vm.FilteredApplications.FirstOrDefault() is not { } entry || !vm.OpenApplicationCommand.CanExecute(entry)) return;
            vm.OpenApplicationCommand.Execute(entry);
            e.Handled = true;
        };
        const double taskSlotWidth = 46;
        LauncherInteraction.AttachTaskbarPaging(TaskbarPages, TaskbarApplicationScroller, PreviousTaskbarPage, NextTaskbarPage, taskSlotWidth);
        LauncherInteraction.EnableSteppedWheel(TaskbarApplicationScroller, taskSlotWidth);
        LauncherInteraction.AttachDesktopIcons(DesktopShortcuts, DesktopScroller);
        LauncherInteraction.EnableSteppedWheel(DesktopScroller, 102);
        LauncherInteraction.AttachButtonNavigation(TaskbarRow, arrowsOnly: true);
        AddHandler(KeyDownEvent, CycleShellFocus, RoutingStrategies.Tunnel);
        LauncherInteraction.AttachTaskbarNavigation(TaskbarApplications, TaskbarApplicationScroller);
        LauncherInteraction.AttachTaskbarTips(TaskbarApplicationScroller);
        LauncherInteraction.AttachTaskbarNavigation(StyleChoices, StyleScroller, vertical: true);
        void AlignTaskbar()
        {
            // The clock still opens quick settings. Reclaim its decorative glyph only
            // when the compact strip would be too narrow for one slot and both arrows.
            QuickIconSlot.IsVisible = Bounds.Width >= 354 || launcher?.TaskbarEntries.Count is not > 1;
            // The first catalog publication can precede the initial SizeChanged.
            if (double.IsNaN(StartButton.Width)) return;
            var reserve = SystemTray.Bounds.Width + SystemTray.Margin.Right;
            // Reserve the three system actions, two app slots and both paging arrows before centering.
            var actionsWidth = 3 * StartButton.Width + 2 * TaskbarActions.Spacing + TaskbarCenter.ColumnSpacing;
            var minimumCenter = actionsWidth + 2 * taskSlotWidth + 2 * 24;
            TaskbarCenter.Margin = new Thickness(Math.Clamp(Bounds.Width - reserve - minimumCenter, 0, reserve), 0, 0, 0);
        }
        StartActions.SizeChanged += (_, e) => StartActions.Columns = e.NewSize.Width < 390 ? 2 : 3;
        SystemTray.SizeChanged += (_, _) => AlignTaskbar();
        SizeChanged += (_, e) =>
        {
            StylePanel.Width = Math.Clamp(Math.Floor(e.NewSize.Width * 0.24), 124, 240);
            // Expand the five tray/launcher controls and four gaps over 80 DIP.
            // A single breakpoint would take 66 DIP back from the running apps.
            var expansion = Math.Clamp((e.NewSize.Width - 440) / 80, 0, 1);
            StartButton.Width = SearchButton.Width = TaskViewButton.Width =
                TrayShowDesktop.Width = 36 + 10 * expansion;
            QuickIconSlot.Width = TrayShowDesktop.Width - 2;
            TaskbarActions.Spacing = 4 * expansion;
            TrayClock.Margin = new Thickness(4 + 4 * expansion, 0);
            TrayClock.Width = Math.Clamp(e.NewSize.Width - 340, 72, 100);
            AlignTaskbar();
            QuickPanel.HorizontalAlignment = e.NewSize.Width < 364
                ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
            var wideTray = e.NewSize.Width >= 384 && e.NewSize.Height < 360;
            QuickCommands.Classes.Set("compact", wideTray && e.NewSize.Width < 480);
            QuickCommands.Columns = wideTray ? 2 : 1;
            // Keep the tray edge anchored while the actions switch between one and two columns.
            var trayExpansion = Math.Clamp((400 - e.NewSize.Height) / 100, 0, 1);
            QuickPanel.Width = Math.Min(340 + 160 * trayExpansion, Math.Max(0, e.NewSize.Width - 24));
            var shortPanel = e.NewSize.Height < 300;
            QuickTitle.IsVisible = !shortPanel;
            Grid.SetRow(QuickDate, shortPanel ? 0 : 1);
            Grid.SetColumnSpan(QuickDate, shortPanel ? 1 : 2);
            QuickDate.Margin = shortPanel ? default : new Thickness(0, 4, 0, 6);
            QuickPanel.Padding = new Thickness(8 + 8 * Math.Clamp((e.NewSize.Height - 260) / 80, 0, 1));
            var compact = e.NewSize.Height < 470;
            var narrow = e.NewSize.Width < 400;
            // When the heading and account row appear, reserve two full rows of results
            // before expanding the vertical insets. Width changes only affect side margins.
            var vertical = Math.Clamp((e.NewSize.Height - 470) / 90, 0, 1);
            var horizontal = Math.Clamp((e.NewSize.Width - 400) / 80, 0, 1);
            var searchInset = compact ? 12 : 14 + 18 * horizontal;
            SearchRow.Margin = new Thickness(searchInset, 8 + 20 * vertical, searchInset, 8 + 10 * vertical);
            EmptyCatalogNotice.Margin = NoMatchesNotice.Margin = FilterNotice.Margin = new Thickness(
                SearchRow.Margin.Left, 0, SearchRow.Margin.Right, compact ? 8 : 16);
            SectionHeading.IsVisible = !compact;
            var iconOnly = compact && narrow;
            LauncherListLabel.IsVisible = !iconOnly;
            SwitchLauncherList.Width = iconOnly ? 38 : double.NaN;
            SwitchLauncherList.Height = iconOnly ? 38 : double.NaN;
            SwitchLauncherList.Padding = iconOnly ? default : new Thickness(12, 5);
            UpdateFooter();
            Grid.SetRow(SectionRow, compact ? 0 : 1);
            Grid.SetColumn(SectionRow, compact ? 1 : 0);
            SwitchLauncherList.Margin = compact ? new Thickness(0, 0, 12, 0) : default;
            var headingInset = 16 + 22 * horizontal;
            SectionRow.Margin = compact ? new Thickness(0, 8) :
                new Thickness(headingInset, 0, headingInset, 8 + 4 * vertical);
            var listInset = compact ? 10 : 10 + 20 * horizontal;
            QuickActionsScroll.Margin = AppResults.Margin = new Thickness(listInset, 0, listInset, 6 + 20 * vertical);
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && DataContext is Windows11ShellViewModel vm && (vm.IsStartOpen || vm.IsQuickSettingsOpen))
            {
                DismissPanel(vm);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        DesktopIconMenu.AttachWallpaperShortcuts(DesktopArea, DesktopShortcuts,
            button => button.DataContext is ShellDesktopEntry { IsSelected: true },
            () => { if (DataContext is Windows11ShellViewModel vm) DesktopShortcutsView.ShowSelectedProperties(vm); });
        var marquee = new DesktopMarquee(DesktopArea, DesktopScroller, SelectionRectangle, bounds =>
        {
            if (DataContext is not Windows11ShellViewModel vm) return;
            var hits = DesktopArea.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.DataContext is ShellDesktopEntry)
                .Where(button => button.TranslatePoint(default, DesktopArea) is { } point && bounds.Intersects(new Rect(point, button.Bounds.Size)))
                .Select(button => ((ShellDesktopEntry)button.DataContext!).Id);
            vm.SetDesktopSelection(_initialSelection.Union(hits));
        });
        DesktopArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(DesktopArea).Properties.IsLeftButtonPressed) return;
            if (IsWindowInput(e.Source)) return;
            if (e.Source is Visual source && source.GetVisualAncestors().Prepend(source)
                .Any(visual => visual is Avalonia.Controls.Primitives.ScrollBar)) return;
            for (var control = e.Source as Control; control is not null && control != DesktopArea; control = control.Parent as Control)
                if (control is Button || control == WindowHost) return;
            if (DataContext is not Windows11ShellViewModel vm) return;
            DesktopShortcuts.ResetSelectionRange();
            _initialSelection = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0
                ? vm.DesktopEntries.Where(item => item.IsSelected).Select(item => item.Id).ToArray() : [];
            vm.SetDesktopSelection(_initialSelection);
            DesktopArea.Focus();
            marquee.Begin(e);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        DesktopArea.KeyDown += (_, e) =>
        {
            if (IsWindowInput(e.Source) || e.Handled) return;
            if (DataContext is not Windows11ShellViewModel vm) return;
            if (e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                if (vm.AreDesktopIconsVisible) vm.SetDesktopSelection(vm.DesktopEntries.Select(item => item.Id));
                e.Handled = true;
            }
            else if (e.Key is Key.C or Key.X && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                var selected = vm.DesktopEntries.Where(item => item.IsSelected).ToArray();
                if (selected.Length > 0 && selected.All(item => item.Kind is ShellDesktopEntryKind.File or ShellDesktopEntryKind.Folder))
                    (e.Key == Key.C ? vm.CopyDesktopEntryCommand : vm.CutDesktopEntryCommand).Execute(selected[0]);
                e.Handled = true;
            }
            else if (vm.IsWorkspaceDesktop && e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None)
            {
                var selection = vm.DesktopEntries.Where(item => item.IsSelected).Take(2).ToArray();
                if (selection is [{ Kind: ShellDesktopEntryKind.File or ShellDesktopEntryKind.Folder } entry])
                    vm.RenameDesktopEntryCommand.Execute(entry);
                e.Handled = true;
            }
            else if (vm.IsWorkspaceDesktop && e.Key == Key.N && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                vm.CreateDesktopFolderCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None)
            {
                vm.RefreshDesktopCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
            {
                var entry = vm.DesktopEntries.FirstOrDefault(item => item.IsSelected);
                if (entry is not null) vm.DeleteDesktopEntryCommand.Execute(entry);
                e.Handled = true;
            }
            else if (vm.IsWorkspaceDesktop && e.Key == Key.V && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                var selection = vm.DesktopEntries.Where(item => item.IsSelected).Take(2).ToArray();
                if (selection is [{ Kind: ShellDesktopEntryKind.Folder } folder])
                    vm.PasteDesktopEntryCommand.Execute(folder);
                else vm.PasteDesktopCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                marquee.Finish();
                vm.ClearDesktopSelection();
                e.Handled = true;
            }
        };
    }

    private void TaskView_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not Windows11ShellViewModel vm) return;
        FlyoutBase.GetAttachedFlyout(button)?.Hide();
        if (vm.TryShowWindowOverview()) return;
        var message = new TextBlock
        {
            MaxWidth = 240, TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        message.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(vm.EmptyTaskView)) { Source = vm });
        var hint = new Flyout { Content = message };
        LauncherInteraction.AttachFlyoutNavigation(button, hint, message, readOnly: true);
        FlyoutBase.SetAttachedFlyout(button, hint);
        hint.ShowAt(button);
    }

    private void DismissPanel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is Windows11ShellViewModel vm) DismissPanel(vm);
    }

    private void DismissPanel(Windows11ShellViewModel vm)
    {
        vm.CloseFlyoutsCommand.Execute(null);
        RestorePanelOpener();
    }

    private void RestorePanelOpener()
    {
        _panelOpener?.Focus(NavigationMethod.Tab);
        _panelOpener = null;
    }

    private void CycleShellFocus(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.F6 || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) ||
            DataContext is not Windows11ShellViewModel { IsStartOpen: false, IsQuickSettingsOpen: false }) return;

        // The desktop also hosts application windows. Only shell controls own this shortcut.
        var current = DesktopArea.IsFocused || DesktopShortcuts.IsKeyboardFocusWithin ? 0
            : TaskbarActions.IsKeyboardFocusWithin ? 1
            : TaskbarApplications.IsKeyboardFocusWithin ? 2
            : SystemTray.IsKeyboardFocusWithin ? 3 : -1;
        if (current < 0) return;

        static Button? Preferred(Control group, Func<Button, bool> preferred) =>
            group.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable)
                .OrderByDescending(preferred).FirstOrDefault();

        var step = e.KeyModifiers == KeyModifiers.Shift ? -1 : 1;
        for (var i = 1; i < 4; i++)
        {
            Control? target = ((current + step * i + 4) % 4) switch
            {
                0 => (Control?)Preferred(DesktopShortcuts, b => b.DataContext is ShellDesktopEntry { IsSelected: true }) ?? DesktopArea,
                1 => StartButton,
                2 => Preferred(TaskbarApplications, b => b.DataContext is ShellTaskbarEntry { IsActive: true }),
                _ => QuickSettingsButton
            };
            if (target is null || !target.Focus(NavigationMethod.Directional)) continue;
            target.BringIntoView();
            e.Handled = true;
            return;
        }
    }

    private void NavigateStartBack()
    {
        if (DataContext is not Windows11ShellViewModel vm) return;
        if (vm.HasSearchText) vm.SearchQuery = string.Empty;
        else if (vm.IsAllAppsOpen) vm.ToggleAllAppsCommand.Execute(null);
        else
        {
            DismissPanel(vm);
            return;
        }
        LauncherSearch.Focus(NavigationMethod.Directional);
    }

    private void AppGrid_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not WrapPanel grid || e.NewSize.Width <= 0) return;
        var width = e.NewSize.Width;
        var columns = width >= 450 ? 3 : width >= 240 ? 2 : 1;
        grid.ItemWidth = Math.Floor(width / columns);
    }

    private void NavigateQuickSettings(object? sender, KeyEventArgs e)
    {
        var columns = QuickCommands.Columns;
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            && !(columns == 2 && e.Key is Key.Left or Key.Right)) return;
        var actions = QuickCommands.Children.OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).ToArray();
        if (actions.Length == 0) return;
        var current = Array.FindIndex(actions, button => button.IsKeyboardFocusWithin);
        var index = e.Key switch
        {
            Key.Home or Key.PageUp => 0,
            Key.End or Key.PageDown => actions.Length - 1,
            _ when current < 0 => 0,
            Key.Left => current % columns == 0 ? current : current - 1,
            Key.Right => current % columns == columns - 1 ? current : Math.Min(actions.Length - 1, current + 1),
            Key.Up => current < columns ? current : current - columns,
            _ => current + columns < actions.Length ? current + columns : current
        };
        if (!actions[index].IsFocused && !actions[index].Focus(NavigationMethod.Directional)) return;
        e.Handled = true;
        if (index == 0) QuickScroll.Offset = default;
        actions[index].BringIntoView();
    }

    private void OpenPanel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button opener || DataContext is not Windows11ShellViewModel vm) return;
        _panelOpener = opener;
        var method = opener.Classes.Contains(":focus-visible") ? NavigationMethod.Tab : NavigationMethod.Unspecified;
        if (opener == QuickSettingsButton)
        {
            vm.ToggleQuickSettingsCommand.Execute(null);
            if (vm.IsQuickSettingsOpen)
            {
                QuickPanel.UpdateLayout();
                QuickScroll.Offset = default;
                (QuickDisplaySettings.IsVisible ? QuickDisplaySettings : QuickPersonalization).Focus(method);
            }
        }
        else
        {
            if (opener == StartButton || !vm.IsStartOpen) vm.ToggleStartCommand.Execute(null);
            if (vm.IsStartOpen)
            {
                LauncherSearch.Focus(method);
                if (opener == SearchButton) LauncherSearch.SelectAll();
            }
        }
        if (!vm.IsStartOpen && !vm.IsQuickSettingsOpen)
        {
            opener.Focus(method);
            _panelOpener = null;
        }
    }

    private void AllApplication_OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Control { DataContext: ShellApplicationEntry entry } control || DataContext is not Windows11ShellViewModel vm) return;
        control.ContextMenu = LauncherInteraction.PinMenu(() => new MenuItem
        {
            Header = vm.TaskbarEntries.Any(item => item.Id == entry.Id && item.IsPinned) ? vm.UnpinFromTaskbar : vm.PinToTaskbar,
            Command = vm.ToggleApplicationPinCommand,
            CommandParameter = entry,
        });
    }

    private void TaskbarApplication_OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Control { DataContext: ShellTaskbarEntry entry } control || DataContext is not Windows11ShellViewModel vm) return;
        control.ContextMenu = new TaskbarWindowMenu(() => vm.GetWindows(entry), vm.ActivateWindow,
            vm.CloseWindow, () => vm.CloseWindowLabel, () => vm.MinimizedLabel, () => vm.ActiveWindowLabel, () => vm.TaskAttention, () => vm.NoMatchingWindows,
            () => new MenuItem { Header = entry.IsPinned ? vm.UnpinFromTaskbar : vm.PinToTaskbar, Command = vm.ToggleTaskbarPinCommand, CommandParameter = entry });
    }

    private void TaskbarApplication_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ShellTaskbarEntry { IsRunning: true } entry } button
            || DataContext is not Windows11ShellViewModel vm || button.ContextMenu is not TaskbarWindowMenu menu) return;
        vm.CloseFlyoutsCommand.Execute(null);
        e.Handled = menu.TryOpenGroup(button);
    }

    private bool IsWindowInput(object? source) => source is Visual visual &&
        (ReferenceEquals(visual, WindowHost) || visual.GetVisualAncestors().Contains(WindowHost));

    private string[] _initialSelection = [];

    public Canvas WindowHostSurface => WindowHost;
    public Canvas FullScreenHostSurface => FullScreenHost;
    public Panel ShellOverlaySurface => ShellOverlayHost;
    public Control InputBackdropSurface => InputBackdrop;

    /// <summary>The wallpaper surface that owns the desktop menu, below icons and managed windows.</summary>
    public Control DesktopBackdropSurface => DesktopBackdrop;

    private void Desktop_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled) return;
        // Selection belongs to the wallpaper: a press inside a managed window, on a shortcut, on the
        // display-style panel or on the taskbar must keep it. Only the empty desktop surface itself
        // replaces the selection, which is what the platform does on both buttons.
        if (!ReferenceEquals(e.Source, DesktopBackdrop)) return;
        if (DataContext is Windows11ShellViewModel viewModel) viewModel.ClearDesktopSelection();
    }
}
