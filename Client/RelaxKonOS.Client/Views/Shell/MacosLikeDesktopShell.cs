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
        layout.Compose(MacosMenuBar(vm), desktop, MacosDock(vm), MacosLaunchpad(vm));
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

    private Control MacosMenuBar(DesktopShellViewModel vm)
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
        menus.Children.Add(MacosMenuButton("●", LocalizedText.Get("shell.launcher.launchpad", "Launchpad"), vm.ToggleStartCommand, bold: true));
        menus.Children.Add(MacosMenuButton("RelaxKonOS", LocalizedText.Get("shell.launcher.system_settings", "System Settings"), vm.OpenSettingsCommand, bold: true));
        menus.Children.Add(MacosMenuButton(LocalizedText.Get("common.file", "File"), LocalizedText.Get("shell.launcher.open_files", "Open Files"), vm.OpenFileExplorerCommand));
        menus.Children.Add(MacosMenuButton(LocalizedText.Get("common.view", "View"), LocalizedText.Get("shell.launcher.show_desktop", "Show desktop"), vm.ShowDesktopCommand));
        menus.Children.Add(MacosWindowMenuButton(vm));
        menus.Children.Add(MacosMenuButton(LocalizedText.Get("shell.macos.menu.help", "Help"), LocalizedText.Get("shell.macos.menu.help", "Help"), vm.OpenHelpCenterCommand));
        layout.Children.Add(menus);

        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        status.Children.Add(MacosStatusButton("⌂", LocalizedText.Get("shell.launcher.show_desktop", "Show desktop"), vm.ShowDesktopCommand));
        status.Children.Add(MacosStatusButton("⌕", LocalizedText.Get("shell.launcher.open_launchpad", "Open Launchpad"), vm.ToggleStartCommand));
        status.Children.Add(MacosStatusButton("⚙", LocalizedText.Get("shell.launcher.system_settings", "System Settings"), vm.OpenSettingsCommand));
        var clock = new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
        ThemeResources.Bind(clock, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        clock.Bind(TextBlock.TextProperty, new Binding(nameof(vm.Clock)));
        var date = new TextBlock { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        ThemeResources.Bind(date, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        date.Bind(TextBlock.TextProperty, new Binding(nameof(vm.DateText)));
        status.Children.Add(clock);
        status.Children.Add(date);
        status.Children.Add(MacosPowerButton(vm.ShutdownCommand));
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
        apps.Children.Add(MacosDockButton("explorer", LocalizedText.Get("shell.launcher.files", "Files"), vm.OpenFileExplorerCommand));
        apps.Children.Add(MacosDockButton("terminal", LocalizedText.Get("shell.launcher.terminal", "Terminal"), vm.OpenTerminalCommand));
        apps.Children.Add(MacosDockButton("taskmanager", LocalizedText.Get("shell.launcher.task_manager", "Task Manager"), vm.OpenTaskManagerCommand));
        apps.Children.Add(MacosDockButton("settings", LocalizedText.Get("shell.launcher.system_settings", "System Settings"), vm.OpenSettingsCommand));
        var dockDivider1 = new Border { Width = 1, Height = 36, Margin = new Thickness(5, 5) };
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
        apps.Children.Add(MacosDockButton("launchpad", LocalizedText.Get("shell.launcher.launchpad", "Launchpad"), vm.ToggleStartCommand));
        dock.Child = new ScrollViewer
        {
            Content = apps,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        return dock;
    }

    private static Control MacosLaunchpad(DesktopShellViewModel vm)
    {
        var overlay = new Border
        {
            IsVisible = false,
        };
        ThemeResources.Bind(overlay, Border.BackgroundProperty, "OverlayScrimBrush");
        overlay.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.IsStartOpen)));
        overlay.PointerPressed += (_, _) => vm.CloseStartCommand.Execute(null);
        overlay.KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Escape"), Command = vm.CloseStartCommand });
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 26, Margin = new Thickness(80, 58, 80, 78) };
        var search = new TextBox
        {
            MaxWidth = 430,
            Height = 38,
            PlaceholderText = LocalizedText.Get("shell.launcher.search_applications", "Search applications"),
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ThemeResources.Bind(search, TextBox.CornerRadiusProperty, "OverlayCornerRadius");
        search.Bind(TextBox.TextProperty, new Binding(nameof(vm.StartSearchQuery)) { Mode = BindingMode.TwoWay });
        ConfigureLauncherSearch(search, overlay, vm);
        search.PointerPressed += (_, eventArgs) => eventArgs.Handled = true;
        layout.Children.Add(search);
        var apps = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<AppEntryViewModel>((app, _) => MacosAppTile(vm, app)),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        apps.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.StartSearchResults)));
        var scroller = LauncherResults(apps);
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        overlay.Child = layout;
        return overlay;
    }

    private static Button MacosAppTile(DesktopShellViewModel vm, AppEntryViewModel app)
    {
        var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Width = 106, Height = 108 };
        var icon = MacosIcon(app, 58);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(icon);
        var name = new TextBlock
        {
            Text = app.DisplayName,
            FontSize = 12,
            MaxLines = app.HasAvailabilityBadge ? 1 : 2,
            MaxWidth = 100,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        name.Classes.Add("desktop-label");
        var caption = AppLabelWithAvailability(name, app, 100);
        Grid.SetRow(caption, 1);
        content.Children.Add(caption);
        var button = new Button
        {
            Content = content,
            Width = 116,
            Height = 118,
            Padding = new Thickness(4),
            Margin = new Thickness(4),
            Command = vm.LaunchCommand,
            CommandParameter = app.Id,
            ContextMenu = ApplicationPinMenu(vm, app.Id),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
        };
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
        var button = MacosInteractiveButton(content, vm.ToggleTaskbarGroupCommand, group, group.DisplayName);
        button.ContextMenu = TaskbarContextMenu(vm, group);
        return button;
    }

    /// <summary>Creates a fixed Dock shortcut with the same raster app-icon treatment as running apps.</summary>
    private Button MacosDockButton(string iconName, string tooltip, System.Windows.Input.ICommand command)
    {
        var image = LoadDockIcon(iconName);
        return MacosInteractiveButton(new Image
        {
            Source = image,
            Width = 40,
            Height = 40,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        }, command, null, tooltip);
    }

    /// <summary>Creates a static macOS Dock button.</summary>
    private static Button MacosInteractiveButton(Control content, System.Windows.Input.ICommand command, object? parameter, string tooltip)
    {
        var button = new Button
        {
            Content = content,
            Command = command,
            CommandParameter = parameter,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
        };
        button.Width = 48;
        button.Height = 48;
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    private static Button MacosMenuButton(string title, string tooltip, System.Windows.Input.ICommand command, bool bold = false)
    {
        var button = new Button
        {
            Content = title,
            Command = command,
            Height = 27,
            Padding = new Thickness(8, 0),
            FontSize = 14,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ThemeResources.Bind(button, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    /// <summary>Creates the macOS Window menu rather than treating it as a Task Manager shortcut.</summary>
    private Button MacosWindowMenuButton(DesktopShellViewModel vm)
    {
        var button = MacosMenuButton(
            LocalizedText.Get("shell.macos.menu.window", "Window"),
            LocalizedText.Get("shell.macos.menu.window", "Window"),
            vm.ToggleHostFullScreenCommand);
        button.Command = null;

        var fullScreenItem = new MenuItem { Command = vm.ToggleHostFullScreenCommand };
        var label = new TextBlock();
        label.Bind(TextBlock.TextProperty, new Binding(nameof(vm.HostFullScreenMenuText)) { Source = vm });
        fullScreenItem.Header = label;
        var overviewItem = new MenuItem { Header = LocalizedText.Get("shell.overview.title", "Window overview") };
        overviewItem.Click += (_, _) =>
        {
            vm.CloseStartCommand.Execute(null);
            Actions?.ShowWindowOverview();
        };
        var menu = new ContextMenu { ItemsSource = new object[] { overviewItem, fullScreenItem } };
        button.ContextMenu = menu;
        button.Click += (_, _) => menu.Open(button);
        return button;
    }

    private static Button MacosStatusButton(string glyph, string tooltip, System.Windows.Input.ICommand command)
    {
        var button = new Button
        {
            Content = glyph,
            Command = command,
            Width = 34,
            Height = 27,
            Padding = new Thickness(0),
            FontSize = 20,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        ThemeResources.Bind(button, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        ToolTip.SetTip(button, tooltip);
        return button;
    }

    private static Button MacosPowerButton(System.Windows.Input.ICommand command)
    {
        var button = MacosStatusButton(string.Empty, LocalizedText.Get("shell.launcher.power", "Power"), command);
        button.Content = ShellIconFactory.Power("TextPrimaryBrush", 20);
        return button;
    }

    private static Control MacosIcon(AppEntryViewModel app, double size)
    {
        if (app.IconImage is { } image)
            return new Image { Source = image, Width = size, Height = size };
        var text = new TextBlock { Text = app.IconGlyph ?? "◼", FontSize = size - 6 };
        ThemeResources.Bind(text, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return text;
    }

    private static Control MacosIcon(TaskbarGroupViewModel group, double size) => GroupArtwork(group, size);
}
