using Avalonia;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Input.Raw;
using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using RelaxKonOS.App.ImageViewer;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Examples.ImageViewerPilot;
using RelaxKonOS.WindowManager;
using Rect = RelaxKonOS.Core.Primitives.Rect;

internal static class ImageViewerWorkspaceChecks
{
    internal static readonly byte[] Svg = Encoding.UTF8.GetBytes("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 60"><rect width="120" height="60" fill="red"/></svg>
        """);

    public static void Run(ShellSettings settings, LocalizationService localization)
    {
        var originalLanguage = settings.Language;
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        var canvas = new Canvas();
        var host = new Window { Width = 1100, Height = 800, Content = canvas };
        try
        {
            settings.Language = "en-US";
            host.Show();
            manager.Attach(canvas);
            manager.SetHostBounds(new Rect(0, 0, 1100, 800));
            var context = DispatchProxy.Create<IExternalAppContext, ImageViewerPackageFixture>();
            var fixture = (ImageViewerPackageFixture)(object)context;
            fixture.ReadPermission = AppPermissionStatus.Undecided;
            var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
            var session = (EventAlertsAuthFixture)(object)auth;
            var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "image-memory.json"));
            fixture.Connection = new ExternalServerConnection(memory.Capture(auth));
            var official = new ImageViewerApp();
            fixture.Initialize(manager, localization, official.Manifest.Id);
            Check(official.Manifest.SupportsFile("/test/photo.JFIF"), "Image Viewer lost its file associations.");
            official.OpenFileAsync(context, "/test/logo.SVG").GetAwaiter().GetResult();
            var officialWindow = manager.Windows.Single();
            var officialView = CheckViewer(officialWindow);
            Check(fixture.PermissionRequests == 1 && fixture.ReadPath == "/test/logo.SVG",
                "The official entry did not request permission before reading via the SDK.");
            var model = (ImageViewerViewModel)officialView.DataContext!;

            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            KeyPress(officialWindow, Key.D0, KeyModifiers.Control);
            Check(model.ZoomPercent == 100, "Ctrl+0 did not reset to actual size.");
            var more = ((StackPanel)officialWindow.View.HeaderTrailing!).GetVisualDescendants()
                .OfType<Button>().Single(button => button.Name == "ViewerMore");
            var flyout = (MenuFlyout)more.Flyout!;
            var moreBounds = more.Bounds;
            Check(more.Focus(NavigationMethod.Tab), "The keyboard can reach More.");
            host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Dispatcher.UIThread.RunJobs();
            var levels = flyout.Items.OfType<MenuItem>().Single(item => Equals(item.Header, model.ZoomLevelText));
            var presets = levels.Items.OfType<MenuItem>().ToArray();
            Check(levels.IsEnabled && presets.Select(item => item.CommandParameter).Cast<int>()
                .SequenceEqual([25, 50, 75, 100, 150, 200, 300, 400]), "The viewer exposes eight fixed zoom levels.");
            var fitAction = flyout.Items.OfType<MenuItem>().Single(item => item.Name == "FitAction");
            var resetAction = flyout.Items.OfType<MenuItem>().Single(item => item.Name == "ResetZoomAction");
            void CheckZoomSelection(bool fitting, int? presetValue)
            {
                var selected = presets.Where(item => item.IsChecked).Select(item => (int)item.CommandParameter!).ToArray();
                Check(fitAction.IsChecked == fitting && resetAction.IsChecked == (presetValue == 100) &&
                    selected.SequenceEqual(presetValue.HasValue ? [presetValue.Value] : Array.Empty<int>()),
                    $"Zoom menu must distinguish fit={fitting}, preset={presetValue} at {model.ZoomText}.");
            }
            CheckZoomSelection(false, 100);
            levels.Open();
            Dispatcher.UIThread.RunJobs();
            var preset = presets.Single(item => Equals(item.Header, "200%"));
            Check(preset.Focus(), "Keyboard users can reach the 200% zoom command.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(model.ZoomPercent == 200 && !flyout.IsOpen, "Selecting a zoom preset updates the image and dismisses the menu.");
            var presenter = more.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                .First(part => part.TemplatedParent == more);
            Check(more.IsFocused && presenter.BorderThickness == new Thickness(1) &&
                ReferenceEquals(presenter.BorderBrush, more.FindResource("FocusRingBrush")),
                "Choosing a preset must restore visible keyboard focus to More.");
            var zoomIn = ((StackPanel)officialWindow.View.HeaderTrailing!).GetVisualDescendants()
                .OfType<Button>().Single(button => button.Command == model.ZoomInCommand);
            Check(zoomIn.Focus(NavigationMethod.Tab), "Keyboard navigation can leave More.");
            host.UpdateLayout();
            Check(more.Bounds == moreBounds && presenter.BorderThickness == default,
                "Moving focus must remove the previous ring without shifting the toolbar.");
            CheckZoomSelection(false, 200);
            var restore = flyout.Items.OfType<MenuItem>().Single(item => item.Name == "ResetRotationAction");
            Check(!model.ResetRotationCommand.CanExecute(null), "An upright image needs no orientation reset.");
            KeyPress(officialWindow, Key.R, KeyModifiers.Control);
            KeyPress(officialWindow, Key.R, KeyModifiers.Control);
            flyout.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            Check(model.Rotation == 180 && restore.IsEnabled && restore.Focus(), "Restore is reachable for an inverted image.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(!flyout.IsOpen && model.Rotation == 0 && model.ZoomPercent == 200 &&
                !model.ResetRotationCommand.CanExecute(null), "Restore keeps manual zoom and dismisses the menu.");
            flyout.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            levels.Open();
            Dispatcher.UIThread.RunJobs();
            CheckZoomSelection(false, 200);
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            KeyPress(officialWindow, Key.D0, KeyModifiers.Control);
            KeyPress(officialWindow, Key.OemPlus, KeyModifiers.Control);
            Check(model.ZoomPercent == 125, "Ctrl++ did not zoom in.");
            CheckZoomSelection(false, null);
            KeyPress(officialWindow, Key.OemMinus, KeyModifiers.Control);
            Check(model.ZoomPercent == 100, "Ctrl+- did not zoom out.");
            KeyPress(officialWindow, Key.OemPlus, KeyModifiers.Meta | KeyModifiers.Shift);
            KeyPress(officialWindow, Key.R, KeyModifiers.Meta);
            Check(model.ZoomPercent == 125 && model.Rotation == 90, "Command zoom and rotation use the same image controls.");
            KeyPress(officialWindow, Key.R, KeyModifiers.Control | KeyModifiers.Meta);
            Check(model.Rotation == 90, "Combined system modifiers must not rotate the image.");
            KeyPress(officialWindow, Key.R, KeyModifiers.Meta | KeyModifiers.Shift);
            KeyPress(officialWindow, Key.D0, KeyModifiers.Meta);
            Check(model.ZoomPercent == 100 && model.Rotation == 0, "Command shortcuts restore orientation and actual size.");
            KeyPress(officialWindow, Key.F, KeyModifiers.None);
            Check(model.ZoomPercent > 100 && model.DisplayWidth > 120, "F did not fit the image to the viewer.");
            var oriented = officialView.FindControl<LayoutTransformControl>("OrientedImage")!;
            KeyPress(officialWindow, Key.R, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(model.Rotation == 90 && oriented.Bounds.Height > oriented.Bounds.Width
                && model.PixelWidth == 120 && model.PixelHeight == 60, "Rotation must swap layout axes without changing source dimensions.");
            KeyPress(officialWindow, Key.R, KeyModifiers.Control | KeyModifiers.Shift);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(model.Rotation == 0 && oriented.Bounds.Width > oriented.Bounds.Height, "Counterclockwise rotation restores landscape layout.");
            void ClickTool(Button button, string? expectedName = null)
            {
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    Avalonia.Automation.AutomationProperties.GetName(button) == (expectedName ?? model.ToggleZoomText),
                    $"{button.Name} is enabled and announces {expectedName ?? model.ToggleZoomText}.");
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            }
            var wideZoom = ((StackPanel)officialWindow.View.HeaderTrailing!).GetVisualDescendants()
                .OfType<Button>().Single(button => button.Name == "ZoomLabel");
            var rotateLeft = officialView.FindControl<Button>("RotateLeftButton")!;
            var rotateRight = officialView.FindControl<Button>("RotateRightButton")!;
            Check(rotateLeft.IsEffectivelyVisible && rotateRight.IsEffectivelyVisible &&
                Avalonia.Automation.AutomationProperties.GetName(rotateLeft) == model.RotateLeftText &&
                Avalonia.Automation.AutomationProperties.GetName(rotateRight) == model.RotateRightText,
                "Wide image headers expose both localized rotation actions.");
            ClickTool(rotateRight, model.RotateRightText);
            Check(model.Rotation == 90, "A single header click rotates clockwise.");
            ClickTool(rotateLeft, model.RotateLeftText);
            Check(model.Rotation == 0, "The left header action restores orientation.");
            ClickTool(wideZoom);
            Check(model.ZoomPercent == 100, "The title bar percentage locks actual size.");
            ClickTool(wideZoom);
            Check(model.ZoomPercent > 100, "The title bar percentage restores fit.");
            Check(wideZoom.Focus(NavigationMethod.Tab), "Keyboard focus reaches the title bar zoom.");
            officialView.Width = 360;
            officialView.Height = 320;
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var viewport = officialView.FindControl<ScrollViewer>("ImageViewport")!;
            var image = viewport.GetVisualDescendants().OfType<Image>().Single();
            var center = image.TranslatePoint(new Avalonia.Point(image.Bounds.Width / 2, image.Bounds.Height / 2), viewport)!.Value;
            Check(Math.Abs(center.X - viewport.Bounds.Width / 2) <= 1 && Math.Abs(center.Y - viewport.Bounds.Height / 2) <= 1,
                $"Fitted image is not centered: {center} in {viewport.Bounds}.");
            var compact = officialView.FindControl<Button>("CompactZoomLabel")!;
            Check(compact.IsEffectivelyVisible && Equals(compact.Content, model.ZoomText) && model.ZoomPercent < 400,
                "Narrow view lost the current zoom.");
            Check(compact.IsFocused, "Narrowing the viewer keeps focus on the compact zoom control.");
            officialView.Width = 650;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Check(wideZoom.IsFocused, "Widening the viewer returns focus to the title bar zoom.");
            rotateLeft.Focus(NavigationMethod.Tab);
            officialView.Width = 500;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Check(!rotateLeft.IsVisible && rotateRight.IsEffectivelyVisible && more.IsFocused,
                "Medium width keeps clockwise rotation and moves focus to More.");
            rotateRight.Focus(NavigationMethod.Tab);
            officialView.Width = 360;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Check(!rotateRight.IsVisible && more.IsFocused, "Narrowing from clockwise rotation focuses More.");
            flyout.ShowAt(more);
            Dispatcher.UIThread.RunJobs();
            Check(flyout.Items.OfType<MenuItem>().Any(item => item.Command == model.RotateRightCommand) &&
                flyout.Items.OfType<MenuItem>().Any(item => item.Command == model.RotateLeftCommand),
                "Narrow headers retain both rotation commands in the focused menu.");
            flyout.Hide();
            officialView.Width = 650;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            officialWindow.View.Focus();
            officialView.Width = 360;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Check(officialWindow.View.IsFocused, "Reflow does not steal unrelated focus.");
            var fitted = model.ZoomPercent;
            void DoubleClickImage(bool cancel = false)
            {
                var point = viewport.TranslatePoint(center, host)!.Value;
                for (var click = 0; click < 2; click++)
                {
                    host.MouseDown(point, MouseButton.Left);
                    if (cancel && click == 1) KeyPress(officialWindow, Key.Escape, KeyModifiers.None);
                    host.MouseMove(point + new Vector(1, 1));
                    host.MouseUp(point + new Vector(1, 1), MouseButton.Left);
                }
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            }
            DoubleClickImage(cancel: true);
            Check(model.ZoomPercent == fitted, "Escape during the second press suppresses double-click zoom.");
            DoubleClickImage();
            Check(model.ZoomPercent == 100, "Double-click switches a fitted image to actual size.");
            DoubleClickImage();
            Check(model.ZoomPercent == fitted, "Double-click restores fit mode.");
            model.SetViewportSize(192, 132);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(model.ZoomPercent == 100 && model.ToggleZoomText.Contains(model.ResetZoomText),
                "Exact fit must still offer a fixed actual size.");
            CheckZoomSelection(true, null);
            DoubleClickImage();
            model.SetViewportSize(312, 192);
            Check(model.ZoomPercent == 100 && model.ToggleZoomText.Contains(model.FitText),
                "Double-click locks actual size even at an exact fit.");
            CheckZoomSelection(false, 100);
            ClickTool(compact);
            Check(model.ZoomPercent == 200 && model.ToggleZoomText.Contains(model.ResetZoomText),
                "The compact percentage resumes automatic fit.");
            CheckZoomSelection(true, null);
            officialView.Height = 215;
            host.UpdateLayout();
            KeyPress(officialWindow, Key.D0, KeyModifiers.Control);
            KeyPress(officialWindow, Key.OemPlus, KeyModifiers.Control | KeyModifiers.Shift);
            Check(model.ZoomPercent == 125, "Shifted plus key did not zoom in.");
            for (var i = 0; i < 12; i++) KeyPress(officialWindow, Key.Add, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            viewport.Offset = default;
            KeyPress(officialWindow, Key.Right, KeyModifiers.None);
            KeyPress(officialWindow, Key.Down, KeyModifiers.None);
            Check(viewport.Offset.X > 0 && viewport.Offset.Y > 0, "Arrow keys pan the enlarged image.");
            KeyPress(officialWindow, Key.Left, KeyModifiers.None);
            KeyPress(officialWindow, Key.Up, KeyModifiers.None);
            Check(viewport.Offset == default, "Reverse arrows return to the origin.");
            KeyPress(officialWindow, Key.Right, KeyModifiers.Control);
            KeyPress(officialWindow, Key.Down, KeyModifiers.Meta);
            var detailStep = viewport.Offset;
            Check(Math.Abs(detailStep.X - viewport.Viewport.Width / 8) < 1 &&
                Math.Abs(detailStep.Y - viewport.Viewport.Height / 8) < 1, "Modified arrows move by one eighth of each viewport axis.");
            KeyPress(officialWindow, Key.Right, KeyModifiers.Control | KeyModifiers.Shift);
            Check(viewport.Offset.Y == detailStep.Y && Math.Abs(viewport.Offset.X - (viewport.Extent.Width - viewport.Viewport.Width)) < 1,
                "Jumping to the right edge preserves the vertical reading position.");
            KeyPress(officialWindow, Key.Left, KeyModifiers.Meta | KeyModifiers.Shift);
            KeyPress(officialWindow, Key.Up, KeyModifiers.Control | KeyModifiers.Shift);
            Check(viewport.Offset == default && model.ZoomPercent == 400, "Edge navigation returns to the origin at the original zoom.");
            viewport.Offset = new Vector(70, 0);
            KeyPress(officialWindow, Key.PageDown, KeyModifiers.Control);
            Check(viewport.Offset == new Vector(70, 0), "Modified page keys leave the image in place.");
            KeyPress(officialWindow, Key.PageDown, KeyModifiers.None);
            var pageOffset = viewport.Offset;
            Check(pageOffset.X == 70 && pageOffset.Y > 0 && pageOffset.Y < viewport.Viewport.Height,
                "Page Down retains context and the horizontal position.");
            KeyPress(officialWindow, Key.PageUp, KeyModifiers.None);
            Check(viewport.Offset == new Vector(70, 0), "Page Up returns to the previous image section.");
            KeyPress(officialWindow, Key.End, KeyModifiers.None);
            Check(viewport.Offset.X == 70 && viewport.Offset.Y > 0 &&
                Math.Abs(viewport.Offset.Y + viewport.Viewport.Height - viewport.Extent.Height) < 1,
                "End reveals the bottom edge without shifting sideways.");
            KeyPress(officialWindow, Key.Home, KeyModifiers.None);
            Check(viewport.Offset == new Vector(70, 0) && model.ZoomPercent == 400,
                "Home returns to the top at the same zoom.");
            viewport.Offset = new Vector(0, 60);
            var right = viewport.Extent.Width - viewport.Viewport.Width;
            KeyPress(officialWindow, Key.PageDown, KeyModifiers.Shift);
            Check(viewport.Offset.Y == 60 && viewport.Offset.X > 0 &&
                Math.Abs(viewport.Offset.X - Math.Min(right, viewport.Viewport.Width * 0.9)) < 1,
                "Shift+Page Down moves across a wide image without losing vertical context.");
            KeyPress(officialWindow, Key.PageUp, KeyModifiers.Shift);
            Check(viewport.Offset == new Vector(0, 60), "Shift+Page Up returns to the left edge.");
            KeyPress(officialWindow, Key.End, KeyModifiers.Shift);
            Check(Math.Abs(viewport.Offset.X - right) < 1 && viewport.Offset.Y == 60, "Shift+End reaches the right edge.");
            KeyPress(officialWindow, Key.Home, KeyModifiers.Control | KeyModifiers.Shift);
            Check(Math.Abs(viewport.Offset.X - right) < 1, "Extra modifiers do not move the image.");
            KeyPress(officialWindow, Key.Home, KeyModifiers.Shift);
            Check(viewport.Offset == new Vector(0, 60) && model.ZoomPercent == 400,
                "Shift+Home returns to the left edge without changing zoom.");
            KeyPress(officialWindow, Key.End, KeyModifiers.Control);
            Check(Math.Abs(viewport.Offset.X - right) < 1 &&
                Math.Abs(viewport.Offset.Y + viewport.Viewport.Height - viewport.Extent.Height) < 1,
                "Ctrl+End reaches the lower-right corner on both axes.");
            KeyPress(officialWindow, Key.Home, KeyModifiers.Control);
            Check(viewport.Offset == default && model.ZoomPercent == 400, "Ctrl+Home restores the origin at manual zoom.");
            viewport.Offset = new Vector(70, 60);
            host.UpdateLayout();
            Point CenterFraction()
            {
                var point = viewport.TranslatePoint(new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2), image)!.Value;
                return new Point(point.X / image.Bounds.Width, point.Y / image.Bounds.Height);
            }
            var detail = CenterFraction();
            void CheckDetail(string source)
            {
                host.UpdateLayout();
                var current = CenterFraction();
                Check(Math.Abs(current.X - detail.X) < 0.005 && Math.Abs(current.Y - detail.Y) < 0.005,
                    $"{source} moved the detail away from the center: {detail} -> {current}");
            }
            officialView.Width = 310;
            officialView.Height = 201;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            CheckDetail("Narrower viewport");
            officialView.Width = 360;
            officialView.Height = 215;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            CheckDetail("Restored viewport");
            officialView.Height = 480;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Check(viewport.Extent.Height <= viewport.Viewport.Height && viewport.Extent.Width > viewport.Viewport.Width,
                "Only the horizontal axis should scroll in the wide-image fixture.");
            var wideDetail = CenterFraction().X;
            officialView.Width = 310;
            officialView.Height = 455;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Check(Math.Abs(CenterFraction().X - wideDetail) < 0.005, "A wide image retains its horizontal center when only width overflows.");
            officialView.Width = 360;
            officialView.Height = 215;
            host.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            viewport.Offset = new Vector(70, 60);
            host.UpdateLayout();
            KeyPress(officialWindow, Key.OemMinus, KeyModifiers.Control);
            CheckDetail("Keyboard zoom out");
            var zoomButton = ((StackPanel)officialWindow.View.HeaderTrailing!).GetVisualDescendants()
                .OfType<Button>().Single(button => button.Command == model.ZoomInCommand);
            var zoomPoint = zoomButton.TranslatePoint(new Point(zoomButton.Bounds.Width / 2, zoomButton.Bounds.Height / 2), host)!.Value;
            host.MouseDown(zoomPoint, MouseButton.Left);
            host.MouseUp(zoomPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(model.ZoomPercent == 400, "The zoom button did not restore the previous scale.");
            CheckDetail("Toolbar zoom in");
            var cursor = viewport.TranslatePoint(new Point(110, 76), host)!.Value;
            Point ImageFraction()
            {
                var local = host.TranslatePoint(cursor, image)!.Value;
                return new Point(local.X / image.Bounds.Width, local.Y / image.Bounds.Height);
            }
            void Wheel(double delta, RawInputModifiers modifiers = RawInputModifiers.Control)
            {
                host.MouseWheel(cursor, new Vector(0, delta), modifiers);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
            }
            var anchor = ImageFraction();
            Wheel(-0.5);
            Check(model.ZoomPercent == 400 && ImageFraction() == anchor, "A partial scroll should not zoom a full step.");
            Wheel(-0.5);
            Check(model.ZoomPercent == 375 && Math.Abs(ImageFraction().X - anchor.X) < 0.005 &&
                Math.Abs(ImageFraction().Y - anchor.Y) < 0.005, $"Zoom out keeps the pointer anchor: {anchor} -> {ImageFraction()} at {model.ZoomPercent}.");
            Wheel(1);
            Check(model.ZoomPercent == 400 && Math.Abs(ImageFraction().X - anchor.X) < 0.005 &&
                Math.Abs(ImageFraction().Y - anchor.Y) < 0.005, "Zoom in restores the pointer anchor.");
            var limit = viewport.Offset;
            Wheel(1);
            Check(viewport.Offset == limit && model.ZoomPercent == 400, "The zoom limit does not pan.");
            Wheel(-1, RawInputModifiers.None);
            Check(viewport.Offset.Y > limit.Y && model.ZoomPercent == 400, "Plain wheel still scrolls.");
            var beforeShift = viewport.Offset;
            Wheel(-1, RawInputModifiers.Shift);
            Check(viewport.Offset.X > beforeShift.X && viewport.Offset.Y == beforeShift.Y && model.ZoomPercent == 400,
                "Shift+wheel pans horizontally without changing zoom or vertical position.");
            Wheel(-0.5);
            KeyPress(officialWindow, Key.OemMinus, KeyModifiers.Control);
            Wheel(-0.5);
            Check(model.ZoomPercent == 375, "Keyboard zoom discards the previous fractional wheel gesture.");
            Wheel(-0.5);
            Check(model.ZoomPercent == 350, "A new wheel gesture still accumulates both half steps.");
            Wheel(1.5);
            Wheel(0.5);
            Check(model.ZoomPercent == 400, "Wheel zoom retains the fraction after a complete step.");
            for (var tick = 0; tick < 9; tick++) Wheel(-0.1);
            Check(model.ZoomPercent == 400, "Nine tenth-steps stay below a wheel notch.");
            Wheel(-0.1);
            Check(model.ZoomPercent == 375, "Ten fractional wheel events produce one zoom step.");
            Wheel(0.5);
            Thread.Sleep(1050);
            Wheel(0.5);
            Check(model.ZoomPercent == 375, "A pause separates two partial wheel gestures.");
            Wheel(0.5);
            Check(model.ZoomPercent == 400, "The new gesture can complete after a pause.");
            Wheel(-0.5);
            KeyPress(officialWindow, Key.R, KeyModifiers.Control);
            KeyPress(officialWindow, Key.R, KeyModifiers.Control | KeyModifiers.Shift);
            Wheel(-0.5);
            Check(model.ZoomPercent == 400, "Rotation starts a separate wheel gesture.");
            viewport.Offset = new Vector(70, 60);
            host.UpdateLayout();
            host.MouseDown(cursor, MouseButton.Left);
            host.MouseMove(cursor + new Vector(20, 15));
            Check(viewport.Offset == new Vector(50, 45), $"Dragging follows the pointer: {viewport.Offset}");
            var outside = viewport.TranslatePoint(new Point(-40, -30), host)!.Value;
            host.MouseMove(outside);
            host.MouseUp(outside, MouseButton.Left);
            var released = viewport.Offset;
            Check(released.X > 70 && released.Y > 60, "Pointer capture continues outside the viewport.");
            host.MouseMove(cursor);
            Check(viewport.Offset == released && model.ZoomPercent == 400, "Releasing outside ends pan without zooming.");
            Wheel(-0.5);
            Check(model.ZoomPercent == 400, "Dragging discards the fractional wheel input from before the pan.");
            viewport.Offset = new Vector(70, 60);
            host.UpdateLayout();
            host.MouseDown(cursor, MouseButton.Middle);
            host.MouseMove(cursor + new Vector(12, 8));
            Check(viewport.Offset == new Vector(58, 52), "Middle drag pans both axes.");
            host.MouseDown(cursor + new Vector(12, 8), MouseButton.Left, RawInputModifiers.MiddleMouseButton);
            host.MouseUp(cursor + new Vector(12, 8), MouseButton.Left, RawInputModifiers.MiddleMouseButton);
            host.MouseMove(cursor + new Vector(16, 12), RawInputModifiers.MiddleMouseButton);
            Check(viewport.Offset == new Vector(54, 48), "Releasing the other button does not stop a middle drag.");
            KeyPress(officialWindow, Key.Escape, KeyModifiers.None);
            host.MouseUp(cursor + new Vector(16, 12), MouseButton.Middle);
            Check(viewport.Offset == new Vector(70, 60), "Escape cancels middle drag.");
            for (var click = 0; click < 2; click++)
            {
                host.MouseDown(cursor, MouseButton.Middle);
                host.MouseUp(cursor, MouseButton.Middle);
            }
            Check(model.ZoomPercent == 400 && viewport.Offset == new Vector(70, 60),
                "Repeated middle clicks do not toggle zoom.");
            viewport.Offset = new Vector(70, 60);
            host.UpdateLayout();
            host.MouseDown(cursor, MouseButton.Left);
            host.MouseMove(cursor + new Vector(10, 10));
            Check(viewport.Offset == new Vector(60, 50), "A new drag starts independently.");
            KeyPress(officialWindow, Key.Escape, KeyModifiers.None);
            host.MouseMove(cursor + new Vector(30, 25));
            host.MouseUp(cursor + new Vector(30, 25), MouseButton.Left);
            Check(viewport.Offset == new Vector(70, 60) && model.ZoomPercent == 400,
                "Escape restores the pan origin and releases the pointer without toggling zoom.");
            host.MouseDown(cursor, MouseButton.Left);
            host.MouseMove(cursor + new Vector(10, 10));
            Check(viewport.Offset == new Vector(60, 50), "Dragging resumes after cancellation.");
            KeyPress(officialWindow, Key.Home, KeyModifiers.None);
            host.UpdateLayout();
            var afterHome = viewport.Offset;
            host.MouseMove(cursor + new Vector(20, 5));
            KeyPress(officialWindow, Key.Escape, KeyModifiers.None);
            host.MouseUp(cursor, MouseButton.Left);
            Check(afterHome.Y == 0 && viewport.Offset == afterHome,
                "Keyboard panning ends pointer capture without restoring the previous drag origin.");
            viewport.Offset = new Vector(70, 60);
            host.UpdateLayout();
            host.MouseDown(cursor, MouseButton.Left);
            KeyPress(officialWindow, Key.Escape, KeyModifiers.None);
            host.MouseMove(cursor + new Vector(12, 10));
            host.MouseUp(cursor + new Vector(12, 10), MouseButton.Left);
            Check(viewport.Offset == new Vector(70, 60) && model.ZoomPercent == 400,
                "Escape cancels a pending pointer gesture before the first movement.");
            host.MouseDown(cursor, MouseButton.Left);
            host.MouseMove(cursor + new Vector(10, 10));
            KeyPress(officialWindow, Key.Subtract, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var afterZoom = viewport.Offset;
            KeyPress(officialWindow, Key.Escape, KeyModifiers.None);
            host.MouseMove(cursor);
            host.MouseUp(cursor, MouseButton.Left);
            Check(model.ZoomPercent < 400 && viewport.Offset == afterZoom, "Zoom ends dragging at the new scale.");
            Wheel(-0.5);
            model.OpenPathAsync("/test/second.svg").GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var secondFit = model.ZoomPercent;
            Wheel(-0.5);
            Check(model.ZoomPercent == secondFit && fixture.ReadPath == "/test/second.svg",
                "Switching images discards fractional wheel input from the previous image.");
            Wheel(-0.5);
            Check(model.ZoomPercent < secondFit, "The new image accumulates its own wheel input.");
            CheckFit(model);
            settings.Language = "ja-JP";
            Dispatcher.UIThread.RunJobs();
            Check(officialWindow.Title == "画像ビューアー" && model.ZoomInText == "拡大", "The open window did not follow the workspace language.");
            fixture.Pending = new();
            var late = model.OpenPathAsync("/test/late.svg");
            Check(model.IsLoading && model.HasImage, "Existing image remains during loading.");
            session.ServiceId = "https://next.invalid";
            Task.Run(session.NotifyStateChanged).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Check(!model.HasImage && !model.IsLoading && model.CurrentPath == null && model.DimensionsText.Length == 0
                && !model.OpenImageCommand.CanExecute(null) && model.StatusText.Contains("接続"),
                "An expired connection must remove the image and disable opening files.");
            fixture.Pending.SetResult(new ServerFileReadResult(AppCapabilityResult.Succeeded, new MemoryStream(Svg), "late.svg"));
            Dispatcher.UIThread.RunJobs();
            Check(late.IsCompletedSuccessfully && !model.HasImage, "Late image data cannot restore the expired preview.");
            fixture.Pending = null;
            manager.Close(officialWindow);
            Check(!model.HasImage, "Closing the official window retained the image.");

            fixture.IsSshSession = true;
            var pilot = new ImageViewerPilotApp();
            fixture.Initialize(manager, localization, pilot.Manifest.Id);
            Check(pilot.Manifest.Id != official.Manifest.Id && pilot.Manifest.FileExtensions.SequenceEqual(official.Manifest.FileExtensions),
                "The pilot should retain its external id and advertise the same image formats.");
            pilot.OpenFileAsync(context, "/test/pilot.svg").GetAwaiter().GetResult();
            var pilotWindow = manager.Windows.Single();
            var pilotView = CheckViewer(pilotWindow);
            Check(pilotView.GetType() == officialView.GetType() && fixture.ReadPath == "/test/pilot.svg"
                && ((ImageViewerViewModel)pilotView.DataContext!).SessionText.StartsWith("SSH ", StringComparison.Ordinal)
                && pilotWindow.Title == "pilot.svg · 画像ビューアー プレビュー版",
                "The pilot did not render the shared viewer using SDK server files.");
            var pilotModel = (ImageViewerViewModel)pilotView.DataContext!;
            CheckFit(pilotModel);
            host.UpdateLayout();
            pilotModel.RotateLeftCommand.Execute(null);
            pilotModel.ResetRotationCommand.Execute(null);
            Check(pilotModel.ResetRotationText == "元の向きに戻す" && pilotModel.Rotation == 0, "The pilot restores the original orientation.");
            CheckFit(pilotModel);
            var pilotRight = pilotView.FindControl<Button>("RotateRightButton")!;
            Check(pilotRight.IsEffectivelyVisible && Equals(ToolTip.GetTip(pilotRight), "右に回転") &&
                pilotRight.Command == pilotModel.RotateRightCommand, "The pilot exposes the localized rotation shortcut.");
            KeyPress(pilotWindow, Key.D0, KeyModifiers.Control);
            host.UpdateLayout();
            cursor = pilotView.FindControl<ScrollViewer>("ImageViewport")!.TranslatePoint(new Point(90, 90), host)!.Value;
            Wheel(2);
            Check(pilotModel.ZoomPercent == 150, "The pilot handles both steps of a Ctrl+wheel gesture.");
            pilotView.Width = 270;
            pilotModel.SelectZoomCommand.Execute(75);
            Check(pilotView.FindControl<MenuItem>("ZoomLevels")!.Items.OfType<MenuItem>().Single(item => item.IsChecked)
                .CommandParameter is 75, "The pilot marks the active preset independently of the official window.");
            pilotView.Height = 320;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(pilotModel.ZoomLevelText == "ズーム倍率" && pilotModel.ZoomPercent == 75 &&
                pilotView.FindControl<Button>("CompactZoomLabel")!.Content?.ToString() == "75%",
                "The pilot retains its fixed zoom preset in the compact footer after resizing.");
            pilotModel.SelectZoomCommand.Execute(150);
            for (var step = 0; step < 10; step++) KeyPress(pilotWindow, Key.Add, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var pilotViewport = pilotView.FindControl<ScrollViewer>("ImageViewport")!;
            var landscape = pilotViewport.Extent;
            var pilotImage = pilotView.FindControl<Image>("PreviewImage")!;
            double HorizontalDetail() => pilotViewport.TranslatePoint(
                new Point(pilotViewport.Bounds.Width / 2, pilotViewport.Bounds.Height / 2), pilotImage)!.Value.X;
            pilotViewport.Offset = new Vector(52, 0);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var beforeTurn = HorizontalDetail();
            KeyPress(pilotWindow, Key.R, KeyModifiers.Control | KeyModifiers.Shift);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var left = pilotImage.TranslatePoint(default, pilotViewport)!.Value;
            var rotatedEnd = pilotImage.TranslatePoint(new Point(pilotImage.Bounds.Width, 0), pilotViewport)!.Value;
            Check(pilotModel.Rotation == 270 && pilotModel.ZoomPercent == 400 && pilotModel.RotateLeftText == "左に回転"
                && rotatedEnd.Y < left.Y && Math.Abs(left.X - rotatedEnd.X) < 1
                && pilotViewport.Extent.Width < landscape.Width && pilotViewport.Extent.Height > landscape.Height,
                "The Japanese pilot rotates left at manual zoom and exchanges the scroll axes.");
            Check(Math.Abs(HorizontalDetail() - beforeTurn) <= 1,
                $"Rotating left keeps the same detail centered along the long axis: {beforeTurn} -> {HorizontalDetail()}.");
            KeyPress(pilotWindow, Key.R, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(Math.Abs(HorizontalDetail() - beforeTurn) <= 1,
                $"Rotating back restores the original detail: {beforeTurn} -> {HorizontalDetail()}.");
            KeyPress(pilotWindow, Key.R, KeyModifiers.Control | KeyModifiers.Shift);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            KeyPress(pilotWindow, Key.W, KeyModifiers.None);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var widthAction = pilotView.FindControl<MenuItem>("FitWidthAction")!;
            Check(widthAction.IsChecked && pilotModel.FitWidthText == "幅に合わせる" &&
                !pilotView.FindControl<MenuItem>("FitAction")!.IsChecked &&
                pilotViewport.Extent.Width <= pilotViewport.Viewport.Width + 1 &&
                pilotViewport.Extent.Height > pilotViewport.Viewport.Height &&
                Math.Abs(pilotImage.Bounds.Height - (pilotViewport.Viewport.Width - 72)) <= 2,
                $"Width fit should leave only vertical scrolling: {pilotViewport.Bounds} {pilotViewport.Extent} {pilotViewport.Viewport} {pilotImage.Bounds}.");
            double ReadingPosition() => pilotViewport.TranslatePoint(
                new Point(pilotViewport.Viewport.Width / 2, pilotViewport.Viewport.Height / 2),
                pilotImage)!.Value.X / pilotImage.Bounds.Width;
            void ResizePilot(double width, double height)
            {
                pilotView.Width = width;
                pilotView.Height = height;
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            }

            pilotViewport.Offset = new Vector(0, 60);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var readingPosition = ReadingPosition();
            var originalHeight = pilotViewport.Extent.Height;
            ResizePilot(302, 320);
            Check(pilotViewport.Extent.Height > originalHeight && widthAction.IsChecked &&
                Math.Abs(ReadingPosition() - readingPosition) < 0.01,
                $"Resizing a rotated image should keep the same detail centered: {readingPosition} -> {ReadingPosition()}.");
            KeyPress(pilotWindow, Key.End, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            ResizePilot(270, 290);
            Check(Math.Abs(pilotViewport.Offset.Y + pilotViewport.Viewport.Height - pilotViewport.Extent.Height) < 1,
                "The bottom of a width-fitted image stays visible on resize.");
            KeyPress(pilotWindow, Key.Home, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            ResizePilot(302, 320);
            Check(pilotViewport.Offset.Y == 0, "Width fit keeps the top edge visible on resize.");
            ResizePilot(270, 320);
            pilotModel.SelectZoomCommand.Execute(400);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(!widthAction.IsChecked, "A preset leaves fit-width mode.");
            KeyPress(pilotWindow, Key.End, KeyModifiers.Control);
            Check(pilotViewport.Offset.Y > 0 &&
                Math.Abs(pilotViewport.Offset.Y + pilotViewport.Viewport.Height - pilotViewport.Extent.Height) < 1 &&
                Math.Abs(pilotViewport.Offset.X - Math.Max(0, pilotViewport.Extent.Width - pilotViewport.Viewport.Width)) < 1,
                "The rotated pilot uses the displayed axes for Ctrl+End.");
            KeyPress(pilotWindow, Key.Home, KeyModifiers.Control);
            Check(pilotViewport.Offset == default && pilotModel.ZoomPercent == 400, "Pilot corner navigation preserves zoom.");
            KeyPress(pilotWindow, Key.R, KeyModifiers.Control);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(pilotModel.Rotation == 0 && pilotViewport.Extent == landscape, "Rotating back restores the pilot scroll extent.");
            KeyPress(pilotWindow, Key.H, KeyModifiers.None);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var heightAction = pilotView.FindControl<MenuItem>("FitHeightAction")!;
            Check(heightAction.IsChecked && !widthAction.IsChecked && pilotModel.FitHeightText == "高さに合わせる" &&
                pilotViewport.Extent.Height <= pilotViewport.Viewport.Height + 1 &&
                pilotViewport.Extent.Width > pilotViewport.Viewport.Width &&
                Math.Abs(pilotImage.Bounds.Height - (pilotViewport.Viewport.Height - 72)) <= 2,
                $"Height fit leaves only horizontal scrolling: {pilotViewport.Extent} {pilotViewport.Viewport} {pilotImage.Bounds}.");
            pilotViewport.Offset = new Vector((pilotViewport.Extent.Width - pilotViewport.Viewport.Width) / 3, 0);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var horizontalPosition = ReadingPosition();
            ResizePilot(270, 360);
            Check(Math.Abs(ReadingPosition() - horizontalPosition) < 0.01 && heightAction.IsChecked,
                $"Height fit keeps the centered detail on resize: {horizontalPosition} -> {ReadingPosition()}.");
            KeyPress(pilotWindow, Key.End, KeyModifiers.Shift);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            ResizePilot(270, 320);
            Check(Math.Abs(pilotViewport.Offset.X + pilotViewport.Viewport.Width - pilotViewport.Extent.Width) < 1,
                "Height fit keeps the right edge on resize.");
            KeyPress(pilotWindow, Key.Home, KeyModifiers.Shift);
            pilotModel.SelectZoomCommand.Execute(400);
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(!heightAction.IsChecked, "A fixed zoom exits height fit.");
            var pilotPoint = pilotViewport.TranslatePoint(new Point(80, 80), host)!.Value;
            pilotViewport.Offset = new Vector(40, 40);
            host.UpdateLayout();
            host.MouseDown(pilotPoint, MouseButton.Middle);
            host.MouseMove(pilotPoint + new Vector(12, 0));
            host.MouseUp(pilotPoint + new Vector(12, 0), MouseButton.Middle);
            host.MouseMove(pilotPoint);
            Check(pilotViewport.Offset.X == 28 && pilotModel.ZoomPercent == 400,
                "Pilot middle-button pan ends on release without changing zoom.");
            var pilotZoom = pilotView.FindControl<Button>("CompactZoomLabel")!;
            Check(pilotZoom.Focus(NavigationMethod.Tab), "The pilot zoom control accepts keyboard focus.");
            pilotViewport.Offset = new Vector(0, 40);
            var startY = pilotViewport.Offset.Y;
            var stepWidth = pilotViewport.Viewport.Width * 0.9;
            Check(stepWidth > 0 && pilotViewport.Extent.Width - pilotViewport.Viewport.Width > stepWidth,
                "The pilot fixture has more than one horizontal page.");
            void PageAcross(Key key, PhysicalKey physical)
            {
                host.KeyPress(key, RawInputModifiers.Shift, physical, null);
                host.KeyRelease(key, RawInputModifiers.Shift, physical, null);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
            }
            PageAcross(Key.PageDown, PhysicalKey.PageDown);
            Check(Math.Abs(pilotViewport.Offset.X - stepWidth) < 1 && pilotViewport.Offset.Y == startY &&
                pilotZoom.IsFocused, "The pilot pans one horizontal page from toolbar focus.");
            PageAcross(Key.PageUp, PhysicalKey.PageUp);
            Check(pilotViewport.Offset.X < 1 && pilotViewport.Offset.Y == startY && pilotModel.ZoomPercent == 400,
                "The pilot pans back without changing zoom.");
            host.KeyPress(Key.Right, RawInputModifiers.Control, PhysicalKey.ArrowRight, null);
            host.KeyRelease(Key.Right, RawInputModifiers.Control, PhysicalKey.ArrowRight, null);
            Dispatcher.UIThread.RunJobs();
            Check(Math.Abs(pilotViewport.Offset.X - pilotViewport.Viewport.Width / 8) < 1 &&
                pilotViewport.Offset.Y == startY && pilotZoom.IsFocused, "The pilot pans by a viewport fraction without leaving the toolbar.");
            settings.Language = "zh-CN";
            Dispatcher.UIThread.RunJobs();
            Check(pilotModel.ZoomLevelText == "缩放比例", "Zoom presets follow the pilot language.");
            Check(pilotWindow.Title == "pilot.svg · 图像查看器预览版", "Pilot title lost the file or language.");
            manager.Close(pilotWindow);
            using var failed = new ImageViewerViewModel(localization, (_, _) => throw new IOException("private path"));
            failed.OpenPathAsync("/bad.png").GetAwaiter().GetResult();
            Check(failed.StatusText == "无法打开图片。请检查文件和连接。", "File error exposed raw details.");
            settings.Language = "en-US";
            Dispatcher.UIThread.RunJobs();
            Check(failed.StatusText == "Cannot open the image. Check the file and connection.", "Error did not translate.");
            Check(pilotView.DataContext is ImageViewerViewModel { HasImage: false }, "Closing the package window retained the image.");

            fixture.IsSshSession = false;
            fixture.Connection = new ExternalServerConnection(memory.Capture(auth));
            pilot.ActivateAsync(context).GetAwaiter().GetResult();
            var blank = manager.Windows.Single();
            var picker = (ImageViewerViewModel)((ImageViewerView)blank.View.Content!).DataContext!;
            Check(!picker.SelectZoomCommand.CanExecute(100), "An empty viewer disables zoom presets.");
            var blankView = (ImageViewerView)blank.View.Content!;
            Check(!blankView.FindControl<MenuItem>("FitAction")!.IsChecked &&
                !blankView.FindControl<MenuItem>("ResetZoomAction")!.IsChecked &&
                blankView.FindControl<MenuItem>("ZoomLevels")!.Items.OfType<MenuItem>().All(item => !item.IsChecked),
                "An empty viewer does not report a selected zoom mode.");
            Check(!picker.HasImage && picker.OpenImageCommand.CanExecute(null), "Empty viewer cannot open an image.");
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var openImage = blankView.FindControl<Button>("OpenImage")!;
            Check(openImage.Focus(NavigationMethod.Tab), "Focus the empty viewer's open action.");
            fixture.PendingPick = new();
            var initialPick = picker.OpenImageCommand.ExecuteAsync(null);
            Check(!initialPick.IsCompleted && !openImage.IsEffectivelyEnabled, "Pending file selection disables Open.");
            fixture.PendingPick.SetResult(new(AppCapabilityResult.Succeeded));
            Dispatcher.UIThread.RunJobs();
            initialPick.GetAwaiter().GetResult();
            fixture.PendingPick = null;
            Dispatcher.UIThread.RunJobs();
            Check(openImage.IsFocused && openImage.IsEffectivelyEnabled,
                $"Cancelling file selection restores the empty viewer's Open button. Focus: {host.FocusManager?.GetFocusedElement()}");
            fixture.PickResult = new(AppCapabilityResult.Succeeded, "/test/chosen.svg");
            KeyPress(blank, Key.O, KeyModifiers.Control);
            Check(picker.HasImage && picker.CurrentPath == "/test/chosen.svg" && blank.Title == "chosen.svg · Image Viewer Pilot"
                && fixture.Options is { Mode: ServerFilePickerMode.OpenFile, Title: "Open image" }
                && fixture.Options.Filters!.Single().Patterns.Contains("*.svg"), "Ctrl+O did not open a filtered server image.");
            var pendingPicker = fixture.PendingPicker = new();
            var picking = picker.OpenImageCommand.ExecuteAsync(null);
            picker.OpenPathAsync("/newer.svg").GetAwaiter().GetResult();
            pendingPicker.SetResult(new(AppCapabilityResult.Succeeded, "/older.svg"));
            picking.GetAwaiter().GetResult();
            fixture.PendingPicker = null;
            Check(picker.CurrentPath == "/newer.svg" && fixture.ReadPath == "/newer.svg",
                "A late picker read the superseded path.");
            var slow = fixture.Pending = new();
            var slowLoad = picker.OpenPathAsync("/slow.svg");
            fixture.Pending = null;
            picker.OpenPathAsync("/fast.svg").GetAwaiter().GetResult();
            var stale = new MemoryStream(Svg);
            slow.SetResult(new(AppCapabilityResult.Succeeded, stale, "slow.svg"));
            slowLoad.GetAwaiter().GetResult();
            Check(!stale.CanRead && picker.CurrentPath == "/fast.svg", "Late stream replaced the current selection.");
            var revoked = fixture.Pending = new();
            var revokedLoad = picker.OpenPathAsync("/revoked.svg");
            fixture.Pending = null;
            fixture.ReadPermission = AppPermissionStatus.Denied;
            var rejected = new MemoryStream(Svg);
            revoked.SetResult(new(AppCapabilityResult.Succeeded, rejected, "revoked.svg"));
            revokedLoad.GetAwaiter().GetResult();
            Check(!rejected.CanRead && !picker.HasImage && picker.CurrentPath is null && picker.NeedsPermission,
                "Late image survived permission loss.");
            fixture.ReadPermission = AppPermissionStatus.Granted;
            picker.OpenPathAsync("/test/chosen.svg").GetAwaiter().GetResult();
            picker.ResetZoomCommand.Execute(null);
            var displayed = picker.ImageSource;
            fixture.PickResult = new(AppCapabilityResult.Succeeded);
            picker.OpenImageCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(ReferenceEquals(displayed, picker.ImageSource) && picker.ZoomPercent == 100, "Cancel lost the current image.");
            fixture.PickResult = new(AppCapabilityResult.Unavailable);
            picker.OpenImageCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(ReferenceEquals(displayed, picker.ImageSource) && picker.ZoomPercent == 100
                && picker.StatusText.StartsWith("Cannot open"), "Picker failure lost the current image.");
            fixture.ReadPermission = AppPermissionStatus.Denied;
            picker.OpenPathAsync("/test/blocked.svg").GetAwaiter().GetResult();
            Check(picker.CanRetry, "Direct file denial did not expose retry before logout.");
            session.State = AuthSessionState.Unauthenticated;
            session.NotifyStateChanged();
            Dispatcher.UIThread.RunJobs();
            Check(!picker.CanRetry && picker.RetryPath is null && picker.RetryFileName is null && !picker.RetryCommand.CanExecute(null) && !picker.HasImage && !blank.Title.Contains("chosen.svg") && !picker.OpenImageCommand.CanExecute(null)
                && picker.StatusText == "Connection changed. Reopen Image Viewer.", "Sign-out retained the pilot preview or title.");
            manager.Close(blank);
            fixture.IsSshSession = true;
            Console.WriteLine("PASS IMAGE VIEWER: sign-out, server replacement, delayed response and SSH isolation.");
            fixture.ReadPermission = AppPermissionStatus.Denied;
            settings.Language = "zh-CN";
            Dispatcher.UIThread.RunJobs();
            pilot.OpenFileAsync(context, "/test/denied.svg").GetAwaiter().GetResult();
            var deniedView = (ImageViewerView)manager.Windows.Single().View.Content!;
            var denied = (ImageViewerViewModel)deniedView.DataContext!;
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            deniedView.Width = 360;
            deniedView.Height = 320;
            var deniedViewport = deniedView.FindControl<ScrollViewer>("ImageViewport")!;
            var retry = deniedView.FindControl<Button>("RetryImage")!;
            var retryFile = deniedView.FindControl<TextBlock>("RetryFile")!;
            Check(retryFile.IsEffectivelyVisible && retryFile.Text == "denied.svg" &&
                Equals(ToolTip.GetTip(retryFile), "/test/denied.svg"), "The retry target must identify the denied image.");
            foreach (var culture in new[] { "en-US", "ja-JP", "zh-CN" })
            {
                settings.Language = culture;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                foreach (var button in deniedViewport.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
                {
                    var point = button.TranslatePoint(default, deniedViewport)!.Value;
                    Check(point.X >= 0 && point.Y >= 0 && point.X + button.Bounds.Width <= deniedViewport.Bounds.Width + 1 &&
                        point.Y + button.Bounds.Height <= deniedViewport.Bounds.Height + 1, $"{culture} clips {button.Content} in the denied view.");
                }
            }
            Check(retry.IsEffectivelyVisible && retry.IsEffectivelyEnabled && Equals(retry.Content, "重试"),
                "A denied file needs a localized retry action.");
            var longPath = "/test/" + new string('W', 180) + ".svg";
            denied.OpenPathAsync(longPath).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            var emptyLink = deniedView.FindControl<Button>("RetryFileLink")!;
            Check(emptyLink.Bounds.Width <= deniedViewport.Bounds.Width && retryFile.TextLayout.TextLines.Any(l => l.HasCollapsed),
                "A long file name should be ellipsized within the empty view.");
            var linkPoint = emptyLink.TranslatePoint(new Point(8, 8), host)!.Value;
            host.MouseDown(linkPoint, MouseButton.Left);
            host.MouseUp(linkPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            var emptyPopup = (Flyout)emptyLink.Flyout!;
            var fullPath = (SelectableTextBlock)((ScrollViewer)emptyPopup.Content!).Content!;
            host.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            host.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
            Dispatcher.UIThread.RunJobs();
            Check(emptyPopup.IsOpen && fullPath.SelectedText == longPath, "Select all must include the complete server path.");
            denied.OpenPathAsync("/test/denied.svg").GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Check(!emptyPopup.IsOpen && string.IsNullOrEmpty(fullPath.Text), "A new request must remove the old path.");
            denied.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(!denied.HasImage && denied.CanRetry && denied.NeedsPermission, "Retry must recheck access.");
            Check(!denied.ZoomInCommand.CanExecute(null) && !denied.ZoomOutCommand.CanExecute(null)
                && !denied.ResetZoomCommand.CanExecute(null) && !denied.FitToViewCommand.CanExecute(null),
                "Image controls were enabled without an image.");
            Check(!denied.HasImage && denied.StatusText == "请在设置中允许此应用读取服务器文件。", "The pilot did not explain the denied capability in the workspace language.");
            Check(denied.NeedsPermission && denied.PermissionsText == "应用权限", "No permission recovery action.");
            void OpenPermissions() => denied.ShowPermissionsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            fixture.SettingsResult = Task.FromException(new InvalidOperationException());
            OpenPermissions();
            Check(denied.NeedsPermission && denied.StatusText == "无法打开权限设置。", "Settings failure must keep the retry action.");
            fixture.SettingsResult = Task.FromCanceled(new CancellationToken(true));
            OpenPermissions();
            Check(denied.NeedsPermission && denied.StatusText == "无法打开权限设置。", "Cancelling settings lost the retry action.");
            KeyPress(manager.Windows.Single(), Key.F5, KeyModifiers.Control);
            Check(denied.StatusText == "无法打开权限设置。", "Modified F5 must not issue a retry.");
            KeyPress(manager.Windows.Single(), Key.F5, KeyModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Check(denied.CanRetry && denied.NeedsPermission && denied.StatusText == "请在设置中允许此应用读取服务器文件。",
                "F5 retries the original file and rechecks permission.");
            fixture.SettingsResult = Task.CompletedTask;
            OpenPermissions();
            Check(fixture.SettingsVisits == 3 && !denied.HasImage && denied.NeedsPermission
                && denied.StatusText == "请在设置中允许此应用读取服务器文件。", "Retry should clear the settings error without assuming a grant.");
            var pendingSettings = new TaskCompletionSource();
            fixture.SettingsResult = pendingSettings.Task;
            var openingSettings = denied.ShowPermissionsCommand.ExecuteAsync(null);
            fixture.ReadPermission = AppPermissionStatus.Granted;
            fixture.PickResult = new(AppCapabilityResult.Succeeded, "/test/unrelated.svg");
            host.UpdateLayout();
            var retryPoint = retry.TranslatePoint(new Point(retry.Bounds.Width / 2, retry.Bounds.Height / 2), host)!.Value;
            host.MouseDown(retryPoint, MouseButton.Left);
            host.MouseUp(retryPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(denied.HasImage && !denied.NeedsPermission && !denied.CanRetry && fixture.ReadPath == "/test/denied.svg",
                "Retry after grant must use the original file without picking another.");
            var openedStatus = denied.StatusText;
            pendingSettings.SetException(new InvalidOperationException());
            openingSettings.GetAwaiter().GetResult();
            Check(!denied.NeedsPermission && denied.StatusText == openedStatus, "Late settings failure replaced the new image status.");
            denied.ResetZoomCommand.Execute(null);
            denied.RotateRightCommand.Execute(null);
            var original = denied.ImageSource;
            // Per-file rejection while the app still has its read grant.
            fixture.Pending = new();
            fixture.Pending.SetResult(new(AppCapabilityResult.PermissionDenied, null, null));
            denied.OpenPathAsync("/test/replacement.svg").GetAwaiter().GetResult();
            fixture.Pending = null;
            fixture.ReadPermission = AppPermissionStatus.Denied;
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Check(deniedView.FindControl<Button>("RetryReplacement")!.IsEffectivelyVisible &&
                ReferenceEquals(original, denied.ImageSource) && denied.ZoomPercent == 100 && denied.Rotation == 90,
                "A denied replacement must preserve the original image, zoom and retry action.");
            var access = deniedView.FindControl<Button>("ReplacementPermissions")!;
            var notice = deniedView.FindControl<TextBlock>("ReplacementNotice")!;
            var retryReplacement = deniedView.FindControl<Button>("RetryReplacement")!;
            var replacementFile = deniedView.FindControl<TextBlock>("ReplacementFile")!;
            deniedView.Height = 220;
            var zoomControl = deniedView.FindControl<Button>("CompactZoomLabel")!;
            foreach (var paneWidth in new[] { 240, 320 })
            foreach (var culture in new[] { "en-US", "ja-JP", "zh-CN" })
            {
                deniedView.Width = paneWidth;
                settings.Language = culture;
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                var start = access.TranslatePoint(default, deniedView)!.Value;
                Check(replacementFile.IsEffectivelyVisible && replacementFile.Text == "replacement.svg" &&
                    Equals(ToolTip.GetTip(replacementFile), "/test/replacement.svg") &&
                    Avalonia.Automation.AutomationProperties.GetHelpText(retryReplacement) == "/test/replacement.svg" &&
                    denied.DocumentName != replacementFile.Text, "Retry must identify the replacement rather than the displayed image.");
                var retryStart = retryReplacement.TranslatePoint(default, deniedView)!.Value;
                Check(access.IsEffectivelyVisible && access.IsEffectivelyEnabled && notice.Text == denied.StatusText &&
                    start.X + access.Bounds.Width <= retryStart.X && retryStart.X + retryReplacement.Bounds.Width <= paneWidth &&
                    start.Y + access.Bounds.Height <= 220 && deniedViewport.Bounds.Height > 60,
                    $"{culture} replacement permission and retry controls must fit below the image.");
                using var preview = new RenderTargetBitmap(new PixelSize(paneWidth, 220));
                preview.Render(deniedView);
                var suffix = paneWidth == 320 ? "" : $"-{paneWidth}";
                preview.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"image-permission-{culture}{suffix}.png"),
                    PngBitmapEncoderOptions.Default);
                foreach (var action in new[] { access, retryReplacement, zoomControl })
                {
                    var label = action.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == action.Content?.ToString());
                    Check(action.IsEffectivelyVisible && label.TextLayout.Width <= label.Bounds.Width + 1 &&
                        label.TextLayout.TextLines.All(line => !line.HasCollapsed),
                        $"{culture} {paneWidth}: {action.Name} must show its full label.");
                }
            }
            deniedView.Width = 240;
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            var recoveryZoomPoint = zoomControl.TranslatePoint(default, deniedView)!.Value;
            var filePoint = replacementFile.TranslatePoint(default, deniedView)!.Value;
            Check(filePoint.X + replacementFile.Bounds.Width <= recoveryZoomPoint.X &&
                recoveryZoomPoint.Y + zoomControl.Bounds.Height <= notice.TranslatePoint(default, deniedView)!.Value.Y &&
                denied.ZoomPercent == 100 && denied.Rotation == 90 && ReferenceEquals(original, denied.ImageSource),
                "The narrow recovery layout separates zoom from the file link and preserves the original view.");
            var link = deniedView.FindControl<Button>("ReplacementFileLink")!;
            Check(link.Focus(), "The replacement path must be keyboard accessible.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            var popup = (Flyout)link.Flyout!;
            var pathText = (SelectableTextBlock)((ScrollViewer)popup.Content!).Content!;
            Check(popup.IsOpen && pathText.IsFocused && pathText.Text == "/test/replacement.svg" &&
                ReferenceEquals(original, denied.ImageSource), "Enter must reveal a selectable path without opening the image.");
            host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Check(!popup.IsOpen && link.IsFocused && string.IsNullOrEmpty(pathText.Text), "Escape must return to the file link.");
            var visits = fixture.SettingsVisits;
            fixture.SettingsResult = Task.CompletedTask;
            Check(access.Focus(), "Replacement permissions must be keyboard accessible.");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Check(fixture.SettingsVisits == visits + 1 && denied.CanRetry && denied.NeedsPermission &&
                ReferenceEquals(original, denied.ImageSource) && denied.ZoomPercent == 100 && denied.Rotation == 90,
                "Opening permissions must preserve the current image and pending replacement.");
            fixture.ReadPermission = AppPermissionStatus.Granted;
            fixture.PendingPick = new();
            var reads = fixture.ReadCount;
            Check(retryReplacement.Focus(NavigationMethod.Tab), "Focus retry before choosing another file.");
            var choosingReplacement = denied.OpenImageCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            Check(!choosingReplacement.IsCompleted && retryReplacement.IsEffectivelyVisible &&
                !retryReplacement.IsEffectivelyEnabled && !access.IsEffectivelyEnabled &&
                replacementFile.IsEffectivelyVisible && replacementFile.Text == "replacement.svg",
                "Pending picker keeps the failed file visible without enabling competing actions.");
            KeyPress(manager.Windows.Single(), Key.F5, KeyModifiers.None);
            denied.RetryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            OpenPermissions();
            Check(fixture.ReadCount == reads && fixture.SettingsVisits == visits + 1,
                "F5, direct retry and settings must not compete with file selection.");
            fixture.PendingPick.SetResult(new(AppCapabilityResult.Succeeded));
            Dispatcher.UIThread.RunJobs();
            choosingReplacement.GetAwaiter().GetResult();
            fixture.PendingPick = null;
            Check(retryReplacement.IsFocused && retryReplacement.IsEffectivelyEnabled && access.IsEffectivelyEnabled &&
                denied.RetryPath == "/test/replacement.svg" && ReferenceEquals(original, denied.ImageSource) &&
                denied.ZoomPercent == 100 && denied.Rotation == 90,
                "Cancelling file selection restores recovery actions and the original image transform.");
            fixture.PendingPick = new();
            var cancelledPick = denied.OpenImageCommand.ExecuteAsync(null);
            var moreAfterPicker = deniedView.FindControl<Button>("ViewerMore")!;
            Check(moreAfterPicker.Focus(NavigationMethod.Tab), "Move focus while the picker is pending.");
            fixture.PendingPick.SetCanceled();
            Dispatcher.UIThread.RunJobs();
            cancelledPick.GetAwaiter().GetResult();
            fixture.PendingPick = null;
            Dispatcher.UIThread.RunJobs();
            Check(moreAfterPicker.IsFocused, "Picker cancellation must respect a newer toolbar focus.");
            fixture.ReadPermission = AppPermissionStatus.Denied;
            denied.OpenImageCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
            Check(!denied.HasImage && !denied.CanRetry && denied.NeedsPermission, "Revoked picker retained image or retry path.");
            Check(!link.IsEffectivelyVisible && !zoomControl.IsEffectivelyVisible,
                "Revoked permission clears the image, retry link and zoom bar.");
            fixture.ReadPermission = AppPermissionStatus.Granted;
            denied.OpenPathAsync("/test/replacement.svg").GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Check(!access.IsEffectivelyVisible && !notice.IsEffectivelyVisible && !retryReplacement.IsEffectivelyVisible &&
                !replacementFile.IsEffectivelyVisible && denied.RetryPath is null,
                "Successful replacement must clear the permission notice and retry.");
            Check(denied.Rotation == 0 && denied.HasImage && !ReferenceEquals(original, denied.ImageSource),
                "A successful replacement starts at the source orientation.");
            Console.WriteLine("PASS IMAGE VIEWER: rotation, fit, manual scale and replacement orientation.");
            Console.WriteLine("PASS IMAGE VIEWER: settings retry, cancellation and stale failure.");
            Console.WriteLine("PASS IMAGE VIEWER: picker, cancellation, permission recovery, fit and manual zoom.");
            Console.WriteLine("PASS IMAGE VIEWER: official identity, shared SVG view and icon, shortcuts, live localization and SDK file permissions.");
        }
        finally
        {
            foreach (var window in manager.Windows.ToArray()) manager.ForceClose(window);
            host.Close();
            settings.Language = originalLanguage;
        }
    }

    private static void CheckFit(ImageViewerViewModel model)
    {
        model.FitToViewCommand.Execute(null);
        model.SetViewportSize(90, 100);
        Check(Math.Abs(model.DisplayWidth - 18) < 0.01 && model.ZoomPercent == 15, "Fit did not follow a narrow viewport.");
        model.ZoomOutCommand.Execute(null);
        Check(model.ZoomPercent < 15, "Zoom out enlarged a fitted image.");
        var manual = model.ZoomPercent;
        model.SetViewportSize(980, 700);
        Check(model.ZoomPercent == manual, "Resize discarded manual zoom.");
        model.FitToViewCommand.Execute(null);
        Check(model.ZoomPercent == 400 && !model.ZoomInCommand.CanExecute(null), "Fit exceeded the zoom limit.");
        model.SetViewportSize(192, 132);
        model.RotateRightCommand.Execute(null);
        Check(model.ZoomPercent == 50, "Fit must use the rotated height.");
        model.FitWidthCommand.Execute(null);
        Check(model.ZoomPercent == 200, "Tall images can fill the available width.");
        model.SetViewportSize(252, 132);
        Check(model.ZoomPercent == 300, "Fit width follows resize independently of height.");
        model.RotateLeftCommand.Execute(null);
        Check(model.ZoomPercent == 150, "Fit width follows the displayed orientation.");
        model.FitHeightCommand.Execute(null);
        Check(model.ZoomPercent == 100, "Height fit fills the available height.");
        model.SetViewportSize(252, 192);
        Check(model.ZoomPercent == 200, "Fit height follows resize independently of width.");
        model.RotateRightCommand.Execute(null);
        Check(model.ZoomPercent == 100, "Height fit follows the displayed orientation.");
        model.RotateLeftCommand.Execute(null);
        model.RotateRightCommand.Execute(null);
        model.SetViewportSize(192, 132);
        model.FitToViewCommand.Execute(null);
        model.RotateLeftCommand.Execute(null);
        Check(model.ZoomPercent == 100, "Fit restores the source aspect ratio.");
        model.SetViewportSize(73, 200);
        Check(model.DisplayWidth <= 1.001 && !model.ZoomOutCommand.CanExecute(null), "Very small fit was clipped.");
        model.ResetZoomCommand.Execute(null);
        model.SetViewportSize(200, 130);
        Check(model.ZoomPercent == 100 && model.ZoomText == "100%", "Resize discarded actual size.");
    }

    private static ImageViewerView CheckViewer(ManagedWindow window)
    {
        var view = (ImageViewerView)window.View.Content!;
        Check(view.DataContext is ImageViewerViewModel { HasImage: true, PixelWidth: 120, PixelHeight: 60, DisplayWidth: > 0 },
            "The shared viewer did not decode or size the SVG.");
        Check(window.View.HeaderLeading is Image { Source: not null } && window.View.HeaderTrailing is StackPanel,
            "The shared view did not attach its icon and actions to the managed title bar.");
        return view;
    }

    private static void KeyPress(ManagedWindow window, Key key, KeyModifiers modifiers)
    {
        window.View.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });
        window.View.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = modifiers });
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

public class ImageViewerPackageFixture : DispatchProxy, IServerFiles, IExternalAppWindowService, IAppPermissionScope
{
    private IWindowManager _manager = null!;
    private ISystemLanguage _language = null!;
    private AppId _id;
    internal IExternalServerConnection? Connection { get; set; }
    internal IExternalMediaService? Media { get; set; }
    internal TaskCompletionSource<ServerFileReadResult>? Pending { get; set; }
    public int ReadCount { get; private set; }
    public TaskCompletionSource<ServerFilePickResult>? PendingPick { get; set; }
    public string? ReadPath { get; private set; }
    public AppPermissionStatus ReadPermission { get; set; } = AppPermissionStatus.Granted;
    public int PermissionRequests { get; private set; }
    public bool IsSshSession { get; set; }
    public EditorWriteCapabilities GetEditorWriteCapabilities(string path) =>
        new(false, false, null, null, AppCapabilityResult.Unavailable);
    public bool IsPathCaseSensitive => true;
    public IAppActivation? Activations { get; set; }
    public ITerminalSessionDiscovery? TerminalSessions { get; set; }

    internal void Initialize(IWindowManager manager, ISystemLanguage language, AppId id)
    {
        _manager = manager;
        _language = language;
        _id = id;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_ServerFiles" or "get_Windows" or "get_Permissions" => this,
        "get_ServerConnection" => Connection,
        "get_Media" when Media is not null => Media,
        "get_SystemLanguage" => _language,
        "get_TextEditorPreferences" => null,
        "get_Activations" when Activations is not null => Activations,
        "get_TerminalSessions" => TerminalSessions,
        _ => throw new NotSupportedException(method?.Name),
    };

    public Task<ServerFileReadResult> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ReadCount++;
        ReadPath = path;
        if (Pending != null) return Pending.Task;
        return Task.FromResult(ReadPermission != AppPermissionStatus.Granted
            ? new ServerFileReadResult(AppCapabilityResult.PermissionDenied, null, null)
            : new ServerFileReadResult(AppCapabilityResult.Succeeded, new MemoryStream(ImageViewerWorkspaceChecks.Svg), "pilot.svg"));
    }

    public Task<AppCapabilityResult> WriteAsync(string path, byte[] content, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public Task<ServerFileContentResult> ReadAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public Task<ServerDirectoryResult> ListDirectoryAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public Task<ServerFileEntryResult> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public Task<ServerFileWriteResult> WriteConditionalAsync(string path, byte[] content, string? expectedVersion,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<AppCapabilityResult> CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public Task<ServerFileRenameResult> RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public Task<AppCapabilityResult> DeleteAsync(string path, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    public TaskCompletionSource<ServerFilePickResult>? PendingPicker { get; set; }
    public ServerFilePickResult PickResult { get; set; } = new(AppCapabilityResult.Succeeded);
    public ServerFilePickerOptions? Options { get; private set; }
    public Task<ServerFilePickResult> PickAsync(IExternalAppWindowHandle owner, ServerFilePickerOptions options, ManagedWindow? dialogOwner = null)
    {
        Options = options;
        return PendingPick?.Task ?? PendingPicker?.Task ?? Task.FromResult(PickResult);
    }

    public AppPermissionStatus GetStatus(string permissionId) => ReadPermission;
    public bool IsGranted(string permissionId) => ReadPermission == AppPermissionStatus.Granted;
    public Task<AppPermissionStatus> RequestAsync(string permissionId, CancellationToken cancellationToken = default)
    {
        PermissionRequests++;
        ReadPermission = AppPermissionStatus.Granted;
        return Task.FromResult(ReadPermission);
    }
    public Task SettingsResult { get; set; } = Task.CompletedTask;
    public int SettingsVisits { get; private set; }
    public Task OpenSettingsAsync()
    {
        SettingsVisits++;
        return SettingsResult;
    }

    public IExternalAppWindowHandle ShowWindow(string title, Control content, Rect? bounds = null, string? iconGlyph = null,
        bool canResize = true, bool canMinimize = true, bool canMaximize = true) =>
        new WindowHandle(_manager, _manager.Create(new WindowCreateOptions(_id, title, content, bounds)));

    private sealed class WindowHandle : IExternalAppWindowHandle
    {
        private readonly CancellationTokenSource _closed = new();
        public WindowHandle(IWindowManager manager, ManagedWindow window)
        {
            Window = window;
            manager.WindowClosed += Close;
            void Close(object? sender, ManagedWindow closed)
            {
                if (closed != window) return;
                manager.WindowClosed -= Close;
                _closed.Cancel();
                _closed.Dispose();
            }
        }
        public ManagedWindow Window { get; }
        public CancellationToken Closed => _closed.Token;
        public bool IsFullScreen => Window.IsFullScreen;
        public void EnterFullScreen() => throw new NotSupportedException();
        public void ExitFullScreen() => throw new NotSupportedException();
        public Task<TResult?> ShowDialogAsync<TResult>(string title, Func<ModalDialog<TResult>, Control> content, RelaxKonOS.Core.Primitives.Size preferredSize)
            => throw new NotSupportedException();
        public Task<TResult?> ShowOwnedDialogAsync<TResult>(ManagedWindow owner, string title,
            Func<ModalDialog<TResult>, Control> content, RelaxKonOS.Core.Primitives.Size preferredSize) =>
            throw new NotSupportedException();
        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel) => throw new NotSupportedException();
        public Task<bool> ConfirmNestedAsync<T>(ModalDialog<T> owner, string title, string message, string confirmLabel) =>
            throw new NotSupportedException();
    }
}
