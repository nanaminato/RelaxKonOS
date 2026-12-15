using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ShapePath = Avalonia.Controls.Shapes.Path;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.UI.Themes;
using RelaxKonOS.Shell;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Client.Views.Shell;

/// <summary>
/// An in-host preview strip: fullscreen windows and system dialogs still outrank it.
/// Hover never changes activation, z-order or the minimized state of an application.
/// </summary>
internal sealed class WindowsTaskbarPreview : IDisposable
{
    private const double CardWidth = 220;
    private const double CardSpacing = 8;

    private readonly Control _root;
    private readonly ITaskbarPreviewContext _vm;
    private readonly Border _panel;
    // Keep the short trip from the icon to its elevated strip inside the hover region.
    private readonly Border _hoverBridge = new() { Background = Brushes.Transparent, IsVisible = false };
    private readonly ItemsControl _cards;
    private readonly ScrollViewer _previewScroll;
    private readonly Dictionary<Button, TaskbarGroupViewModel> _buttons = [];
    private readonly DispatcherTimer _open = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _close = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Button? _pending;
    private Button? _hoveredButton;
    private Button? _anchor;
    private Window? _window;
    private readonly Stopwatch _traceClock = Stopwatch.StartNew();
    private long _observeUntil;
    private long _lastPointerTrace = -250;
    private long _lastHeartbeat;
    private Rect? _lastPanelPosition;
    private Point? _pointerPosition;
    private bool _pointerPositionKnown;
    private bool _keyboardMode;
    private bool _suppressSpace;
    private bool _enterHeld;
    private readonly WindowTitleSearch _titleSearch = new();
    private Border? _missedSearch;

    private void SetMissedSearch(Border? hint)
    {
        if (_missedSearch != null) _missedSearch.IsVisible = false;
        _missedSearch = hint;
        if (hint != null) hint.IsVisible = true;
    }
    private ManagedWindow? _pendingClose;

    public Canvas Host { get; } = new() { ClipToBounds = true };

    public WindowsTaskbarPreview(Control root, ITaskbarPreviewContext vm)
    {
        _root = root;
        _vm = vm;
        _cards = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = CardSpacing }),
            ItemTemplate = new FuncDataTemplate<ManagedWindow>((window, _) => CreateCard(window)),
        };
        _previewScroll = new ScrollViewer
        {
            Content = _cards,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _previewScroll.ScrollChanged += RevealFocusedPreview;
        _panel = new Border
        {
            IsVisible = false,
            Padding = new Thickness(8),
            Child = _previewScroll,
        };
        KeyboardNavigation.SetTabNavigation(_panel, KeyboardNavigationMode.Cycle);
        ThemeResources.BindSurface(_panel, "SurfaceRaisedBrush", borderKey: "BorderDefaultBrush",
            borderThicknessKey: "ControlBorderThickness", cornerRadiusKey: "OverlayCornerRadius");
        ThemeResources.Bind(_panel, Border.BoxShadowProperty, "WindowShadow");
        Host.Children.Add(_hoverBridge);
        Host.Children.Add(_panel);
        _hoverBridge.PointerEntered += OnPanelEntered;
        _hoverBridge.PointerExited += OnPanelExited;
        _panel.PointerEntered += OnPanelEntered;
        _panel.PointerExited += OnPanelExited;
        _panel.SizeChanged += OnHostSizeChanged;
        _open.Tick += OnOpen;
        _close.Tick += OnClose;
        _refresh.Tick += OnRefresh;
        _vm.PropertyChanged += OnStateChanged;
        _root.AddHandler(InputElement.PointerPressedEvent, OnRootPressed, RoutingStrategies.Tunnel);
        _root.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _root.AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        Host.SizeChanged += OnHostSizeChanged;
        Host.AttachedToVisualTree += OnAttached;
        Host.DetachedFromVisualTree += OnDetached;
        Trace("view.created");
    }

    public void Register(Button button, TaskbarGroupViewModel group)
    {
        _buttons[button] = group;
        // Let the taskbar handle clipped buttons before activation reaches the group.
        button.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Space &&
                group.HasMultipleWindows && button.IsFocused)
                OpenKeyboardPreview(group, e);
        }, RoutingStrategies.Tunnel);
        Trace("icon.registered", new { app = group.AppId.ToString(), button = Describe(button) });
        button.AttachedToVisualTree += (_, _) =>
        {
            _buttons[button] = group;
            Trace("icon.attached", new { app = group.AppId.ToString(), button = Describe(button) });
        };
        button.DetachedFromVisualTree += (_, _) =>
        {
            Trace("icon.detached", new { app = group.AppId.ToString(), button = Describe(button) });
            _buttons.Remove(button);
            if (_hoveredButton == button) _hoveredButton = null;
            if (ReferenceEquals(_pending, button) || ReferenceEquals(_anchor, button)) Dismiss("anchor.detached");
        };
        void EnterIcon(object? sender, PointerEventArgs args)
        {
            if (_hoveredButton == button) return;
            _hoveredButton = button;
            if (_keyboardMode && _panel.IsKeyboardFocusWithin) return;
            TracePointer("icon.enter", args, new { app = group.AppId.ToString(), button = Describe(button) });
            _close.Stop();
            _open.Stop();
            _pending = button;
            if (_vm.OpenTaskbarGroup is not null) OpenPending();
            else _open.Start();
            Trace("open.scheduled");
        }
        button.PointerEntered += EnterIcon;
        // After a delayed exit the next hit may deliver only a move on the button's content.
        // Keep the same hover until leave so movement cannot restart the delay or undo Escape.
        button.PointerMoved += (_, args) =>
        {
            if (_hoveredButton != button && args.Pointer.Captured is null && args.Pointer.Type == PointerType.Mouse)
                EnterIcon(button, args);
        };
        button.PointerExited += (_, args) =>
        {
            TracePointer("icon.exit", args, new { app = group.AppId.ToString(), button = Describe(button), button.IsPointerOver });
            // A delayed leave from a previous preview must not cancel a fresh re-entry.
            if (button.IsPointerOver) { Trace("icon.exit.ignored"); return; }
            if (_hoveredButton == button) _hoveredButton = null;
            if (ReferenceEquals(_pending, button)) CancelPendingHover();
            ScheduleClose("icon.exit");
        };
        // Pointer presses identify the clicked anchor even when the pointer did not hover first.
        button.AddHandler(InputElement.PointerPressedEvent, (_, args) =>
        {
            if (!args.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            TracePointer("icon.press", args, new { app = group.AppId.ToString(), button = Describe(button) });
            _open.Stop();
            _close.Stop();
            _pending = null;
            _anchor = button;
        }, RoutingStrategies.Tunnel);
        button.Click += (_, _) => Trace("icon.click", new { app = group.AppId.ToString(), button = Describe(button) });
    }

    private sealed class PreviewCard(ManagedWindow window, WindowPathLabel title, TextBlock number,
        Button activate, Button close, string closeLabel) : Grid
    {
        public ManagedWindow Window => window;

        public void UpdateTitle(string? suffix, bool showTail, string? excerpt)
        {
            var name = suffix == null ? window.Title : $"{window.Title} {suffix}";
            number.Text = suffix;
            title.Excerpt = excerpt;
            title.TextTrimming = showTail ? TextTrimming.LeadingCharacterEllipsis : TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(title, name);
            AutomationProperties.SetName(activate, name);
            ToolTip.SetTip(activate, name);
            AutomationProperties.SetName(close, $"{closeLabel} {name}");
        }
    }

    private Control CreateCard(ManagedWindow window)
    {
        var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(6) };
        image.Bind(Image.SourceProperty, new Binding("Thumbnail.Image") { Source = window });
        image.Bind(Visual.IsVisibleProperty, new Binding("Thumbnail.HasImage") { Source = window });
        var fallback = new WindowPreviewIcon { MaxWidth = 48, MaxHeight = 40 };
        fallback.Bind(Visual.IsVisibleProperty, new Binding("!Thumbnail.HasImage") { Source = window });
        fallback.Bind(WindowPreviewIcon.IconImageProperty, new Binding(nameof(window.IconImage)) { Source = window });
        fallback.Bind(WindowPreviewIcon.IconGlyphProperty, new Binding(nameof(window.IconGlyph)) { Source = window });
        var content = new Grid();
        content.Children.Add(image);
        content.Children.Add(fallback);
        var minimized = LocalizedText.Get("shell.overview.minimized", "Minimized");
        var activeWindow = LocalizedText.Get("shell.overview.active", "Active window");
        var waiting = LocalizedText.Get("shell.taskbar.attention", "Needs attention");
        var label = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        label.Bind(TextBlock.TextProperty, new MultiBinding
        {
            Bindings =
            {
                new Binding(nameof(window.HasActiveDialog)) { Source = window },
                new Binding(nameof(window.HasOpenDialog)) { Source = window },
                new Binding(nameof(window.IsOnScreen)) { Source = window },
            },
            Converter = new Avalonia.Data.Converters.FuncMultiValueConverter<bool, string>(
                (IReadOnlyList<bool> flags) => flags[0] ? activeWindow : flags[1] ? waiting : flags[2] ? "" : minimized),
        });
        ThemeResources.Bind(label, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var badge = new Border
        {
            Name = "PreviewStatus", Child = label, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10), Padding = new Thickness(6, 2), CornerRadius = new CornerRadius(4),
        };
        ThemeResources.Bind(badge, Border.BackgroundProperty, "SurfaceRaisedBrush");
        badge.Bind(Visual.IsVisibleProperty, new Binding(nameof(label.Text))
        {
            Source = label, Converter = Avalonia.Data.Converters.StringConverters.IsNotNullOrEmpty,
        });
        content.Children.Add(badge);
        var noMatches = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        noMatches.Bind(TextBlock.TextProperty, LocExtension.CreateBinding("shell.overview.no_matches"));
        ThemeResources.Bind(noMatches, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetLiveSetting(noMatches, AutomationLiveSetting.Polite);
        var hint = new Border
        {
            Name = "PreviewNoMatches", Child = noMatches, IsVisible = false, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8), Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(4)
        };
        ThemeResources.Bind(hint, Border.BackgroundProperty, "SurfaceRaisedBrush");
        content.Children.Add(hint);
        var activate = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Command = _vm.ActivateTaskbarWindowCommand,
            CommandParameter = window,
        };
        activate.Bind(AutomationProperties.HelpTextProperty, label.GetObservable(TextBlock.TextProperty));
        ObserveCardButton(activate, "activate", window);

        var title = new WindowPathLabel
        {
            Name = "PreviewTitle", FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0),
        };
        title.PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowPathLabel.FullTitleProperty) return;
            title.Match = null;
            ScheduleTitleLayout();
        };
        title.Bind(WindowPathLabel.FullTitleProperty, new Binding(nameof(window.Title)) { Source = window });
        activate.LostFocus += (_, _) =>
        {
            title.Match = null;
            if (_missedSearch == hint) SetMissedSearch(null);
        };
        activate.TextInput += (_, e) =>
        {
            if (!activate.IsFocused || string.IsNullOrWhiteSpace(e.Text) || e.Text.Any(char.IsControl) ||
                _vm.OpenTaskbarGroup is not { } group) return;
            e.Handled = true;
            var index = _titleSearch.Find(e.Text, group.Windows, SearchTitles(group));
            SetMissedSearch(index < 0 ? hint : null);
            if (index < 0) title.Match = null;
            else FocusMatch(group, index);
        };
        ThemeResources.Bind(title, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var mark = new ShapePath { Classes = { "caption-glyph" }, IsHitTestVisible = false };
        ThemeResources.Bind(mark, ShapePath.DataProperty, "WindowCaptionCloseGlyph");
        ThemeResources.Bind(mark, ShapePath.WidthProperty, "WindowCaptionGlyphSize");
        ThemeResources.Bind(mark, ShapePath.HeightProperty, "WindowCaptionGlyphSize");
        var close = new Button
        {
            Classes = { "caption", "close" },
            // Use caption feedback while keeping the button inside the 30 DIP preview header.
            Content = mark, MinWidth = 30, MinHeight = 30, Width = 30, Height = 30,
            Command = _vm.CloseTaskbarWindowCommand, CommandParameter = window,
        };
        close.Bind(InputElement.IsEnabledProperty, new Binding("!HasOpenDialog") { Source = window });
        mark.Bind(ShapePath.StrokeProperty, close.GetObservable(Button.ForegroundProperty));
        var closeLabel = LocalizedText.Get("shell.overview.close", "Close window");
        close.Bind(ToolTip.TipProperty, close.GetObservable(AutomationProperties.NameProperty));
        ObserveCardButton(close, "close", window);
        close.Click += (_, _) =>
        {
            if (_keyboardMode && close.IsFocused) _pendingClose = window;
        };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        header.Children.Add(title);
        var number = new TextBlock { Name = "PreviewNumber", FontSize = 12, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(number, 1);
        header.Children.Add(number);
        Grid.SetColumn(close, 2);
        header.Children.Add(close);
        var card = new PreviewCard(window, title, number, activate, close, closeLabel) { Width = CardWidth, Height = 166, RowDefinitions = new RowDefinitions("30,*") };
        Grid.SetRow(activate, 1);
        card.Children.Add(activate);
        card.Children.Add(header);
        Trace("card.created", new { window = window.Info.Id.ToString(), app = window.Info.OwnerAppId.ToString(), card = Describe(card) });
        card.AttachedToVisualTree += (_, _) => Trace("card.attached", new { window = window.Info.Id.ToString(), card = Describe(card) });
        card.DetachedFromVisualTree += (_, _) => Trace("card.detached", new { window = window.Info.Id.ToString(), card = Describe(card) });
        return card;
    }

    private void ObserveCardButton(Button button, string action, ManagedWindow window)
    {
        object Details() => new { action, window = window.Info.Id.ToString(), button = Describe(button), window.IsActive, state = window.State.ToString() };
        button.AddHandler(InputElement.PointerPressedEvent, (_, e) => TracePointer("card.press", e, Details()), RoutingStrategies.Tunnel, handledEventsToo: true);
        button.AddHandler(InputElement.PointerReleasedEvent, (_, e) => TracePointer("card.release", e, Details()), RoutingStrategies.Tunnel, handledEventsToo: true);
        button.PointerCaptureLost += (_, e) => Trace("card.captureLost", new { details = Details(), captured = Describe(e.Pointer.Captured) });
        button.GotFocus += (_, _) => _pendingClose = null;
        button.Click += (_, _) => Trace("card.click", Details());
    }

    private void OnOpen(object? sender, EventArgs e) => OpenPending();

    private void CancelPendingHover()
    {
        _open.Stop();
        _pending = null;
    }

    private static bool IsClipped(Button button, ScrollViewer strip)
    {
        if (button.TranslatePoint(default, strip) is not { } point) return true;
        return point.X < -0.5 || point.X + button.Bounds.Width > strip.Viewport.Width + 0.5;
    }

    internal void OnTaskbarScrolled(ScrollViewer strip)
    {
        if (_hoveredButton is { } hovered && IsClipped(hovered, strip)) _hoveredButton = null;
        if (_pending is { } pending && IsClipped(pending, strip)) CancelPendingHover();
        if (!_panel.IsVisible || _anchor is not { } anchor) return;
        if (IsClipped(anchor, strip))
        {
            // Keep a keyboard-owned preview stable until its user leaves it.
            if (!_panel.IsKeyboardFocusWithin) Dismiss("anchor.scrolled");
            return;
        }
        Position();
    }

    private void OpenPending()
    {
        _open.Stop();
        Trace("open.timerOrSwitch");
        if (_pending is not { } button || !_buttons.TryGetValue(button, out var group)) { Trace("open.cancelled.noAnchor"); return; }
        _pending = null;
        if (button.FindAncestorOfType<ScrollViewer>() is { } strip && IsClipped(button, strip)) return;
        _close.Stop();
        _anchor = button;
        _vm.ShowTaskbarPreview(group);
        Trace("open.completed", new { requestedApp = group.AppId.ToString() });
        Position();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(_vm.IsStartOpen)) Trace("start.changed", new { _vm.IsStartOpen });
        if (e.PropertyName == nameof(_vm.IsStartOpen) && _vm.IsStartOpen) Dismiss("start.open");
        if (e.PropertyName != nameof(_vm.OpenTaskbarGroup)) return;
        Trace("group.changed.begin");
        _titleSearch.Reset();
        SetMissedSearch(null);
        _pendingClose = null;
        if (_cards.ItemsSource is INotifyCollectionChanged previous)
            previous.CollectionChanged -= OnPreviewWindowsChanged;
        var group = _vm.OpenTaskbarGroup;
        if (group is null)
        {
            ResetTimers();
            _keyboardMode = false;
            _suppressSpace = false;
            _enterHeld = false;
            _anchor = null;
            _panel.IsVisible = false;
            _hoverBridge.IsVisible = false;
            _cards.ItemsSource = null;
            Trace("group.changed.hidden");
            return;
        }
        _open.Stop();
        _close.Stop();
        _pending = null;
        _panel.IsVisible = true;
        _hoverBridge.IsVisible = true;
        group.Windows.CollectionChanged += OnPreviewWindowsChanged;
        _cards.ItemsSource = group.Windows;
        ScheduleTitleLayout();
        if (_anchor is null || !_buttons.TryGetValue(_anchor, out var anchored) || !ReferenceEquals(anchored, group))
            _anchor = _buttons.FirstOrDefault(pair => ReferenceEquals(pair.Value, group)).Key;
        RefreshThumbnails();
        _refresh.Start();
        Position();
        Trace("group.changed.shown");
    }

    private bool _titleLayoutPending;

    private void ScheduleTitleLayout()
    {
        if (_titleLayoutPending) return;
        _titleLayoutPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _titleLayoutPending = false;
            if (_vm.OpenTaskbarGroup is not { } group) return;
            var titles = group.Windows.Select(window => window.Title).ToArray();
            var excerpts = new Dictionary<string, string>(StringComparer.Ordinal);
            var tails = WindowTitleSearch.DistinctFileTitles(titles, excerpts);
            var numbers = WindowTitleSearch.DuplicateNumbers(titles);
            var index = 0;
            foreach (var window in group.Windows)
            {
                if (_cards.ContainerFromIndex(index)?.GetVisualDescendants().OfType<PreviewCard>().FirstOrDefault() is { } card &&
                    card.Window == window)
                    card.UpdateTitle(numbers[index], tails.Contains(window.Title), excerpts.GetValueOrDefault(window.Title));
                index++;
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnPreviewWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleTitleLayout();
        if (e.Action != NotifyCollectionChangedAction.Remove || _pendingClose is not { } closing ||
            e.OldItems?.Contains(closing) != true || _vm.OpenTaskbarGroup is not { } group) return;

        // A close guard may complete much later. Wait for the remaining cards to be laid out.
        var index = e.OldStartingIndex;
        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingClose != closing) return;
            _pendingClose = null;
            if (!_keyboardMode || !ReferenceEquals(group, _vm.OpenTaskbarGroup) || group.WindowCount == 0) return;
            _panel.UpdateLayout();
            FocusCard(group.Windows[Math.Clamp(index, 0, group.WindowCount - 1)], _vm.ActivateTaskbarWindowCommand);
        }, DispatcherPriority.Loaded);
    }

    private void Position()
    {
        if (!_panel.IsVisible || _anchor?.TranslatePoint(default, Host) is not { } point) return;
        var keepPosition = _panel.IsKeyboardFocusWithin &&
            _anchor.FindAncestorOfType<ScrollViewer>() is { } strip && IsClipped(_anchor, strip);
        _panel.MaxWidth = Math.Max(1, Host.Bounds.Width - 16);
        _panel.Measure(new Size(_panel.MaxWidth, double.PositiveInfinity));
        var width = _panel.DesiredSize.Width;
        var left = keepPosition && _lastPanelPosition is { } previous
            ? previous.X : point.X + _anchor.Bounds.Width / 2 - width / 2;
        Canvas.SetLeft(_panel, Math.Clamp(left,
            8, Math.Max(8, Host.Bounds.Width - width - 8)));
        var top = Math.Max(8, point.Y - _panel.DesiredSize.Height - 6);
        Canvas.SetTop(_panel, top);
        Canvas.SetLeft(_hoverBridge, point.X);
        Canvas.SetTop(_hoverBridge, top + _panel.DesiredSize.Height);
        _hoverBridge.Width = _anchor.Bounds.Width;
        _hoverBridge.Height = Math.Max(0, point.Y - top - _panel.DesiredSize.Height);
        var position = new Rect(Canvas.GetLeft(_panel), top, width, _panel.DesiredSize.Height);
        if (_lastPanelPosition != position)
        {
            _lastPanelPosition = position;
            Trace("layout.position", new { x = position.X, y = position.Y, width, height = position.Height, anchorX = point.X, anchorY = point.Y });
        }
    }

    private void RefreshThumbnails()
    {
        if (_vm.OpenTaskbarGroup is not { } group) return;
        foreach (var window in group.Windows) window.Thumbnail.Refresh();
    }

    private void OnRefresh(object? sender, EventArgs e)
    {
        RefreshThumbnails();
        Position();
        if (_traceClock.ElapsedMilliseconds - _lastHeartbeat >= 2000)
        {
            _lastHeartbeat = _traceClock.ElapsedMilliseconds;
            Trace("preview.heartbeat", observe: false);
        }
    }

    private void OnPanelEntered(object? sender, PointerEventArgs e)
    {
        TracePointer("panel.enter", e, new { region = Describe(sender) });
        _close.Stop();
    }
    private void OnPanelExited(object? sender, PointerEventArgs e)
    {
        TracePointer("panel.exit", e, new { region = Describe(sender) });
        ScheduleClose("panel.exit");
    }

    private void ScheduleClose(string reason)
    {
        // Hidden cards can emit leave notifications after an activation has dismissed them.
        // They must not cancel the next application's pending hover/open timer.
        if (_vm.OpenTaskbarGroup is not null && _panel.IsVisible) _close.Start();
        Trace("close.scheduledOrIgnored", new { reason });
    }
    private void OnClose(object? sender, EventArgs e)
    {
        _close.Stop();
        Trace("close.timer");
        if (_keyboardMode && _panel.IsKeyboardFocusWithin) return;
        // Native pointer delivery can report a parent as exited while its image is still
        // under the pointer. Use the last host input position, not that stale hover flag.
        if (IsPointerInHoverRegion()) { Trace("close.cancelled.hovered"); return; }
        Dismiss("hover.timeout");
    }

    private bool IsPointerInHoverRegion()
    {
        if (!_pointerPositionKnown)
            return _panel.IsPointerOver || _hoverBridge.IsPointerOver || _anchor?.IsPointerOver == true || _pending?.IsPointerOver == true;
        if (_pointerPosition is not { } point) return false;
        return ContainsPointer(_panel, point) || ContainsPointer(_hoverBridge, point)
            || ContainsPointer(_anchor, point) || ContainsPointer(_pending, point);
    }

    private bool ContainsPointer(Control? control, Point point)
        => control is { IsEffectivelyVisible: true }
            && control.TranslatePoint(default, Host) is { } origin
            && new Rect(origin, control.Bounds.Size).Contains(point);
    private void OnHostSizeChanged(object? sender, SizeChangedEventArgs e) => Position();

    private void OnRootPressed(object? sender, PointerPressedEventArgs e)
    {
        TracePointer("root.press", e);
        for (var current = e.Source as Visual; current is not null; current = current.GetVisualParent())
            if (ReferenceEquals(current, _panel) || current is Button button && _buttons.ContainsKey(button)) return;
        Dismiss("outside.press");
    }

    // A rename or removal can precede the posted card layout. Resolve numbers once per
    // lookup from the live group, after Find or TryCorrect has updated the query.
    private Func<ManagedWindow, string> SearchTitles(TaskbarGroupViewModel group)
    {
        Dictionary<ManagedWindow, string>? titles = null;
        return window =>
        {
            if (!_titleSearch.IncludesWindowNumber) return window.Title;
            if (titles is null)
            {
                var numbers = WindowTitleSearch.DuplicateNumbers(group.Windows.Select(item => item.Title).ToArray());
                titles = [];
                for (var i = 0; i < numbers.Length; i++)
                    if (numbers[i] is { } suffix) titles[group.Windows[i]] = $"{group.Windows[i].Title} {suffix}";
            }
            return titles.GetValueOrDefault(window, window.Title);
        };
    }

    private void FocusMatch(TaskbarGroupViewModel group, int index)
    {
        var target = group.Windows[index];
        FocusCard(target, _vm.ActivateTaskbarWindowCommand);
        var label = _cards.ContainerFromItem(target)?.GetVisualDescendants().OfType<WindowPathLabel>().FirstOrDefault();
        if (label != null && (label.Text != target.Title || label.TextLayout.TextLines.Any(line => line.HasCollapsed)))
            label.Match = _titleSearch.RevealMatch(target.Title, group.Windows.Select(item => item.Title), label);
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _enterHeld = false;
        if (e.Key != Key.Space || !_suppressSpace) return;
        _suppressSpace = false;
        // Focus moved during key-down. The new button must not click on the opener's release.
        if (_panel.IsKeyboardFocusWithin) e.Handled = true;
    }

    private void OpenKeyboardPreview(TaskbarGroupViewModel group, KeyEventArgs e)
    {
        _vm.ShowTaskbarPreview(group);
        if (!ReferenceEquals(_vm.OpenTaskbarGroup, group)) return;
        _panel.UpdateLayout();
        if (group.PreferredWindow is not { } selected) return;
        _suppressSpace = e.Key == Key.Space;
        _enterHeld = e.Key == Key.Enter;
        FocusCard(selected, _vm.ActivateTaskbarWindowCommand);
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Repeated key-down events still belong to the opener or the previous card's close action.
        if (_panel.IsKeyboardFocusWithin && (e.Key == Key.Space && _suppressSpace || e.Key == Key.Enter && _enterHeld))
        {
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Up && e.Source is Button opener &&
            _buttons.TryGetValue(opener, out var group) && group.WindowCount > 0)
        {
            opener.BringIntoView();
            opener.FindAncestorOfType<ScrollViewer>()?.UpdateLayout();
            OpenKeyboardPreview(group, e);
            return;
        }

        if (!_panel.IsVisible)
        {
            // A delayed preview owns no focus. Leave Escape available to the active app.
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None) CancelPendingHover();
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None &&
            (e.Key == Key.Escape || (e.Key == Key.Down && _panel.IsKeyboardFocusWithin)))
        {
            var openerToRestore = _panel.IsKeyboardFocusWithin ? _anchor : null;
            Dismiss(e.Key == Key.Down ? "key.down" : "key.escape");
            openerToRestore?.Focus(NavigationMethod.Tab);
            e.Handled = true;
            return;
        }

        if (!_panel.IsKeyboardFocusWithin || _vm.OpenTaskbarGroup is not { } current) return;
        if ((e.KeyModifiers != KeyModifiers.None || _missedSearch != null) && e.Key is Key.Enter or Key.Space)
        {
            // Ignore repeats until release even if the modifier is released first.
            if (e.Key == Key.Enter) _enterHeld = true;
            else _suppressSpace = true;
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Tab)
        {
            if (e.KeyModifiers != KeyModifiers.None && !(e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift))
            {
                e.Handled = true;
                return;
            }
            _titleSearch.Reset();
            SetMissedSearch(null);
        }
        _keyboardMode = true;
        if (e.Source is not Button { CommandParameter: ManagedWindow window } button) return;
        if (e.Key == Key.Enter && ReferenceEquals(button.Command, _vm.CloseTaskbarWindowCommand))
            _enterHeld = true;
        var index = current.Windows.IndexOf(window);
        if (index < 0) return;
        if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None &&
            ReferenceEquals(button.Command, _vm.ActivateTaskbarWindowCommand))
        {
            if (!_titleSearch.TryCorrect(current.Windows, SearchTitles(current), index, out var corrected))
            {
                if (_missedSearch == null) return;
                _titleSearch.Reset();
            }
            if (!_titleSearch.HasMissedQuery) SetMissedSearch(null);
            if (corrected >= 0) FocusMatch(current, corrected);
            else if (_cards.ContainerFromItem(window)?.GetVisualDescendants().OfType<WindowPathLabel>().FirstOrDefault() is { } label)
                label.Match = null;
            e.Handled = true;
            return;
        }
        if (_titleSearch.IsCycleShortcut(e.Key, e.KeyModifiers) &&
            ReferenceEquals(button.Command, _vm.ActivateTaskbarWindowCommand))
        {
            var match = _titleSearch.FindNext(current.Windows, SearchTitles(current),
                index, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            if (match >= 0) FocusMatch(current, match);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        var last = current.WindowCount - 1;
        // Keep one card in common between pages, even when resizing the open strip.
        var visible = (int)((_previewScroll.Viewport.Width + CardSpacing) / (CardWidth + CardSpacing));
        var page = Math.Max(1, visible - 1);
        var next = e.Key switch
        {
            Key.Left => Math.Max(0, index - 1),
            Key.Right => Math.Min(last, index + 1),
            Key.PageUp => Math.Max(0, index - page),
            Key.PageDown => Math.Min(last, index + page),
            Key.Home => 0,
            Key.End => last,
            _ => -1,
        };
        if (next < 0) return;
        FocusCard(current.Windows[next], button.Command);
        e.Handled = true;
    }

    private void RevealFocusedPreview(object? sender, ScrollChangedEventArgs e)
    {
        // Offset-only changes are deliberate scrolling, not a reason to move the viewport back.
        if (!_keyboardMode || !_panel.IsKeyboardFocusWithin ||
            (e.ViewportDelta == default && e.ExtentDelta == default)) return;
        if (TopLevel.GetTopLevel(_panel)?.FocusManager?.GetFocusedElement() is Button { CommandParameter: ManagedWindow window })
            _cards.ContainerFromItem(window)?.BringIntoView();
    }

    private void FocusCard(ManagedWindow window, System.Windows.Input.ICommand? command)
    {
        var button = _cards.GetVisualDescendants().OfType<Button>().FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Command, command) && ReferenceEquals(candidate.CommandParameter, window));
        if (button is null) return;
        _keyboardMode = true;
        _close.Stop();
        button.Focus(NavigationMethod.Tab);
        _cards.ContainerFromItem(window)?.BringIntoView();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _window = TopLevel.GetTopLevel(Host) as Window;
        if (_window is not null)
        {
            _window.Deactivated += OnDeactivated;
            _window.Activated += OnActivated;
            _window.PointerExited += OnWindowPointerExited;
            _window.AddHandler(InputElement.PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            _window.AddHandler(InputElement.PointerPressedEvent, OnWindowPointerButton, RoutingStrategies.Tunnel, handledEventsToo: true);
            _window.AddHandler(InputElement.PointerReleasedEvent, OnWindowPointerButton, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        Trace("view.attached");
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        Trace("view.detached");
        UnsubscribeWindow();
        _window = null;
        Dismiss("view.detached");
    }

    private void OnActivated(object? sender, EventArgs e) => Trace("host.activated");
    private void OnDeactivated(object? sender, EventArgs e) => Dismiss("host.deactivated");

    public void Dismiss(string reason = "shell.deactivate")
    {
        Trace("dismiss.begin", new { reason });
        ResetTimers();
        _anchor = null;
        _vm.CloseTaskbarPreviewCommand.Execute(null);
        Trace("dismiss.end", new { reason });
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        RememberPointer(e);
        if (_hoveredButton is { } hovered && _pointerPosition is { } point && !ContainsPointer(hovered, point))
        {
            _hoveredButton = null;
            if (_pending == hovered) CancelPendingHover();
        }
        if (_panel.IsVisible)
        {
            if (IsPointerInHoverRegion()) _close.Stop();
            else if (!_close.IsEnabled) ScheduleClose("pointer.outside");
        }
        var now = _traceClock.ElapsedMilliseconds;
        if ((_pending is null && !_panel.IsVisible && now > _observeUntil) || now - _lastPointerTrace < 250) return;
        _lastPointerTrace = now;
        TracePointer("host.pointerMove", e, observe: false);
    }

    private void OnWindowPointerButton(object? sender, PointerEventArgs e)
    {
        RememberPointer(e);
        if (_pending is null && !_panel.IsVisible && _traceClock.ElapsedMilliseconds > _observeUntil) return;
        if (e is PointerPressedEventArgs) _keyboardMode = false;
        TracePointer(e is PointerPressedEventArgs ? "host.press" : "host.release", e);
    }

    private void RememberPointer(PointerEventArgs e)
    {
        _pointerPositionKnown = true;
        _pointerPosition = e.GetPosition(Host);
    }

    private void OnWindowPointerExited(object? sender, PointerEventArgs e)
    {
        // A native leave can carry the last in-window coordinates; don't keep that
        // position alive. A subsequent in-window move will establish it again.
        _pointerPositionKnown = true;
        _pointerPosition = null;
        _hoveredButton = null;
        CancelPendingHover();
        TracePointer("host.pointerExit", e);
        ScheduleClose("host.pointerExit");
    }

    private static string? Describe(object? value) => value is null ? null
        : $"{value.GetType().Name}#{RuntimeHelpers.GetHashCode(value):x}";

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    private string? AppFor(Button? button) => button is not null && _buttons.TryGetValue(button, out var group) ? group.AppId.ToString() : null;

    private void TracePointer(string eventName, PointerEventArgs e, object? details = null, bool observe = true)
    {
        var point = e.GetPosition(Host);
        var ancestry = e.Source is Visual source ? source.GetVisualAncestors().Prepend(source).ToArray() : null;
        Trace(eventName, new
        {
            x = Finite(point.X), y = Finite(point.Y), source = Describe(e.Source),
            sourcePath = ancestry?.Take(10).Select(Describe).ToArray(),
            sourceInPanel = ancestry?.Contains(_panel),
            captured = Describe(e.Pointer.Captured), e.Handled, details,
        }, observe);
    }

    private void Trace(string eventName, object? details = null, bool observe = true)
    {
        if (observe) _observeUntil = _traceClock.ElapsedMilliseconds + 10000;
        TaskbarPreviewDiagnostics.Record(eventName, new
        {
            view = Describe(this),
            group = _vm.OpenTaskbarGroup?.AppId.ToString(),
            windows = _vm.OpenTaskbarGroup?.WindowCount,
            visible = _panel.IsVisible,
            pending = Describe(_pending), pendingApp = AppFor(_pending),
            anchor = Describe(_anchor), anchorApp = AppFor(_anchor),
            timers = new { open = _open.IsEnabled, close = _close.IsEnabled, refresh = _refresh.IsEnabled },
            hovered = new { panel = _panel.IsPointerOver, bridge = _hoverBridge.IsPointerOver, anchor = _anchor?.IsPointerOver, pending = _pending?.IsPointerOver },
            pointer = new { known = _pointerPositionKnown, x = _pointerPosition?.X, y = _pointerPosition?.Y, inside = IsPointerInHoverRegion() },
            host = new { _root.IsVisible, _root.IsHitTestVisible, _root.IsEnabled, active = _window?.IsActive, scale = _window?.RenderScaling, focus = Describe(_window?.FocusManager?.GetFocusedElement()) },
            panel = new { x = _lastPanelPosition?.X, y = _lastPanelPosition?.Y, width = _panel.Bounds.Width, height = _panel.Bounds.Height },
            bridge = new { x = Finite(Canvas.GetLeft(_hoverBridge)), y = Finite(Canvas.GetTop(_hoverBridge)), width = _hoverBridge.Bounds.Width, height = _hoverBridge.Bounds.Height },
            details,
        });
    }

    private void UnsubscribeWindow()
    {
        if (_window is null) return;
        _window.Deactivated -= OnDeactivated;
        _window.Activated -= OnActivated;
        _window.PointerExited -= OnWindowPointerExited;
        _window.RemoveHandler(InputElement.PointerMovedEvent, OnWindowPointerMoved);
        _window.RemoveHandler(InputElement.PointerPressedEvent, OnWindowPointerButton);
        _window.RemoveHandler(InputElement.PointerReleasedEvent, OnWindowPointerButton);
    }

    private void ResetTimers()
    {
        _open.Stop();
        _close.Stop();
        _refresh.Stop();
        _pending = null;
    }

    public void Dispose()
    {
        Dismiss("view.dispose");
        UnsubscribeWindow();
        _vm.PropertyChanged -= OnStateChanged;
        _hoverBridge.PointerEntered -= OnPanelEntered;
        _hoverBridge.PointerExited -= OnPanelExited;
        _panel.PointerEntered -= OnPanelEntered;
        _panel.PointerExited -= OnPanelExited;
        _root.RemoveHandler(InputElement.PointerPressedEvent, OnRootPressed);
        _root.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        _root.RemoveHandler(InputElement.KeyUpEvent, OnKeyUp);
        Host.SizeChanged -= OnHostSizeChanged;
        _panel.SizeChanged -= OnHostSizeChanged;
        _previewScroll.ScrollChanged -= RevealFocusedPreview;
        Host.AttachedToVisualTree -= OnAttached;
        Host.DetachedFromVisualTree -= OnDetached;
        _open.Tick -= OnOpen;
        _close.Tick -= OnClose;
        _refresh.Tick -= OnRefresh;
        _buttons.Clear();
    }
}
