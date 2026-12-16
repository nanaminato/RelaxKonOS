using Avalonia.Reactive;
using Avalonia.Styling;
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

/// <summary>
/// Shared launcher primitives. Each concrete shell builds its own root layout; this type never
/// wraps or instantiates the retired DesktopShellView style-only presentation.
/// </summary>
public abstract class LauncherDesktopShellBase : IDesktopShell
{
    protected readonly Grid Root = new();

    protected Button ClockButton(DesktopShellViewModel vm, Control face)
    {
        var time = new TextBlock { FontSize = 24, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var date = new TextBlock { MaxWidth = 232, TextWrapping = TextWrapping.Wrap };
        var zone = new TextBlock { MaxWidth = 232, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        zone.Bind(TextBlock.TextProperty, new Binding(nameof(vm.HostZoneText)) { Source = vm });
        zone.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.HostZoneText))
        {
            Source = vm, Converter = Avalonia.Data.Converters.StringConverters.IsNotNullOrEmpty
        });
        ThemeResources.Bind(zone, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        time.Bind(TextBlock.TextProperty, new Binding(nameof(vm.Clock)) { Source = vm });
        date.Bind(TextBlock.TextProperty, new Binding(nameof(vm.FullDateText)) { Source = vm });
        ThemeResources.Bind(time, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        ThemeResources.Bind(date, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var details = new ScrollViewer
        {
            Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel { Spacing = 4, Children = { time, date, zone } }
        };
        var panel = new StackPanel { MinWidth = 204, MaxWidth = 232, Spacing = 4, Children = { details } };
        panel.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || details.Extent.Height <= details.Viewport.Height) return;
            switch (e.Key)
            {
                case Key.Home: details.ScrollToHome(); break;
                case Key.End: details.ScrollToEnd(); break;
                case Key.PageUp: details.PageUp(); break;
                case Key.PageDown: details.PageDown(); break;
                case Key.Up: details.LineUp(); break;
                case Key.Down: details.LineDown(); break;
                default: return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        var flyout = new Flyout { Content = panel };
        if (vm.IsWorkspaceDesktop)
        {
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            label.Bind(TextBlock.TextProperty, LocExtension.CreateBinding("shell.clock.time_language"));
            var arrow = ShellIconFactory.Line("M9,5 L16,12 L9,19", 16, "TextSecondaryBrush");
            Grid.SetColumn(label, 1);
            Grid.SetColumn(arrow, 2);
            var settings = new Button
            {
                Name = "ClockTimeLanguage",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 8, 0, 0),
                Padding = new Thickness(8, 6),
                MinHeight = 40,
                Content = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8,
                    Children = { ShellIconFactory.Line(ShellIconFactory.Settings, 20), label, arrow }
                }
            };
            settings.Bind(AutomationProperties.NameProperty, label.GetObservable(TextBlock.TextProperty));
            settings.Click += (_, _) =>
            {
                if (!flyout.IsOpen || !vm.IsWorkspaceDesktop) return;
                flyout.Hide();
                _context?.Actions.OpenSettings(SettingsRoute.TimeLanguage);
            };
            panel.Children.Add(settings);
        }
        var button = new Button
        {
            Name = "HostClockButton",
            Content = face,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 27,
            BorderThickness = new Thickness(1),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = flyout
        };
        // Reserve space for the bar, flyout padding and the fixed settings action.
        void FitDetails(double height) =>
            details.MaxHeight = Math.Clamp(height - (vm.IsWorkspaceDesktop ? 152 : 96), 64, 260);

        Root.SizeChanged += (_, e) =>
        {
            if (flyout.IsOpen && e.HeightChanged) FitDetails(e.NewSize.Height);
        };
        flyout.Opening += (_, _) =>
        {
            FitDetails(Root.Bounds.Height);
            details.Offset = default;
        };
        LauncherInteraction.AttachFlyoutNavigation(button, flyout, panel, readOnly: !vm.IsWorkspaceDesktop);
        button.Bind(AutomationProperties.HelpTextProperty, new Binding(nameof(vm.HostZoneText)) { Source = vm });
        button.Bind(AutomationProperties.NameProperty, new MultiBinding
        {
            StringFormat = "{0} · {1}",
            Bindings = { new Binding(nameof(vm.Clock)), new Binding(nameof(vm.DateText)) }
        });
        return button;
    }

    // Keep keyboard and pointer tips on the workspace side of the strip, including new task groups.
    protected static void PlaceBarTips(Border bar, PlacementMode placement)
    {
        bar.Styles.Add(new Style(selector => selector.Is<Button>())
        {
            Setters = { new Setter(ToolTip.PlacementProperty, placement) }
        });
    }

    protected static void BindActionLabel(Button button, string key)
    {
        button.Bind(AutomationProperties.NameProperty, LocExtension.CreateBinding(key));
        button.Bind(ToolTip.TipProperty, LocExtension.CreateBinding(key));
    }

    protected static DockPanel HorizontalTaskbar(ScrollViewer strip, double slotWidth, double minimumArrow)
    {
        var panel = new DockPanel();
        Button CreateArrow(bool forward)
        {
            var button = new Button
            {
                Name = forward ? "NextTaskbarPage" : "PreviousTaskbarPage",
                Content = ShellIconFactory.Line(forward ? "M9,5 L16,12 9,19" : "M15,5 L8,12 15,19", 16),
                MinWidth = minimumArrow, Height = 36, Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = false, IsVisible = false,
            };
            BindActionLabel(button, forward ? "shell.launcher.next_apps" : "shell.launcher.previous_apps");
            DockPanel.SetDock(button, forward ? Dock.Right : Dock.Left);
            panel.Children.Add(button);
            return button;
        }
        var previous = CreateArrow(false);
        var next = CreateArrow(true);
        panel.Children.Add(strip);
        LauncherInteraction.AttachTaskbarPaging(panel, strip, previous, next, slotWidth);
        return panel;
    }

    protected static Grid LauncherResults(ItemsControl items, TextBox search, Control launcher, Action dismissLauncher, bool overWallpaper = false, double tileWidth = 0)
    {
        var scroller = new ScrollViewer
        {
            Content = items,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        if (tileWidth > 0)
        {
            items.ItemsPanel = new FuncTemplate<Panel?>(() =>
            {
                var panel = new WrapPanel();
                // Account for the dock and the vertical scrollbar before choosing a second column.
                panel.Bind(WrapPanel.ItemWidthProperty, new Binding(nameof(ScrollViewer.Viewport))
                {
                    Source = scroller,
                    Converter = new FuncValueConverter<Size, double>(viewport =>
                        viewport.Width >= 208 ? Math.Min(tileWidth, Math.Floor(viewport.Width / 2)) : tileWidth),
                });
                return panel;
            });
        }
        LauncherInteraction.PreserveSearchPosition(launcher, search, scroller, () => scroller);
        LauncherInteraction.Attach(search, items, scroller, "launcher-app");

        TextBlock EmptyNotice(string key)
        {
            var message = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12),
                IsHitTestVisible = false,
            };
            AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
            message.Bind(TextBlock.TextProperty, LocExtension.CreateBinding(key));
            ThemeResources.Bind(message, TextBlock.ForegroundProperty, "TextSecondaryBrush");
            return message;
        }

        var reason = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetLiveSetting(reason, AutomationLiveSetting.Polite);
        reason.Bind(TextBlock.TextProperty, LocExtension.CreateBinding("shell.launcher.filtered_apps"));
        ThemeResources.Bind(reason, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var configure = new Button { Name = "ConfigureLauncherFilter", HorizontalAlignment = HorizontalAlignment.Center };
        configure.Classes.Add("primary");
        configure.Bind(AutomationProperties.HelpTextProperty, LocExtension.CreateBinding("shell.launcher.filtered_apps"));
        LauncherInteraction.AttachFilterAction(search, configure);
        configure.Bind(ContentControl.ContentProperty, LocExtension.CreateBinding("shell.launcher.adjust_filter"));
        configure.CommandParameter = true;
        configure.Bind(Button.CommandProperty, new Binding(nameof(DesktopShellViewModel.OpenDesktopDisplaySettingsCommand)));
        // Restore the invoking button before the settings dialog captures its return target.
        configure.Click += (_, _) => dismissLauncher();
        var filtered = new ScrollViewer
        {
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 8, Children = { reason, configure } },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Control Notice(Control content, string visibility)
        {
            if (overWallpaper)
            {
                var surface = new Border
                {
                    Name = "LauncherNotice" + visibility, Child = content, MaxWidth = 430,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                };
                ThemeResources.BindSurface(surface, "SurfaceRaisedBrush", cornerRadiusKey: "OverlayCornerRadius");
                content = surface;
            }
            content.Bind(Visual.IsVisibleProperty, new Binding(visibility));
            return content;
        }
        return new Grid
        {
            Children =
            {
                scroller,
                Notice(EmptyNotice("shell.launcher.empty_catalog"), nameof(DesktopShellViewModel.IsLauncherCatalogEmpty)),
                Notice(EmptyNotice("shell.launcher.no_matching_apps"), nameof(DesktopShellViewModel.HasNoSearchMatches)),
                Notice(filtered, nameof(DesktopShellViewModel.HasFilteredMatches)),
            },
        };
    }

    protected static StackPanel TaskbarActivityMark(TaskbarGroupViewModel group, bool vertical = false)
    {
        var activity = new Grid();
        var mark = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = 3,
            Children = { activity },
            HorizontalAlignment = vertical ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            VerticalAlignment = vertical ? VerticalAlignment.Center : VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        };
        foreach (var (property, length, brush) in new[]
        {
            (nameof(group.IsRunning), 5, "TextSecondaryBrush"),
            (nameof(group.IsActive), 16, "AccentBrush"),
            (nameof(group.NeedsAttention), 11, "WarningBrush"),
        })
        {
            var segment = new Border
            {
                Width = vertical ? 3 : length,
                Height = vertical ? length : 3,
                CornerRadius = new CornerRadius(2),
            };
            segment.Name = property;
            ThemeResources.Bind(segment, Border.BackgroundProperty, brush);
            segment.Bind(Visual.IsVisibleProperty, new Binding(property) { Source = group });
            if (property == nameof(group.NeedsAttention))
            {
                segment.Bind(vertical ? Layoutable.HeightProperty : Layoutable.WidthProperty,
                    new Binding(nameof(group.IsActive))
                    {
                        Source = group,
                        Converter = new FuncValueConverter<bool, double>(active => active ? 5 : length),
                    });
                mark.Children.Add(segment);
            }
            else activity.Children.Add(segment);
        }
        var multiple = new Border
        {
            Name = "MultipleWindowMark",
            Width = vertical ? 3 : 5,
            Height = vertical ? 5 : 3,
            CornerRadius = new CornerRadius(2),
        };
        ThemeResources.Bind(multiple, Border.BackgroundProperty, "TextSecondaryBrush");
        multiple.Bind(Visual.IsVisibleProperty, new Binding(nameof(group.HasMultipleWindows)) { Source = group });
        mark.Children.Add(multiple);
        return mark;
    }

    protected static Grid LauncherSearch(TextBox search, Control launcher, DesktopShellViewModel vm, out Action dismissLauncher,
        Control? alternateOpener = null, Button? searchButton = null)
    {
        search.Bind(TextBox.TextProperty, new Binding(nameof(vm.StartSearchQuery)) { Mode = BindingMode.TwoWay });
        search.Bind(TextBox.PlaceholderTextProperty, LocExtension.CreateBinding("shell.launcher.search_applications"));
        search.Bind(AutomationProperties.NameProperty, LocExtension.CreateBinding("shell.launcher.search_applications"));
        var clear = new Button
        {
            Name = "ClearLauncherSearch",
            Content = new VectorPath
            {
                Data = Geometry.Parse("M2 2 L14 14 M2 14 L14 2"),
                StrokeThickness = 1.5,
                Width = 16,
                Height = 16,
            },
            Padding = new Thickness(0),
            Width = 32,
            Height = 30,
            Margin = new Thickness(0, 0, 3, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = default,
        };
        ThemeResources.Bind((VectorPath)clear.Content, VectorPath.StrokeProperty, "TextPrimaryBrush");
        BindActionLabel(clear, "shell.launcher.clear_search");
        clear.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.StartSearchQuery)) { Converter = StringConverters.IsNotNullOrEmpty });
        LauncherInteraction.AttachClearSearch(search, clear, () => vm.StartSearchQuery = string.Empty);
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6,
            Margin = search.Margin,
            MaxWidth = search.MaxWidth,
        };
        Button ListSwitch(string name, string key, string visibility, bool pinned)
        {
            var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            label.Bind(TextBlock.TextProperty, LocExtension.CreateBinding(key));
            var icon = ShellIconFactory.Line(pinned ? ShellIconFactory.Pin : ShellIconFactory.Apps, 18);
            var button = new Button
            {
                Name = name, Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { icon, label } },
            };
            BindActionLabel(button, key);
            row.SizeChanged += (_, e) =>
            {
                var compact = e.NewSize.Width < 340;
                label.IsVisible = !compact;
                button.Width = compact ? 38 : double.NaN;
                button.Padding = compact ? default : new Thickness(10, 4);
            };
            button.Bind(Visual.IsVisibleProperty, new Binding(visibility));
            button.Click += (_, _) =>
            {
                vm.ShowLauncherPins(pinned);
                search.Focus(NavigationMethod.Tab);
            };
            return button;
        }
        var pins = ListSwitch("ShowLauncherPins", "shell.launcher.pinned", nameof(vm.CanShowPinnedApps), true);
        var all = ListSwitch("ShowAllLauncherApps", "shell.launcher.all_apps", nameof(vm.CanShowAllApps), false);
        var glyph = ShellIconFactory.Line(ShellIconFactory.Search, 20, "TextSecondaryBrush");
        glyph.Name = "LauncherSearchGlyph";
        glyph.IsHitTestVisible = false;
        glyph.HorizontalAlignment = HorizontalAlignment.Left;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        glyph.Margin = new Thickness(8, 0, 0, 0);
        var count = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center };
        var counter = new Border
        {
            Child = count, MinWidth = 26, Height = 20, CornerRadius = new CornerRadius(6),
        };
        count.VerticalAlignment = VerticalAlignment.Center;
        ThemeResources.Bind(counter, Border.BackgroundProperty, "SelectionBackgroundBrush");
        ThemeResources.Bind(count, TextBlock.ForegroundProperty, "SelectionForegroundBrush");
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        var badge = new Viewbox
        {
            Name = "LauncherMatchCount", Child = counter, Width = 26, Height = 20,
            StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(5, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, IsVisible = false,
        };
        search.VerticalContentAlignment = VerticalAlignment.Center;
        void UpdatePadding() => search.Padding = new Thickness(34, 0, clear.IsVisible ? 38 : 8, 0);
        clear.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.IsVisibleProperty) UpdatePadding();
        };
        UpdatePadding();
        // Whitespace is editable but does not filter the catalog, so both actions can be visible.
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children = { pins, all },
        };
        Grid.SetColumn(actions, 1);
        row.Children.AddRange(new Control[] { search, glyph, badge, clear, actions });
        search.Margin = default;
        KeyboardNavigation.SetTabNavigation(launcher, KeyboardNavigationMode.Cycle);
        AppId? focusedApp = null;
        bool scrolledAway = false;
        void BeforeUpdate(bool replacingResults, bool catalogRefresh)
        {
            focusedApp = null;
            if (!vm.IsStartOpen || !launcher.IsKeyboardFocusWithin) return;
            if ((pins.IsFocused && !vm.CanShowPinnedApps) || (all.IsFocused && !vm.CanShowAllApps))
            {
                search.Focus(NavigationMethod.Directional);
                return;
            }
            if (!replacingResults || TopLevel.GetTopLevel(launcher)?.FocusManager?.GetFocusedElement()
                is not Button { DataContext: AppEntryViewModel app } tile || !tile.Classes.Contains("launcher-app")) return;
            if (catalogRefresh)
            {
                focusedApp = app.Id;
                var viewport = tile.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
                scrolledAway = viewport != null && tile.TranslatePoint(default, viewport) is { } point &&
                    (point.Y < -1 || point.Y + tile.Bounds.Height > viewport.Viewport.Height + 1);
            }
            else search.Focus(NavigationMethod.Directional);
        }
        void UpdateCount()
        {
            var matches = vm.StartSearchResults.Count;
            badge.IsVisible = matches > 0 && !string.IsNullOrWhiteSpace(vm.StartSearchQuery);
            glyph.IsVisible = !badge.IsVisible;
            count.Text = badge.IsVisible ? matches.ToString() : string.Empty;
            AutomationProperties.SetName(count, badge.IsVisible
                ? LocalizedText.Format("shell.launcher.match_count", matches) : string.Empty);
        }
        void AfterUpdate()
        {
            UpdateCount();
            if (focusedApp is not { } id) return;
            focusedApp = null;
            launcher.UpdateLayout();
            var target = launcher.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                button.Classes.Contains("launcher-app") && button.DataContext is AppEntryViewModel app && app.Id == id);
            // Keep the user's reading position when other tiles change around a retained focus.
            if (scrolledAway && target?.IsFocused == true) return;
            if (target != null && (target.IsFocused || target.Focus(NavigationMethod.Directional)))
                target.BringIntoView();
            else if (search.Focus(NavigationMethod.Directional))
                search.SelectAll();
        }
        launcher.AttachedToVisualTree += (_, _) =>
        {
            vm.LauncherContentChanging += BeforeUpdate;
            vm.LauncherContentChanged += AfterUpdate;
            UpdateCount();
        };
        launcher.DetachedFromVisualTree += (_, _) =>
        {
            vm.LauncherContentChanging -= BeforeUpdate;
            vm.LauncherContentChanged -= AfterUpdate;
        };

        Control? opener = null;
        if (searchButton != null)
        {
            searchButton.Click += (_, e) =>
            {
                if (!vm.IsStartOpen) return;
                e.Handled = true;
                opener = searchButton;
                search.Focus(NavigationMethod.Directional);
                search.SelectAll();
            };
        }
        void DismissLauncher()
        {
            var target = opener;
            vm.CloseStartCommand.Execute(null);
            bool Restore(Control? button) =>
                button is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                && TopLevel.GetTopLevel(button) is { } host && host == TopLevel.GetTopLevel(launcher)
                && button.Focus(NavigationMethod.Tab);
            if (!Restore(target)) Restore(alternateOpener);
        }

        dismissLauncher = DismissLauncher;
        LauncherInteraction.AttachSearchShortcut(launcher, search, () => vm.IsStartOpen);
        LauncherInteraction.AttachBackNavigation(launcher, () => vm.IsStartOpen, () =>
        {
            if (vm.StartSearchQuery.Length != 0) vm.StartSearchQuery = string.Empty;
            else if (vm.CanShowAllApps) vm.ShowLauncherPins(false);
            else
            {
                DismissLauncher();
                return;
            }
            search.Focus(NavigationMethod.Directional);
        });
        launcher.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Handled || !vm.IsStartOpen) return;
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            DismissLauncher();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        launcher.PropertyChanged += (_, change) =>
        {
            if (change.Property != Visual.IsVisibleProperty) return;
            opener = launcher.IsVisible
                ? TopLevel.GetTopLevel(launcher)?.FocusManager?.GetFocusedElement() as Control : null;
            if (!launcher.IsVisible) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (search.IsEffectivelyVisible) search.Focus(NavigationMethod.Tab);
            });
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || string.IsNullOrWhiteSpace(search.Text)) return;
            if (vm.HasNoSearchMatches)
            {
                search.SelectAll();
                e.Handled = true;
                return;
            }
            var result = vm.StartSearchResults.FirstOrDefault();
            if (result is null || !vm.LaunchCommand.CanExecute(result.Id)) return;
            vm.LaunchCommand.Execute(result.Id);
            e.Handled = true;
        };
        return row;
    }

    private readonly Canvas _windowHost = new() { ClipToBounds = true };
    private readonly Canvas _fullScreenHost = new() { ClipToBounds = true, IsHitTestVisible = false };
    private readonly Panel _overlayHost = new() { IsHitTestVisible = false };
    private readonly Border _backdrop = new() { Background = Brushes.Transparent };
    private Control? _desktopSurface;
    private ItemsControl? _tasks;
    private IReadOnlyCollection<Button> _dockShortcuts = [];
    private Button? _launcherButton;
    protected Control? LauncherRegion { get; set; }
    protected Control? SystemRegion { get; set; }
    private ShellPresentationContext? _context;
    private DesktopShellViewModel? _vm;
    private System.ComponentModel.PropertyChangedEventHandler? _wallpaperChanged;
    private LocalizationService? _localization;
    private EventHandler<SystemLanguageChangedEventArgs>? _languageChanged;
    private Window? _topLevel;
    private readonly List<IDisposable> _ownedIcons = [];
    private static readonly object DesktopEntryMarker = new();

    /// <summary>
    /// Desktop icon names are narrow, so a long name is shortened with a character-based trailing
    /// ellipsis. The tooltip always carries the untouched name, so nothing is silently lost.
    /// </summary>
    private static readonly TextTrimming DesktopNameTrimming = new TextTrailingTrimming("…", isWordBased: false);

    protected LauncherDesktopShellBase(ShellDescriptor descriptor)
    {
        Descriptor = descriptor;
        Root.AddHandler(InputElement.KeyDownEvent, CycleShellFocus, RoutingStrategies.Tunnel);
        Root.PropertyChanged += (_, change) =>
        {
            if (change.Property == InputElement.IsEffectivelyEnabledProperty && !Root.IsEffectivelyEnabled &&
                _vm is { IsStartOpen: true } shell)
                shell.IsStartOpen = false;
        };
    }
    public ShellDescriptor Descriptor { get; }
    public Control View => Root;

    public Task InitializeAsync(ShellPresentationContext context, CancellationToken cancellationToken)
    {
        _context = context;
        _vm = context.State.Snapshot as DesktopShellViewModel
            ?? throw new InvalidOperationException("The client did not publish a desktop workspace state.");
        Root.DataContext = _vm;
        Root.PointerPressed += OnRootPointerPressed;
        Root.DetachedFromVisualTree += OnDetachedFromVisualTree;
        Root.Background = _vm.Settings.CurrentWallpaper;
        _wallpaperChanged = (_, args) =>
        {
            if (args.PropertyName is null or nameof(ShellSettings.CurrentWallpaper))
                Root.Background = _vm?.Settings.CurrentWallpaper;
        };
        _vm.Settings.PropertyChanged += _wallpaperChanged;
        _localization = App.Services.GetRequiredService<LocalizationService>();
        _languageChanged = (_, _) =>
        {
            if (_vm is not null)
                _backdrop.ContextMenu = CreateDesktopContextMenu(_vm);
        };
        _localization.LanguageChanged += _languageChanged;
        var overlays = new MultiBinding { Converter = BoolConverters.Or };
        overlays.Bindings.Add(new Binding(nameof(DesktopShellViewModel.IsStartOpen)) { Source = _vm });
        if (this is WindowsLikeDesktopShell)
            overlays.Bindings.Add(new Binding(nameof(DesktopShellViewModel.IsTaskbarPreviewOpen)) { Source = _vm });
        _windowHost.Bind(RelaxKonOS.UI.NativeSurfaceLayer.FlyoutOpenProperty, overlays);
        BuildLayout(_vm);
        // Full-screen windows and system dialogs must cover every launcher chrome, rather than
        // merely the regular work area that deliberately avoids a taskbar or Dock.
        Grid.SetRowSpan(_fullScreenHost, Math.Max(1, Root.RowDefinitions.Count));
        Grid.SetColumnSpan(_fullScreenHost, Math.Max(1, Root.ColumnDefinitions.Count));
        Grid.SetRowSpan(_overlayHost, Math.Max(1, Root.RowDefinitions.Count));
        Grid.SetColumnSpan(_overlayHost, Math.Max(1, Root.ColumnDefinitions.Count));
        Root.Children.Add(_fullScreenHost);
        Root.Children.Add(_overlayHost);
        _windowHost.SizeChanged += (_, _) => ReportWorkArea();
        _fullScreenHost.SizeChanged += (_, _) => ReportWorkArea();
        context.Surfaces.Register(new ShellSurfaces(_windowHost, _fullScreenHost, _overlayHost, _backdrop));
        return Task.CompletedTask;
    }

    public virtual Task ActivateAsync(CancellationToken cancellationToken)
    {
        TrackTopLevelActivation();
        ReportWorkArea();
        return Task.CompletedTask;
    }

    public virtual Task DeactivateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public virtual ValueTask DisposeAsync()
    {
        if (_vm is not null && _wallpaperChanged is not null)
            _vm.Settings.PropertyChanged -= _wallpaperChanged;
        if (_localization is not null && _languageChanged is not null)
            _localization.LanguageChanged -= _languageChanged;
        Root.PointerPressed -= OnRootPointerPressed;
        Root.DetachedFromVisualTree -= OnDetachedFromVisualTree;
        if (_topLevel is not null) _topLevel.Deactivated -= OnTopLevelDeactivated;
        _topLevel = null;
        _wallpaperChanged = null;
        _languageChanged = null;
        _localization = null;
        _context = null;
        _vm = null;
        foreach (var icon in _ownedIcons) icon.Dispose();
        _ownedIcons.Clear();
        return ValueTask.CompletedTask;
    }

    protected IImage? LoadDockIcon(string iconName)
    {
        var image = AppIconImageLoader.Load($"avares://RelaxKonOS.Client/Assets/AppIcons/{iconName}.png");
        if (image is IDisposable owned) _ownedIcons.Add(owned);
        return image;
    }

    protected abstract void BuildLayout(DesktopShellViewModel vm);

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null) _topLevel.Deactivated -= OnTopLevelDeactivated;
        _topLevel = null;
    }

    /// <summary>
    /// Shell-facing host commands, available once the shell has been initialized. A shell may only
    /// ask the host to act; it can never reach the window manager or the system UI layer directly.
    /// </summary>
    protected IShellActions? Actions => _context?.Actions;

    protected void ShowOverviewOrHint(DesktopShellViewModel vm, Button anchor)
    {
        var hint = FlyoutBase.GetAttachedFlyout(anchor);
        hint?.Hide();
        if (Actions?.ShowWindowOverview() == true)
        {
            vm.CloseStartCommand.Execute(null);
            return;
        }
        if (hint is null)
        {
            var message = new TextBlock { MaxWidth = 240, TextWrapping = TextWrapping.Wrap };
            message.Bind(TextBlock.TextProperty, LocExtension.CreateBinding("shell.overview.empty"));
            var empty = new Flyout { Content = message };
            LauncherInteraction.AttachFlyoutNavigation(anchor, empty, message, readOnly: true);
            hint = empty;
            FlyoutBase.SetAttachedFlyout(anchor, hint);
        }
        hint.ShowAt(anchor);
    }

    protected Control Desktop(DesktopShellViewModel vm)
    {
        var workspace = new Grid { ClipToBounds = true };
        _backdrop.ContextMenu = CreateDesktopContextMenu(vm);
        _backdrop.Focusable = true;
        _backdrop.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(_backdrop).Properties.IsLeftButtonPressed) _backdrop.Focus();
        };
        if (vm.IsWorkspaceDesktop)
        {
            workspace.KeyBindings.Add(new KeyBinding
            {
                Command = vm.OpenDesktopDisplaySettingsCommand,
                Gesture = KeyGesture.Parse("Ctrl+Shift+D"),
            });
        }
        var icons = new ItemsControl
        {
            Margin = this is MacosLikeDesktopShell ? new Thickness(14, 14, 14, 88) : new Thickness(14),
            ItemsPanel = new FuncTemplate<Panel?>(() => new DesktopIconPanel(this is MacosLikeDesktopShell)),
            ItemTemplate = new FuncDataTemplate<object>((item, _) => Icon(vm, item)),
        };
        icons.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.DesktopItems)));
        icons.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.AreDesktopIconsVisible)));
        var desktop = new Grid { Children = { _backdrop, icons } };
        _desktopSurface = desktop;
        var viewport = new ScrollViewer
        {
            Content = desktop,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        var mirrored = this is MacosLikeDesktopShell;
        if (mirrored)
        {
            // The floating Dock overlays the bottom of the desktop. Keep the scrollbar
            // in the reserved icon margin without shrinking the wallpaper hit area.
            viewport.TemplateApplied += (_, args) =>
            {
                if (args.NameScope.Find<ScrollBar>("PART_HorizontalScrollBar") is { } bar)
                    bar.RenderTransform = new TranslateTransform(0, -76);
            };
            // The first column stays at the right edge as the number of columns changes.
            double previousLimit = 0;
            viewport.ScrollChanged += (_, _) =>
            {
                var limit = Math.Max(0, viewport.Extent.Width - viewport.Viewport.Width);
                if (limit == previousLimit) return;
                var distance = Math.Max(0, previousLimit - viewport.Offset.X);
                previousLimit = limit;
                viewport.Offset = new Vector(Math.Max(0, limit - distance), 0);
            };
        }
        LauncherInteraction.AttachDesktopIcons(icons, viewport);
        LauncherInteraction.EnableSteppedWheel(viewport, mirrored ? -DesktopIconPanel.CellWidth : DesktopIconPanel.CellWidth);
        workspace.Children.Add(viewport);
        if (this is MacosLikeDesktopShell) _windowHost.Margin = new Thickness(0, 0, 0, 88);
        InstallDesktopSelection(workspace, icons, viewport, vm);
        workspace.Children.Add(_windowHost);
        return workspace;
    }

    private static void ActivateDesktopItem(DesktopShellViewModel vm, object item)
    {
        switch (item)
        {
            case AppEntryViewModel app: app.LaunchCommand.Execute(null); break;
            case ShortcutEntryViewModel shortcut: shortcut.ActivateCommand.Execute(null); break;
            case DesktopFileEntryViewModel file: vm.OpenDesktopEntryCommand.Execute(file); break;
        }
    }

    private void CycleShellFocus(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.F6 || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) ||
            _vm is not { IsStartOpen: false, IsTaskbarPreviewOpen: false } ||
            _desktopSurface is null || _tasks is null || _launcherButton is null || SystemRegion is null) return;

        // Restrict the cycle to shell regions. Managed windows and overlays own their own keys.
        var current = _desktopSurface.IsKeyboardFocusWithin ? 0
            : (LauncherRegion ?? _launcherButton).IsKeyboardFocusWithin ? 1
            : _tasks.IsKeyboardFocusWithin || _dockShortcuts.Any(button => button.IsKeyboardFocusWithin) ? 2
            : SystemRegion.IsKeyboardFocusWithin ? 3 : -1;
        if (current < 0) return;

        static IEnumerable<Button> Buttons(Control region) => region.GetVisualDescendants().OfType<Button>()
            .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Focusable);

        var step = e.KeyModifiers == KeyModifiers.Shift ? -1 : 1;
        for (var i = 1; i < 4; i++)
        {
            Control? target = ((current + step * i + 4) % 4) switch
            {
                0 => (Control?)Buttons(_desktopSurface).Where(b => ReferenceEquals(b.Tag, DesktopEntryMarker))
                    .OrderByDescending(b => b.DataContext is { } item && DesktopShellViewModel.IsDesktopItemSelected(item))
                    .FirstOrDefault() ?? _backdrop,
                1 => _launcherButton,
                2 => Buttons(_tasks).Where(b => b.CommandParameter is TaskbarGroupViewModel)
                    .OrderByDescending(b => b.CommandParameter is TaskbarGroupViewModel { IsActive: true }).FirstOrDefault()
                    ?? _dockShortcuts.FirstOrDefault(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable),
                _ => Buttons(SystemRegion).FirstOrDefault()
            };
            if (target is null || !target.Focus(NavigationMethod.Directional)) continue;
            target.BringIntoView();
            e.Handled = true;
            return;
        }
    }

    protected static Dictionary<AppId, Button> AddDockShortcuts(Panel shortcuts, DesktopShellViewModel vm,
        Func<string, string, System.Windows.Input.ICommand, Button> createButton, string settingsLabel)
    {
        var defaults = new Dictionary<AppId, Button>();
        void AddShortcut(string id, string icon, string label, System.Windows.Input.ICommand command)
        {
            var button = createButton(icon, label, command);
            defaults.Add(new AppId(id), button);
            shortcuts.Children.Add(button);
        }
        AddShortcut(vm.IsSshDesktop ? "relaxkonos.ssh-files" : "relaxkonos.explorer",
            "explorer", "shell.launcher.files", vm.OpenFileExplorerCommand);
        AddShortcut("relaxkonos.terminal", "terminal", "shell.launcher.terminal", vm.OpenTerminalCommand);
        if (vm.IsWorkspaceDesktop)
            AddShortcut("relaxkonos.taskmanager", "taskmanager", "shell.launcher.task_manager", vm.OpenTaskManagerCommand);
        AddShortcut("relaxkonos.settings", "settings", settingsLabel, vm.OpenSettingsCommand);
        return defaults;
    }

    protected void AttachDockGroups(ItemsControl running, Button applications, DesktopShellViewModel vm,
        Dictionary<AppId, Button> defaults, Border? divider = null)
    {
        _dockShortcuts = defaults.Values;
        // A pinned or running group owns the Dock entry, including its window menu and status mark.
        void SyncShortcuts(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs? args)
        {
            foreach (var (id, button) in defaults)
            {
                var visible = !vm.TaskbarGroups.Any(group => group.AppId == id);
                if (button.IsVisible == visible) continue;
                var transfer = !visible && button.IsFocused;
                button.IsVisible = visible;
                if (!transfer) continue;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!running.IsAttachedToVisualTree() ||
                        TopLevel.GetTopLevel(running)?.FocusManager?.GetFocusedElement() is not null) return;
                    var target = button.IsVisible ? button : running.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(item => item.CommandParameter is TaskbarGroupViewModel group && group.AppId == id);
                    if (target?.Focus(NavigationMethod.Directional) == true) target.BringIntoView();
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
            if (divider is not null)
                divider.IsVisible = vm.TaskbarGroups.Count > 0 && defaults.Values.Any(button => button.IsVisible);
        }
        running.AttachedToVisualTree += (_, _) =>
        {
            vm.TaskbarGroups.CollectionChanged += SyncShortcuts;
            SyncShortcuts(null, null);
        };
        running.DetachedFromVisualTree += (_, _) => vm.TaskbarGroups.CollectionChanged -= SyncShortcuts;
        KeepTaskbarFocus(running, applications, vm, group =>
            defaults.TryGetValue(group.AppId, out var shortcut) && shortcut.IsEffectivelyVisible ? shortcut : null);
    }

    protected void KeepTaskbarFocus(ItemsControl tasks, Button launcher, DesktopShellViewModel vm,
        Func<TaskbarGroupViewModel, Button?>? fallbackShortcut = null)
    {
        _tasks = tasks;
        _launcherButton = launcher;
        var groups = (System.ComponentModel.INotifyPropertyChanged)vm.TaskbarGroups;
        void RevealActive() => LauncherInteraction.RevealActiveTask(tasks,
            button => button.CommandParameter is TaskbarGroupViewModel { IsActive: true });
        tasks.AttachedToVisualTree += (_, _) =>
        {
            groups.PropertyChanged += BeforeLayout;
            vm.ActiveTaskChanged += RevealActive;
            RevealActive();
        };
        tasks.DetachedFromVisualTree += (_, _) =>
        {
            groups.PropertyChanged -= BeforeLayout;
            vm.ActiveTaskChanged -= RevealActive;
        };

        void BeforeLayout(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // ObservableCollection raises Item[] before the ItemsControl receives CollectionChanged.
            if (e.PropertyName != "Item[]" || !tasks.IsKeyboardFocusWithin ||
                TopLevel.GetTopLevel(tasks) is not { } host ||
                host.FocusManager?.GetFocusedElement() is not Button { CommandParameter: TaskbarGroupViewModel group } current) return;
            var index = Array.IndexOf(Buttons(), current);
            if (index < 0) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!tasks.IsAttachedToVisualTree() || !tasks.IsEffectivelyVisible ||
                    host.FocusManager?.GetFocusedElement() is not null) return;
                var buttons = Buttons();
                var target = buttons.FirstOrDefault(button => ReferenceEquals(button.CommandParameter, group))
                    ?? fallbackShortcut?.Invoke(group)
                    ?? (buttons.Length == 0 ? launcher : buttons[Math.Min(index, buttons.Length - 1)]);
                if (target.Focus(NavigationMethod.Directional)) target.BringIntoView();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        Button[] Buttons() => tasks.GetVisualDescendants().OfType<Button>()
            .Where(button => button.CommandParameter is TaskbarGroupViewModel).ToArray();
    }

    private static void ShowSelectedProperties(DesktopShellViewModel vm)
    {
        var selection = vm.DesktopItems.Where(DesktopShellViewModel.IsDesktopItemSelected).Take(2).ToArray();
        if (selection is [var item]) ShowDesktopProperties(vm, item);
    }

    private static void ShowDesktopProperties(DesktopShellViewModel vm, object item)
    {
        if (item is DesktopFileEntryViewModel file)
            vm.ShowDesktopEntryPropertiesCommand.Execute(file);
        else if (item is AppEntryViewModel app)
            vm.ShowDesktopAppDetailsCommand.Execute(app);
    }

    private void InstallDesktopSelection(Grid workspace, ItemsControl icons, ScrollViewer viewport, DesktopShellViewModel vm)
    {
        // A non-interactive overlay above icons, below managed windows; coordinates remain local
        // to the desktop work area in every shell and at every display scale.
        var overlay = new Canvas { IsHitTestVisible = false };
        var rectangle = new Border { IsVisible = false, BorderThickness = new Thickness(1) };
        ThemeResources.Bind(rectangle, Border.BackgroundProperty, "DesktopIconSelectedBrush");
        ThemeResources.Bind(rectangle, Border.BorderBrushProperty, "AccentBrush");
        overlay.Children.Add(rectangle);
        workspace.Children.Add(overlay);
        DesktopIconMenu.AttachWallpaperShortcuts(_backdrop, icons,
            button => button.DataContext is { } data && DesktopShellViewModel.IsDesktopItemSelected(data),
            () => ShowSelectedProperties(vm));
        object[] initial = [];
        var marquee = new DesktopMarquee(workspace, viewport, rectangle, bounds =>
        {
            var hits = icons.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && ReferenceEquals(button.Tag, DesktopEntryMarker))
                .Where(button => button.TranslatePoint(default, workspace) is { } point &&
                    bounds.Intersects(new Rect(point, button.Bounds.Size)))
                .Select(button => button.DataContext).OfType<object>();
            vm.SetDesktopSelection(initial.Union(hits));
        });
        workspace.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(workspace).Properties.IsLeftButtonPressed) return;
            // Only empty desktop starts a marquee. Windows, menus, and icon presses retain their input.
            if (!ReferenceEquals(e.Source, _backdrop) && !ReferenceEquals(e.Source, icons) &&
                e.Source is not DesktopIconPanel) return;
            icons.GetVisualDescendants().OfType<DesktopIconPanel>().FirstOrDefault()?.SelectionRange.Reset();
            initial = vm.DesktopItems.Where(DesktopShellViewModel.IsDesktopItemSelected).ToArray();
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) == 0)
            {
                initial = [];
                vm.ClearDesktopSelectionCommand.Execute(null);
            }
            _backdrop.Focus();
            marquee.Begin(e);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        workspace.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Source is Visual source && (ReferenceEquals(source, _windowHost) || source.GetVisualAncestors().Contains(_windowHost))) return;
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                marquee.Finish();
                vm.ClearDesktopSelectionCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.C or Key.X)
            {
                var file = vm.DesktopFiles.FirstOrDefault(item => item.IsDesktopSelected);
                if (file is not null)
                    (e.Key == Key.C ? vm.CopyDesktopEntryCommand : vm.CutDesktopEntryCommand).Execute(file);
                e.Handled = true;
            }
            else switch (e.Key)
            {
                case Key.V when vm.IsWorkspaceDesktop && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta:
                {
                    var selection = vm.DesktopItems.Where(DesktopShellViewModel.IsDesktopItemSelected).Take(2).ToArray();
                    vm.PasteDesktopCommand.Execute(selection is [DesktopFileEntryViewModel { IsDirectory: true } folder] ? folder : null);
                    e.Handled = true;
                    break;
                }
                case Key.N when vm.IsWorkspaceDesktop && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift):
                    if (vm.CreateDesktopFolderCommand.CanExecute(null)) vm.CreateDesktopFolderCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.F5 when e.KeyModifiers == KeyModifiers.None:
                    vm.RefreshDesktopCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Delete when e.KeyModifiers == KeyModifiers.None:
                    vm.DeleteDesktopItemsCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.F2 when e.KeyModifiers == KeyModifiers.None:
                {
                    var selected = vm.DesktopItems.Where(DesktopShellViewModel.IsDesktopItemSelected).ToArray();
                    if (selected.Length == 1 && selected[0] is DesktopFileEntryViewModel file)
                        vm.RenameDesktopEntryCommand.Execute(file);
                    e.Handled = true;
                    break;
                }
                case Key.A when e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta:
                {
                    if (vm.AreDesktopIconsVisible) vm.SetDesktopSelection(vm.DesktopItems);
                    e.Handled = true;
                    break;
                }
            }
        };
    }

    /// <summary>
    /// Default desktop context menu, shared by shells that do not provide a platform-specific
    /// interaction model. Built-in shells may override this while retaining the same commands.
    /// </summary>
    protected virtual ContextMenu CreateDesktopContextMenu(DesktopShellViewModel vm)
    {
        var view = new MenuItem { Header = LocalizedText.Get("common.view", "View") };
        view.ItemsSource = new object[] { DesktopIconsToggle(vm) };

        return new ContextMenu
        {
            ItemsSource = new object[]
            {
                view,
                new MenuItem { Header = LocalizedText.Get("common.refresh", "Refresh"), Command = vm.RefreshDesktopCommand, InputGesture = new KeyGesture(Key.F5) },
                new MenuItem { Header = LocalizedText.Get("explorer.new_folder"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.CreateDesktopFolderCommand, InputGesture = KeyGesture.Parse("Ctrl+Shift+N") },
                new MenuItem { Header = LocalizedText.Get("common.paste", "Paste"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.PasteDesktopCommand, InputGesture = KeyGesture.Parse("Ctrl+V") },
                new Separator(),
                new MenuItem
                {
                    Header = LocalizedText.Get("shell.desktop_display.configure_ellipsis", "Configure desktop display..."),
                    IsVisible = vm.IsWorkspaceDesktop, Command = vm.OpenDesktopDisplaySettingsCommand,
                    InputGesture = KeyGesture.Parse("Ctrl+Shift+D"),
                },
                new Separator { IsVisible = vm.IsWorkspaceDesktop },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_folder", "Open desktop folder"), IsVisible = vm.IsWorkspaceDesktop, Command = vm.OpenDesktopFolderCommand },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_explorer", "Open File Explorer"), Command = vm.OpenFileExplorerCommand },
                new MenuItem { Header = LocalizedText.Get("shell.desktop.context.open_terminal", "Open Terminal"), Command = vm.OpenTerminalCommand },
                new Separator(),
                new MenuItem { Header = LocalizedText.Get("settings.page.personalization", "Personalization"), Command = vm.OpenPersonalizationCommand },
            },
        };
    }

    protected static MenuItem DesktopIconsToggle(DesktopShellViewModel vm)
    {
        var showIcons = new MenuItem
        {
            Header = LocalizedText.Get("shell.desktop.context.show_icons", "Show desktop icons"),
            ToggleType = MenuItemToggleType.CheckBox,
        };
        // Context menus are detached from the visual tree, so this must use an explicit source
        // rather than relying on inherited DataContext. Otherwise the menu can hide icons but
        // cannot reliably turn them back on.
        showIcons.Bind(MenuItem.IsCheckedProperty, new Binding(nameof(vm.AreDesktopIconsVisible))
        {
            Source = vm,
            Mode = BindingMode.TwoWay,
        });
        return showIcons;
    }

    protected const double LauncherTileWidth = 136;

    protected static Control LauncherArtwork(AppEntryViewModel app, double size)
    {
        if (app.IconImage is { } image)
            return new Image { Source = image, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };

        return ApplicationSymbol(size, new TextBlock { Text = SymbolText(app.IconGlyph) });
    }

    private static string SymbolText(string? value) => string.IsNullOrWhiteSpace(value) ? "◇" : value;

    private static Border ApplicationSymbol(double size, TextBlock glyph)
    {
        glyph.FontSize = size * 0.56;
        glyph.FontWeight = FontWeight.SemiBold;
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var surface = new Border
        {
            Classes = { "launcher-symbol" },
            Width = size, Height = size, CornerRadius = new CornerRadius(Math.Round(size * 0.23)),
            Padding = new Thickness(Math.Round(size * 0.12)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Viewbox { Child = glyph, StretchDirection = StretchDirection.DownOnly }
        };
        ThemeResources.Bind(surface, Border.BackgroundProperty, "AccentBrush");
        ThemeResources.Bind(glyph, TextBlock.ForegroundProperty, "TextOnAccentBrush");
        return surface;
    }

    protected static Button LauncherGridTile(DesktopShellViewModel vm, AppEntryViewModel app,
        Grid results, Control icon, double tileWidth, bool overWallpaper = false)
    {
        var captionWidth = tileWidth - 18;
        // Align names across the row and let artwork shrink before the status crowds the title.
        var content = new Grid { RowDefinitions = new RowDefinitions("*,48"), MaxWidth = captionWidth };
        content.Children.Add(new Viewbox
        {
            Child = icon,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var name = new TextBlock
        {
            Text = app.DisplayName,
            FontSize = 12,
            MaxLines = 2,
            MaxWidth = captionWidth,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (overWallpaper) name.Classes.Add("desktop-label");
        else ThemeResources.Bind(name, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var caption = AppLabelWithAvailability(name, app, captionWidth);
        caption.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(caption, 1);
        content.Children.Add(caption);
        var button = new Button
        {
            Content = content,
            MaxWidth = tileWidth - 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(1),
            Margin = new Thickness(4, 2),
            Command = vm.LaunchCommand,
            CommandParameter = app.Id,
        };
        button.Bind(Button.HeightProperty, new Binding(nameof(Visual.Bounds))
        {
            Source = results,
            Converter = new FuncValueConverter<Rect, double>(bounds =>
                Math.Clamp(Math.Floor(bounds.Height / 2), 76, 126) - 4),
        });
        ConfigureLauncherApp(button, vm, app);
        return button;
    }

    protected static void ConfigureLauncherApp(Button button, DesktopShellViewModel vm, AppEntryViewModel app)
    {
        button.ContextMenu = ApplicationPinMenu(vm, app.Id);
        button.Classes.Add("launcher-app");
        BindApplicationName(button, app);
    }

    private static void BindApplicationName(Button button, AppEntryViewModel app)
    {
        button.Bind(AutomationProperties.NameProperty, new Binding(nameof(app.AccessibleName)) { Source = app });
        button.Bind(ToolTip.TipProperty, new Binding(nameof(app.AccessibleName)) { Source = app });
    }

    protected static Control AppLabelWithAvailability(TextBlock name, AppEntryViewModel app, double width = double.PositiveInfinity)
    {
        if (!app.HasComponentDependency) return name;
        var status = new TextBlock { FontSize = 10, MaxWidth = width,
            TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = name.HorizontalAlignment };
        if (name.Classes.Contains("desktop-label"))
        {
            status.Classes.Add("desktop-label");
            ThemeResources.Bind(status, TextBlock.ForegroundProperty, "DesktopItemLabelForegroundBrush");
        }
        else ThemeResources.Bind(status, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        status.Bind(TextBlock.TextProperty, new Binding(nameof(app.AvailabilityLabel)) { Source = app });
        status.Bind(Visual.IsVisibleProperty, new Binding(nameof(app.HasAvailabilityBadge)) { Source = app });
        status.Bind(ToolTip.TipProperty, new Binding(nameof(app.AvailabilityLabel)) { Source = app });
        return new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, status } };
    }

    protected Control Launcher(DesktopShellViewModel vm, string label)
    {
        var panel = new Border
        {
            Padding = new Thickness(10), IsVisible = false, Width = 310, MaxHeight = 460,
        };
        ThemeResources.BindSurface(panel, "SurfaceRaisedBrush", borderKey: "BorderDefaultBrush",
            borderThicknessKey: "ControlBorderThickness", cornerRadiusKey: "OverlayCornerRadius");
        panel.Bind(Visual.IsVisibleProperty, new Binding(nameof(vm.IsStartOpen)));
        var stack = new StackPanel { Spacing = 6 };
        var title = new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, FontSize = 15 };
        ThemeResources.Bind(title, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        stack.Children.Add(title);
        var apps = new ItemsControl
        {
            ItemTemplate = new FuncDataTemplate<AppEntryViewModel>((app, _) =>
            {
                var button = new Button
                {
                    Content = AppLabelWithAvailability(new TextBlock { Text = app.DisplayName }, app), Command = app.LaunchCommand, ContextMenu = ApplicationPinMenu(vm, app.Id), HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                ThemeResources.Bind(button, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
                return button;
            }),
        };
        apps.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.StartApps)));
        stack.Children.Add(apps); panel.Child = stack;
        return panel;
    }

    protected Control AppBar(DesktopShellViewModel vm, string launcherGlyph, bool vertical = false)
    {
        var bar = new Border
        {
            Padding = new Thickness(5),
        };
        ThemeResources.BindSurface(bar, "SurfaceRaisedBrush", borderKey: "BorderDefaultBrush", borderThicknessKey: "ControlBorderThickness");
        var stack = new StackPanel { Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal, Spacing = 4 };
        var launcherButton = new Button
        {
            Content = launcherGlyph, Command = vm.ToggleStartCommand, Width = 38, Height = 34,
        };
        ThemeResources.Bind(launcherButton, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        ToolTip.SetTip(launcherButton, LocalizedText.Get("shell.launcher.applications", "Applications"));
        stack.Children.Add(launcherButton);
        var groups = new ItemsControl
        {
            ItemTemplate = new FuncDataTemplate<TaskbarGroupViewModel>((group, _) => TaskbarButton(vm, group)),
        };
        groups.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.TaskbarGroups)));
        stack.Children.Add(groups);
        var showDesktopButton = new Button { Content = "⌄", Command = vm.ShowDesktopCommand, Width = 34, Height = 34 };
        ThemeResources.Bind(showDesktopButton, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        ToolTip.SetTip(showDesktopButton, LocalizedText.Get("shell.launcher.show_desktop", "Show desktop"));
        stack.Children.Add(showDesktopButton);
        var clock = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
        clock.Bind(TextBlock.TextProperty, new Binding(nameof(vm.Clock)));
        stack.Children.Add(clock);
        bar.Child = stack;
        return bar;
    }

    private static Control Icon(DesktopShellViewModel vm, object item)
    {
        var name = item switch
        {
            AppEntryViewModel app => app.DisplayName,
            DesktopFileEntryViewModel file => file.DisplayName,
            ShortcutEntryViewModel shortcut => shortcut.DisplayName,
            _ => item.ToString() ?? string.Empty,
        };
        var content = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        Control artwork = item switch
        {
            AppEntryViewModel app => LauncherArtwork(app, 48),
            ShortcutEntryViewModel shortcut => ApplicationSymbol(48, new TextBlock { Text = shortcut.IconGlyph }),
            DesktopFileEntryViewModel { IconImage: { } image } => new Image
            {
                Source = image, Width = 48, Height = 48, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            _ => new TextBlock
            {
                Classes = { "desktop-label" }, Text = (item as DesktopFileEntryViewModel)?.IconGlyph ?? "◼",
                FontSize = 42, Height = 48, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center
            }
        };
        var label = new TextBlock
        {
            Text = name, MaxWidth = 88, MaxLines = 2, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, TextTrimming = DesktopNameTrimming,
        };
        label.Classes.Add("desktop-label");
        // Desktop icons are narrow, so a long name is shortened to a preview. The untouched name
        // stays reachable from the tooltip rather than being silently lost to the ellipsis.
        ToolTip.SetTip(label, name);
        if (item is AppEntryViewModel or ShortcutEntryViewModel)
        {
            var badge = new Grid { Width = 48, Height = 48 };
            badge.Children.Add(artwork);
            var arrow = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M1,9 L9,1 M2,1 H9 V8"), StrokeThickness = 1.6,
                Width = 10, Height = 10, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            ThemeResources.Bind(arrow, Avalonia.Controls.Shapes.Shape.StrokeProperty, "TextPrimaryBrush");
            var shortcutMark = new Border
            {
                Classes = { "shortcut-mark" }, Width = 16, Height = 16,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false, Child = arrow
            };
            ThemeResources.BindSurface(shortcutMark, "SurfaceRaisedBrush", "BorderStrongBrush");
            badge.Children.Add(shortcutMark);
            if (item is AppEntryViewModel { HasComponentDependency: true } app)
            {
                var dependency = new DesktopAvailabilityBadge();
                ThemeResources.BindSurface(dependency, "SurfaceRaisedBrush", "TextPrimaryBrush");
                dependency.Bind(DesktopAvailabilityBadge.CanOpenProperty, new Binding(nameof(app.IsReady)) { Source = app });
                dependency.Bind(Visual.IsVisibleProperty, new Binding(nameof(app.HasAvailabilityBadge)) { Source = app });
                dependency.Bind(ToolTip.TipProperty, new Binding(nameof(app.AvailabilityLabel)) { Source = app });
                badge.Children.Add(dependency);
                label.Bind(ToolTip.TipProperty, new Binding(nameof(app.AccessibleName)) { Source = app });
            }
            artwork = badge;
        }
        content.Children.Add(artwork);
        content.Children.Add(label);
        var button = new Button { Content = content, Width = 96, Height = 98, Margin = new Thickness(3),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Tag = DesktopEntryMarker };
        button.Classes.Add("desktop-shortcut");
        if (item is AppEntryViewModel application) BindApplicationName(button, application);
        else
        {
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);
        }
        button.BorderThickness = new Thickness(1);
        button.Padding = new Thickness(5);
        void UpdateSelection() => button.Classes.Set("selected", DesktopShellViewModel.IsDesktopItemSelected(item));
        System.ComponentModel.PropertyChangedEventHandler selectionChanged = (_, args) =>
        {
            if (args.PropertyName == "IsDesktopSelected") UpdateSelection();
        };
        button.AttachedToVisualTree += (_, _) =>
        {
            ((System.ComponentModel.INotifyPropertyChanged)item).PropertyChanged += selectionChanged;
            UpdateSelection();
        };
        button.DetachedFromVisualTree += (_, _) => ((System.ComponentModel.INotifyPropertyChanged)item).PropertyChanged -= selectionChanged;
        UpdateSelection();
        button.AddHandler(InputElement.PointerPressedEvent, (_, args) =>
        {
            var range = button.FindAncestorOfType<DesktopIconPanel>()?.SelectionRange;
            var properties = args.GetCurrentPoint(button).Properties;
            if (properties.IsLeftButtonPressed)
            {
                var additive = (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
                if (args.KeyModifiers.HasFlag(KeyModifiers.Shift) && range is not null)
                {
                    var span = range.ExtendTo(vm.DesktopItems, item, DesktopShellViewModel.IsDesktopItemSelected, additive);
                    vm.SetDesktopSelection(span);
                }
                else if (additive)
                {
                    vm.ToggleDesktopSelection(item);
                    range?.Reset(DesktopShellViewModel.IsDesktopItemSelected(item) ? item : null);
                }
                else
                {
                    range?.Reset(item);
                    vm.SelectDesktopItemCommand.Execute(item);
                }
            }
            else if (properties.IsRightButtonPressed && !DesktopShellViewModel.IsDesktopItemSelected(item))
            {
                range?.Reset(item);
                vm.SelectDesktopItemCommand.Execute(item);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        button.DoubleTapped += (_, args) =>
        {
            if (args.KeyModifiers == KeyModifiers.Alt)
            {
                args.Handled = true;
                ShowDesktopProperties(vm, item);
            }
            else if (args.KeyModifiers == KeyModifiers.None)
                ActivateDesktopItem(vm, item);
        };
        button.AddHandler(InputElement.KeyUpEvent, (_, args) =>
            button.FindAncestorOfType<DesktopIconPanel>()?.SelectionRange.HandleKeyUp(button, args), RoutingStrategies.Tunnel);
        button.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (button.FindAncestorOfType<DesktopIconPanel>() is not { } panel) return;
            if (DesktopIconMenu.TryOpen(args, panel, button,
                    candidate => candidate.DataContext is { } data && DesktopShellViewModel.IsDesktopItemSelected(data),
                    () => vm.SelectDesktopItemCommand.Execute(item))) return;
            var appendRange = args.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);
            var extend = appendRange || args.KeyModifiers == KeyModifiers.Shift;
            var focusOnly = args.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
            panel.SelectionRange.HandleKeyDown(args);
            if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.Alt)
            {
                args.Handled = true;
                ShowSelectedProperties(vm);
                return;
            }
            if (focusOnly && args.Key == Key.Space)
            {
                args.Handled = true;
                vm.ToggleDesktopSelection(item);
                panel.SelectionRange.Reset(DesktopShellViewModel.IsDesktopItemSelected(item) ? item : null);
                return;
            }
            if (args.KeyModifiers == KeyModifiers.None && args.Key is Key.Enter or Key.Space)
            {
                args.Handled = true;
                if (args.Key == Key.Enter) ActivateDesktopItem(vm, item);
                else vm.SelectDesktopItemCommand.Execute(item);
                return;
            }
            if ((!extend && !focusOnly && args.KeyModifiers != KeyModifiers.None) ||
                args.Key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)) return;
            args.Handled = true;
            var index = panel.MoveFocus(vm.DesktopItems.IndexOf(item), args.Key);
            if (index < 0 || index >= vm.DesktopItems.Count) return;
            if (extend)
            {
                var span = panel.SelectionRange.Extend(vm.DesktopItems, item, vm.DesktopItems[index],
                    DesktopShellViewModel.IsDesktopItemSelected, appendRange);
                vm.SetDesktopSelection(span);
            }
            else if (!focusOnly) vm.SelectDesktopItemCommand.Execute(vm.DesktopItems[index]);
        }, RoutingStrategies.Tunnel);
        button.ContextMenu = new DesktopIconMenu(() =>
        {
            var entries = CreateDesktopItemContextMenu(vm, item).ItemsSource!.Cast<object>().ToList();
            if (item is ShortcutEntryViewModel && vm.DesktopSelectionFor(item).Length == 1 && vm.DesktopApplicationId(item) is { } appId)
                entries.Add(new MenuItem { Header = LocalizedText.Get(vm.IsTaskbarPinned(appId) ? "shell.taskbar.unpin" : "shell.taskbar.pin"), Command = vm.ToggleTaskbarPinCommand, CommandParameter = appId });
            return entries;
        });
        return button;
    }

    /// <summary>All built-in shells use the same item operations; only their desktop chrome differs.</summary>
    private static ContextMenu CreateDesktopItemContextMenu(DesktopShellViewModel vm, object item)
    {
        var selected = vm.DesktopSelectionFor(item);
        MenuItem RemoveSelection() => new()
        {
            Header = selected.Any(value => value is DesktopFileEntryViewModel)
                ? LocalizedText.Get("common.delete", "Delete")
                : LocalizedText.Get("shell.desktop.remove", "Remove from desktop"),
            InputGesture = new KeyGesture(Key.Delete), Command = vm.DeleteDesktopItemsCommand, CommandParameter = item,
        };
        if (selected.Length > 1)
        {
            var multiple = new List<object>();
            if (selected.All(value => value is DesktopFileEntryViewModel) && item is DesktopFileEntryViewModel first)
            {
                multiple.Add(new MenuItem { Header = LocalizedText.Get("common.cut", "Cut"), InputGesture = new KeyGesture(Key.X, KeyModifiers.Control), Command = vm.CutDesktopEntryCommand, CommandParameter = first });
                multiple.Add(new MenuItem { Header = LocalizedText.Get("common.copy", "Copy"), InputGesture = new KeyGesture(Key.C, KeyModifiers.Control), Command = vm.CopyDesktopEntryCommand, CommandParameter = first });
                multiple.Add(new Separator());
            }
            multiple.Add(RemoveSelection());
            return new ContextMenu { ItemsSource = multiple };
        }
        MenuItem Pin(AppId id) => new()
        {
            Header = LocalizedText.Get(vm.IsTaskbarPinned(id) ? "shell.taskbar.unpin" : "shell.taskbar.pin", vm.IsTaskbarPinned(id) ? "Unpin from taskbar" : "Pin to taskbar"),
            Command = vm.ToggleTaskbarPinCommand, CommandParameter = id,
        };
        switch (item)
        {
            case AppEntryViewModel app:
                return new ContextMenu
                {
                    ItemsSource = new object[]
                    {
                        new MenuItem { Header = LocalizedText.Get("common.open", "Open"), Command = vm.OpenDesktopAppCommand, CommandParameter = app },
                        new Separator(),
                        new MenuItem { Header = LocalizedText.Get("shell.desktop.context.app_details", "App details"), InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Alt), Command = vm.ShowDesktopAppDetailsCommand, CommandParameter = app },
                        Pin(app.Id), RemoveSelection(),
                    },
                };
            case ShortcutEntryViewModel shortcut:
                return new ContextMenu
                {
                    ItemsSource = new object[]
                    {
                        new MenuItem { Header = LocalizedText.Get("common.open", "Open"), Command = shortcut.ActivateCommand },
                        new Separator(), RemoveSelection(),
                    },
                };
        }

        if (item is not DesktopFileEntryViewModel file) return new ContextMenu();
        var items = new List<object>
        {
            new MenuItem { Header = LocalizedText.Get("common.open", "Open"), Command = vm.OpenDesktopEntryCommand, CommandParameter = file },
        };
        if (!file.IsDirectory)
            items.Add(new MenuItem { Header = LocalizedText.Get("explorer.open_with", "Open with..."), Command = vm.OpenDesktopEntryWithCommand, CommandParameter = file });
        items.Add(new Separator());
        items.Add(new MenuItem { Header = LocalizedText.Get("common.cut", "Cut"), InputGesture = new KeyGesture(Key.X, KeyModifiers.Control), Command = vm.CutDesktopEntryCommand, CommandParameter = file });
        items.Add(new MenuItem { Header = LocalizedText.Get("common.copy", "Copy"), InputGesture = new KeyGesture(Key.C, KeyModifiers.Control), Command = vm.CopyDesktopEntryCommand, CommandParameter = file });
        if (file.IsDirectory)
            items.Add(new MenuItem { Header = LocalizedText.Get("common.paste", "Paste"), IsVisible = vm.IsWorkspaceDesktop, InputGesture = new KeyGesture(Key.V, KeyModifiers.Control), Command = vm.PasteDesktopCommand, CommandParameter = file });
        items.Add(new Separator());
        items.Add(RemoveSelection());
        items.Add(new MenuItem { Header = LocalizedText.Get("common.rename", "Rename"), InputGesture = new KeyGesture(Key.F2), Command = vm.RenameDesktopEntryCommand, CommandParameter = file });
        items.Add(new Separator());
        items.Add(new MenuItem { Header = LocalizedText.Get("shell.desktop.context.show_in_explorer", "Show in File Explorer"), Command = vm.ShowDesktopEntryInExplorerCommand, CommandParameter = file });
        items.Add(new MenuItem { Header = LocalizedText.Get("explorer.properties", "Properties"), InputGesture = new KeyGesture(Key.Enter, KeyModifiers.Alt), Command = vm.ShowDesktopEntryPropertiesCommand, CommandParameter = file });
        return new ContextMenu { ItemsSource = items };
    }

    private void TrackTopLevelActivation()
    {
        var next = TopLevel.GetTopLevel(Root) as Window;
        if (ReferenceEquals(_topLevel, next)) return;
        if (_topLevel is not null) _topLevel.Deactivated -= OnTopLevelDeactivated;
        _topLevel = next;
        if (_topLevel is not null) _topLevel.Deactivated += OnTopLevelDeactivated;
    }

    private void OnTopLevelDeactivated(object? sender, EventArgs args) => _vm?.CloseStartCommand.Execute(null);

    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.Handled) return;
        // Selection belongs to the desktop surface: a press inside a managed window, on a desktop
        // entry or on taskbar chrome must keep it. The backdrop is the only control that means
        // "empty desktop", and it answers both buttons the way the platform does.
        if (!ReferenceEquals(args.Source, _backdrop)) return;
        _vm?.ClearDesktopSelectionCommand.Execute(null);
    }

    protected static Control GroupArtwork(TaskbarGroupViewModel group, double size)
    {
        var content = new Grid { Width = size, Height = size };
        var image = new Image { Width = size, Height = size };
        image.Bind(Image.SourceProperty, new Binding(nameof(group.IconImage)) { Source = group });
        image.Bind(Visual.IsVisibleProperty, new Binding(nameof(group.HasIconImage)) { Source = group });
        var glyph = new TextBlock();
        glyph.Bind(TextBlock.TextProperty, new Binding(nameof(group.IconGlyph))
        {
            Source = group, Converter = new FuncValueConverter<string?, string>(SymbolText)
        });
        var symbol = ApplicationSymbol(size, glyph);
        symbol.Bind(Visual.IsVisibleProperty, new Binding("!" + nameof(group.HasIconImage)) { Source = group });
        content.Children.Add(image);
        content.Children.Add(symbol);
        return content;
    }

    protected static ContextMenu ApplicationPinMenu(DesktopShellViewModel vm, AppId id)
    {
        return LauncherInteraction.PinMenu(() => new MenuItem
        {
            Header = LocalizedText.Get(vm.IsTaskbarPinned(id) ? "shell.taskbar.unpin" : "shell.taskbar.pin"),
            Command = vm.ToggleTaskbarPinCommand,
            CommandParameter = id,
        });
    }

    protected static void AttachTaskbarMenu(Button button, DesktopShellViewModel vm, TaskbarGroupViewModel group,
        bool supportsPreviews = false, bool vertical = false)
    {
        button.Bind(AutomationProperties.HelpTextProperty, new MultiBinding
        {
            Converter = TaskbarStatusConverter.Instance,
            Bindings =
            {
                new Binding(nameof(group.WindowCount)) { Source = group },
                new Binding(nameof(group.IsActive)) { Source = group },
                new Binding(nameof(group.NeedsAttention)) { Source = group },
                new Binding(nameof(group.IsPinned)) { Source = group },
                LocExtension.CreateBinding("shell.taskbar.windows"),
                LocExtension.CreateBinding("shell.taskbar.active"),
                LocExtension.CreateBinding("shell.taskbar.attention"),
                LocExtension.CreateBinding("shell.taskbar.pinned"),
            },
        });
        if (!supportsPreviews)
        {
            void UpdateTip()
            {
                var status = AutomationProperties.GetHelpText(button);
                ToolTip.SetTip(button, string.IsNullOrEmpty(status) ? group.DisplayName : $"{group.DisplayName}\n{status}");
            }
            button.PropertyChanged += (_, e) =>
            {
                if (e.Property == AutomationProperties.HelpTextProperty) UpdateTip();
            };
            UpdateTip();
        }

        var menu = new TaskbarWindowMenu(
            group.GetTaskbarWindows,
            id =>
            {
                if (group.Windows.FirstOrDefault(w => w.Info.Id == id) is { } window)
                    vm.ActivateTaskbarWindowCommand.Execute(window);
            },
            id =>
            {
                if (group.Windows.FirstOrDefault(w => w.Info.Id == id) is { } window)
                    vm.CloseTaskbarWindowCommand.Execute(window);
            },
            () => LocalizedText.Get("shell.overview.close", "Close window"),
            () => LocalizedText.Get("shell.overview.minimized", "Minimized"),
            () => LocalizedText.Get("shell.overview.active", "Active window"),
            () => LocalizedText.Get("shell.taskbar.attention", "Needs attention"),
            () => LocalizedText.Get("shell.overview.no_matches", "No matching windows"),
            () => new MenuItem
            {
                Header = LocalizedText.Get(group.IsPinned ? "shell.taskbar.unpin" : "shell.taskbar.pin"),
                Command = vm.ToggleTaskbarPinCommand, CommandParameter = group.AppId,
            });
        if (vertical) menu.Placement = PlacementMode.Right;
        button.ContextMenu = menu;
        button.Click += (_, e) =>
        {
            if (!group.HasMultipleWindows || (supportsPreviews && vm.Settings.ShowTaskbarWindowPreviews)) return;
            vm.CloseStartCommand.Execute(null);
            e.Handled = menu.TryOpenGroup(button);
        };
    }

    private static Button TaskbarButton(DesktopShellViewModel vm, TaskbarGroupViewModel group)
    {
        var button = new Button
        {
            Command = vm.ToggleTaskbarGroupCommand, CommandParameter = group,
            Width = 38, Height = 34, Padding = new Thickness(2),
        };
        ThemeResources.Bind(button, Avalonia.Controls.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        AttachTaskbarMenu(button, vm, group);
        button.Content = GroupArtwork(group, 22);
        return button;
    }

    private void ReportWorkArea()
    {
        if (_context is null) return;
        var b = _windowHost.Bounds;
        _context.Surfaces.UpdateWorkArea(new RelaxKonOS.Core.Primitives.Rect(0, 0, b.Width, b.Height));
    }
}
