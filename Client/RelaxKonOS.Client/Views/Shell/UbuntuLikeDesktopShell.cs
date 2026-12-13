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
        layout.Compose(UbuntuTopBar(vm), UbuntuDock(vm), Desktop(vm), UbuntuLauncher(vm));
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
    private static Control UbuntuLauncher(DesktopShellViewModel vm)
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
            layout.Margin = compact ? new Thickness(16, 10) : new Thickness(72, 28, 72, 48);
            layout.RowSpacing = compact ? 8 : 26;
        };
        var search = new TextBox
        {
            MaxWidth = 480,
            Height = 42,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var searchRow = LauncherSearch(search, panel, vm);
        layout.Children.Add(searchRow);
        var apps = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<AppEntryViewModel>((app, _) => UbuntuAppTile(vm, app)),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        apps.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.StartSearchResults)));
        var scroller = LauncherResults(apps, search, panel);
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        panel.Child = layout;
        return panel;
    }

    private Control UbuntuTopBar(DesktopShellViewModel vm)
    {
        var bar = new Border
        {
            Height = 32,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        ThemeResources.Bind(bar, Border.BackgroundProperty, "TaskbarBackgroundBrush");
        ThemeResources.Bind(bar, Border.BorderBrushProperty, "BorderSubtleBrush");
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*") };
        var activities = new Button
        {

            Height = 30, Padding = new Thickness(14, 0),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
        };
        ThemeResources.Bind(activities, Button.ForegroundProperty, "TaskbarForegroundBrush");
        activities.Bind(ContentControl.ContentProperty, LocExtension.CreateBinding("shell.launcher.activities"));
        BindActionLabel(activities, "shell.overview.title");
        activities.Click += (_, _) =>
        {
            if (Actions?.ShowWindowOverview() == true)
                vm.CloseStartCommand.Execute(null);
            else
                vm.ToggleStartCommand.Execute(null);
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
        Grid.SetColumn(clock, 1);
        layout.Children.Add(clock);

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 3, Margin = new Thickness(0, 0, 9, 0) };
        right.Children.Add(UbuntuTopButton(ShellIconFactory.Line(ShellIconFactory.Desktop, 18, "TaskbarForegroundBrush"), "shell.launcher.show_desktop", vm.ShowDesktopCommand));
        right.Children.Add(UbuntuTopButton(ShellIconFactory.Line(ShellIconFactory.Settings, 18, "TaskbarForegroundBrush"), "common.settings", vm.OpenSettingsCommand));
        right.Children.Add(UbuntuTopButton(ShellIconFactory.Power("TaskbarForegroundBrush", 18), "shell.launcher.power", vm.ShutdownCommand));
        layout.Name = "UbuntuTopBar";
        LauncherInteraction.AttachButtonNavigation(layout);
        layout.SizeChanged += (_, e) => date.IsVisible = e.NewSize.Width >= 520;
        Grid.SetColumn(right, 2);
        layout.Children.Add(right);
        bar.Child = layout;
        return bar;
    }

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
        shortcuts.Children.Add(UbuntuDockButton("explorer", "shell.launcher.files", vm.OpenFileExplorerCommand));
        shortcuts.Children.Add(UbuntuDockButton("terminal", "shell.launcher.terminal", vm.OpenTerminalCommand));
        if (vm.IsWorkspaceDesktop)
            shortcuts.Children.Add(UbuntuDockButton("taskmanager", "shell.launcher.task_manager", vm.OpenTaskManagerCommand));
        shortcuts.Children.Add(UbuntuDockButton("settings", "common.settings", vm.OpenSettingsCommand));

        var running = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Spacing = 4 }),
            ItemTemplate = new FuncDataTemplate<TaskbarGroupViewModel>((group, _) => UbuntuRunningApp(vm, group)),
            Margin = new Thickness(0, 8),
        };
        running.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.TaskbarGroups)));
        shortcuts.Children.Add(running);
        var dockScroller = new ScrollViewer
        {
            Content = shortcuts,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        LauncherInteraction.AttachTaskbarNavigation(running, dockScroller, vertical: true);
        actions.Children.Add(dockScroller);

        var applications = UbuntuDockButton("launchpad", "shell.launcher.show_applications", vm.ToggleStartCommand);
        Grid.SetRow(applications, 1);
        KeepTaskbarFocus(running, applications, vm);
        actions.Children.Add(applications);
        // Arrow keys cross sections. Home and End stay local to the running application list.
        LauncherInteraction.AttachButtonNavigation(actions, vertical: true, arrowsOnly: true);
        dock.Child = actions;
        return dock;
    }

    private static Button UbuntuAppTile(DesktopShellViewModel vm, AppEntryViewModel app)
    {
        var content = new Grid { RowDefinitions = new RowDefinitions("72,*"), Width = 118, Height = 108 };
        var icon = UbuntuAppIcon(app, 56);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(icon);
        var name = new TextBlock
        {
            Text = app.DisplayName,
            FontSize = 12,
            MaxLines = app.HasAvailabilityBadge ? 1 : 2,
            MaxWidth = 110,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ThemeResources.Bind(name, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var caption = AppLabelWithAvailability(name, app, 110);
        caption.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(caption, 1);
        content.Children.Add(caption);
        var button = new Button
        {
            Content = content,
            Width = 128,
            Height = 120,
            Padding = new Thickness(4),
            Margin = new Thickness(4),
            Command = vm.LaunchCommand,
            CommandParameter = app.Id,
            ContextMenu = ApplicationPinMenu(vm, app.Id),
        };
        ConfigureLauncherApp(button, app);
        return button;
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
            Width = 48,
            Height = 48,
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
        };
        AttachTaskbarMenu(button, vm, group, vertical: true);
        ToolTip.SetTip(button, group.DisplayName);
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
            HorizontalAlignment = HorizontalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
        };
        button.Width = 48;
        button.Height = 48;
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
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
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
