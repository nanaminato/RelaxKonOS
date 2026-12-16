using System.Reflection;
using System.Runtime.InteropServices;
using RelaxKonOS.Client.Services.Dialogs;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Core.Applications;
using Rect = RelaxKonOS.Core.Primitives.Rect;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using Avalonia;
using Avalonia.Controls;
using NavigationMethod = Avalonia.Input.NavigationMethod;
using Avalonia.Threading;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Views;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Runtime;
using RelaxKonOS.Example.Windows11DesktopShell;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;
using RelaxKonOS.Shell;
using RelaxKonOS.UI.Themes.SystemStyle;
using RelaxKonOS.WindowManager;

internal static class NativeShellScaleChecks
{
    public static void Run(bool closeChecks, bool dark, string? locale = null) =>
        RunNative(() => VerifyAsync(closeChecks, dark ? ThemeKind.Dark : ThemeKind.Light, locale: locale), allowX11: true);

    internal static void RunNative(Func<Task> verify, bool allowX11 = false)
    {
        if (!OperatingSystem.IsWindows() && !(allowX11 && X11PreviewInput.Enabled))
            throw new PlatformNotSupportedException("Use Windows or an isolated Xvfb display for shell scaling.");
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<PreviewTestApp>().UsePlatformDetect().SetupWithoutStarting();
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                Dispatcher.UIThread.Post(async () =>
                {
                    try { await verify(); result.TrySetResult(); }
                    catch (Exception error) { result.TrySetException(error); }
                    finally { stop.Cancel(); }
                });
                Dispatcher.UIThread.MainLoop(stop.Token);
                if (!result.Task.IsCompleted) result.TrySetException(new TimeoutException());
            }
            catch (Exception error) { result.TrySetException(error); }
        });
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        result.Task.GetAwaiter().GetResult();
    }

    private static void CheckVisible(Control item, Control viewport)
    {
        var corner = item.TranslatePoint(default, viewport)!.Value;
        if (!item.IsEffectivelyVisible || item.Bounds.Width <= 0 || item.Bounds.Height <= 0 || corner.Y < -1 || corner.X < -1 ||
            corner.Y + item.Bounds.Height > viewport.Bounds.Height + 1 ||
            corner.X + item.Bounds.Width > viewport.Bounds.Width + 1)
            throw new InvalidOperationException($"Clipped control {item.Bounds} at {corner} in {viewport.Bounds}.");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(nint hwnd, uint message, nuint keyState, nint coordinates);

    internal static async Task CheckFullScreenSwitchAsync(RelaxKonOS.WindowManager.WindowManager windows,
        SystemUiCoordinator coordinator, ManagedWindow owner, Control surface, Action<PixelPoint> setProbe,
        Func<string, bool, Task> check)
    {
        PixelPoint Center() => surface.PointToScreen(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2));
        windows.EnterFullScreen(owner);
        await Task.Delay(250);
        var probe = Center();
        setProbe(probe);
        await check("full screen", false);
        var panel = new Border { Background = Avalonia.Media.Brushes.DimGray };
        var regular = windows.Create(new WindowCreateOptions(new AppId("test.app0"), "Regular",
            panel, new Rect(12, 12, 650, 380)));
        try
        {
            await Task.Delay(150);
            if (!regular.IsActive || !new Avalonia.Rect(panel.Bounds.Size).Contains(panel.PointToClient(probe)))
                throw new Exception("Regular window did not cover the full-screen probe.");
            await check("regular window over full screen", true);
            if (!coordinator.CycleApplication(1) || !owner.IsActive || !owner.IsFullScreen)
                throw new Exception("Could not switch back to full screen.");
            await check("full screen reactivated", false);
        }
        finally
        {
            windows.ForceClose(regular);
            windows.ExitFullScreen(owner);
        }
        await Task.Delay(250);
        setProbe(Center());
        await check("regular size restored", false);
    }

    private static async Task CheckBarNavigationAsync(Window host, DesktopShellViewModel vm, SettingsWindowSession session)
    {
        var bar = host.FindControl<Border>("ConnectionBar")!;
        var handle = host.FindControl<Border>("ConnectionDragHandle")!;
        var caption = host.FindControl<StackPanel>("CaptionActions")!;
        var user = host.FindControl<StackPanel>("ConnectionUserLabel")!;
        bar.DataContext = null;
        session.User = null;
        bar.DataContext = vm;
        host.UpdateLayout();
        if (user.IsVisible) throw new InvalidOperationException("Missing user left a dangling account marker.");
        bar.DataContext = null;
        session.BaseUrl = "https://workspace-production-east.example.invalid:8443/";
        session.User = new(Guid.NewGuid(), "workspace-operator-international-東京-上海", RelaxKonOS.Protocol.Common.HostPlatformKind.Linux,
            "fixture", DateTimeOffset.UtcNow, null);
        bar.DataContext = vm;
        host.UpdateLayout();
        if (!user.IsEffectivelyVisible) throw new InvalidOperationException("Connection user was not restored.");
        foreach (var name in new[] { "PinButton", "FullScreenButton", "DisconnectButton" })
        {
            var button = host.FindControl<Button>(name)!;
            var glyph = (Control)button.Content!;
            var center = glyph.TranslatePoint(new Point(glyph.Bounds.Width / 2, glyph.Bounds.Height / 2), button)!.Value;
            if (button.Bounds.Width < 40 || Math.Abs(center.X - button.Bounds.Width / 2) > 1 ||
                Math.Abs(center.Y - button.Bounds.Height / 2) > 1)
                throw new InvalidOperationException($"{name} glyph at {center} in {button.Bounds.Size}.");
        }
        var icon = host.FindControl<Control>("HostIcon")!;
        var hwnd = host.TryGetPlatformHandle()!.Handle;
        async Task Press(uint key, int scan)
        {
            if (OperatingSystem.IsLinux())
            {
                X11PreviewInput.Press(hwnd, key);
                await Task.Delay(60);
                host.UpdateLayout();
                return;
            }
            var flags = (scan << 16) | 1;
            SendMessageW(hwnd, 0x100, key, flags);
            SendMessageW(hwnd, 0x101, key, flags | unchecked((int)0xc0000000));
            host.UpdateLayout();
        }
        double Left() => bar.TranslatePoint(default, host)!.Value.X;
        var opener = host.FindControl<Button>("InfoButton")!;
        var server = host.FindControl<TextBlock>("ConnectionServerLabel")!;
        var port = host.FindControl<TextBlock>("ConnectionPortLabel")!;
        if (server.Text != "workspace-production-east.example.invalid" || port.Text != ":8443" ||
            port.Bounds.Width <= 0 || port.TextLayout.TextLines.Any(line => line.HasCollapsed) ||
            port.TranslatePoint(new Point(port.Bounds.Width, 0), opener)!.Value.X > opener.Bounds.Width ||
            !Equals(ToolTip.GetTip(port), session.BaseUrl))
            throw new InvalidOperationException("The compact connection bar lost the host or nondefault port.");
        var account = user.Children.OfType<TextBlock>().Last();
        if (!server.TextLayout.TextLines.Any(line => line.HasCollapsed) ||
            !account.TextLayout.TextLines.Any(line => line.HasCollapsed) ||
            !Equals(ToolTip.GetTip(server), session.BaseUrl) || !Equals(ToolTip.GetTip(user), session.User.Username) ||
            Avalonia.Automation.AutomationProperties.GetHelpText(opener) != session.BaseUrl ||
            Avalonia.Automation.AutomationProperties.GetHelpText(handle) != session.User.Username)
            throw new InvalidOperationException("Truncated connection values need complete tooltips and accessible descriptions.");
        var panel = host.FindControl<Border>("ConnectionInfo")!;
        panel.DataContext = vm;
        if (!opener.Focus(Avalonia.Input.NavigationMethod.Tab)) throw new InvalidOperationException("Cannot focus connection info.");
        await Press(0x0d, 0x1c); // Enter
        if (!panel.IsEffectivelyVisible || !host.FindControl<Button>("CloseConnectionInfo")!.IsFocused ||
            host.FindControl<SelectableTextBlock>("ConnectionServerValue")!.Text != session.BaseUrl ||
            host.FindControl<SelectableTextBlock>("ConnectionUserValue")!.Text != session.User.Username)
            throw new InvalidOperationException("Keyboard connection details lost the original values or focus.");
        await Press(0x1b, 0x01); // Escape
        if (panel.IsVisible || !opener.IsFocused) throw new InvalidOperationException("Escape did not return to connection info.");
        if (!host.FindControl<Button>("PinButton")!.Focus(Avalonia.Input.NavigationMethod.Tab))
            throw new InvalidOperationException("Cannot focus connection bar pin.");
        await Press(0x09, 0x0f); // Tab
        if (!handle.IsFocused || handle.BorderBrush == null)
            throw new InvalidOperationException("Tab did not reveal the connection bar handle focus outline.");
        await Press(0x24, 0x147); // Home
        var left = Left();
        if (left < icon.TranslatePoint(new Point(icon.Bounds.Width, 0), host)!.Value.X)
            throw new InvalidOperationException("Connection bar overlaps the host icon.");
        await Press(0x27, 0x14d); // Right
        if (Left() <= left) throw new InvalidOperationException("Right did not move the connection bar.");
        await Press(0x25, 0x14b); // Left
        if (Math.Abs(Left() - left) > 0.5) throw new InvalidOperationException("Left did not reverse Right.");
        await Press(0x23, 0x14f); // End
        var right = Left();
        if (right <= left || bar.TranslatePoint(new Point(bar.Bounds.Width, 0), host)!.Value.X >
            caption.TranslatePoint(default, host)!.Value.X + 0.5)
            throw new InvalidOperationException("Connection bar overlaps the window actions.");
        await Press(0x20, 0x39); // Space
        if (!handle.IsFocused || Math.Abs(Left() - Math.Clamp((host.ClientSize.Width - bar.Bounds.Width) / 2, left, right)) > 1)
            throw new InvalidOperationException("Connection bar did not reset with focus intact.");
    }

    internal static async Task CheckConnectionPanelAsync(Window host, PixelPoint probe, Func<string, bool, Task> check)
    {
        var opener = host.FindControl<Button>("InfoButton")!;
        var panel = host.FindControl<Border>("ConnectionInfo")!;
        var close = host.FindControl<Button>("CloseConnectionInfo")!;
        await ClickAsync(host, opener);
        if (!panel.IsEffectivelyVisible || !close.IsFocused ||
            !new Avalonia.Rect(panel.Bounds.Size).Contains(panel.PointToClient(probe)))
            throw new Exception($"Connection info missed {panel.PointToClient(probe)} in {panel.Bounds.Size}");
        await check("connection info", true);
        await ClickAsync(host, close);
        if (panel.IsVisible || !opener.IsFocused) throw new Exception("Connection info did not restore focus");
        await check("connection info dismissed", false);
    }

    internal static async Task CheckNativePreviewAsync(Window host, IDesktopShell shell,
        DesktopShellViewModel vm, ManagedWindow owner, PixelPoint probe, Func<string, bool, Task> check)
    {
        var group = vm.TaskbarGroups.Single(g => g.AppId == owner.Info.OwnerAppId);
        var task = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter == group);
        task.BringIntoView();
        await Task.Delay(200);
        await check("before preview", false);
        if (!task.Focus()) throw new Exception("Taskbar button could not receive focus.");
        void Press(Avalonia.Input.Key key) => ((Control)host.FocusManager!.GetFocusedElement()!).RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = key
        });
        Press(Avalonia.Input.Key.Up);
        if (vm.OpenTaskbarGroup != group) throw new Exception("Up did not open the preview.");
        await check("taskbar preview", true);
        var card = shell.View.GetVisualDescendants().OfType<Button>().Single(b =>
            b.CommandParameter == owner && b.Command == vm.ActivateTaskbarWindowCommand);
        if (!new Avalonia.Rect(card.Bounds.Size).Contains(card.PointToClient(probe)))
            throw new Exception($"Preview missed probe {card.PointToClient(probe)} in {card.Bounds.Size}");
        Press(Avalonia.Input.Key.Escape);
        await Task.Delay(100);
        if (vm.IsTaskbarPreviewOpen || !task.IsFocused)
            throw new Exception("Escape did not restore the taskbar button.");
        await check("taskbar preview dismissed", false);
    }

    private static async Task DragTiledAsync(Window host, ManagedWindow owner, Rect original)
    {
        await Task.Delay(150);
        var bar = owner.View.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_TitleBar");
        var grip = new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2);
        var handle = host.TryGetPlatformHandle()!.Handle;
        var origin = host.PointToScreen(default);
        var initial = owner.Info.Bounds;
        var local = bar.TranslatePoint(grip, owner.View)!.Value;
        var start = bar.PointToScreen(grip);
        var end = bar.PointToScreen(grip + new Vector(48, 56));
        void Pointer(uint message, PixelPoint point, bool held)
        {
            if (OperatingSystem.IsLinux())
            {
                if (message == 0x0200) X11PreviewInput.Move(handle, point);
                else X11PreviewInput.LeftButton(handle, held);
                return;
            }
            var packed = ((point.Y - origin.Y) << 16) | ((point.X - origin.X) & 0xffff);
            if (!PostMessageW(handle, message, held ? 1u : 0u, packed))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        Pointer(0x0200, start, false);
        await Task.Delay(60);
        Pointer(0x0201, start, true);
        try
        {
            await Task.Delay(60);
            Pointer(0x0200, bar.PointToScreen(grip + new Vector(2, 2)), true);
            await Task.Delay(80);
            if (owner.Info.Bounds != initial) throw new InvalidOperationException("Title grip jitter moved the draft.");
            Pointer(0x0200, end, true);
            await Task.Delay(100);
        }
        finally { Pointer(0x0202, end, false); }
        await Task.Delay(100);
        var drop = owner.Info.Bounds;
        var expectedX = initial.X + local.X * (1 - original.Width / initial.Width) + 48;
        if (owner.IsMaximized || drop.Size != original.Size ||
            Math.Abs(drop.X - expectedX) > 2 || Math.Abs(drop.Y - initial.Y - 56) > 2)
            throw new InvalidOperationException($"Unexpected drag from {initial} to {drop}, expected X={expectedX}.");
    }

    internal static async Task ClickAsync(TopLevel host, Control control, bool right = false)
    {
        var hwnd = host.TryGetPlatformHandle()!.Handle;
        var center = control.PointToScreen(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2));
        if (OperatingSystem.IsLinux())
        {
            await X11PreviewInput.ClickAsync(hwnd, center, right);
            return;
        }
        var origin = host.PointToScreen(default);
        var packed = ((center.Y - origin.Y) << 16) | ((center.X - origin.X) & 0xffff);
        // Target the test HWND only, without moving the system cursor.
        foreach (uint message in right ? new uint[] { 0x0200, 0x0204, 0x0205 } : new uint[] { 0x0200, 0x0201, 0x0202 })
        {
            if (!PostMessageW(hwnd, message, message == 0x0201 ? 1u : message == 0x0204 ? 2u : 0u, packed))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            await Task.Delay(60);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetKeyboardState([Out] byte[] state);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetKeyboardState(byte[] state);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint message, nuint key, nint flags);

    private static void SendAltF4(Window host, bool repeat = false, bool release = false)
    {
        if (OperatingSystem.IsLinux())
        {
            // Xvfb repeats a held key itself.
            X11PreviewInput.AltF4(host.TryGetPlatformHandle()!.Handle, release);
            return;
        }
        // Only change this isolated STA's keyboard state for the synchronous message.
        var hwnd = host.TryGetPlatformHandle()!.Handle;
        var original = new byte[256];
        if (!GetKeyboardState(original)) throw new System.ComponentModel.Win32Exception();
        var state = new byte[256];
        state[0x12] = state[0xa4] = 0x80; // VK_MENU, VK_LMENU
        if (!release) state[0x73] = 0x80;
        if (!SetKeyboardState(state)) throw new System.ComponentModel.Win32Exception();
        try
        {
            var flags = 0x203e0001 | (repeat ? 0x40000000 : 0) | (release ? unchecked((int)0xc0000000) : 0);
            SendMessageW(hwnd, release ? 0x105u : 0x104u, 0x73, flags);
        }
        finally
        {
            if (!SetKeyboardState(original)) throw new System.ComponentModel.Win32Exception();
        }
    }

    private static void RequestHostClose(Window host)
    {
        var handle = host.TryGetPlatformHandle()!.Handle;
        if (OperatingSystem.IsLinux()) X11PreviewInput.RequestHostClose(handle);
        else if (!PostMessageW(handle, 0x0010, 0, 0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    private static async Task VerifyCloseAsync(Window host, RelaxKonOS.WindowManager.WindowManager windows, SystemUiCoordinator coordinator, DesktopShellViewModel vm, IDesktopShell shell, ThemeKind theme, Action dismissDesktop)
    {
        void Capture(string stage, Control? target = null)
        {
            target ??= (Control)host.Content!;
            var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", theme == ThemeKind.Dark ? "native-close-dark" : "native-close");
            Directory.CreateDirectory(output);
            using var frame = new RenderTargetBitmap(PixelSize.FromSize(target.Bounds.Size, 1));
            frame.Render(target);
            frame.Save(Path.Combine(output, $"{shell.Descriptor.Id}-{stage}.png"), PngBitmapEncoderOptions.Default);
        }

        var details = host.FindControl<Border>("ConnectionInfo")!;
        var openerButton = host.FindControl<Button>("InfoButton")!;
        var dismiss = host.FindControl<Button>("CloseConnectionInfo")!;
        await ClickAsync(host, openerButton);
        if (!details.IsVisible || !dismiss.IsFocused)
            throw new InvalidOperationException("Connection details did not receive focus.");
        // The isolated host has no live session. Exercise wrapping with synthetic values.
        var fields = details.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
        fields[0].SetCurrentValue(TextBlock.TextProperty, "https://production-workspace.internal.example.org:8443/remote/desktop");
        fields[1].SetCurrentValue(TextBlock.TextProperty, "workspace-administrator@example.org");
        fields[2].SetCurrentValue(TextBlock.TextProperty, "研发工作区");
        await Task.Delay(160);
        Capture("connection");
        // Rendering the capture can finish before the native input surface reflects the panel.
        // Require a real hit at the button centre before posting a single pointer gesture.
        for (var frame = 0; ; frame++)
        {
            var center = dismiss.TranslatePoint(new Point(dismiss.Bounds.Width / 2, dismiss.Bounds.Height / 2), host)!.Value;
            var hit = Avalonia.Input.InputExtensions.InputHitTest(host, center) as Visual;
            if (hit == dismiss || (hit != null && dismiss.IsVisualAncestorOf(hit)))
            {
                if (frame > 0) Console.WriteLine($"Connection close became hittable after {frame} checks.");
                break;
            }
            if (frame == 30)
                throw new InvalidOperationException($"Connection close at {center} is covered by {hit?.GetType().Name}.");
            await Task.Delay(16);
        }
        var hitTrace = new List<string>();
        void RecordHit(object? sender, Avalonia.Input.PointerEventArgs e)
        {
            var source = e.Source as Control;
            var button = source as Button ?? source?.FindAncestorOfType<Button>();
            var center = dismiss.TranslatePoint(new Point(dismiss.Bounds.Width / 2, dismiss.Bounds.Height / 2), host);
            hitTrace.Add($"{e.RoutedEvent?.Name} at {e.GetPosition(host)}, target={button?.Name ?? source?.Name ?? source?.GetType().Name}, center={center}");
        }
        host.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, RecordHit, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        host.AddHandler(Avalonia.Input.InputElement.PointerReleasedEvent, RecordHit, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        try { await ClickAsync(host, dismiss); }
        finally
        {
            host.RemoveHandler(Avalonia.Input.InputElement.PointerPressedEvent, RecordHit);
            host.RemoveHandler(Avalonia.Input.InputElement.PointerReleasedEvent, RecordHit);
        }
        // The native button release is queued. Wait for both the dismissal and the focus transfer.
        for (var i = 0; i < 20 && (details.IsVisible || !openerButton.IsFocused); i++) await Task.Delay(25);
        if (details.IsVisible || !openerButton.IsFocused)
            throw new InvalidOperationException($"Connection details did not restore focus: visible={details.IsVisible}, focus={(host.FocusManager?.GetFocusedElement() as Control)?.Name}, {string.Join(" / ", hitTrace)}.");

        var draft = new TextBox { Text = "unfinished" };
        var owner = windows.Create(new WindowCreateOptions(new AppId("test.app0"), "Draft",
            draft, new Rect(20, 20, 520, 320), IconGlyph: "D"));
        DraftWindowCloseGuard.Attach(windows, owner, () => false, () => true);
        await Task.Delay(200);
        var floating = owner.Info.Bounds;
        owner.ToggleMaximizeCommand.Execute(null);
        await DragTiledAsync(host, owner, floating);
        var dropped = owner.Info.Bounds;
        async Task ChoosePlacement(ManagedWindow target, string label)
        {
            var title = target.View.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_TitleBar");
            await ClickAsync(host, title, right: true);
            await Task.Delay(120);
            if (title.ContextMenu is not { IsOpen: true } menu)
                throw new InvalidOperationException($"Missing title menu for {target.Title}.");
            var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, label));
            if (!item.IsEffectivelyVisible || !item.IsEnabled)
                throw new InvalidOperationException($"Unavailable title command {label}.");
            await ClickAsync(OperatingSystem.IsLinux() ? host : TopLevel.GetTopLevel(item)!, item);
            await Task.Delay(140);
            if (menu.IsOpen) throw new InvalidOperationException($"{label} did not dismiss its menu.");
        }

        var labels = WindowCaptionLabels.Current;
        draft.CaretIndex = 3;
        await ChoosePlacement(owner, labels.SnapLeft);
        var secondDraft = new TextBox { Text = "second document" };
        var peer = windows.Create(new WindowCreateOptions(new AppId("test.app0"), "Notes",
            secondDraft, new Rect(160, 50, 420, 310)));
        try
        {
            await Task.Delay(150);
            secondDraft.CaretIndex = 5;
            var peerFloating = peer.Info.Bounds;
            await ChoosePlacement(peer, labels.SnapRight);
            var area = windows.HostBounds;
            var left = owner.Info.Bounds;
            var right = peer.Info.Bounds;
            var firstOrigin = owner.View.TranslatePoint(default, host)!.Value;
            var secondOrigin = peer.View.TranslatePoint(default, host)!.Value;
            if (left.X != area.X || left.Right != right.X || right.Right != area.Right ||
                left.Width != right.Width || left.Height != area.Height || right.Height != area.Height ||
                Math.Abs(firstOrigin.X + owner.View.Bounds.Width - secondOrigin.X) > 1 ||
                Math.Abs(firstOrigin.Y - secondOrigin.Y) > 1)
                throw new InvalidOperationException($"Windows do not tile {area}: {left}, {right}.");
            Capture("snap");
            await ChoosePlacement(owner, labels.Restore);
            if (owner.Info.Bounds != dropped || peer.Info.Bounds != right ||
                draft.Text != "unfinished" || secondDraft.Text != "second document" ||
                draft.CaretIndex != 3 || secondDraft.CaretIndex != 5)
                throw new InvalidOperationException($"Restore changed the other pane or lost a draft: {draft.CaretIndex}, {secondDraft.CaretIndex}.");
            windows.Focus(peer);
            await DragTiledAsync(host, peer, peerFloating);
            if (owner.Info.Bounds != dropped || secondDraft.CaretIndex != 5)
                throw new InvalidOperationException("Dragging out of snap changed the other window or lost the caret.");
            Console.WriteLine($"PASS: {shell.Descriptor.Id} snaps adjacent drafts, restores one and drags the other free.");
        }
        finally { windows.ForceClose(peer); }
        await Task.Delay(120);
        if (!draft.Focus()) throw new InvalidOperationException("Cannot focus draft.");
        Button TaskButton() => host.GetVisualDescendants().OfType<Button>().Single(b =>
            b.CommandParameter is TaskbarGroupViewModel group && group.AppId == owner.Info.OwnerAppId ||
            b.CommandParameter is ShellTaskbarEntry entry && entry.Id == owner.Info.OwnerAppId);
        draft.CaretIndex = 3;
        draft.SelectionStart = draft.SelectionEnd = 3;
        await ClickAsync(host, TaskButton());
        await Task.Delay(180);
        if (owner.IsOnScreen) throw new InvalidOperationException($"{shell.Descriptor.Id} did not minimize the draft.");
        draft.SelectAll();
        await ClickAsync(host, TaskButton());
        await Task.Delay(180);
        if (!owner.IsActive || !draft.IsFocused || draft.CaretIndex != 3 || draft.SelectionStart != draft.SelectionEnd)
            throw new InvalidOperationException($"{shell.Descriptor.Id} failed to restore the draft: active={owner.IsActive}, focused={draft.IsFocused}, selection={draft.SelectionStart}-{draft.SelectionEnd}.");
        if (owner.Info.Bounds != dropped)
            throw new InvalidOperationException($"{shell.Descriptor.Id} lost the draft position after restore.");
        Console.WriteLine($"PASS: {shell.Descriptor.Id} drag from maximized, task button restores position and draft caret.");
        draft.SelectionStart = 2;
        draft.SelectionEnd = 6;
        await ClickAsync(host, TaskButton());
        await Task.Delay(180);
        if (owner.IsOnScreen) throw new InvalidOperationException($"{shell.Descriptor.Id} did not minimize the selection.");
        draft.ClearSelection();
        await ClickAsync(host, TaskButton());
        await Task.Delay(180);
        if (!owner.IsActive || !draft.IsFocused || draft.SelectedText != "fini")
            throw new InvalidOperationException($"{shell.Descriptor.Id} failed to restore the selection: {draft.SelectionStart}-{draft.SelectionEnd}.");
        Console.WriteLine($"PASS: {shell.Descriptor.Id} task button restores the selected text.");
        var reviewDraft = owner.CanCloseAsync;
        owner.CanCloseAsync = () => Task.FromResult(false);
        windows.Minimize(owner);
        await Task.Delay(120);
        RequestHostClose(host);
        for (var i = 0; i < 20 && !draft.IsFocused; i++) await Task.Delay(50);
        if (!host.IsVisible || !owner.IsOnScreen || !owner.IsActive || !draft.IsFocused || draft.SelectedText != "fini")
            throw new InvalidOperationException($"Host exit failed to reveal the minimized editor in {shell.Descriptor.Id}.");
        owner.CanCloseAsync = reviewDraft;
        Console.WriteLine($"PASS: {shell.Descriptor.Id} host exit reveals a minimized blocking editor and its selection.");
        Capture("caption");
        var close = owner.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_Close");
        // A keyboard user who deliberately focused the caption should return there.
        if (!close.Focus(Avalonia.Input.NavigationMethod.Tab))
            throw new InvalidOperationException("Close caption is not keyboard focusable.");
        close.Command!.Execute(close.CommandParameter);
        await Task.Delay(180);
        Capture("confirm");
        var prompt = (ConfirmDialogView)windows.Windows.Last().View.Content!;
        await ClickAsync(host, prompt.FindControl<Button>("Cancel")!);
        await Task.Delay(180);
        if (!close.IsFocused) throw new InvalidOperationException("Lost keyboard caption focus.");
        if (!draft.Focus()) throw new InvalidOperationException("Cannot resume editing.");

        RequestHostClose(host);
        await Task.Delay(250);
        if (!host.IsVisible || windows.Windows.Count != 2 || windows.Windows.Last().View.Content is not ConfirmDialogView hostPrompt)
            throw new InvalidOperationException("Native close did not protect the draft.");
        RequestHostClose(host);
        await Task.Delay(150);
        if (!host.IsVisible || windows.Windows.Count != 2 || windows.Windows.Last().View.Content != hostPrompt)
            throw new InvalidOperationException("Repeated native close bypassed the prompt.");
        await ClickAsync(host, hostPrompt.FindControl<Button>("Cancel")!);
        await Task.Delay(180);
        if (!host.IsVisible || !draft.IsFocused || draft.Text != "unfinished" || windows.Windows.Single() != owner)
            throw new InvalidOperationException($"Cancelling native close lost the draft or focus: visible={host.IsVisible}, focus={draft.IsFocused}, windows={windows.Windows.Count}.");
        Console.WriteLine($"PASS: {shell.Descriptor.Id} native host close protects the draft and resumes editing.");

        foreach (var exit in new[] { "CloseButton", "DisconnectButton" })
        {
            await ClickAsync(host, host.FindControl<Button>(exit)!);
            await Task.Delay(180);
            if (!host.IsVisible || windows.Windows.Count != 2 || windows.Windows.Last().View.Content is not ConfirmDialogView exitPrompt)
                throw new InvalidOperationException($"{exit} did not request a draft review.");
            await ClickAsync(host, exitPrompt.FindControl<Button>("Cancel")!);
            await Task.Delay(180);
            if (!draft.IsFocused || draft.Text != "unfinished" || windows.Windows.Single() != owner ||
                host.FindControl<Control>("DisconnectingOverlay")!.IsVisible)
                throw new InvalidOperationException($"Cancelling {exit} did not resume editing.");
            Console.WriteLine($"PASS: {shell.Descriptor.Id} {exit} cancels back to the draft.");
        }

        var closePresses = 0;
        void CountClose(object? sender, Avalonia.Input.KeyEventArgs e)
        {
            if (e.Key == Avalonia.Input.Key.F4 && e.KeyModifiers == Avalonia.Input.KeyModifiers.Alt)
                closePresses++;
        }
        host.AddHandler(Avalonia.Input.InputElement.KeyDownEvent, CountClose,
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        async Task RepeatAndReleaseAsync()
        {
            var before = closePresses;
            if (OperatingSystem.IsLinux()) await Task.Delay(900);
            else SendAltF4(host, repeat: true);
            SendAltF4(host, release: true);
            if (closePresses <= before) throw new InvalidOperationException("The host never received a repeated Alt+F4.");
        }

        // A child editor handling function keys must not intercept the system gesture.
        draft.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.F4) e.Handled = true;
        };
        SendAltF4(host);
        await Task.Delay(180);
        if (windows.Windows.Count != 2 || windows.Windows.Last().View.Content is not ConfirmDialogView keyboardPrompt)
            throw new InvalidOperationException("Alt+F4 did not prompt for the draft.");
        await RepeatAndReleaseAsync();
        await Task.Delay(180);
        if (windows.Windows.Count != 2 || windows.Windows.Last().View.Content != keyboardPrompt)
            throw new InvalidOperationException("Held Alt+F4 dismissed the new prompt.");
        SendAltF4(host);
        SendAltF4(host, release: true);
        await Task.Delay(180);
        if (!draft.IsFocused || windows.Windows.Single() != owner)
            throw new InvalidOperationException("Fresh Alt+F4 did not cancel and resume editing.");

        var temporary = windows.Create(new WindowCreateOptions(new AppId("test.temporary"), "Temporary",
            new TextBlock(), new Rect(40, 40, 320, 240)));
        await Task.Delay(180);
        if (windows.ActiveWindow != temporary) throw new InvalidOperationException("Temporary window inactive.");
        SendAltF4(host);
        await Task.Delay(120);
        await RepeatAndReleaseAsync();
        await Task.Delay(120);
        if (windows.Windows.Single() != owner || windows.ActiveWindow != owner)
            throw new InvalidOperationException("Alt+F4 repeated into the next window.");
        if (!draft.Focus()) throw new InvalidOperationException("Cannot resume draft after switching.");

        host.RemoveHandler(Avalonia.Input.InputElement.KeyDownEvent, CountClose);
        foreach (var minimized in new[] { false, true })
        {
            if (minimized) windows.Minimize(owner);
            if (!coordinator.ShowOverview()) throw new InvalidOperationException("Cannot open task view.");
            await Task.Delay(350);
            Capture(minimized ? "minimized" : "overview");
            var cardClose = host.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("overview-card-close"));
            await ClickAsync(host, cardClose);
            await Task.Delay(180);
            if (coordinator.IsOverviewVisible || windows.Windows.Last().View.Content is not ConfirmDialogView review)
                throw new InvalidOperationException("Task view obscured or failed to open the discard prompt.");
            await ClickAsync(host, review.FindControl<Button>("Cancel")!);
            await Task.Delay(180);
            if (!draft.IsFocused || windows.Windows.Single() != owner)
                throw new InvalidOperationException("Task view cancellation did not resume editing.");
        }

        const string renamed = "月报 · Draft";
        owner.Title = renamed;
        windows.EnterFullScreen(owner);
        if (!owner.IsFullScreen || owner.Title != renamed)
            throw new InvalidOperationException("Entering full screen lost the document title.");
        var clicks = 0;
        var regularButton = new Button { Content = "Other window", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        regularButton.Click += (_, _) => clicks++;
        var regular = windows.Create(new WindowCreateOptions(new AppId("test.app0"), "Regular",
            regularButton, new Rect(24, 24, 360, 240)));
        await Task.Delay(150);
        await ClickAsync(host, regularButton);
        if (clicks != 1 || !regular.IsActive || owner.View.IsEffectivelyVisible || !owner.IsFullScreen)
            throw new InvalidOperationException("The background full-screen window blocked a regular window.");
        windows.Close(regular);
        await Task.Delay(150);
        if (!owner.IsActive || !owner.View.IsEffectivelyVisible || !owner.IsFullScreen)
            throw new InvalidOperationException("Closing the regular window did not reveal the full-screen owner.");
        Console.WriteLine($"PASS: {shell.Descriptor.Id} routes input across full-screen and regular surfaces.");
        windows.ExitFullScreen(owner);
        windows.Minimize(owner);
        await Task.Delay(180);
        if (owner.Title != renamed || owner.Info.Title != renamed)
            throw new InvalidOperationException("Minimizing after full screen lost the current title.");
        var taskbar = TaskButton();
        await ClickAsync(host, taskbar, right: true);
        await Task.Delay(180);
        if (taskbar.ContextMenu is not TaskbarWindowMenu { IsOpen: true } menu || menu.Items.Count != 2)
            throw new InvalidOperationException($"Missing taskbar close command: {taskbar.ContextMenu?.Items.Count}");
        if (Avalonia.Automation.AutomationProperties.GetName((MenuItem)menu.Items[1]!)?.Contains(renamed) != true)
            throw new InvalidOperationException("Taskbar close did not announce the renamed document.");
        Console.WriteLine($"PASS: {shell.Descriptor.Id} preserves a renamed draft across full screen and minimization.");
        dismissDesktop();
        await Task.Delay(120);
        if (menu.IsOpen || windows.Windows.Single() != owner)
            throw new InvalidOperationException("Disconnect must dismiss the task menu without closing the draft.");
        Console.WriteLine($"PASS: {shell.Descriptor.Id} dismisses the task menu without invoking a command.");
        await ClickAsync(host, taskbar, right: true);
        await Task.Delay(180);
        if (!menu.IsOpen) throw new InvalidOperationException("Task menu did not reopen.");
        Capture("menu", menu);
        var closeItem = (MenuItem)menu.Items[1]!;
        // X11 keeps keyboard focus on the owner while a popup receives screen-coordinate clicks.
        await ClickAsync(OperatingSystem.IsLinux() ? host : TopLevel.GetTopLevel(closeItem)!, closeItem);
        await Task.Delay(180);
        if (menu.IsOpen || windows.Windows.Last().View.Content is not ConfirmDialogView taskbarPrompt)
            throw new InvalidOperationException("Taskbar close did not expose the prompt.");
        await ClickAsync(host, taskbarPrompt.FindControl<Button>("Cancel")!);
        await Task.Delay(180);
        if (!draft.IsFocused || windows.Windows.Single() != owner)
            throw new InvalidOperationException("Taskbar cancellation did not resume editing.");

        if (shell is WindowsLikeDesktopShell)
        {
            var sibling = windows.Create(new WindowCreateOptions(owner.Info.OwnerAppId, "Second draft",
                new TextBlock(), new Rect(100, 100, 360, 240)));
            windows.Minimize(owner);
            var group = vm.TaskbarGroups.Single(g => g.AppId == owner.Info.OwnerAppId);
            if (group.WindowCount != 2) throw new InvalidOperationException("Missing taskbar sibling.");
            await Task.Delay(180);
            var opener = host.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter == group);
            await ClickAsync(host, opener);
            await Task.Delay(180);
            if (vm.OpenTaskbarGroup != group) throw new InvalidOperationException("Missing grouped preview.");
            Capture("preview");
            var previewClose = host.GetVisualDescendants().OfType<Button>().Single(b =>
                b.CommandParameter == owner && b.Command == vm.CloseTaskbarWindowCommand);
            await ClickAsync(host, previewClose);
            await Task.Delay(180);
            if (vm.OpenTaskbarGroup != null || windows.Windows.Count != 3 ||
                windows.ActiveWindow?.View.Content is not ConfirmDialogView previewPrompt)
                throw new InvalidOperationException($"Preview failed to yield to confirmation: open={vm.IsTaskbarPreviewOpen}, count={windows.Windows.Count}");
            await ClickAsync(host, previewPrompt.FindControl<Button>("Cancel")!);
            await Task.Delay(180);
            if (!draft.IsFocused || windows.ActiveWindow != owner || !windows.Windows.Contains(sibling))
                throw new InvalidOperationException("Preview close did not resume the selected draft.");
            windows.Close(sibling);
            if (group.WindowCount != 1) throw new InvalidOperationException("Stale taskbar sibling.");
            Console.WriteLine("PASS: grouped preview closes the selected minimized draft and yields to confirmation.");
        }

        foreach (var choice in new[] { "Cancel", "Confirm" })
        {
            await ClickAsync(host, close);
            await Task.Delay(180);
            if (windows.Windows.Count != 2 || windows.Windows.Last().View.Content is not ConfirmDialogView dialog)
                throw new InvalidOperationException($"Expected one prompt before {choice}.");
            await ClickAsync(host, dialog.FindControl<Button>(choice)!);
            await Task.Delay(180);
            if (choice == "Cancel" && (windows.Windows.Single() != owner || !draft.IsFocused || draft.Text != "unfinished"))
                throw new InvalidOperationException($"Lost draft or focus: {host.FocusManager?.GetFocusedElement()}");
        }
        if (windows.Windows.Count != 0) throw new InvalidOperationException("Discard left a window open.");
    }

    internal static IEnumerable<(string Name, AppearancePreferencesDto Preferences)> SamplePalettes(ThemeKind theme)
    {
        var baseline = AppearancePreferencesDto.Default with { Mode = theme };
        foreach (var name in new[] { "aurora", "ember" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "preview-themes", $"{name}.relaxkonos-theme.json");
            var imported = System.Text.Json.JsonSerializer.Deserialize<ThemePaletteDto>(
                File.ReadAllText(path), System.Text.Json.JsonSerializerOptions.Web);
            if (!ThemePaletteImport.TryNormalize(imported, [], null, out var palette, out var error) || palette == null)
                throw new InvalidOperationException($"Invalid sample theme {name}: {error}.");
            yield return (name, baseline with { PaletteId = "custom:" + palette.Id, CustomPalettes = [palette] });
        }
    }

    private static Avalonia.Media.Color Composite(object? layer, Avalonia.Media.Color background)
    {
        if (layer is not Avalonia.Media.ISolidColorBrush brush)
            throw new InvalidOperationException("Expected a solid Launchpad brush.");
        var alpha = brush.Color.A / 255d * brush.Opacity;
        byte Blend(byte front, byte back) => (byte)Math.Round(front * alpha + back * (1 - alpha));
        return Avalonia.Media.Color.FromRgb(Blend(brush.Color.R, background.R), Blend(brush.Color.G, background.G),
            Blend(brush.Color.B, background.B));
    }

    internal static async Task VerifyAsync(bool closeChecks, ThemeKind theme,
        Func<Window, RelaxKonOS.WindowManager.WindowManager, SystemUiCoordinator, DesktopShellViewModel, IDesktopShell, Task>? exercise = null, string? locale = null)
    {
        using var appearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
        var settings = new ShellSettings(appearance);
        var palettes = locale == null ? [] : SamplePalettes(theme).ToArray();
        if (locale != null) settings.Language = locale;
        if (closeChecks || exercise != null) settings.ShowTaskbarWindowPreviews = true;
        var ssh = new SshDesktopSession(null!, settings);
        var language = new LocalizationService(settings, ssh);
        var preferences = new DesktopDevicePreferences(Path.Combine(Path.GetTempPath(),
            Guid.NewGuid().ToString("N"), "desktop-device.json"));
        using var accessibility = new DesktopAccessibilityService(Application.Current!, preferences, appearance);
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        using var overview = new WindowOverviewController(windows);
        using var coordinator = new SystemUiCoordinator(windows, overview);
        using var services = new ServiceCollection().AddSingleton(language).AddSingleton(preferences)
            .AddSingleton<RelaxKonOS.AppSDK.IAppActivationDiagnostics, UriSchemeRoutingDiagnostics>()
            .AddSingleton(DispatchProxy.Create<IAuthSession, DisconnectSessionProxy>())
            .AddSingleton<DesktopNotificationService>().AddSingleton(coordinator).BuildServiceProvider();
        typeof(RelaxKonOS.Client.App).GetProperty("Services")!.SetValue(null, services);
        var apps = new ApplicationManager(windows, services);
        var previewSession = DispatchProxy.Create<IAuthSession, SettingsWindowSession>();
        // Supply a real clock snapshot so the one-second tick cannot replace the preview time with a placeholder.
        var time = DispatchProxy.Create<IHostTimeService, RemoteClockProxy>();
        var connection = new RelaxKonOS.AppSDK.HostSettingsConnection("native-scale", Guid.NewGuid(), Guid.NewGuid());
        var observed = new DateTimeOffset(2026, 12, 12, 12, 59, 0, TimeSpan.Zero);
        ((RemoteClockProxy)time).Handler = (method, _) => method.Name switch
        {
            "CaptureConnection" => connection,
            "IsCurrent" => true,
            "ReadAsync" => Task.FromResult(new HostTimeSnapshot(new("Australia/Lord_Howe", [], "test", observed, "test"),
                new("host/time", SettingsScope.HostMachine), new(SettingsCapabilityState.Available))),
            _ => throw new InvalidOperationException(method.Name)
        };
        var vm = new DesktopShellViewModel(windows, apps, settings,
            language, previewSession, ssh, () => { },
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, time, null);
        var launcherName = locale switch
        {
            "zh-CN" => "跨区域服务器应用安装与组件管理中心（国际化工作区部署、长标题显示、系统组件配置与多语言窗口无障碍键盘导航验证）",
            "ja-JP" => "複数リージョンのサーバーアプリケーションのインストールとコンポーネント管理センター（国際化ワークスペースの検証）",
            _ when closeChecks || exercise != null => "Native",
            _ => "Native application with a very long installation and component management title for the international desktop deployment verification workspace"
        };
        var nativeEntry = new AppEntryViewModel(new(new("test.native"), launcherName, "N"), apps);
        vm.StartApps.Add(nativeEntry);
        vm.StartSearchResults.Add(nativeEntry);
        var groups = Enumerable.Range(0, closeChecks ? 1 : 18).Select(index => new ShellTaskbarEntry(
            new($"test.app{index}"), $"Application {index}", "A", null, true, 0, false, false)).ToArray();
        foreach (var group in groups)
        {
            var entry = new TaskbarGroupViewModel(group.Id, group.DisplayName, []);
            entry.SetApplication(new AppEntryViewModel(new(group.Id, group.DisplayName, "A"), apps), true);
            vm.TaskbarGroups.Add(entry);
        }
        var actions = DispatchProxy.Create<IShellActions, DesktopClipboardProxy>();
        ((DesktopClipboardProxy)(object)actions).Handler = (method, _) =>
            method.Name == nameof(IShellActions.HasReadinessFilteredMatches) ? false : null;
        if (closeChecks)
            ((DesktopClipboardProxy)(object)actions).Handler = (method, args) =>
            {
                if (method.Name == nameof(IShellActions.GetTaskbarWindows))
                    return windows.Windows.Where(w => !w.IsModalDialog && Equals(w.Info.OwnerAppId, args![0]))
                        .Select(w => new ShellTaskbarWindow(w.Info.Id, w.Title, w.IsActive, !w.IsOnScreen, w.HasOpenDialog)).ToArray();
                if (method.Name == nameof(IShellActions.ToggleWindowGroup))
                    vm.ToggleTaskbarGroupCommand.Execute(vm.TaskbarGroups.Single(group => Equals(group.AppId, args![0])));
                if (method.Name == nameof(IShellActions.CloseWindow))
                    windows.Close(windows.Windows.Single(w => Equals(w.Info.Id, args![0])));
                return null;
            };
        var overlays = DispatchProxy.Create<IShellOverlayService, DesktopClipboardProxy>();
        var state = new ShellStateStore();
        state.Publish(vm);
        if (!closeChecks && exercise is null)
        {
            ((SettingsWindowSession)(object)previewSession).State = AuthSessionState.Authenticated;
            vm.ResetHostClock();
        }
        state.PublishDesktop(new ShellDesktopState([new(new("test.native"), launcherName, "N", null)], [], true,
            IsWorkspaceDesktop: true, Wallpaper: settings.CurrentWallpaper, TaskbarEntries: groups,
            Clock: vm.Clock, DateText: vm.DateText, FullDateText: vm.FullDateText, HostZoneText: vm.HostZoneText));
        var snapshot = DispatchProxy.Create<ILocalizationSnapshot, DesktopClipboardProxy>();
        ((DesktopClipboardProxy)(object)snapshot).Handler = (method, args) =>
            method.Name == "get_Language" ? language.CurrentLanguage :
            method.Name == "Get" ? language.Get((string)args![0]!, (string)args[1]!) : null;
        var host = new MainWindow { WindowState = WindowState.Normal, Width = 1000, Height = 720,
            ShowInTaskbar = false, ShowActivated = exercise != null || OperatingSystem.IsLinux(), Topmost = exercise != null };
        var surface = host.FindControl<ContentControl>("ShellHost")!;
        var title = host.FindControl<Border>("WindowTitleBar")!;
        host.FindControl<Border>("DesktopLoadingOverlay")!.IsVisible = false;
        host.Show();
        try
        {
            await Task.Delay(200);
            if (OperatingSystem.IsLinux())
            {
                // Openbox applies the initial maximized state after mapping the X11 window.
                host.WindowState = WindowState.Normal;
                await Task.Delay(300);
                X11PreviewInput.Activate(host.TryGetPlatformHandle()!.Handle);
                await Task.Delay(100);
            }
            Console.WriteLine($"Screens: {host.Screens.All.Count}, render scale: {host.RenderScaling}");
            host.Width = 800;
            host.Height = 520;
            await Task.Delay(200);
            var normal = host.ClientSize;
            if (OperatingSystem.IsLinux() && (host.WindowState != WindowState.Normal ||
                Math.Abs(normal.Width - 800) > 2 || Math.Abs(normal.Height - 520) > 2))
                throw new InvalidOperationException($"Expected normal 800 × 520 X11 client, got {host.WindowState} {normal}.");
            foreach (var shell in new IDesktopShell[] { new WindowsLikeDesktopShell(),
                         new MacosLikeDesktopShell(), new UbuntuLikeDesktopShell(), new Windows11ShellFactory().Create() })
            {
                await using var lifetime = shell;
                if (OperatingSystem.IsLinux()) X11PreviewInput.ParkPointer(host.TryGetPlatformHandle()!.Handle);
                void CaptureScale(string stage)
                {
                    var target = (Control)host.Content!;
                    var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "native-scale", locale ?? string.Empty, theme.ToString());
                    Directory.CreateDirectory(output);
                    using var frame = new RenderTargetBitmap(PixelSize.FromSize(target.Bounds.Size, 1));
                    frame.Render(target);
                    frame.Save(Path.Combine(output, $"{shell.Descriptor.Id}-{stage}.png"), PngBitmapEncoderOptions.Default);
                }
                appearance.Apply(theme, AppearancePreferencesDto.Default with { Mode = theme }, shell switch
                {
                    MacosLikeDesktopShell => SystemStyleIds.MacOsLike,
                    UbuntuLikeDesktopShell => SystemStyleIds.UbuntuLike,
                    _ => SystemStyleIds.WindowsLike
                });
                var registry = new PreviewSurfaceRegistry(windows);
                await shell.InitializeAsync(new ShellPresentationContext(state, actions, overlays, registry, snapshot), default);
                surface.Content = shell.View;
                windows.Attach(registry.Surfaces!.WindowHost);
                windows.AttachFullScreenHost(registry.Surfaces.FullScreenWindowHost);
                await shell.ActivateAsync(default);
                void DismissDesktop()
                {
                    typeof(MainWindow).GetMethod("DismissDesktopPopups", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(host, null);
                    if (shell.View.IsEffectivelyEnabled) throw new InvalidOperationException("Desktop still accepts input.");
                    surface.IsEnabled = true;
                }
                if (shell is Windows11Shell && shell.View.FindControl<Grid>("DesktopArea")?.Background != settings.CurrentWallpaper)
                    throw new InvalidOperationException("The packaged desktop did not bind the host wallpaper.");
                if (exercise != null)
                {
                    await Task.Delay(200);
                    await exercise(host, windows, coordinator, vm, shell);
                    await shell.DeactivateAsync(default);
                    windows.Detach();
                    surface.Content = null;
                    continue;
                }
                if (closeChecks)
                {
                    await VerifyCloseAsync(host, windows, coordinator, vm, shell, theme, DismissDesktop);
                    Console.WriteLine($"PASS: {shell.Descriptor.Id} Alt+F4 repeat isolation, overview, taskbar, caption, resume editing and discard.");
                    await shell.DeactivateAsync(default);
                    windows.Detach();
                    surface.Content = null;
                    continue;
                }
                foreach (var scale in DesktopDevicePreferences.ScaleChoices)
                {
                    preferences.Update(p => p with { InterfaceScale = scale, ReducedMotion = theme == ThemeKind.Dark });
                    await Task.Delay(120);
                    host.UpdateLayout();
                    await CheckBarNavigationAsync(host, vm, (SettingsWindowSession)(object)previewSession);
                    if (scale is 100 or 200) CaptureScale($"connection-focus-{scale}");
                    Console.WriteLine($"PASS: {shell.Descriptor.Id} connection bar keyboard focus and bounds at {scale}%.");
                }
                if (shell.View.DataContext is Windows11ShellViewModel external)
                {
                    external.ToggleStartCommand.Execute(null);
                    external.SearchQuery = locale switch { "zh-CN" => "服务器", "ja-JP" => "サーバー", _ => "Native" };
                }
                else vm.IsStartOpen = true;
                foreach (var scale in DesktopDevicePreferences.ScaleChoices)
                {
                    preferences.Update(p => p with { InterfaceScale = scale, ReducedMotion = theme == ThemeKind.Dark });
                    await Task.Delay(120);
                    host.UpdateLayout();
                    var search = shell.View.GetVisualDescendants().OfType<TextBox>().Single(b => b.IsEffectivelyVisible);
                    if (locale != null && (language.CurrentLanguage != locale ||
                        search.PlaceholderText != language.Get("shell.launcher.search_applications", "")))
                        throw new InvalidOperationException($"{shell.Descriptor.Id} {scale}% expected {locale}, got '{search.PlaceholderText}'.");
                    var start = search.TranslatePoint(default, host)!.Value;
                    var end = search.TranslatePoint(new Point(search.Bounds.Width, search.Bounds.Height), host)!.Value;
                    var scroller = shell.View.GetVisualDescendants().OfType<ItemsControl>()
                        .FirstOrDefault(c => c.IsEffectivelyVisible && (c.Name == "AppTiles" || ReferenceEquals(c.ItemsSource, vm.StartSearchResults)))
                        ?.FindAncestorOfType<ScrollViewer>() ?? throw new InvalidOperationException("Missing launcher result list.");
                    var rowHeight = shell switch
                    {
                        WindowsLikeDesktopShell => 52,
                        Windows11Shell => 96,
                        _ => 128
                    };
                    if (scroller.Bounds.Height < rowHeight)
                        throw new InvalidOperationException($"{shell.Descriptor.Id} at {scale}% clips the first row: {scroller.Bounds}.");
                    var tile = scroller.GetVisualDescendants().OfType<Button>().First(b =>
                        b.Classes.Contains("launcher-app") || b.Classes.Contains("start-tile"));
                    CheckVisible(tile, scroller);
                    void CheckLaunchpadContrast(AppearancePreferencesDto palette)
                    {
                        var colors = ThemePaletteDefaults.Resolve(palette, theme == ThemeKind.Dark);
                        Avalonia.Media.ISolidColorBrush ExpectBrush(object? brush, string token)
                        {
                            if (brush is not Avalonia.Media.ISolidColorBrush solid || solid.Opacity != 1 ||
                                solid.Color != Avalonia.Media.Color.Parse(colors[token]))
                                throw new InvalidOperationException($"{palette.PaletteId}: stale Launchpad {token} at {scale}%.");
                            return solid;
                        }
                        var backdrop = tile.GetVisualAncestors().OfType<Border>()
                            .First(border => border.IsVisualAncestorOf(search));
                        var caption = tile.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == launcherName);
                        var ink = ExpectBrush(caption.Foreground, "DesktopItemLabelForeground");
                        var scrim = ExpectBrush(backdrop.Background, "DesktopItemLabelShadow");
                        if (ink.Color.A != 255) throw new InvalidOperationException("Launchpad captions must be opaque.");
                        foreach (var wallpaper in new[] { Avalonia.Media.Colors.White, Avalonia.Media.Colors.Black })
                        {
                            var background = Composite(scrim, wallpaper);
                            foreach (var token in new[] { "DesktopIconHover", "DesktopIconSelected", null })
                            {
                                var surfaceColor = token == null ? background :
                                    Composite(ExpectBrush(tile.FindResource(token + "Brush"), token), background);
                                var ratio = ApplicationReadinessShellChecks.Contrast(ink.Color, surfaceColor);
                                if (ratio < 4.5)
                                    throw new InvalidOperationException($"Launchpad {palette.PaletteId} {token} contrast {ratio:F2}:1 at {scale}%.");
                                if (scale == 100) Console.WriteLine($"PASS: Launchpad {palette.PaletteId} {token ?? "idle"} on {wallpaper}: {ratio:F2}:1.");
                            }
                        }
                    }
                    if (shell is MacosLikeDesktopShell) CheckLaunchpadContrast(AppearancePreferencesDto.Default);
                    if (!tile.Focus(NavigationMethod.Directional))
                        throw new InvalidOperationException("Cannot focus native launcher result.");
                    await Task.Delay(75);
                    if (!ToolTip.GetIsOpen(tile) || !tile.IsFocused ||
                        ToolTip.GetTip(tile)?.ToString()?.Contains(launcherName) != true)
                        throw new InvalidOperationException($"Missing keyboard title tip in {shell.Descriptor.Id} at {scale}%. " +
                            $"Focused={tile.IsFocused}, open={ToolTip.GetIsOpen(tile)}, text={ToolTip.GetTip(tile)}, " +
                            $"clipped={tile.GetVisualDescendants().OfType<TextBlock>().Any(b => b.TextLayout.TextLines.Any(line => line.HasCollapsed))}");
                    if (shell is UbuntuLikeDesktopShell)
                    {
                        var activities = shell.View.GetVisualDescendants().OfType<Button>()
                            .Single(button => button.Name == "UbuntuActivities");
                        var caption = activities.GetVisualDescendants().OfType<TextBlock>()
                            .First(text => Equals(text.Text, activities.Content));
                        var bar = activities.GetVisualAncestors().OfType<Grid>().Single(grid => grid.Name == "UbuntuTopBar");
                        var captionCenter = caption.TranslatePoint(new Point(0, caption.Bounds.Height / 2), bar)!.Value.Y;
                        if (Math.Abs(captionCenter - bar.Bounds.Height / 2) > 1.5 ||
                            caption.TextLayout.TextLines.Any(line => line.HasCollapsed))
                            throw new InvalidOperationException($"Ubuntu Activities label clipped or off center at {scale}%: {captionCenter} in {bar.Bounds}.");
                        var dock = shell.View.GetVisualDescendants().OfType<Button>()
                            .First(b => b.CommandParameter is TaskbarGroupViewModel).FindAncestorOfType<ScrollViewer>()!;
                        var track = dock.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                            .Single(b => b.Orientation == Avalonia.Layout.Orientation.Vertical);
                        if (track.IsEffectivelyVisible || Math.Abs(dock.Viewport.Height % 48) > 0.5)
                            throw new InvalidOperationException($"Ubuntu Dock overflow at {scale}%: {dock.Viewport}.");
                        var first = dock.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Focusable);
                        var center = first.TranslatePoint(new Point(first.Bounds.Width / 2, 0), dock)!.Value.X;
                        if (Math.Abs(center - dock.Viewport.Width / 2) > 1)
                            throw new InvalidOperationException($"Ubuntu Dock shortcut off center at {scale}%: {center}.");
                        foreach (var arrow in shell.View.GetVisualDescendants().OfType<Button>()
                                     .Where(b => b.Name is "PreviousTaskbarPage" or "NextTaskbarPage"))
                        {
                            if (!arrow.IsEffectivelyVisible || arrow.Bounds.Height < 24 || arrow.Focusable)
                                throw new InvalidOperationException($"Ubuntu Dock paging unavailable at {scale}%.");
                        }
                    }
                    if (scale is 100 or 200) CaptureScale($"launcher-{scale}");
                    if (locale != null && shell is MacosLikeDesktopShell)
                    {
                        var baseline = AppearancePreferencesDto.Default with { Mode = theme };
                        foreach (var (name, custom) in palettes)
                        {
                            appearance.Apply(theme, custom, SystemStyleIds.MacOsLike);
                            await Task.Delay(75);
                            host.UpdateLayout();
                            CheckLaunchpadContrast(custom);
                            ApplicationReadinessShellChecks.CheckPlaceholder(search, $"{name} {theme} {locale} {scale}%");
                            var colors = ThemePaletteDefaults.Resolve(custom, theme == ThemeKind.Dark);
                            if (!tile.IsFocused || search.Foreground is not Avalonia.Media.ISolidColorBrush foreground ||
                                foreground.Color != Avalonia.Media.Color.Parse(colors["TextPrimary"]))
                                throw new InvalidOperationException($"{name}: Launchpad lost focus or retained the old search color.");
                            if (scale is 100 or 200) CaptureScale($"{name}-{scale}");
                            Console.WriteLine($"PASS: {name} {theme} {locale} {scale}% Launchpad contrast and focus.");
                        }
                        appearance.Apply(theme, baseline, SystemStyleIds.MacOsLike);
                        host.UpdateLayout();
                        CheckLaunchpadContrast(baseline);
                        ApplicationReadinessShellChecks.CheckPlaceholder(search, $"Restored {theme} {locale} {scale}%");
                        if (!tile.IsFocused) throw new InvalidOperationException("Restoring the palette moved Launchpad focus.");
                    }
                    search.Focus(NavigationMethod.Directional);
                    await Task.Delay(50);
                    if (ToolTip.GetIsOpen(tile)) throw new InvalidOperationException("Launcher tip remained after focus moved.");
                    Console.WriteLine($"PASS: {shell.Descriptor.Id} native launcher tip at {scale}%.");
                    Console.WriteLine($"Result area {scroller.Bounds}");
                    var expected = host.ClientSize.Width * 100 / scale;
                    Console.WriteLine($"{shell.Descriptor.Id} {scale}% width={shell.View.Bounds.Width}, search={start}..{end}");
                    if (Math.Abs(shell.View.Bounds.Width - expected) > 2 || end.X - start.X < 100 ||
                        start.X < -1 || start.Y < title.Bounds.Height - 1 || end.X > host.ClientSize.Width + 1 ||
                        end.Y > host.ClientSize.Height + 1)
                        throw new InvalidOperationException("Launcher outside the native client area.");
                    var original = search.Text;
                    const string miss = "missing-app-7842";
                    search.SetCurrentValue(TextBox.TextProperty, miss);
                    await Task.Delay(50);
                    host.UpdateLayout();
                    var clearSearch = shell.View.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.Name == "ClearLauncherSearch" && b.IsEffectivelyVisible);
                    CheckVisible(clearSearch, shell.View);
                    search.RaiseEvent(new Avalonia.Input.KeyEventArgs
                    {
                        RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter
                    });
                    if (!search.IsFocused || search.SelectedText != miss)
                        throw new InvalidOperationException($"Unmatched query not selected in {shell.Descriptor.Id} at {scale}%.");
                    if (scale is 100 or 200) CaptureScale($"launcher-empty-{scale}");
                    var replacement = locale switch { "zh-CN" => "服务器", "ja-JP" => "サーバー", _ => "Native" };
                    search.RaiseEvent(new Avalonia.Input.TextInputEventArgs
                    {
                        RoutedEvent = Avalonia.Input.InputElement.TextInputEvent, Text = replacement
                    });
                    await Task.Delay(50);
                    host.UpdateLayout();
                    if (!search.IsFocused || search.Text != replacement ||
                        !scroller.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                            (b.Classes.Contains("launcher-app") || b.Classes.Contains("start-tile"))))
                        throw new InvalidOperationException($"No replacement result in {shell.Descriptor.Id} at {scale}%.");
                    search.SetCurrentValue(TextBox.TextProperty, original);
                    Console.WriteLine($"PASS: {shell.Descriptor.Id} native query replacement at {scale}%.");
                }
                if (shell.View.DataContext is Windows11ShellViewModel example)
                {
                    example.SearchQuery = "";
                    await Task.Delay(100);
                    var actionsScroll = shell.View.FindControl<ScrollViewer>("QuickActionsScroll")!;
                    var last = shell.View.FindControl<Button>("StartTaskView")!;
                    last.BringIntoView();
                    await Task.Delay(100);
                    CheckVisible(last, actionsScroll);
                    Console.WriteLine("PASS: last Windows 11 quick action scrolls fully into view.");
                    DismissDesktop();
                    if (example.IsStartOpen) throw new InvalidOperationException("Windows 11 Start remained open.");
                    example.ToggleQuickSettingsCommand.Execute(null);
                    await Task.Delay(120);
                    var quick = shell.View.FindControl<ScrollViewer>("QuickScroll")!;
                    if (shell.View.FindControl<TextBlock>("QuickHostZone")?.Text != vm.HostZoneText ||
                        !vm.HostZoneText.Contains("Australia/Lord_Howe") || vm.Clock == "—:—")
                        throw new InvalidOperationException("Quick settings lost the host time or time zone.");
                    foreach (var name in new[] { "QuickClock", "QuickDate", "QuickHostZone", "QuickDisplaySettings",
                                 "QuickPersonalization", "QuickTimeLanguage", "QuickOpenSettings" })
                        CheckVisible(shell.View.FindControl<Control>(name)!, quick);
                    CaptureScale("quick-settings-200");
                    var top = quick.TranslatePoint(default, host)!.Value;
                    var bottom = quick.TranslatePoint(new Point(quick.Bounds.Width, quick.Bounds.Height), host)!.Value;
                    if (top.Y < title.Bounds.Height || top.X < 0 || bottom.X > host.ClientSize.Width || bottom.Y > host.ClientSize.Height)
                        throw new InvalidOperationException("Quick settings exceed the desktop area.");
                    DismissDesktop();
                    if (example.IsQuickSettingsOpen) throw new InvalidOperationException("Quick settings remained open.");
                    Console.WriteLine("PASS: host clock, zone and all four quick settings fit at 200% scale.");
                }
                else
                {
                    if (!vm.IsStartOpen) throw new InvalidOperationException("Expected an open launcher.");
                    DismissDesktop();
                    if (vm.IsStartOpen) throw new InvalidOperationException("Launcher remained open.");
                }
                Console.WriteLine($"PASS: {shell.Descriptor.Id} dismisses launcher on host disconnect.");
                await Task.Delay(120);
                if (shell is MacosLikeDesktopShell)
                {
                    var more = shell.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MacosMore");
                    if (!more.IsEffectivelyVisible || !more.Focus())
                        throw new InvalidOperationException("Compact menu button is unreachable.");
                    more.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(120);
                    var menu = more.ContextMenu!;
                    try
                    {
                        var choices = menu.Items.OfType<MenuItem>().ToArray();
                        if (!menu.IsOpen || choices.Length != 4 || !choices[0].IsFocused)
                            throw new InvalidOperationException("Compact menu did not focus the first command.");
                        foreach (var choice in choices) CheckVisible(choice, menu);
                        DismissDesktop();
                        if (menu.IsOpen) throw new InvalidOperationException("More menu remained open.");
                        Console.WriteLine("PASS: macOS More menu closes on host disconnect.");
                        Console.WriteLine("PASS: macOS More focuses Files and shows all four commands at 200%.");
                    }
                    finally { menu.Close(); }
                }
                var buttons = shell.View.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.CommandParameter is TaskbarGroupViewModel or ShellTaskbarEntry).ToArray();
                if (buttons.Length != groups.Length) throw new InvalidOperationException($"Found {buttons.Length} groups.");
                var strip = buttons[0].FindAncestorOfType<ScrollViewer>()!;
                Console.WriteLine($"Taskbar: {shell.Descriptor.Id} {strip.Bounds}, content {strip.Extent}");
                if (shell is UbuntuLikeDesktopShell)
                {
                    var arrows = shell.View.GetVisualDescendants().OfType<Button>();
                    var previous = arrows.Single(b => b.Name == "PreviousTaskbarPage");
                    var next = arrows.Single(b => b.Name == "NextTaskbarPage");
                    if (!next.IsEffectivelyVisible || !next.IsEnabled || previous.IsEnabled || strip.Viewport.Height < 48)
                        throw new InvalidOperationException($"Unexpected Dock controls at {strip.Bounds}.");
                    var clipped = strip.GetVisualDescendants().OfType<Button>().First(b => b.Focusable &&
                        b.TranslatePoint(default, strip)!.Value.Y + b.Bounds.Height > strip.Viewport.Height + 0.5);
                    CaptureScale("taskbar-200");
                    await ClickAsync(host, next);
                    CheckVisible(clipped, strip);
                    if (!previous.IsEnabled || next.IsFocused) throw new InvalidOperationException("Dock did not advance.");
                    await ClickAsync(host, previous);
                    if (strip.Offset.Y > 0.5 || previous.IsEnabled || previous.IsFocused)
                        throw new InvalidOperationException("Dock did not return to the first row.");
                    Console.WriteLine("PASS: Ubuntu Dock pages vertically by pointer at 200%.");
                }
                else if (shell is WindowsLikeDesktopShell or MacosLikeDesktopShell or Windows11Shell)
                {
                    var arrows = shell.View.GetVisualDescendants().OfType<Button>();
                    var previous = arrows.Single(b => b.Name == "PreviousTaskbarPage");
                    var next = arrows.Single(b => b.Name == "NextTaskbarPage");
                    if (!next.IsEffectivelyVisible || !next.IsEnabled || previous.IsEnabled || strip.Viewport.Width < 48)
                        throw new InvalidOperationException($"Unexpected taskbar overflow controls at {strip.Bounds}.");
                    var clipped = buttons.First(b => b.TranslatePoint(default, strip)!.Value.X + b.Bounds.Width >
                        strip.Viewport.Width + 0.5);
                    CaptureScale("taskbar-200");
                    await ClickAsync(host, next);
                    if (strip.Offset.X <= 0 || !previous.IsEnabled || next.IsFocused)
                        throw new InvalidOperationException("Next apps did not move the taskbar.");
                    CheckVisible(clipped, strip);
                    await ClickAsync(host, previous);
                    if (strip.Offset.X > 0.5 || previous.IsEnabled || previous.IsFocused)
                        throw new InvalidOperationException("Previous apps did not return to the first page.");
                    Console.WriteLine($"PASS: {shell.Descriptor.Id} pages by pointer at 200%.");
                }
                foreach (var button in new[] { buttons[^1], buttons[0] })
                {
                    button.BringIntoView();
                    await Task.Delay(100);
                    CheckVisible(button, strip);
                }
                var launcher = shell.View.GetVisualDescendants().OfType<Button>().Last(b =>
                    b.Name == "StartButton" || ReferenceEquals(b.Command, vm.ToggleStartCommand));
                var location = launcher.TranslatePoint(default, host)!.Value;
                var edge = launcher.TranslatePoint(new Point(launcher.Bounds.Width, launcher.Bounds.Height), host)!.Value;
                if (!launcher.IsEffectivelyVisible || location.X < -1 || location.Y < -1 ||
                    edge.X > host.ClientSize.Width + 1 || edge.Y > host.ClientSize.Height + 1)
                    throw new InvalidOperationException($"Launcher out of bounds: {location}..{edge}");
                Console.WriteLine($"PASS: {shell.Descriptor.Id} reaches both ends of the taskbar and retains the launcher.");
                host.WindowState = WindowState.FullScreen;
                await Task.Delay(300);
                if (title.IsVisible || host.WindowState != WindowState.FullScreen)
                    throw new InvalidOperationException("Native full screen did not hide the caption.");
                host.WindowState = WindowState.Normal;
                await Task.Delay(300);
                if (!title.IsVisible || Math.Abs(host.ClientSize.Width - normal.Width) > 2 ||
                    Math.Abs(host.ClientSize.Height - normal.Height) > 2)
                    throw new InvalidOperationException($"Expected {normal}, restored {host.ClientSize}.");
                Console.WriteLine($"PASS: {shell.Descriptor.Id} full-screen restore.");
                await shell.DeactivateAsync(default);
                windows.Detach();
                surface.Content = null;
            }
            if (closeChecks)
            {
                RequestHostClose(host);
                for (var i = 0; i < 20 && host.IsVisible; i++) await Task.Delay(50);
                if (host.IsVisible) throw new InvalidOperationException("An empty host refused to close.");
                Console.WriteLine("PASS: a native close exits an empty workspace.");
            }
        }
        finally { if (host.IsVisible) host.Close(); }
    }
}
