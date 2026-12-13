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

public sealed class MacosLikeDesktopShell() : LauncherDesktopShellBase(BuiltInShells.Macos)
{
    protected override void BuildLayout(DesktopShellViewModel vm)
    {
        var layout = new MacosShellLayoutView();
        var desktop = Desktop(vm);
        // Launchpad replaces the desktop presentation without closing its windows or changing
        // the user's icon visibility preference. Hiding the surface also prevents click-through.
        desktop.Bind(Visual.IsVisibleProperty, new Binding("!" + nameof(vm.IsStartOpen)));
        var dock = MacosDock(vm);
        var bar = MacosMenuBar(vm, out var launcher, out var find);
        layout.Compose(bar, desktop, dock, MacosLaunchpad(vm, dock, launcher, find));
        Root.Children.Add(layout);
    }

    /// <summary>macOS-style desktop actions keep view options and background changes prominent.</summary>
    protected override ContextMenu CreateDesktopContextMenu(DesktopShellViewModel vm)
    {
        var menu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                new MenuItem { Header = LocalizedText.Get("shell.desktop.macos.view_options", "Show View Options..."), IsVisible = vm.IsWorkspaceDesktop, Command = vm.OpenDesktopDisplaySettingsCommand },
                DesktopIconsToggle(vm),
                new MenuItem { Header = LocalizedText.Get("common.paste", "Paste"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.PasteDesktopCommand, InputGesture = KeyGesture.Parse("Ctrl+V") },
                new Separator(),
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_folder", "Open desktop folder"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.OpenDesktopFolderCommand },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_explorer", "Open File Explorer"), Command = vm.OpenFileExplorerCommand },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_terminal", "Open Terminal"), Command = vm.OpenTerminalCommand },
                new Separator(),
                new MenuItem { Header = LocalizedText.Get("shell.desktop.macos.change_background", "Change Desktop Background..."), Command = vm.OpenPersonalizationCommand },
            },
        };
        menu.Classes.Add("macos-desktop-context-menu");
        return menu;
    }

    private Control MacosMenuBar(DesktopShellViewModel vm, out Button primaryLauncher, out Button searchButton)
    {
        var bar = new Border
        {
            Height = 28,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        ThemeResources.Bind(bar, Border.BackgroundProperty, "SurfaceBrush");
        ThemeResources.Bind(bar, Border.BorderBrushProperty, "BorderSubtleBrush");
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var menus = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var launcher = MacosStatusButton(ShellIconFactory.Line(ShellIconFactory.Apps, 18), "shell.launcher.launchpad", vm.ToggleStartCommand);
        primaryLauncher = launcher;
        menus.Children.Add(launcher);
        var settings = MacosMenuButton(null, "shell.launcher.system_settings", vm.OpenSettingsCommand, literal: "RelaxKonOS");
        var files = MacosMenuButton("common.file", "shell.launcher.open_files", vm.OpenFileExplorerCommand);
        var desktop = MacosMenuButton("common.view", "shell.launcher.show_desktop", vm.ShowDesktopCommand);
        var help = MacosMenuButton("shell.macos.menu.help", "shell.macos.menu.help", vm.OpenHelpCenterCommand);
        menus.Children.Add(settings);
        menus.Children.Add(files);
        menus.Children.Add(desktop);
        menus.Children.Add(MacosWindowMenuButton(vm));
        menus.Children.Add(help);
        var more = MacosMenuButton("shell.macos.menu.more", "shell.macos.menu.more", null);
        more.Name = "MacosMore";
        MenuItem ActionItem(Button source, string key)
        {
            var item = new MenuItem { Command = source.Command };
            item.Bind(MenuItem.HeaderProperty, LocExtension.CreateBinding(key));
            return item;
        }
        var menu = new ContextMenu { ItemsSource = new[]
        {
            ActionItem(files, "shell.launcher.open_files"),
            ActionItem(desktop, "shell.launcher.show_desktop"),
            ActionItem(settings, "shell.launcher.system_settings"),
            ActionItem(help, "shell.macos.menu.help"),
        } };
        var returnTarget = files;
        AttachTopMenu(more, menu, () => returnTarget.Command);
        menus.Children.Add(more);
        layout.Children.Add(menus);

        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var shortcuts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        shortcuts.Children.Add(MacosStatusButton(ShellIconFactory.Line(ShellIconFactory.Desktop, 18), "shell.launcher.show_desktop", vm.ShowDesktopCommand));
        var find = MacosStatusButton(ShellIconFactory.Line(ShellIconFactory.Search, 18), "shell.launcher.search_applications", vm.ToggleStartCommand);
        find.Name = "MacosSearch";
        searchButton = find;
        shortcuts.Children.Add(find);
        shortcuts.Children.Add(MacosStatusButton(ShellIconFactory.Line(ShellIconFactory.Settings, 18), "shell.launcher.system_settings", vm.OpenSettingsCommand));
        status.Children.Add(shortcuts);
        var clock = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        ThemeResources.Bind(clock, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        clock.Name = "TopBarTime";
        clock.Bind(TextBlock.TextProperty, new Binding(nameof(vm.Clock)));
        var date = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        ThemeResources.Bind(date, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        date.Name = "TopBarDate";
        date.MaxWidth = 140;
        date.TextTrimming = TextTrimming.CharacterEllipsis;
        date.Bind(ToolTip.TipProperty, new Binding(nameof(vm.DateText)));
        date.Bind(TextBlock.TextProperty, new Binding(nameof(vm.DateText)));
        status.Children.Add(ClockButton(vm, new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = status.Spacing, Children = { clock, date }
        }));
        status.Children.Add(MacosStatusButton(ShellIconFactory.Power("TextPrimaryBrush", 20), "shell.launcher.power", vm.ShutdownCommand));
        var collapsible = new[] { settings, files, desktop, help };
        layout.Name = "MacosTopBar";
        SystemRegion = layout;
        LauncherInteraction.AttachButtonNavigation(layout);
        layout.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 800;
            if (!wide && !more.IsVisible)
            {
                more.IsVisible = true;
                if (collapsible.FirstOrDefault(button => button.IsFocused) is { } focused)
                {
                    returnTarget = focused;
                    more.Focus(NavigationMethod.Directional);
                }
                else if (shortcuts.Children.OfType<Button>().FirstOrDefault(button => button.IsFocused) is { } shortcut)
                {
                    if (shortcut.Command == vm.ToggleStartCommand)
                        launcher.Focus(NavigationMethod.Directional);
                    else
                    {
                        returnTarget = shortcut.Command == vm.ShowDesktopCommand ? desktop : settings;
                        more.Focus(NavigationMethod.Directional);
                    }
                }
            }
            foreach (var button in collapsible) button.IsVisible = wide;
            shortcuts.IsVisible = wide;
            if (wide && more.IsVisible)
            {
                var restore = more.IsFocused || menu.IsOpen;
                if (menu.IsOpen)
                {
                    if (menu.SelectedItem is MenuItem selected &&
                        collapsible.FirstOrDefault(button => button.Command == selected.Command) is { } target)
                        returnTarget = target;
                    menu.Close();
                }
                if (restore) returnTarget.Focus(NavigationMethod.Directional);
                more.IsVisible = false;
            }
            date.IsVisible = e.NewSize.Width >= 520;
        };
        Grid.SetColumn(status, 1);
        layout.Children.Add(status);
        bar.Child = layout;
        return bar;
    }

    private Control MacosDock(DesktopShellViewModel vm)
    {
        var dock = new Border
        {
            Padding = new Thickness(6),
        };
        ThemeResources.BindSurface(dock, "SurfaceRaisedBrush", borderKey: "BorderDefaultBrush",
            borderThicknessKey: "ControlBorderThickness", cornerRadiusKey: "LauncherCornerRadius");
        ThemeResources.Bind(dock, Border.BoxShadowProperty, "ElevationShadow");
        var apps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        var defaults = AddDockShortcuts(apps, vm, MacosDockButton, "shell.launcher.system_settings");
        var dockDivider1 = new Border { Name = "DockGroupDivider", Width = 1, Height = 36, Margin = new Thickness(5, 5) };
        ThemeResources.Bind(dockDivider1, Border.BackgroundProperty, "BorderSubtleBrush");
        apps.Children.Add(dockDivider1);
        var runningApps = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 }),
            ItemTemplate = new FuncDataTemplate<TaskbarGroupViewModel>((group, _) => MacosRunningApp(vm, group)),
        };
        runningApps.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.TaskbarGroups)));
        apps.Children.Add(runningApps);
        var dockDivider2 = new Border { Width = 1, Height = 36, Margin = new Thickness(5, 5) };
        ThemeResources.Bind(dockDivider2, Border.BackgroundProperty, "BorderSubtleBrush");
        apps.Children.Add(dockDivider2);
        var strip = new ScrollViewer
        {
            Content = apps,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Height = 48,
        };
        LauncherInteraction.AttachTaskbarNavigation(runningApps, strip);
        LauncherInteraction.EnableHorizontalWheel(strip, 48);
        var launchpad = MacosDockButton("launchpad", "shell.launcher.launchpad", vm.ToggleStartCommand);
        Grid.SetColumn(launchpad, 1);
        AttachDockGroups(runningApps, launchpad, vm, defaults, dockDivider1);
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { strip, launchpad } };
        LauncherInteraction.AttachButtonNavigation(layout, arrowsOnly: true);
        dock.Child = layout;
        return dock;
    }

    private static Control MacosLaunchpad(DesktopShellViewModel vm, Control dock, Button primaryLauncher, Button find)
    {
        var overlay = new Border
        {
            IsVisible = false,
        };
        ThemeResources.Bind(overlay, Border.BackgroundProperty, "OverlayScrimBrush");
        overlay.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.IsStartOpen)));
        overlay.PointerPressed += (_, _) => vm.CloseStartCommand.Execute(null);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 26, Margin = new Thickness(80, 58, 80, 78) };
        void FitLaunchpad()
        {
            var height = overlay.Bounds.Height;
            var compact = height < 280;
            dock.IsVisible = !overlay.IsVisible || !compact;
            layout.RowSpacing = height < 380 ? 8 : 26;
            var side = height < 380 ? 16 : Math.Clamp((overlay.Bounds.Width - 380) / 2, 16, 80);
            layout.Margin = new Thickness(side, height < 380 ? 10 : 58, side, compact ? 10 : 78);
        }
        overlay.SizeChanged += (_, _) => FitLaunchpad();
        overlay.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.IsVisibleProperty) FitLaunchpad();
        };
        var search = new TextBox
        {
            MaxWidth = 430,
            Height = 38,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ThemeResources.Bind(search, TextBox.CornerRadiusProperty, "OverlayCornerRadius");
        var searchRow = LauncherSearch(search, overlay, vm, primaryLauncher, find);
        // The clear and list buttons share this column. Keep their hover and focus styles
        // above an opaque surface so neither text nor icons depend on wallpaper contrast.
        var actionSurface = new Border { Name = "LaunchpadActionSurface", IsHitTestVisible = false };
        ThemeResources.BindSurface(actionSurface, "SurfaceRaisedBrush", cornerRadiusKey: "OverlayCornerRadius");
        Grid.SetColumn(actionSurface, 1);
        searchRow.Children.Insert(0, actionSurface);
        search.PointerPressed += (_, eventArgs) => eventArgs.Handled = true;
        layout.Children.Add(searchRow);
        var apps = new ItemsControl
        {
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        apps.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.StartSearchResults)));
        var scroller = LauncherResults(apps, search, overlay, overWallpaper: true, tileWidth: 124);
        apps.ItemTemplate = new FuncDataTemplate<AppEntryViewModel>((app, _) => MacosAppTile(vm, app, scroller));
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        overlay.Child = layout;
        return overlay;
    }

    private static Button MacosAppTile(DesktopShellViewModel vm, AppEntryViewModel app, Grid results)
    {
        // Reserve two lines for the name or component status even when the artwork shrinks.
        var content = new Grid { RowDefinitions = new RowDefinitions("*,36"), MaxWidth = 106 };
        content.Children.Add(new Viewbox
        {
            Child = MacosIcon(app, 58),
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var name = new TextBlock
        {
            Text = app.DisplayName,
            FontSize = 12,
            MaxLines = 2,
            MaxWidth = 100,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        name.Classes.Add("desktop-label");
        var caption = AppLabelWithAvailability(name, app, 100);
        caption.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(caption, 1);
        content.Children.Add(caption);
        var button = new Button
        {
            Content = content,
            MaxWidth = 116,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(4, 1),
            Margin = new Thickness(4, 2),
            Command = vm.LaunchCommand,
            CommandParameter = app.Id,
            ContextMenu = ApplicationPinMenu(vm, app.Id),
        };
        button.Bind(Button.HeightProperty, new Binding(nameof(Visual.Bounds))
        {
            Source = results,
            Converter = new FuncValueConverter<Rect, double>(bounds =>
                Math.Clamp(Math.Floor(bounds.Height / 2), 76, 126) - 4),
        });
        ConfigureLauncherApp(button, app);
        button.Classes.Add("wallpaper-app");
        // Let selecting an app run its existing launch command, rather than treating the app
        // tile itself as a blank Launchpad click.
        button.PointerPressed += (_, eventArgs) => eventArgs.Handled = true;
        return button;
    }

    private static Button MacosRunningApp(DesktopShellViewModel vm, TaskbarGroupViewModel group)
    {
        var icon = MacosIcon(group, 31);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var content = new Grid { Width = 44, Height = 44 };
        content.Children.Add(icon);
        content.Children.Add(TaskbarActivityMark(group));
        var button = MacosInteractiveButton(content, vm.ToggleTaskbarGroupCommand, group);
        Avalonia.Automation.AutomationProperties.SetName(button, group.DisplayName);
        AttachTaskbarMenu(button, vm, group);
        return button;
    }

    /// <summary>Creates a fixed Dock shortcut with the same raster app-icon treatment as running apps.</summary>
    private Button MacosDockButton(string iconName, string labelKey, System.Windows.Input.ICommand command)
    {
        var image = LoadDockIcon(iconName);
        var button = MacosInteractiveButton(new Image
        {
            Source = image,
            Width = 40,
            Height = 40,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        }, command, null);
        BindActionLabel(button, labelKey);
        return button;
    }

    /// <summary>Creates a static macOS Dock button.</summary>
    private static Button MacosInteractiveButton(Control content, System.Windows.Input.ICommand command, object? parameter)
    {
        var button = new Button
        {
            Content = content,
            Command = command,
            CommandParameter = parameter,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(1),
        };
        button.Width = 48;
        button.Height = 48;
        return button;
    }

    private static Button MacosMenuButton(string? titleKey, string labelKey, System.Windows.Input.ICommand? command, string? literal = null)
    {
        var button = new Button
        {
            Command = command,
            Height = 27,
            Padding = new Thickness(8, 0),
            FontSize = 14,
            FontWeight = literal is not null ? FontWeight.SemiBold : FontWeight.Normal,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ThemeResources.Bind(button, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        if (titleKey is null) button.Content = literal;
        else button.Bind(ContentControl.ContentProperty, LocExtension.CreateBinding(titleKey));
        BindActionLabel(button, labelKey);
        return button;
    }

    private static void AttachTopMenu(Button button, ContextMenu menu,
        Func<System.Windows.Input.ICommand?>? preferred = null, Action? prepare = null)
    {
        button.ContextMenu = menu;
        menu.Placement = PlacementMode.Bottom;
        if (prepare is not null) menu.Opening += (_, _) => prepare();
        void Open(Key key)
        {
            prepare?.Invoke();
            menu.Open(button);
            var enabled = menu.Items.OfType<MenuItem>().Where(item => item.IsVisible && item.IsEffectivelyEnabled);
            var target = key switch
            {
                Key.Up => enabled.LastOrDefault(),
                Key.Down => enabled.FirstOrDefault(),
                _ => enabled.FirstOrDefault(item => item.Command == preferred?.Invoke()) ?? enabled.FirstOrDefault()
            };
            target?.Focus(NavigationMethod.Tab);
        }

        button.Click += (_, _) => Open(Key.Enter);
        button.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.KeyModifiers != KeyModifiers.None || args.Key is not (Key.Up or Key.Down)) return;
            args.Handled = true;
            Open(args.Key);
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Creates the macOS Window menu rather than treating it as a Task Manager shortcut.</summary>
    private Button MacosWindowMenuButton(DesktopShellViewModel vm)
    {
        var button = MacosMenuButton(
            "shell.macos.menu.window",
            "shell.macos.menu.window",
            vm.ToggleHostFullScreenCommand);
        button.Command = null;

        var fullScreenItem = new MenuItem { Command = vm.ToggleHostFullScreenCommand };
        var label = new TextBlock();
        label.Bind(TextBlock.TextProperty, new Binding(nameof(vm.HostFullScreenMenuText)) { Source = vm });
        fullScreenItem.Header = label;
        var overviewItem = new MenuItem();
        overviewItem.Bind(MenuItem.HeaderProperty, LocExtension.CreateBinding("shell.overview.title"));
        overviewItem.Click += (_, _) => ShowOverviewOrHint(vm, button);
        button.Name = "MacosWindowMenu";
        var menu = new ContextMenu { ItemsSource = new object[] { overviewItem, fullScreenItem } };
        void Populate()
        {
            var items = new List<Control> { overviewItem, fullScreenItem };
            var windows = vm.TaskbarGroups.SelectMany(group => group.Windows)
                .Select(window => new ShellTaskbarWindow(window.Info.Id, window.Title, window.IsActive)).ToArray();
            if (windows.Length > 0)
            {
                items.Add(new Separator());
                items.AddRange(TaskbarWindowMenu.CreateWindowItems(windows, id =>
                {
                    menu.Close();
                    var target = vm.TaskbarGroups.SelectMany(group => group.Windows)
                        .FirstOrDefault(window => window.Info.Id == id);
                    if (target is null) return;
                    vm.CloseStartCommand.Execute(null);
                    vm.ActivateTaskbarWindowCommand.Execute(target);
                }));
            }
            menu.ItemsSource = items;
        }
        AttachTopMenu(button, menu, prepare: Populate);
        return button;
    }

    private static Button MacosStatusButton(Control glyph, string labelKey, System.Windows.Input.ICommand command)
    {
        var button = new Button
        {
            Content = glyph,
            Command = command,
            Width = 34,
            Height = 27,
            Padding = new Thickness(0),
            FontSize = 20,
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ThemeResources.Bind(button, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        BindActionLabel(button, labelKey);
        return button;
    }

    private static Control MacosIcon(AppEntryViewModel app, double size)
    {
        if (app.IconImage is { } image)
            return new Image { Source = image, Width = size, Height = size };
        var text = new TextBlock { Text = app.IconGlyph ?? "◼", FontSize = size - 6 };
        text.Classes.Add("desktop-label");
        return text;
    }

    private static Control MacosIcon(TaskbarGroupViewModel group, double size) => GroupArtwork(group, size);
}
