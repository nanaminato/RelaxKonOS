using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using RelaxKonOS.Core.Input;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.ImageViewer;

public partial class ImageViewerView : UserControl
{
    private static readonly Lazy<Bitmap> Icon = new(() =>
    {
        using var stream = typeof(ImageViewerView).Assembly.GetManifestResourceStream("ImageViewer.Icon.png")!;
        return new Bitmap(stream);
    });

    public void AttachWindow(ManagedWindow window)
    {
        if (DataContext is not ImageViewerViewModel viewModel)
            throw new InvalidOperationException("The image viewer requires an ImageViewerViewModel.");

        var pathText = new SelectableTextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var pathPopup = new Flyout
        {
            Content = new ScrollViewer
            {
                Content = pathText, MaxWidth = 280, MaxHeight = 140,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
            }
        };
        pathPopup.Opening += (_, _) => pathText.Text = viewModel.RetryPath;
        pathPopup.Opened += (_, _) => pathText.Focus(NavigationMethod.Tab);
        pathPopup.Closed += (_, _) => pathText.Text = null;
        RetryFileLink.Flyout = ReplacementFileLink.Flyout = pathPopup;
        Header.DataContext = viewModel;
        Header.Attach(window, HeaderActions);
        window.Title = viewModel.ViewerTitle;
        void UpdateZoomChecks()
        {
            var manual = viewModel.HasImage && viewModel.Mode == ImageViewerViewModel.ZoomMode.Manual;
            FitAction.IsChecked = viewModel.HasImage && viewModel.Mode == ImageViewerViewModel.ZoomMode.Fit;
            FitWidthAction.IsChecked = viewModel.HasImage && viewModel.Mode == ImageViewerViewModel.ZoomMode.Width;
            FitHeightAction.IsChecked = viewModel.HasImage && viewModel.Mode == ImageViewerViewModel.ZoomMode.Height;
            ResetZoomAction.IsChecked = manual && viewModel.ZoomPercent == 100;
            foreach (var item in ZoomLevels.Items.OfType<MenuItem>())
                item.IsChecked = manual && item.CommandParameter is int percent && viewModel.ZoomPercent == percent;
        }
        UpdateZoomChecks();
        Button? pickerOrigin = null;
        void SyncPickerFocus()
        {
            if (viewModel.IsPicking)
            {
                pickerOrigin = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button;
                return;
            }
            var origin = pickerOrigin;
            pickerOrigin = null;
            if (origin == null || (origin != OpenImage && origin != RetryImage && origin != RetryReplacement &&
                origin != ImagePermissions && origin != ReplacementPermissions)) return;
            // Wait until the async command and the host picker have restored their controls.
            Dispatcher.UIThread.Post(() =>
            {
                if (!viewModel.CanReadFiles || viewModel.IsPicking || !window.IsActive || !window.IsOnScreen ||
                    window.HasOpenDialog || !origin.IsEffectivelyVisible || !origin.IsEffectivelyEnabled ||
                    TopLevel.GetTopLevel(this) is not { } host || host.FocusManager?.GetFocusedElement() != null) return;
                origin.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ImageViewerViewModel.IsPicking)) SyncPickerFocus();
            if (e.PropertyName == nameof(ImageViewerViewModel.RetryPath) && pathPopup.IsOpen &&
                pathText.Text != viewModel.RetryPath)
            {
                pathText.Text = null;
                pathPopup.Hide();
            }
            if (e.PropertyName == nameof(ImageViewerViewModel.ViewerTitle)) window.Title = viewModel.ViewerTitle;
            if (e.PropertyName is nameof(ImageViewerViewModel.ZoomPercent) or nameof(ImageViewerViewModel.Mode)
                or nameof(ImageViewerViewModel.HasImage)) UpdateZoomChecks();
            if (e.PropertyName is nameof(ImageViewerViewModel.ZoomPercent) or nameof(ImageViewerViewModel.Rotation))
            {
                _finishPan?.Invoke(false);
                if (!_pointerZoom) _wheelRemainder = 0;
            }
        };
        Point? rotationDetail = null;
        Point Center() => new(ImageViewport.Bounds.Width / 2, ImageViewport.Bounds.Height / 2);
        // The rotation binding changes the coordinate transform before layout runs.
        viewModel.ManualRotationStarting += () => rotationDetail = ImageViewport.TranslatePoint(Center(), PreviewImage);
        viewModel.ManualZoomChanged += () =>
        {
            if (rotationDetail is { } detail)
            {
                rotationDetail = null;
                ImageViewport.UpdateLayout();
                if (PreviewImage.TranslatePoint(detail, ImageViewport) is { } position)
                    ImageViewport.Offset += position - Center();
            }
            else if (!_pointerZoom) RestoreZoomAnchor(Center());
        };
        window.KeyDown += (_, e) =>
        {
            if (!e.Handled && e.Key == RemoteKey.Escape && e.Modifiers == RemoteKeyModifiers.None &&
                _finishPan is { } finish)
            {
                finish(true);
                e.Handled = true;
                return;
            }
            if (!e.Handled && viewModel.HasImage && e.Modifiers is RemoteKeyModifiers.Control or RemoteKeyModifiers.Meta &&
                e.Key.Value is "Home" or "End")
            {
                _finishPan?.Invoke(false);
                ImageViewport.Offset = e.Key.Value == "Home" ? default : new Vector(
                    Math.Max(0, ImageViewport.Extent.Width - ImageViewport.Viewport.Width),
                    Math.Max(0, ImageViewport.Extent.Height - ImageViewport.Viewport.Height));
                e.Handled = true;
                return;
            }
            if (!e.Handled && viewModel.HasImage && e.Modifiers is RemoteKeyModifiers.None or RemoteKeyModifiers.Shift)
            {
                var offset = ImageViewport.Offset;
                if (e.Key.Value is "PageUp" or "Prior" or "PageDown" or "Next" or "Home" or "End")
                {
                    var horizontal = e.Modifiers == RemoteKeyModifiers.Shift;
                    var viewport = horizontal ? ImageViewport.Viewport.Width : ImageViewport.Viewport.Height;
                    var extent = horizontal ? ImageViewport.Extent.Width : ImageViewport.Extent.Height;
                    var position = horizontal ? offset.X : offset.Y;
                    var limit = Math.Max(0, extent - viewport);
                    var next = e.Key.Value switch
                    {
                        "Home" => 0,
                        "End" => limit,
                        "PageUp" or "Prior" => Math.Max(0, position - viewport * 0.9),
                        _ => Math.Min(limit, position + viewport * 0.9),
                    };
                    ImageViewport.Offset = horizontal ? new Vector(next, offset.Y) : new Vector(offset.X, next);
                }
                else if (e.Modifiers == RemoteKeyModifiers.None)
                {
                    if (e.Key == RemoteKey.Left) ImageViewport.LineLeft();
                    else if (e.Key == RemoteKey.Right) ImageViewport.LineRight();
                    else if (e.Key == RemoteKey.Up) ImageViewport.LineUp();
                    else if (e.Key == RemoteKey.Down) ImageViewport.LineDown();
                }
                if (ImageViewport.Offset != offset)
                {
                    _finishPan?.Invoke(false);
                    e.Handled = true;
                    return;
                }
            }
            var primary = e.Modifiers is RemoteKeyModifiers.Control or RemoteKeyModifiers.Meta;
            var shifted = e.Modifiers is (RemoteKeyModifiers.Control | RemoteKeyModifiers.Shift)
                or (RemoteKeyModifiers.Meta | RemoteKeyModifiers.Shift);
            if (!e.Handled && viewModel.HasImage && (primary || shifted) &&
                (e.Key == RemoteKey.Left || e.Key == RemoteKey.Right || e.Key == RemoteKey.Up || e.Key == RemoteKey.Down))
            {
                var horizontal = e.Key == RemoteKey.Left || e.Key == RemoteKey.Right;
                var forward = e.Key == RemoteKey.Right || e.Key == RemoteKey.Down;
                var offset = ImageViewport.Offset;
                var viewport = horizontal ? ImageViewport.Viewport.Width : ImageViewport.Viewport.Height;
                var extent = horizontal ? ImageViewport.Extent.Width : ImageViewport.Extent.Height;
                var position = horizontal ? offset.X : offset.Y;
                var limit = Math.Max(0, extent - viewport);
                var step = shifted ? limit : viewport / 8;
                var next = Math.Clamp(position + (forward ? step : -step), 0, limit);
                _finishPan?.Invoke(false);
                ImageViewport.Offset = horizontal ? new Vector(next, offset.Y) : new Vector(offset.X, next);
                e.Handled = true;
                return;
            }
            System.Windows.Input.ICommand? command = e.Key.Value switch
            {
                "F5" when e.Modifiers == RemoteKeyModifiers.None => viewModel.RetryCommand,
                "W" when e.Modifiers == RemoteKeyModifiers.None => viewModel.FitWidthCommand,
                "H" when e.Modifiers == RemoteKeyModifiers.None => viewModel.FitHeightCommand,
                "F" when e.Modifiers == RemoteKeyModifiers.None => viewModel.FitToViewCommand,
                "R" when primary => viewModel.RotateRightCommand,
                "R" when shifted => viewModel.RotateLeftCommand,
                "O" when primary => viewModel.OpenImageCommand,
                "OemPlus" when primary || shifted => viewModel.ZoomInCommand,
                "Add" when primary => viewModel.ZoomInCommand,
                "Subtract" or "OemMinus" when primary => viewModel.ZoomOutCommand,
                _ when primary && e.Key == RemoteKey.Digit(0) => viewModel.ResetZoomCommand,
                _ => null
            };
            if (command != null) WindowShortcut.TryExecute(e, e.Key, e.Modifiers, command);
        };
    }

    public ImageViewerView()
    {
        InitializeComponent();
        Header.IconSource = Icon.Value;
        void ArrangeStatus()
        {
            var compact = Bounds.Width < 320 && ReplacementFileLink.IsVisible;
            ImageStatus.ColumnSpacing = compact ? 4 : 8;
            Grid.SetColumnSpan(ReplacementFileLink, compact ? 2 : 3);
            Grid.SetRow(CompactZoomLabel, compact ? 0 : 2);
            Grid.SetColumn(CompactZoomLabel, compact ? 2 : 1);
            Grid.SetColumnSpan(ReplacementPermissions, compact ? 2 : 1);
        }
        ReplacementFileLink.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty) ArrangeStatus();
        };
        SizeChanged += (_, e) =>
        {
            ArrangeStatus();
            var wide = e.NewSize.Width >= 600;
            var incoming = wide ? ZoomLabel : CompactZoomLabel;
            var outgoing = wide ? CompactZoomLabel : ZoomLabel;
            incoming.IsVisible = true;
            if (outgoing.IsFocused) incoming.Focus(NavigationMethod.Directional);
            outgoing.IsVisible = false;
            var showRight = e.NewSize.Width >= 480;
            if ((!wide && RotateLeftButton.IsFocused) || (!showRight && RotateRightButton.IsFocused))
                ViewerMore.Focus(NavigationMethod.Directional);
            RotateLeftButton.IsVisible = wide;
            RotateRightButton.IsVisible = showRight;
            ShortcutHint.IsVisible = e.NewSize.Width >= 640;
        };
        EnableImagePan();
        ImageViewport.AddHandler(PointerWheelChangedEvent, ZoomAtPointer, RoutingStrategies.Tunnel);
        ImageViewport.PointerExited += (_, _) => _wheelRemainder = 0;
        ImageViewport.SizeChanged += (_, _) => ReportViewportSize();
        ImageViewport.ScrollChanged += (_, change) =>
        {
            if (change.ViewportDelta != default) ReportViewportSize();
        };
        AttachedToVisualTree += (_, _) => ReportViewportSize();
    }

    private Action<bool>? _finishPan;

    private void EnableImagePan()
    {
        var move = new Cursor(StandardCursorType.SizeAll);
        IPointer? dragging = null;
        MouseButton panButton = MouseButton.None;
        Point previous = default;
        Vector origin = default;
        bool toggleOnRelease = false;
        bool previousClick = false;
        bool moved = false;
        bool WithinClickTolerance(Point point) => new Vector(point.X - previous.X, point.Y - previous.Y).Length <= 3;
        bool CanPan() => ImageViewport.Extent.Width > ImageViewport.Viewport.Width ||
                         ImageViewport.Extent.Height > ImageViewport.Viewport.Height;

        void Stop()
        {
            _finishPan = null;
            if (dragging?.Captured == PreviewImage) dragging.Capture(null);
            dragging = null;
        }

        ImageViewport.ScrollChanged += (_, e) =>
        {
            if (e.ExtentDelta == default && e.ViewportDelta == default) return;
            Stop();
            PreviewImage.Cursor = CanPan() ? move : null;
            var offset = ImageViewport.Offset;
            var previousOffset = offset - e.OffsetDelta;
            if (DataContext is ImageViewerViewModel model && model.Mode != ImageViewerViewModel.ZoomMode.Manual)
            {
                if (model.Mode == ImageViewerViewModel.ZoomMode.Fit) return;
                var horizontal = model.Mode == ImageViewerViewModel.ZoomMode.Height;
                var viewport = ImageViewport.Viewport;
                var size = horizontal ? viewport.Width : viewport.Height;
                var extent = horizontal ? ImageViewport.Extent.Width : ImageViewport.Extent.Height;
                var oldSize = size - (horizontal ? e.ViewportDelta.X : e.ViewportDelta.Y);
                var oldExtent = extent - (horizontal ? e.ExtentDelta.X : e.ExtentDelta.Y);
                if (extent <= size || oldExtent <= oldSize) return;

                // Pin either edge or keep the visible center on the same image detail.
                var padding = ImageViewport.Padding;
                var start = horizontal ? padding.Left : padding.Top;
                var inset = start + (horizontal ? padding.Right : padding.Bottom);
                if (oldExtent <= inset) return;
                var previousStart = horizontal ? previousOffset.X : previousOffset.Y;
                var fraction = (previousStart + oldSize / 2 - start) / (oldExtent - inset);
                var next = previousStart <= 0.5 ? 0 :
                    oldExtent - oldSize - previousStart <= 1 ? extent - size :
                    start + fraction * (extent - inset) - size / 2;
                next = Math.Clamp(next, 0, extent - size);
                ImageViewport.Offset = horizontal ? new Vector(next, 0) : new Vector(0, next);
                return;
            }

            // Resizing an already enlarged image should not pan away from the detail in view.
            // Zoom changes the extent and has its own pointer/keyboard anchor.
            if (e.ViewportDelta == default || !CanPan()) return;
            // A centered, non-scrolling axis follows the viewport extent independently.
            ImageViewport.Offset = new Vector(
                e.ExtentDelta.X == 0 && e.ViewportDelta.X != 0 ? previousOffset.X - e.ViewportDelta.X / 2 : offset.X,
                e.ExtentDelta.Y == 0 && e.ViewportDelta.Y != 0 ? previousOffset.Y - e.ViewportDelta.Y / 2 : offset.Y);
        };
        PreviewImage.PropertyChanged += (_, e) =>
        {
            if (e.Property != Image.SourceProperty) return;
            previousClick = false;
            _wheelRemainder = 0;
            Stop();
        };
        PreviewImage.PointerPressed += (_, e) =>
        {
            if (e.Pointer.Type != PointerType.Mouse || dragging != null) return;
            panButton = e.GetCurrentPoint(PreviewImage).Properties.PointerUpdateKind switch
            {
                PointerUpdateKind.LeftButtonPressed => MouseButton.Left,
                PointerUpdateKind.MiddleButtonPressed when CanPan() => MouseButton.Middle,
                _ => MouseButton.None
            };
            if (panButton == MouseButton.None) return;
            toggleOnRelease = panButton == MouseButton.Left && previousClick && e.ClickCount > 1 &&
                e.KeyModifiers == KeyModifiers.None;
            previousClick = false;
            moved = false;
            _wheelRemainder = 0;
            origin = ImageViewport.Offset;
            previous = e.GetPosition(ImageViewport);
            e.Pointer.Capture(PreviewImage);
            dragging = e.Pointer;
            _finishPan = restoreOrigin =>
            {
                Stop();
                if (restoreOrigin) ImageViewport.Offset = origin;
            };
            e.Handled = true;
        };
        PreviewImage.PointerMoved += (_, e) =>
        {
            if (e.Pointer != dragging) return;
            var current = e.GetPosition(ImageViewport);
            if (!moved && WithinClickTolerance(current)) return;
            moved = true;
            ImageViewport.Offset += new Vector(previous.X - current.X, previous.Y - current.Y);
            previous = current;
            e.Handled = true;
        };
        PreviewImage.PointerReleased += (_, e) =>
        {
            if (e.Pointer != dragging || e.InitialPressMouseButton != panButton) return;
            var click = panButton == MouseButton.Left && !moved && e.KeyModifiers == KeyModifiers.None &&
                WithinClickTolerance(e.GetPosition(ImageViewport));
            var toggle = click && toggleOnRelease;
            previousClick = click && !toggle;
            Stop();
            if (toggle && DataContext is ImageViewerViewModel { HasImage: true } model)
            {
                _wheelRemainder = 0;
                _pointerZoom = true;
                try { model.ToggleZoomCommand.Execute(null); }
                finally { _pointerZoom = false; }
                RestoreZoomAnchor(previous);
            }
            e.Handled = true;
        };
        PreviewImage.PointerCaptureLost += (_, _) =>
        {
            dragging = null;
            _finishPan = null;
        };
    }

    private double _wheelRemainder;
    private long _lastWheelTick;
    private bool _pointerZoom;

    private void ZoomAtPointer(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta) || e.Delta.Y == 0 ||
            DataContext is not ImageViewerViewModel { HasImage: true } model)
        {
            _wheelRemainder = 0;
            return;
        }

        e.Handled = true;
        var now = Environment.TickCount64;
        if (now - _lastWheelTick >= 1000 || _wheelRemainder * e.Delta.Y < 0) _wheelRemainder = 0;
        _lastWheelTick = now;
        _wheelRemainder += e.Delta.Y;
        // Repeated decimal deltas can fall just short of a whole notch in binary.
        var magnitude = Math.Abs(_wheelRemainder);
        var steps = Math.Floor(magnitude + 1e-9);
        if (steps < 1) return;
        _wheelRemainder = Math.CopySign(Math.Max(0, magnitude - steps), _wheelRemainder);
        var command = e.Delta.Y > 0 ? model.ZoomInCommand : model.ZoomOutCommand;
        if (!command.CanExecute(null)) return;
        var anchor = e.GetPosition(ImageViewport);
        // Accumulate high-resolution wheel steps before laying out the final size once.
        _pointerZoom = true;
        try
        {
            for (var step = 0; step < steps && command.CanExecute(null); step++) command.Execute(null);
        }
        finally { _pointerZoom = false; }
        RestoreZoomAnchor(anchor);
    }

    private void RestoreZoomAnchor(Point anchor)
    {
        // Bounds still describe the old arrangement until the pending measure runs.
        var size = PreviewImage.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0 || ImageViewport.TranslatePoint(anchor, PreviewImage) is not { } pointer) return;
        var x = Math.Clamp(pointer.X / size.Width, 0, 1);
        var y = Math.Clamp(pointer.Y / size.Height, 0, 1);
        var before = PreviewImage.TranslatePoint(new Point(x * size.Width, y * size.Height), ImageViewport);
        ImageViewport.UpdateLayout();
        // Centering and scrollbars may both change when the image crosses the viewport size.
        var after = PreviewImage.TranslatePoint(new Point(x * PreviewImage.Bounds.Width, y * PreviewImage.Bounds.Height), ImageViewport);
        if (before is { } origin && after is { } target)
            ImageViewport.Offset += new Vector(target.X - origin.X, target.Y - origin.Y);
    }

    private void ReportViewportSize()
    {
        EmptyHint.MaxWidth = Math.Max(80, ImageViewport.Bounds.Width - 72);
        if (DataContext is ImageViewerViewModel viewModel)
        {
            // Allow for the opposite scrollbar and layout rounding in each axis.
            var width = ImageViewport.Viewport.Width;
            var height = ImageViewport.Viewport.Height;
            viewModel.SetViewportSize(ImageViewport.Bounds.Width, ImageViewport.Bounds.Height,
                width > 1 ? width - 1 : ImageViewport.Bounds.Width,
                height > 1 ? height - 1 : ImageViewport.Bounds.Height);
        }
    }
}
