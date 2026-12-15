using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using RelaxKonOS.Core.Input;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Core.Windows;
using RelaxKonOS.UI.Themes.SystemStyle;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using Point = RelaxKonOS.Core.Primitives.Point;
using WindowState = RelaxKonOS.Core.Windows.WindowState;

namespace RelaxKonOS.WindowManager;

/// <summary>
/// A desktop window rendered inside the shell's window host canvas. Handles its own
/// pointer-driven move / resize / focus interactions and delegates state authority to
/// the <see cref="WindowManager"/> via events.
/// </summary>
public class RemoteWindow : TemplatedControl
{
    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<RemoteWindow, object?>(nameof(Content));

    // ----- Host title-bar content slots -----
    //
    // An application contributes *roles*, never columns. The host template decides where each role
    // lands, exactly as it already does for PART_WindowIcon / PART_TitleText / PART_WindowControls,
    // and the active chrome recipe redeploys them all together. That is what keeps "where do the
    // caption buttons sit" a host decision: a new recipe is one host rule, and every application
    // that hands over the same roles follows it without being touched.

    /// <summary>
    /// Leading identity block in the host title bar (typically a back action and the window's own
    /// title). Rendered immediately after the caption cluster on recipes whose buttons lead, and
    /// against the leading edge on the rest.
    /// </summary>
    public static readonly StyledProperty<Control?> HeaderLeadingProperty =
        AvaloniaProperty.Register<RemoteWindow, Control?>(nameof(HeaderLeading));

    /// <summary>
    /// Centrally anchored block in the host title bar, rendered in the title bar's flexible column
    /// (a search field or a document command centre). When tabs are also present, the host gives
    /// them a separate row so both roles remain reachable.
    /// </summary>
    public static readonly StyledProperty<Control?> HeaderCenterProperty =
        AvaloniaProperty.Register<RemoteWindow, Control?>(nameof(HeaderCenter));

    /// <summary>
    /// Trailing block in the host title bar, rendered just before the caption buttons on recipes
    /// whose buttons trail (a status pill, a branch selector, a refresh action).
    /// </summary>
    public static readonly StyledProperty<Control?> HeaderTrailingProperty =
        AvaloniaProperty.Register<RemoteWindow, Control?>(nameof(HeaderTrailing));

    /// <summary>
    /// The window's tab strip, rendered in the title bar's flexible column so it starts after
    /// whatever the recipe put in the leading cells and stops before the trailing ones. Declaring it
    /// is the whole contract: the host decides whether those tabs are drawn inline in the bar or
    /// pushed onto a row of their own, which is exactly the difference between how a tabbed window
    /// looks on each platform. The strip sizes itself from the <c>WindowTabHeight</c> token rather
    /// than a literal, so its proportions stay a style decision.
    /// </summary>
    public static readonly StyledProperty<Control?> HeaderTabsProperty =
        AvaloniaProperty.Register<RemoteWindow, Control?>(nameof(HeaderTabs));

    public Control? HeaderLeading
    {
        get => GetValue(HeaderLeadingProperty);
        set => SetValue(HeaderLeadingProperty, value);
    }

    public Control? HeaderCenter
    {
        get => GetValue(HeaderCenterProperty);
        set => SetValue(HeaderCenterProperty, value);
    }

    public Control? HeaderTrailing
    {
        get => GetValue(HeaderTrailingProperty);
        set => SetValue(HeaderTrailingProperty, value);
    }

    public Control? HeaderTabs
    {
        get => GetValue(HeaderTabsProperty);
        set => SetValue(HeaderTabsProperty, value);
    }

    /// <summary>Navigation/address/search toolbar. The host places it below the caption row on
    /// Windows-like chrome and inside that row on macOS-like chrome, with tabs below it.</summary>
    public static readonly StyledProperty<Control?> HeaderToolbarProperty =
        AvaloniaProperty.Register<RemoteWindow, Control?>(nameof(HeaderToolbar));

    public Control? HeaderToolbar
    {
        get => GetValue(HeaderToolbarProperty);
        set => SetValue(HeaderToolbarProperty, value);
    }

    public static readonly StyledProperty<bool> ShowShadowProperty =
        AvaloniaProperty.Register<RemoteWindow, bool>(nameof(ShowShadow), true);

    public static readonly StyledProperty<bool> ShowContentWhileDraggingProperty =
        AvaloniaProperty.Register<RemoteWindow, bool>(nameof(ShowContentWhileDragging), true);

    /// <summary>
    /// The active <c>WindowChromeRecipe</c>, mirrored from the host's style resource so the
    /// template can pick a chrome variant. This is the only place the window manager reads a
    /// style decision, and it reads a *recipe selector*, never a colour or a style id: an
    /// application can never influence where the host caption buttons sit.
    /// </summary>
    private static readonly StyledProperty<object?> ChromeRecipeProperty =
        AvaloniaProperty.Register<RemoteWindow, object?>("ChromeRecipe");

    private static readonly string[] ChromePseudoClasses =
    [
        ":chrome-caption-buttons-right",
        ":chrome-traffic-lights-left",
        ":chrome-headerbar-right",
    ];

    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    public bool ShowShadow
    {
        get => GetValue(ShowShadowProperty);
        set => SetValue(ShowShadowProperty, value);
    }

    public bool ShowContentWhileDragging
    {
        get => GetValue(ShowContentWhileDraggingProperty);
        set => SetValue(ShowContentWhileDraggingProperty, value);
    }

    private Border? _titleDrag;
    private Grid? _resizeLayer;
    private ContentPresenter? _contentHost;
    private ContextMenu? _windowMenu;
    private ContextMenu? _fullScreenMenu;

    private readonly Dictionary<ResizeEdge, Border> _resizeBorders = new();

    private bool _dragging;
    private Point? _tiledPress;
    private Point _dragStart;
    private Rect _dragStartBounds;

    private bool _resizing;
    private ResizeEdge _resizeEdge;
    private Point _resizeStart;
    private Rect _resizeStartBounds;
    private readonly HashSet<RemoteKey> _pressedKeys = [];
    private TopLevel? _keyReleaseRoot;

    /// <summary>Raised while the user drags the title bar. Carries the press-time bounds and current delta.</summary>
    public event EventHandler<DragBoundsEventArgs>? DragRequested;

    /// <summary>Raised while the user resizes from an edge. Carries the edge, press-time bounds and current delta.</summary>
    public event EventHandler<ResizeBoundsEventArgs>? ResizeRequested;

    /// <summary>Raised when the window should be brought to the front.</summary>
    public event EventHandler? FocusRequested;

    /// <summary>
    /// Raised when a pointer-driven move or resize begins. Hosts containing native child
    /// windows (for example WebView) can temporarily suspend them while the managed window
    /// is changing bounds.
    /// </summary>
    public event EventHandler? BoundsInteractionStarted;

    /// <summary>Raised when the current pointer-driven move or resize has ended.</summary>
    public event EventHandler? BoundsInteractionCompleted;

    static RemoteWindow()
    {
        // Any one slot puts the title bar into its fused form: the host icon and its own title text
        // are replaced by the application's blocks, and the chrome recipe lays all of them out.
        HeaderLeadingProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateCustomTitleContent());
        HeaderCenterProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateCustomTitleContent());
        HeaderTrailingProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateCustomTitleContent());
        HeaderTabsProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateCustomTitleContent());
        HeaderToolbarProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateCustomTitleContent());
        ShowShadowProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateVisualEffects());
        ShowContentWhileDraggingProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateVisualEffects());
        ChromeRecipeProperty.Changed.AddClassHandler<RemoteWindow>((window, _) => window.UpdateChromeRecipe());
    }

    public RemoteWindow()
    {
        Focusable = true;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        KeyDown += OnKeyDown;
        KeyUp += OnKeyUp;
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is Control control && control != this)
            {
                _lastChildFocus = new(control);
                _draftSelection = null;
            }
            if (e.NavigationMethod != NavigationMethod.Pointer || e.Source is not Button { Name: "PART_Close" })
                _beforeCaptionClose = null;
        }, handledEventsToo: true);

        // Task buttons take focus before minimizing. LostFocus is too late because
        // TextBox has already collapsed the selection by then.
        AddHandler(LosingFocusEvent, (_, e) =>
        {
            if (e.OldFocusedElement is TextBox box &&
                _lastChildFocus?.TryGetTarget(out var child) == true && child == box)
                RememberEditor(box);
        }, handledEventsToo: true);

        // Child controls commonly handle pointer presses. Focus must run before them, otherwise
        // clicking a background window's input, tab or file list never raises that window.
        AddHandler(PointerPressedEvent, OnRootPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A window is an input boundary. A context request the application and the window chrome
        // did not claim stops here: shells own their desktop menu on a surface the window host is
        // nested in, so letting the request bubble would answer a right click inside an
        // application with the wallpaper's menu, and would also clear the desktop selection.
        AddHandler(ContextRequestedEvent, OnContextRequested, RoutingStrategies.Bubble, handledEventsToo: true);
        AttachedToVisualTree += (_, _) =>
        {
            _keyReleaseRoot = TopLevel.GetTopLevel(this);
            _keyReleaseRoot?.AddHandler(KeyUpEvent, OnHostKeyReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _keyReleaseRoot?.RemoveHandler(KeyUpEvent, OnHostKeyReleased);
            _keyReleaseRoot = null;
            _fullScreenMenu?.Close();
            _pressedKeys.Clear();
        };
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        // Live-mirror the host's window-chrome recipe. A resource observable (rather than a one-off
        // lookup) means windows already on screen re-chrome when the user switches system style.
        Bind(ChromeRecipeProperty, this.GetResourceObservable(SystemStyleRecipeKeys.WindowChrome));

        _titleDrag = e.NameScope.Find<Border>("PART_TitleBar");
        _resizeLayer = e.NameScope.Find<Grid>("PART_ResizeLayer");
        _contentHost = e.NameScope.Find<ContentPresenter>("PART_ContentHost");

        if (_titleDrag != null)
        {
            _titleDrag.PointerPressed += OnTitleDragPressed;
            _titleDrag.PointerMoved += OnTitleDragMoved;
            _titleDrag.PointerReleased += OnTitleDragReleased;
            _titleDrag.PointerCaptureLost += OnPointerCaptureLost;
            _titleDrag.DoubleTapped += OnTitleDragDoubleTapped;
            _windowMenu = CreateWindowMenu();
            _titleDrag.ContextMenu = _windowMenu;
        }

        foreach (var (edge, name) in new[]
        {
            (ResizeEdge.NorthWest, "PART_ResizeNW"),
            (ResizeEdge.North, "PART_ResizeN"),
            (ResizeEdge.NorthEast, "PART_ResizeNE"),
            (ResizeEdge.West, "PART_ResizeW"),
            (ResizeEdge.East, "PART_ResizeE"),
            (ResizeEdge.SouthWest, "PART_ResizeSW"),
            (ResizeEdge.South, "PART_ResizeS"),
            (ResizeEdge.SouthEast, "PART_ResizeSE"),
        })
        {
            var border = e.NameScope.Find<Border>(name);
            if (border != null)
            {
                _resizeBorders[edge] = border;
                var capturedEdge = edge;
                border.PointerPressed += (s, ev) => OnResizePressed(capturedEdge, ev);
                border.PointerMoved += (s, ev) => OnResizeMoved(ev);
                border.PointerReleased += (s, ev) => OnResizeReleased(ev);
                border.PointerCaptureLost += OnPointerCaptureLost;
            }
        }

        UpdateResizeLayer();
        UpdateVisualEffects();
    }

    private WeakReference<Control>? _lastChildFocus;
    private WeakReference<Control>? _beforeCaptionClose;

    private (WeakReference<string> Text, int Start, int End)? _draftSelection;

    internal void RememberSelection()
    {
        if (_lastChildFocus?.TryGetTarget(out var child) == true && child is TextBox { IsFocused: true } box)
            RememberEditor(box);
    }

    private void RememberEditor(TextBox box)
    {
        _draftSelection = box.Text is { } text
            ? (new WeakReference<string>(text), box.SelectionStart, box.SelectionEnd) : null;
    }

    internal void FocusContent()
    {
        if (IsKeyboardFocusWithin) return;
        var selection = _draftSelection;
        _draftSelection = null;
        // Never reactivate a caption command or a control from a replaced page.
        if (_lastChildFocus?.TryGetTarget(out var child) != true || Content is not Control content ||
            !this.IsVisualAncestorOf(child) || (child != content && !content.IsVisualAncestorOf(child)) ||
            !child.IsEffectivelyEnabled || !child.IsEffectivelyVisible || !child.Focus())
        {
            Focus();
            return;
        }
        if (child is TextBox box && selection is { } saved &&
            saved.Text.TryGetTarget(out var text) && ReferenceEquals(text, box.Text))
        {
            if (saved.Start == saved.End) box.CaretIndex = saved.Start;
            box.SelectionStart = saved.Start;
            box.SelectionEnd = saved.End;
        }
    }

    internal Control? ModalOpener(bool closing)
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        if (focused is Button { Name: "PART_Close" } button && button.TemplatedParent == this
            && _beforeCaptionClose?.TryGetTarget(out var previous) == true && this.IsVisualAncestorOf(previous))
            return previous;
        // The taskbar or overview may have borrowed focus before requesting close.
        if (closing && (focused is null || !this.IsVisualAncestorOf(focused))
            && _lastChildFocus?.TryGetTarget(out var child) == true && this.IsVisualAncestorOf(child))
            return child;
        return focused;
    }

    private void OnRootPressed(object? sender, PointerPressedEventArgs e)
    {
        // Pointer focus moves to the caption before its command opens a modal.
        // Keyboard activation should still return to the caption itself.
        _beforeCaptionClose = null;
        if (e.Source is Visual source
            && source.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault() is { Name: "PART_Close" } close
            && close.TemplatedParent == this
            && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control focused
            && focused != close && this.IsVisualAncestorOf(focused))
            _beforeCaptionClose = new(focused);

        // Activate an inactive window before its child handles the click. Re-activating an
        // already active window would focus the frame and blur inputs such as the address draft.
        if (ViewModel?.IsActive != true) FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Ends the desktop's menus at the window's edge. An application that wants a context menu
    /// opens it from its own control, which handles the request before it reaches this window.
    /// </summary>
    private static void OnContextRequested(object? sender, ContextRequestedEventArgs e) => e.Handled = true;

    /// <summary>
    /// The window menu a title bar offers on every platform. It carries only the caption actions the
    /// chrome already owns, so it needs no application contract and no strings of its own, and it is
    /// rebuilt on each open so the maximize/restore pair follows the current state and language.
    /// Moving and resizing are deliberately absent: this shell moves and resizes with the pointer,
    /// and an entry that started a keyboard-driven modal loop nobody implemented would be a lie.
    /// </summary>
    private ContextMenu CreateWindowMenu()
    {
        var menu = new ContextMenu();
        // Alt+Space can transfer focus to a separate popup before Space is released.
        menu.AddHandler(KeyUpEvent, OnHostKeyReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        menu.Opening += (_, _) =>
        {
            menu.Placement = PlacementMode.Pointer;
            menu.ItemsSource = BuildWindowMenuItems();
        };
        return menu;
    }

    /// <summary>
    /// Opens the window menu without a pointer, for the platform's keyboard gesture (Alt+Space).
    /// A titled window hangs it under the caption, the same edge the title bar's own click uses; a
    /// full-screen window has no caption, so the menu takes the leading corner instead, which is
    /// where the platform puts it there too.
    /// </summary>
    public void OpenWindowMenu()
    {
        if (_windowMenu is null) return;

        if (_titleDrag is { IsEffectivelyVisible: true } titleBar)
        {
            OpenWindowMenuAt(_windowMenu, titleBar, PlacementMode.BottomEdgeAlignedLeft);
            return;
        }

        // The caption menu is attached to the title bar and cannot be opened on a different control.
        _fullScreenMenu ??= CreateWindowMenu();
        OpenWindowMenuAt(_fullScreenMenu, (Control?)_contentHost ?? this, PlacementMode.TopEdgeAlignedLeft);
    }

    private void OpenWindowMenuAt(ContextMenu menu, Control anchor, PlacementMode placement)
    {
        // Programmatic Open skips the context-request Opening event.
        if (menu.IsOpen) return;
        menu.ItemsSource = BuildWindowMenuItems();
        menu.Placement = placement;
        menu.Open(anchor);
        // Leave focus on the menu itself when the only available command is Close.
        menu.Items.OfType<MenuItem>().FirstOrDefault(item =>
            item.IsVisible && item.IsEnabled && item.Command != ViewModel?.CloseCommand)?.Focus(NavigationMethod.Tab);
    }

    private object[] BuildWindowMenuItems()
    {
        if (ViewModel is not { } window) return [];

        var labels = WindowCaptionLabels.Current;
        var restore = window.IsMaximized || window.IsFullScreen;
        var snapped = !restore && window.Snap.HasValue;
        var showSnap = window.CanResize && window.CanMaximize && !window.IsModalDialog && !window.IsFullScreen;
        MenuItem SnapItem(string label, bool right) => new()
        {
            Header = label, IsVisible = showSnap,
            IsEnabled = window.CanSnap?.Invoke() == true && (!snapped || window.Snap?.Right != right),
            Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => window.Arrange?.Invoke(right)),
        };
        return
        [
            new MenuItem
            {
                Header = labels.Restore,
                Command = snapped ? new CommunityToolkit.Mvvm.Input.RelayCommand(() => window.Arrange?.Invoke(null))
                    : window.ToggleMaximizeCommand,
                IsVisible = restore || snapped, IsEnabled = snapped || window.IsFullScreen || window.CanMaximize,
            },
            new MenuItem
            {
                Header = labels.Maximize, Command = window.ToggleMaximizeCommand,
                IsVisible = !restore, IsEnabled = window.CanMaximize,
            },
            new MenuItem { Header = labels.Minimize, Command = window.MinimizeCommand, IsEnabled = window.CanMinimize },
            new Separator { IsVisible = showSnap },
            SnapItem(labels.SnapLeft, false),
            SnapItem(labels.SnapRight, true),
            new Separator(),
            new MenuItem { Header = labels.Close, Command = window.CloseCommand },
        ];
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ViewModel is null)
            return;

        var key = new RemoteKey(e.Key.ToString());
        var input = new RemoteKeyEventArgs(key, ToRemoteModifiers(e.KeyModifiers), !_pressedKeys.Add(key));
        ViewModel.RaiseKeyDown(input);
        if (input.Handled)
            e.Handled = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ViewModel is null)
            return;

        var key = new RemoteKey(e.Key.ToString());
        _pressedKeys.Remove(key);
        var input = new RemoteKeyEventArgs(key, ToRemoteModifiers(e.KeyModifiers));
        ViewModel.RaiseKeyUp(input);
        if (input.Handled)
            e.Handled = true;
    }

    // Loading can disable the focused control before the physical key is released. Track that
    // release at the top level even when it is handled or routed outside this managed window.
    // Application key-up delivery still follows the normal unhandled bubbling contract above.
    private void OnHostKeyReleased(object? sender, KeyEventArgs e)
        => _pressedKeys.Remove(new RemoteKey(e.Key.ToString()));

    private ManagedWindow? ViewModel => DataContext as ManagedWindow;

    private void OnTitleDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsTitleControl(e.Source)) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        FocusRequested?.Invoke(this, EventArgs.Empty);

        if (ViewModel?.State == WindowState.FullScreen) return;

        _dragStart = ToCore(e.GetPosition(null));
        _dragStartBounds = CurrentBounds();
        if (ViewModel is { } window && (window.IsMaximized || window.Snap.HasValue))
        {
            if (!window.CanMaximize) return;
            _tiledPress = ToCore(e.GetPosition(this));
        }
        e.Pointer.Capture(_titleDrag!);
        if (_tiledPress is null) BeginTitleDrag();
    }

    private void BeginTitleDrag()
    {
        _dragging = true;
        UpdateVisualEffects();
        BoundsInteractionStarted?.Invoke(this, EventArgs.Empty);
    }

    private void OnTitleDragMoved(object? sender, PointerEventArgs e)
    {
        var delta = ToCore(e.GetPosition(null)) - _dragStart;
        if (_tiledPress is { } press)
        {
            // Let a click or double click finish without moving or hiding the window.
            if (Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) < 6) return;
            if (ViewModel is not { CanMaximize: true } window ||
                !(window.IsMaximized || window.State == WindowState.Normal && window.Snap.HasValue)) return;

            _tiledPress = null;
            // A maximized window may itself have been snapped. Drag directly to its floating size.
            var restored = window.Snap?.Original ?? window.Info.RestoreBounds;
            var fraction = Math.Clamp(press.X / Math.Max(1, _dragStartBounds.Width), 0, 1);
            var left = _dragStartBounds.X + press.X - fraction * restored.Width;
            _dragStartBounds = restored.WithPosition(new Point(left, _dragStartBounds.Y));
            if (window.IsMaximized) window.ToggleMaximizeCommand.Execute(null);
            BeginTitleDrag();
        }
        if (!_dragging) return;

        DragRequested?.Invoke(this, new DragBoundsEventArgs(_dragStartBounds, delta));
    }

    private void OnTitleDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging && _tiledPress is null) return;

        EndBoundsInteraction();
        e.Pointer.Capture(null);
    }

    private void OnTitleDragDoubleTapped(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsTitleControl(e.Source)) return;
        if (ViewModel?.CanMaximize == true)
            ViewModel.ToggleMaximizeCommand.Execute(null);
    }
    private static bool IsTitleControl(object? source) => source is Visual visual
        && visual.GetSelfAndVisualAncestors().TakeWhile(parent => parent is not RemoteWindow)
            .OfType<Control>().Any(control => control.Focusable);

    private void OnResizePressed(ResizeEdge edge, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        var vm = ViewModel;
        if (vm is not { CanResize: true } || vm.State is WindowState.Maximized or WindowState.FullScreen)
            return;

        FocusRequested?.Invoke(this, EventArgs.Empty);

        _resizing = true;
        UpdateVisualEffects();
        _resizeEdge = edge;
        _resizeStart = ToCore(e.GetPosition(null));
        _resizeStartBounds = CurrentBounds();

        if (_resizeBorders.TryGetValue(edge, out var border))
            e.Pointer.Capture(border);

        BoundsInteractionStarted?.Invoke(this, EventArgs.Empty);
    }

    private void OnResizeMoved(PointerEventArgs e)
    {
        if (!_resizing)
            return;

        var delta = ToCore(e.GetPosition(null)) - _resizeStart;
        ResizeRequested?.Invoke(this, new ResizeBoundsEventArgs(_resizeEdge, _resizeStartBounds, delta));
    }

    private void OnResizeReleased(PointerReleasedEventArgs e)
    {
        if (!_resizing)
            return;
        EndBoundsInteraction();
        e.Pointer.Capture(null);
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        => EndBoundsInteraction();

    private void EndBoundsInteraction()
    {
        _tiledPress = null;
        if (!_dragging && !_resizing)
            return;

        _dragging = false;
        _resizing = false;
        UpdateVisualEffects();
        BoundsInteractionCompleted?.Invoke(this, EventArgs.Empty);
    }

    private Rect CurrentBounds()
    {
        var left = Canvas.GetLeft(this);
        var top = Canvas.GetTop(this);
        if (double.IsNaN(left)) left = Bounds.X;
        if (double.IsNaN(top)) top = Bounds.Y;

        var w = Bounds.Width > 0 ? Bounds.Width : Width;
        var h = Bounds.Height > 0 ? Bounds.Height : Height;
        return new Rect(left, top, w, h);
    }

    private static Point ToCore(Avalonia.Point p) => new(p.X, p.Y);

    // ----- Called by WindowManager to apply authoritative state -----

    internal void ApplyBounds(Rect bounds)
    {
        UpdateFrameState();
        Canvas.SetLeft(this, bounds.X);
        Canvas.SetTop(this, bounds.Y);
        Width = bounds.Width;
        Height = bounds.Height;
    }

    internal void ApplyState(WindowState state)
    {
        IsVisible = state != WindowState.Minimized;
        PseudoClasses.Set(":fullscreen", state == WindowState.FullScreen);
        UpdateFrameState();
        UpdateResizeLayer();
    }

    internal void SetActive(bool active)
    {
        PseudoClasses.Set(":active", active);
        if (!active)
            _pressedKeys.Clear();
    }

    private void UpdateResizeLayer()
    {
        if (_resizeLayer == null)
            return;

        var vm = ViewModel;
        var canResize = vm?.CanResize ?? true;
        var normal = vm?.State == WindowState.Normal;
        _resizeLayer.IsVisible = canResize && normal;
    }

    private void UpdateFrameState()
    {
        var tiled = ViewModel is { IsMaximized: true } or { IsFullScreen: true } or { Snap: not null };
        PseudoClasses.Set(":tiled", tiled);
        PseudoClasses.Set(":shadow", ShowShadow && !tiled);
    }

    private void UpdateVisualEffects()
    {
        UpdateFrameState();
        if (_contentHost is not null)
            _contentHost.Opacity = ShowContentWhileDragging || (!_dragging && !_resizing) ? 1 : 0;
    }

    /// <summary>True when at least one application block is present in the host title bar.</summary>
    public bool HasTitleBarContent =>
        HeaderLeading is not null || HeaderCenter is not null || HeaderTrailing is not null || HeaderTabs is not null || HeaderToolbar is not null;

    /// <summary>Derives header structure from declared roles and the active chrome recipe.</summary>
    private void UpdateCustomTitleContent()
    {
        PseudoClasses.Set(":custom-title-content", HasTitleBarContent);
        PseudoClasses.Set(":header-tabs", HeaderTabs is not null);
        PseudoClasses.Set(":header-toolbar", HeaderToolbar is not null);
        var toolbarInCaption = GetValue(ChromeRecipeProperty) as string == WindowChromeRecipes.TrafficLightsLeft
            && HeaderToolbar is not null;
        PseudoClasses.Set(":toolbar-in-caption", toolbarInCaption);
        PseudoClasses.Set(":stacked-tabs", HeaderTabs is not null && (HeaderCenter is not null || toolbarInCaption));
    }

    /// <summary>
    /// Mirrors the recipe value into a pseudo-class. Unknown or missing values clear every chrome
    /// variant, which leaves the default (Windows-like) template in place.
    /// </summary>
    private void UpdateChromeRecipe()
    {
        var recipe = GetValue(ChromeRecipeProperty) as string;
        foreach (var pseudoClass in ChromePseudoClasses)
            PseudoClasses.Set(pseudoClass, false);

        if (!string.IsNullOrEmpty(recipe))
            PseudoClasses.Set(":chrome-" + recipe, true);
        UpdateCustomTitleContent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        UpdateResizeLayer();
    }

    private static RemoteKeyModifiers ToRemoteModifiers(KeyModifiers modifiers)
    {
        var result = RemoteKeyModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Shift)) result |= RemoteKeyModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Control)) result |= RemoteKeyModifiers.Control;
        if (modifiers.HasFlag(KeyModifiers.Alt)) result |= RemoteKeyModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Meta)) result |= RemoteKeyModifiers.Meta;
        return result;
    }
}
