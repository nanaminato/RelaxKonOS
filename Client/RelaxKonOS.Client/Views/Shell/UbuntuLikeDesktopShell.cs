using Avalonia.Reactive;
using RelaxKonOS.Core.Applications;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.ViewModels.Shell;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Shell;
using RelaxKonOS.WindowManager;
using RelaxKonOS.UI.Themes;
using VectorPath = Avalonia.Controls.Shapes.Path;

namespace RelaxKonOS.Client.Views.Shell;

public sealed class UbuntuLikeDesktopShell() : LauncherDesktopShellBase(BuiltInShells.Ubuntu)
{
    protected override void BuildLayout(DesktopShellViewModel vm)
    {
        var layout = new UbuntuShellLayoutView();
        var bar = UbuntuTopBar(vm, out var activities);
        layout.Compose(bar, UbuntuDock(vm), Desktop(vm), UbuntuLauncher(vm, activities));
        Root.Children.Add(layout);
    }

    /// <summary>GNOME-style desktop actions prioritize display and background configuration.</summary>
    protected override ContextMenu CreateDesktopContextMenu(DesktopShellViewModel vm)
    {
        var menu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                DesktopIconsToggle(vm),
                new MenuItem { Header = LocalizedText.Get("common.refresh", "Refresh"), Command = vm.RefreshDesktopCommand, InputGesture = new KeyGesture(Key.F5) },
                new MenuItem { Header = LocalizedText.Get("common.paste", "Paste"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.PasteDesktopCommand, InputGesture = KeyGesture.Parse("Ctrl+V") },
                new Separator(),
                new MenuItem { Header = LocalizedText.Get("shell.desktop.ubuntu.display_settings", "Display Settings"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.OpenDesktopDisplaySettingsCommand },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.ubuntu.change_background", "Change Background..."), Command = vm.OpenPersonalizationCommand },
                new Separator(),
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_folder", "Open desktop folder"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.OpenDesktopFolderCommand },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_explorer", "Open File Explorer"), Command = vm.OpenFileExplorerCommand },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_terminal", "Open Terminal"), Command = vm.OpenTerminalCommand },
            },
        };
        menu.Classes.Add("ubuntu-desktop-context-menu");
        return menu;
    }

    /// <summary>
    /// GNOME-style overview opened from the bottom dock button.  It contains only the existing
    /// compatible application catalog, and LaunchCommand closes the overview after activation.
    /// </summary>
    private static Control UbuntuLauncher(DesktopShellViewModel vm, Button activities)
    {
        var panel = new Border
        {
            IsVisible = false,
            // The overview deliberately consumes the desktop work area.  It does not reserve
            // space for workspace thumbnails: this shell exposes an application-only search.
        };
        ThemeResources.Bind(panel, Border.BackgroundProperty, "SurfaceRaisedBrush");
        panel.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.IsStartOpen)));

        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            RowSpacing = 26,
            Margin = new Thickness(72, 28, 72, 48),
        };
        panel.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Height < 300 || e.NewSize.Width < 500;
            layout.Margin = compact ? new Thickness(e.NewSize.Width < 300 ? 8 : 16, 10)
                : new Thickness(72, 28, 72, 48);
            layout.RowSpacing = compact ? 8 : 26;
        };
        var search = new TextBox
        {
            MaxWidth = 480,
            Height = 42,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var searchRow = LauncherSearch(search, panel, vm, searchButton: activities);
        layout.Children.Add(searchRow);
        var apps = new ItemsControl
        {
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        apps.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.StartSearchResults)));
        const double tileWidth = 136;
        var scroller = LauncherResults(apps, search, panel, tileWidth: tileWidth);
        apps.ItemTemplate = new FuncDataTemplate<AppEntryViewModel>((app, _) =>
            LauncherGridTile(vm, app, scroller, UbuntuAppIcon(app, 56), tileWidth));
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        panel.Child = layout;
        return panel;
    }

    private Control UbuntuTopBar(DesktopShellViewModel vm, out Button activities)
    {
        var bar = new Border
        {
            Height = 32,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        ThemeResources.Bind(bar, Border.BackgroundProperty, "TaskbarBackgroundBrush");
        ThemeResources.Bind(bar, Border.BorderBrushProperty, "BorderSubtleBrush");
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*") };
        activities = new Button
        {
            Height = 30, Padding = new Thickness(14, 0),
            BorderThickness = new Thickness(1),
        };
        ThemeResources.Bind(activities, Button.ForegroundProperty, "TaskbarForegroundBrush");
        activities.Bind(ContentControl.ContentProperty, LocExtension.CreateBinding("shell.launcher.activities"));
        BindActionLabel(activities, "shell.overview.title");
        activities.Click += (_, e) =>
        {
            if (Actions?.ShowWindowOverview() == true)
                vm.CloseStartCommand.Execute(null);
            else if (!vm.IsStartOpen)
                vm.ToggleStartCommand.Execute(null);
            else
                return; // LauncherSearch refocuses the existing query.
            e.Handled = true;
        };
        layout.Children.Add(activities);

        var clock = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var date = new TextBlock { FontSize = 14 };
        ThemeResources.Bind(date, TextBlock.ForegroundProperty, "TaskbarForegroundBrush");
        date.Name = "TopBarDate";
        date.MaxWidth = 140;
        date.TextTrimming = TextTrimming.CharacterEllipsis;
        date.Bind(ToolTip.TipProperty, new Binding(nameof(vm.DateText)));
        date.Bind(TextBlock.TextProperty, new Binding(nameof(vm.DateText)));
        var time = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold };
        ThemeResources.Bind(time, TextBlock.ForegroundProperty, "TaskbarForegroundBrush");
        time.Name = "TopBarTime";
        time.Bind(TextBlock.TextProperty, new Binding(nameof(vm.Clock)));
        clock.Children.Add(date);
        clock.Children.Add(time);
        var clockButton = ClockButton(vm, clock);
        Grid.SetColumn(clockButton, 1);
        layout.Children.Add(clockButton);

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 3, Margin = new Thickness(0, 0, 9, 0) };
        right.Children.Add(UbuntuTopButton(ShellIconFactory.Line(ShellIconFactory.Desktop, 18, "TaskbarForegroundBrush"), "shell.launcher.show_desktop", vm.ShowDesktopCommand));
        right.Children.Add(UbuntuTopButton(ShellIconFactory.Line(ShellIconFactory.Settings, 18, "TaskbarForegroundBrush"), "common.settings", vm.OpenSettingsCommand));
        right.Children.Add(UbuntuTopButton(ShellIconFactory.Power("TaskbarForegroundBrush", 18), "shell.launcher.power", vm.ShutdownCommand));
        layout.Name = "UbuntuTopBar";
        SystemRegion = layout;
        LauncherInteraction.AttachButtonNavigation(layout);
        layout.SizeChanged += (_, e) => date.IsVisible = e.NewSize.Width >= 520;
        Grid.SetColumn(right, 2);
        layout.Children.Add(right);
        bar.Child = layout;
        return bar;
    }

    private const double DockRowHeight = 48;

    private Control UbuntuDock(DesktopShellViewModel vm)
    {
        var dock = new Border
        {
            Width = 60,
            BorderThickness = new Thickness(0, 0, 1, 0),
        };
        ThemeResources.Bind(dock, Border.BackgroundProperty, "TaskbarBackgroundBrush");
        ThemeResources.Bind(dock, Border.BorderBrushProperty, "BorderSubtleBrush");
        var actions = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var shortcuts = new StackPanel();
        var defaults = AddDockShortcuts(shortcuts, vm, UbuntuDockButton, "common.settings");

        var running = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
            ItemTemplate = new FuncDataTemplate<TaskbarGroupViewModel>((group, _) => UbuntuRunningApp(vm, group)),
        };
        running.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.TaskbarGroups)));
        shortcuts.Children.Add(running);
        var dockScroller = new ScrollViewer
        {
            Content = shortcuts,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowAutoHide = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        dockScroller.Background = Brushes.Transparent;
        dockScroller.ScrollChanged += (_, _) =>
        {
            // Clip only the app stack, leaving the scrollbar and its thumb fully interactive.
            var top = dockScroller.Offset.Y;
            var bottom = top + dockScroller.Viewport.Height;
            var start = Math.Ceiling((top - 0.5) / DockRowHeight) * DockRowHeight;
            var end = Math.Floor((bottom + 0.5) / DockRowHeight) * DockRowHeight;
            shortcuts.Clip = end > start && (start > top + 0.5 || end < bottom - 0.5)
                ? new RectangleGeometry(new Rect(0, start, shortcuts.Bounds.Width, end - start))
                : null;
        };
        dockScroller.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || e.Delta.X != 0 || e.Delta.Y == 0) return;
            var limit = dockScroller.Extent.Height - dockScroller.Viewport.Height;
            if (limit <= 0) return;
            var offset = Math.Clamp(dockScroller.Offset.Y - e.Delta.Y * DockRowHeight, 0, limit);
            if (offset == dockScroller.Offset.Y) return;
            dockScroller.Offset = new Vector(0, offset);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        LauncherInteraction.AttachTaskbarNavigation(running, dockScroller, vertical: true);
        // Keep complete rows at the ends of the strip. The launcher stays outside the scroll area.
        var viewport = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Button PageButton(bool forward)
        {
            var button = new Button
            {
                Name = forward ? "NextTaskbarPage" : "PreviousTaskbarPage",
                Content = ShellIconFactory.Line(forward ? "M5,9 L12,16 19,9" : "M5,15 L12,8 19,15", 16, "TaskbarForegroundBrush"),
                Focusable = false, IsVisible = false, Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            BindActionLabel(button, forward ? "shell.launcher.next_apps" : "shell.launcher.previous_apps");
            button.Click += (_, _) =>
            {
                var page = dockScroller.Viewport.Height;
                var top = dockScroller.Offset.Y;
                var row = forward ? Math.Floor((top + page + 0.5) / DockRowHeight)
                                  : Math.Ceiling((top - page - 0.5) / DockRowHeight);
                dockScroller.Offset = new Vector(0, row * DockRowHeight);
            };
            Grid.SetRow(button, forward ? 2 : 0);
            viewport.Children.Add(button);
            return button;
        }
        var previous = PageButton(false);
        var next = PageButton(true);
        Grid.SetRow(dockScroller, 1);
        viewport.Children.Add(dockScroller);
        void UpdatePages()
        {
            // Measure against the whole rail so the buttons never cause their own overflow.
            var height = viewport.Bounds.Height;
            var paging = height >= 2 * DockRowHeight && dockScroller.Extent.Height > height + 0.5;
            previous.IsVisible = next.IsVisible = paging;
            previous.IsEnabled = dockScroller.Offset.Y > 0.5;
            next.IsEnabled = dockScroller.Offset.Y + dockScroller.Viewport.Height < dockScroller.Extent.Height - 0.5;
            var rows = Math.Floor(height / DockRowHeight) - (paging ? 1 : 0);
            dockScroller.Height = rows < 1 ? height : rows * DockRowHeight;
            previous.Height = next.Height = paging ? Math.Min(36, (height - dockScroller.Height) / 2) : 0;
            dockScroller.VerticalScrollBarVisibility = paging ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        }
        viewport.SizeChanged += (_, _) => UpdatePages();
        dockScroller.ScrollChanged += (_, _) => UpdatePages();
        actions.Children.Add(viewport);

        var applications = UbuntuDockButton("launchpad", "shell.launcher.show_applications", vm.ToggleStartCommand);
        Grid.SetRow(applications, 1);
        AttachDockGroups(running, applications, vm, defaults);
        actions.Children.Add(applications);
        // Arrow keys cross sections. Home and End stay local to the running application list.
        LauncherInteraction.AttachButtonNavigation(actions, vertical: true, arrowsOnly: true);
        dock.Child = actions;
        return dock;
    }

    private static Button UbuntuRunningApp(DesktopShellViewModel vm, TaskbarGroupViewModel group)
    {
        var icon = UbuntuAppIcon(group, 32);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var content = new Grid();
        content.Children.Add(icon);
        content.Children.Add(TaskbarActivityMark(group, vertical: true));
        var button = new Button
        {
            Content = content,
            Command = vm.ToggleTaskbarGroupCommand,
            CommandParameter = group,
            MaxWidth = 48,
            Height = DockRowHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(1),
        };
        AttachTaskbarMenu(button, vm, group, vertical: true);
        Avalonia.Automation.AutomationProperties.SetName(button, group.DisplayName);
        return button;
    }

    /// <summary>Creates a fixed Ubuntu Dock shortcut using the packaged raster application icon.</summary>
    private Button UbuntuDockButton(string iconName, string labelKey, System.Windows.Input.ICommand command)
    {
        var image = LoadDockIcon(iconName);
        var button = new Button
        {
            Content = new Image
            {
                Source = image,
                Width = 34,
                Height = 34,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Command = command,
            MaxWidth = 48,
            Height = DockRowHeight,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(1),
        };
        BindActionLabel(button, labelKey);
        return button;
    }

    private static Button UbuntuTopButton(Control glyph, string labelKey, System.Windows.Input.ICommand command)
    {
        var button = new Button
        {
            Content = glyph,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Command = command,
            Width = 34,
            Height = 30,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(1),
        };
        BindActionLabel(button, labelKey);
        return button;
    }

    private static Control UbuntuAppIcon(AppEntryViewModel app, double size)
    {
        if (app.IconImage is { } image)
            return new Image { Source = image, Width = size, Height = size };
        var text = new TextBlock { Text = app.IconGlyph ?? "◼", FontSize = size - 5 };
        ThemeResources.Bind(text, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return text;
    }

    private static Control UbuntuAppIcon(TaskbarGroupViewModel group, double size) => GroupArtwork(group, size);
}
