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
        layout.Compose(Desktop(vm), WindowsTaskbar(vm), WindowsLauncher(vm));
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

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,*") };
        var search = new TextBox { Margin = new Thickness(12, 12, 12, 0) };
        var rail = WindowsSystemRail(vm, search);
        Grid.SetRowSpan(rail, 2);
        layout.Children.Add(rail);
        var searchRow = LauncherSearch(search, overlay, vm, out var dismissLauncher);
        Grid.SetColumn(searchRow, 1);
        layout.Children.Add(searchRow);

        var appList = new ItemsControl
        {
            Margin = new Thickness(12, 12, 8, 12),
            ItemTemplate = new FuncDataTemplate<AppEntryViewModel>((app, _) => WindowsStartAppButton(vm, app)),
        };
        appList.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.StartSearchResults)));
        var scroller = LauncherResults(appList, search, overlay, dismissLauncher);
        Grid.SetColumn(scroller, 1);
        Grid.SetRow(scroller, 1);
        layout.Children.Add(scroller);
        panel.Child = layout;
        overlay.Children.Add(panel);
        return overlay;
    }

    private static Control WindowsSystemRail(DesktopShellViewModel vm, TextBox search)
    {
        var rail = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
        };
        ThemeResources.Bind(rail, Border.BackgroundProperty, "SurfaceSunkenBrush");
        ThemeResources.Bind(rail, Border.BorderBrushProperty, "BorderSubtleBrush");
        var actions = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,Auto,Auto") };
        var files = WindowsIconButton(ShellIconFactory.Line("M3,6 H10 L12,8 H21 V19 H3 Z M3,10 H21", 18),
            "shell.launcher.files", vm.OpenFileExplorerCommand);
        var terminal = WindowsIconButton(ShellIconFactory.Line("M2,4 H22 V20 H2 Z M6,9 L9,12 L6,15 M12,15 H17", 18),
            "shell.launcher.terminal", vm.OpenTerminalCommand);
        Grid.SetRow(files, 1);
        Grid.SetRow(terminal, 2);
        actions.Children.Add(files);
        actions.Children.Add(terminal);
        var settings = WindowsIconButton(ShellIconFactory.Line(ShellIconFactory.Settings, 20), "common.settings", vm.OpenSettingsCommand);
        Grid.SetRow(settings, 3);
        actions.Children.Add(settings);
        var shutdown = WindowsIconButton(ShellIconFactory.Power("TextPrimaryBrush", 18), "shell.launcher.power", vm.ShutdownCommand);
        Grid.SetRow(shutdown, 4);
        actions.Children.Add(shutdown);
        rail.SizeChanged += (_, e) =>
        {
            var showShortcuts = e.NewSize.Height >= 4 * settings.Height;
            if (!showShortcuts && (files.IsFocused || terminal.IsFocused))
                search.Focus(NavigationMethod.Directional);
            files.IsVisible = terminal.IsVisible = showShortcuts;
        };
        rail.Child = actions;
        return rail;
    }

    private static Button WindowsStartAppButton(DesktopShellViewModel vm, AppEntryViewModel app)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("48,*"), Height = 52 };
        var icon = LauncherArtwork(app, 32);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        row.Children.Add(icon);
        var name = new TextBlock
        {
            Text = app.DisplayName,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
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
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ConfigureLauncherApp(button, vm, app);
        return button;
    }

    private Control WindowsTaskbar(DesktopShellViewModel vm)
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
        var start = WindowsIconButton(ShellIconFactory.Line(ShellIconFactory.Apps, 21), "shell.launcher.start", vm.ToggleStartCommand);
        // The taskbar's click-to-dismiss handler must not turn an open Start list straight back
        // on when the user clicks its own launcher button.
        start.PointerPressed += (_, eventArgs) => eventArgs.Handled = true;
        startArea.Children.Add(start);

        // Task View sits next to Start, exactly where Windows 11 puts it. The button only asks the
        // host to open the overview: the shell never renders or styles the switcher itself.
        var taskView = WindowsIconButton(ShellIconFactory.Line("M3,7 H16 V20 H3 Z M8,4 H21 V16 H19", 20), "shell.launcher.task_view", null);
        // The taskbar normally dismisses Start on press. Wait for the overview result here.
        taskView.PointerPressed += (_, e) => e.Handled = true;
        taskView.Click += (_, _) => ShowOverviewOrHint(vm, taskView);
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
        LauncherInteraction.AttachTaskbarNavigation(groups, runningApps);
        runningApps.ScrollChanged += (_, _) => _previews?.OnTaskbarScrolled(runningApps);
        KeepTaskbarFocus(groups, start, vm);
        LauncherInteraction.EnableSteppedWheel(runningApps, 40);
        var pages = HorizontalTaskbar(runningApps, slotWidth: 40, minimumArrow: 20);
        Grid.SetColumn(pages, 1);
        layout.Children.Add(pages);

        var systemArea = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto") };
        var tray = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var network = WindowsIconButton(ShellIconFactory.Line("M8,3 H16 V9 H8 Z M12,9 V12 H5 V15 M12,12 H19 V15 M2,15 H8 V21 H2 Z M16,15 H22 V21 H16 Z", 18), "", vm.OpenNetworkSettingsCommand);
        network.Bind(AutomationProperties.NameProperty, new Binding(nameof(vm.ServerConnectionStatus)));
        network.Bind(ToolTip.TipProperty, new Binding(nameof(vm.ServerConnectionStatus)));
        network.Bind(Visual.OpacityProperty, new Binding(nameof(vm.IsServerConnected)) { Converter = new FuncValueConverter<bool, double>(connected => connected ? 1 : 0.45) });
        tray.Children.Add(network);
        // The server protocol currently exposes no remote audio capability.
        const string audioUnavailable = "shell.tray.audio_unavailable";
        var sound = WindowsIconButton(ShellIconFactory.Line("M3,9 L7,9 12,5 12,19 7,15 3,15 Z M16,9 L22,15 M22,9 L16,15", 16),
            audioUnavailable, null);
        sound.Opacity = 0.55;
        var audioHint = new TextBlock { Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
        audioHint.Bind(TextBlock.TextProperty, LocExtension.CreateBinding(audioUnavailable));
        var audioFlyout = new Flyout { Content = audioHint };
        LauncherInteraction.AttachFlyoutNavigation(sound, audioFlyout, audioHint, readOnly: true);
        sound.Flyout = audioFlyout;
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
        var date = new TrayDateLabel { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        ThemeResources.Bind(date, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        date.Name = "WindowsTaskbarDate";
        date.TextTrimming = TextTrimming.CharacterEllipsis;
        date.MaxWidth = 140;
        date.Bind(TrayDateLabel.FullDateTextProperty, new Binding(nameof(vm.FullDateText)));
        date.Bind(TrayDateLabel.HostZoneTextProperty, new Binding(nameof(vm.HostZoneText)));
        date.Bind(TrayDateLabel.DateTextProperty, new Binding(nameof(vm.DateText)));
        date.Bind(TrayDateLabel.CompactDateTextProperty, new Binding(nameof(vm.CompactDateText)));
        runningApps.Name = "WindowsTaskbarApps";
        layout.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width < 420 && (sound.IsKeyboardFocusWithin || sound.Flyout!.IsOpen))
            {
                sound.Flyout!.Hide();
                network.Focus(NavigationMethod.Directional);
            }
            sound.IsVisible = e.NewSize.Width >= 420;
            clock.Margin = sound.IsVisible ? new Thickness(10, 0, 8, 0) : new Thickness(2, 0);
            date.MaxWidth = Math.Clamp(e.NewSize.Width - 340, 72, 140);
        };
        clock.Children.Add(time);
        clock.Children.Add(date);
        var clockButton = ClockButton(vm, clock);
        Grid.SetColumn(clockButton, 1);
        systemArea.Children.Add(clockButton);
        var showDesktop = WindowsIconButton(ShellIconFactory.Line(ShellIconFactory.Desktop, 18),
            "shell.launcher.show_desktop", vm.ShowDesktopCommand);
        Grid.SetColumn(showDesktop, 2);
        systemArea.Children.Add(showDesktop);
        Grid.SetColumn(systemArea, 2);
        layout.Children.Add(systemArea);
        LauncherRegion = startArea;
        SystemRegion = systemArea;
        LauncherInteraction.AttachButtonNavigation(layout, arrowsOnly: true);
        bar.Child = layout;
        PlaceBarTips(bar, PlacementMode.Top);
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
            BorderThickness = new Thickness(1),
        };
        ThemeResources.Bind(button, Control.WidthProperty, "TaskbarIconSize");
        ThemeResources.Bind(button, Control.HeightProperty, "TaskbarIconSize");
        AutomationProperties.SetName(button, group.DisplayName);
        AttachTaskbarMenu(button, vm, group, supportsPreviews: true);
        // Pinned buttons can outlive their last window and become active again.
        _previews?.Register(button, group);
        return button;
    }

    private static Button WindowsIconButton(Control icon, string labelKey, System.Windows.Input.ICommand? command)
    {
        var button = new Button
        {
            Content = icon,
            Command = command,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ThemeResources.Bind(button, Control.WidthProperty, "TaskbarIconSize");
        ThemeResources.Bind(button, Control.HeightProperty, "TaskbarIconSize");
        if (labelKey.Length > 0) BindActionLabel(button, labelKey);
        return button;
    }

    private static Control AppIcon(TaskbarGroupViewModel group, double size) => GroupArtwork(group, size);
}
