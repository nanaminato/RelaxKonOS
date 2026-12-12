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

public sealed class WindowsLikeDesktopShell() : LauncherDesktopShellBase(BuiltInShells.Windows)
{
    private WindowsTaskbarPreview? _previews;

    protected override void BuildLayout(DesktopShellViewModel vm)
    {
        _previews = new WindowsTaskbarPreview(Root, vm);
        var layout = new WindowsShellLayoutView();
        layout.Compose(Desktop(vm), WindowsTaskbar(vm, Actions), WindowsLauncher(vm));
        Root.Children.Add(layout);
        Root.Children.Add(_previews.Host);
    }

    public override Task DeactivateAsync(CancellationToken cancellationToken)
    {
        _previews?.Dismiss();
        return base.DeactivateAsync(cancellationToken);
    }

    public override ValueTask DisposeAsync()
    {
        _previews?.Dispose();
        _previews = null;
        return base.DisposeAsync();
    }

    /// <summary>
    /// The Windows launcher intentionally uses a flat, scrollable application list.  StartApps
    /// is the compatible application catalog, so folders and desktop files never leak into it.
    /// </summary>
    private static Control WindowsLauncher(DesktopShellViewModel vm)
    {
        // The full workspace backdrop dismisses Start without forwarding the click to the
        // desktop beneath it, matching the native Start-menu interaction model.
        var overlay = new Grid { IsVisible = false };
        overlay.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.IsStartOpen)));
        var dismissArea = new Border { Background = Brushes.Transparent };
        dismissArea.PointerPressed += (_, _) => vm.CloseStartCommand.Execute(null);
        overlay.Children.Add(dismissArea);

        var panel = new Border
        {
            MaxWidth = 412,
            MaxHeight = 620,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        overlay.SizeChanged += (_, e) => panel.Width = Math.Min(412, e.NewSize.Width);
        ThemeResources.BindSurface(panel, "StartMenuBackgroundBrush", borderKey: "BorderDefaultBrush",
            borderThicknessKey: "ControlBorderThickness", cornerRadiusKey: "OverlayTopCornerRadius");
        ThemeResources.Bind(panel, Border.BoxShadowProperty, "ElevationShadow");
        // Keep clicks inside Start available to its controls; only the transparent surrounding
        // area should dismiss the list.
        panel.PointerPressed += (_, eventArgs) => eventArgs.Handled = true;

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("52,*"), RowDefinitions = new RowDefinitions("Auto,*") };
        var rail = WindowsSystemRail(vm);
        Grid.SetRowSpan(rail, 2);
        layout.Children.Add(rail);
        var search = new TextBox
        {
            Margin = new Thickness(12, 12, 12, 0),
        };
        var searchRow = LauncherSearch(search, overlay, vm);
        overlay.KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Escape"), Command = vm.CloseStartCommand });
        Grid.SetColumn(searchRow, 1);
        layout.Children.Add(searchRow);

        var appList = new ItemsControl
        {
            Margin = new Thickness(12, 12, 8, 12),
            ItemTemplate = new FuncDataTemplate<AppEntryViewModel>((app, _) => WindowsStartAppButton(vm, app)),
        };
        appList.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.StartSearchResults)));
        var scroller = LauncherResults(appList, search);
        Grid.SetColumn(scroller, 1);
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        panel.Child = layout;
        overlay.Children.Add(panel);
        return overlay;
    }

    private static Control WindowsSystemRail(DesktopShellViewModel vm)
    {
        var rail = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
        };
        ThemeResources.Bind(rail, Border.BackgroundProperty, "SurfaceSunkenBrush");
        ThemeResources.Bind(rail, Border.BorderBrushProperty, "BorderSubtleBrush");
        var actions = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto") };
        var settings = WindowsGlyphButton("⚙", "common.settings", vm.OpenSettingsCommand);
        Grid.SetRow(settings, 1);
        actions.Children.Add(settings);
        var shutdown = WindowsPowerButton(vm.ShutdownCommand);
        Grid.SetRow(shutdown, 2);
        actions.Children.Add(shutdown);
        rail.Child = actions;
        return rail;
    }

    private static Button WindowsStartAppButton(DesktopShellViewModel vm, AppEntryViewModel app)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("48,*"), Height = 52 };
        var icon = AppIcon(app, 32);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        row.Children.Add(icon);
        var name = new TextBlock
        {
            Text = app.DisplayName,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 13,
        };
        ThemeResources.Bind(name, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var caption = AppLabelWithAvailability(name, app);
        Grid.SetColumn(caption, 1);
        row.Children.Add(caption);

        var button = new Button
        {
            Content = row,
            Command = vm.LaunchCommand,
            CommandParameter = app.Id,
            Height = 52,
            Padding = new Thickness(8, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ConfigureLauncherApp(button, app);
        return button;
    }

    private Control WindowsTaskbar(DesktopShellViewModel vm, IShellActions? actions)
    {
        var bar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        ThemeResources.Bind(bar, Control.HeightProperty, "TaskbarHeight");
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("TaskbarBackgroundBrush", TranslucentShellBrushConverter.ConvertBrush));
        ThemeResources.Bind(bar, Border.BorderBrushProperty, "BorderSubtleBrush");
        ThemeResources.Bind(bar, Border.BoxShadowProperty, "WindowShadow");
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var startArea = new StackPanel { Orientation = Orientation.Horizontal };
        var start = WindowsGlyphButton("⊞", "shell.launcher.start", vm.ToggleStartCommand);
        // The taskbar's click-to-dismiss handler must not turn an open Start list straight back
        // on when the user clicks its own launcher button.
        start.PointerPressed += (_, eventArgs) => eventArgs.Handled = true;
        startArea.Children.Add(start);

        // Task View sits next to Start, exactly where Windows 11 puts it. The button only asks the
        // host to open the overview: the shell never renders or styles the switcher itself.
        var taskView = WindowsGlyphButton("⧉", "shell.launcher.task_view", null);
        taskView.Click += (_, _) =>
        {
            vm.CloseStartCommand.Execute(null);
            actions?.ShowWindowOverview();
        };
        startArea.Children.Add(taskView);

        layout.Children.Add(startArea);
        layout.PointerPressed += (_, _) => vm.CloseStartCommand.Execute(null);

        // Live application groups occupy the space between Start and the system area.
        var groups = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<TaskbarGroupViewModel>((group, _) => WindowsTaskbarButton(vm, group)),
        };
        groups.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.TaskbarGroups)));
        var runningApps = new ScrollViewer
        {
            Content = groups,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        LauncherInteraction.EnableHorizontalWheel(runningApps);
        Grid.SetColumn(runningApps, 1);
        layout.Children.Add(runningApps);

        var systemArea = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,8") };
        var tray = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var network = WindowsGlyphButton("", "", vm.OpenNetworkSettingsCommand);
        network.Content = ShellIconFactory.Line("M3,4 L21,4 21,16 3,16 Z M12,16 L12,20 M8,20 L16,20", 16);
        network.Bind(AutomationProperties.NameProperty, new Binding(nameof(vm.ServerConnectionStatus)));
        network.Bind(ToolTip.TipProperty, new Binding(nameof(vm.ServerConnectionStatus)));
        network.Bind(Visual.OpacityProperty, new Binding(nameof(vm.IsServerConnected)) { Converter = new FuncValueConverter<bool, double>(connected => connected ? 1 : 0.45) });
        tray.Children.Add(network);
        // The server protocol currently exposes no remote audio capability.
        const string audioUnavailable = "shell.tray.audio_unavailable";
        var sound = WindowsGlyphButton("", audioUnavailable, null);
        sound.Content = ShellIconFactory.Line("M3,9 L7,9 12,5 12,19 7,15 3,15 Z M16,9 L22,15 M22,9 L16,15", 16);
        sound.Opacity = 0.55;
        var audioHint = new TextBlock { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
        audioHint.Bind(TextBlock.TextProperty, LocExtension.CreateBinding(audioUnavailable));
        sound.Flyout = new Flyout { Content = audioHint };
        tray.Children.Add(sound);
        systemArea.Children.Add(tray);
        var clock = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(10, 0, 8, 0),
        };
        var time = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
        ThemeResources.Bind(time, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        time.Bind(TextBlock.TextProperty, new Binding(nameof(vm.Clock)));
        var date = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        ThemeResources.Bind(date, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        date.Bind(TextBlock.TextProperty, new Binding(nameof(vm.DateText)));
        clock.Children.Add(time);
        clock.Children.Add(date);
        Grid.SetColumn(clock, 1);
        systemArea.Children.Add(clock);
        var showDesktop = new Button
        {
            Command = vm.ShowDesktopCommand,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            Padding = new Thickness(0),
        };
        BindActionLabel(showDesktop, "shell.launcher.show_desktop");
        Grid.SetColumn(showDesktop, 2);
        systemArea.Children.Add(showDesktop);
        Grid.SetColumn(systemArea, 2);
        layout.Children.Add(systemArea);
        bar.Child = layout;
        return bar;
    }

    private Button WindowsTaskbarButton(DesktopShellViewModel vm, TaskbarGroupViewModel group)
    {
        var content = new Grid { RowDefinitions = new RowDefinitions("*,3") };
        var icon = AppIcon(group, 23);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(icon);
        var activeIndicator = TaskbarActivityMark(group);
        Grid.SetRow(activeIndicator, 1);
        content.Children.Add(activeIndicator);
        var button = new Button
        {
            Content = content,
            Command = vm.ToggleTaskbarGroupCommand,
            CommandParameter = group,
            Padding = new Thickness(2),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
        };
        ThemeResources.Bind(button, Control.WidthProperty, "TaskbarIconSize");
        ThemeResources.Bind(button, Control.HeightProperty, "TaskbarIconSize");
        AutomationProperties.SetName(button, group.DisplayName);
        button.ContextMenu = TaskbarContextMenu(vm, group);
        if (group.WindowCount > 0) _previews?.Register(button, group);
        return button;
    }

    private static Button WindowsGlyphButton(string glyph, string labelKey, System.Windows.Input.ICommand? command)
    {
        var glyphText = new TextBlock
        {
            Text = glyph,
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ThemeResources.Bind(glyphText, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var button = new Button
        {
            Content = glyphText,
            Command = command,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
        };
        ThemeResources.Bind(button, Control.WidthProperty, "TaskbarIconSize");
        ThemeResources.Bind(button, Control.HeightProperty, "TaskbarIconSize");
        if (labelKey.Length > 0) BindActionLabel(button, labelKey);
        return button;
    }

    private static Button WindowsPowerButton(System.Windows.Input.ICommand command)
    {
        // A stroked SVG-style power path avoids font fallback rendering the U+23FB glyph as a box.
        var button = new Button
        {
            Content = ShellIconFactory.Power("TextPrimaryBrush", 16),
            Command = command,
            Width = 48,
            Height = 46,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ThemeResources.Bind(button, Control.WidthProperty, "TaskbarIconSize");
        ThemeResources.Bind(button, Control.HeightProperty, "TaskbarIconSize");
        BindActionLabel(button, "shell.launcher.power");
        return button;
    }

    private static Control AppIcon(AppEntryViewModel app, double size)
    {
        if (app.IconImage is { } image)
            return new Image { Source = image, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = app.IconGlyph ?? "◼", FontSize = size - 4, VerticalAlignment = VerticalAlignment.Center };
        ThemeResources.Bind(text, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return text;
    }

    private static Control AppIcon(TaskbarGroupViewModel group, double size) => GroupArtwork(group, size);
}
