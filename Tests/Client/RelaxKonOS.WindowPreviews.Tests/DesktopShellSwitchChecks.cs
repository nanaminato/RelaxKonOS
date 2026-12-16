using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;
using RelaxKonOS.Shell;
using RelaxKonOS.WindowManager;

internal static class DesktopShellSwitchChecks
{
    internal static void CheckFineWheel(Window host, ScrollViewer strip, double step, bool vertical = false)
    {
        var saved = strip.Offset;
        var point = strip.TranslatePoint(new Point(20, 20), host)!.Value;
        double Offset() => vertical ? strip.Offset.Y : strip.Offset.X;
        void Wheel(double delta, double expected)
        {
            host.MouseWheel(point, new Vector(0, delta), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            if (Math.Abs(Offset() - expected) > 0.01)
                throw new Exception($"Wheel {delta} left the task strip at {Offset()}, expected {expected}.");
        }
        strip.Offset = default;
        host.UpdateLayout();
        host.MouseMove(point);
        Wheel(-0.25, 0);
        Wheel(-0.75, step);
        Wheel(-0.5, step);
        Wheel(0.5, step);
        Wheel(0.5, 0);
        strip.Offset = saved;
        host.UpdateLayout();
    }

    internal static void CheckHiddenTask(Window host, Button task, ScrollViewer strip, bool vertical = false)
    {
        void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
        }
        bool Visible()
        {
            var point = task.TranslatePoint(default, strip)!.Value;
            return vertical ? point.Y >= -0.5 && point.Y + task.Bounds.Height <= strip.Viewport.Height + 0.5
                : point.X >= -0.5 && point.X + task.Bounds.Width <= strip.Viewport.Width + 0.5;
        }
        var clicks = 0;
        void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { clicks++; e.Handled = true; }
        task.Click += Count;
        try
        {
            foreach (var (key, physical) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Space, PhysicalKey.Space) })
            {
                task.Focus();
                Settle();
                strip.Offset = default;
                Settle();
                if (!task.IsFocused || Visible()) throw new Exception("Expected a focused offscreen task.");
                host.KeyPress(key, default, physical, null);
                Settle();
                host.KeyPress(key, default, physical, null);
                host.KeyRelease(key, default, physical, null);
                Settle();
                if (!Visible() || clicks != 0 || !task.IsFocused)
                    throw new Exception($"{key} must reveal the task before activation: visible={Visible()}, clicks={clicks}.");
                host.KeyPress(key, default, physical, null);
                host.KeyRelease(key, default, physical, null);
                Settle();
                if (clicks != 1) throw new Exception($"{key} did not activate the revealed task.");
                clicks = 0;
            }
        }
        finally { task.Click -= Count; }
        Console.WriteLine("PASS: Hidden task revealed before activation.");
        foreach (var (key, physical, mods) in new[]
        {
            (Key.F10, PhysicalKey.F10, RawInputModifiers.Shift),
            (Key.Apps, PhysicalKey.ContextMenu, RawInputModifiers.None)
        })
        {
            strip.Offset = default;
            Settle();
            if (!task.IsFocused || Visible()) throw new Exception("Expected a hidden keyboard menu anchor.");
            host.KeyPress(key, mods, physical, null);
            host.KeyRelease(key, mods, physical, null);
            Settle();
            if (!Visible() || task.ContextMenu is not { IsOpen: true } menu ||
                !menu.Items.OfType<MenuItem>().Any(item => item.IsFocused))
                throw new Exception($"{key} did not open commands on a visible task: visible={Visible()}, open={task.ContextMenu?.IsOpen}.");
            host.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, default, PhysicalKey.Escape, null);
            Settle();
            if (menu.IsOpen || !task.IsFocused || !Visible())
                throw new Exception("Closing task commands lost the visible keyboard anchor.");
        }
        Console.WriteLine("PASS: Hidden task revealed for keyboard menus.");
    }

    internal static void CheckTaskbarHits(Window host, ScrollViewer strip, bool vertical = false)
    {
        // Hit testing reads the last rendered scene, not just the updated layout.
        using var frame = host.CaptureRenderedFrame();
        var clipped = 0;
        var whole = 0;
        var length = vertical ? strip.Viewport.Height : strip.Viewport.Width;
        foreach (var button in ((Control)strip.Content!).GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
        {
            var origin = button.TranslatePoint(default, strip)!.Value;
            var start = vertical ? origin.Y : origin.X;
            var end = start + (vertical ? button.Bounds.Height : button.Bounds.Width);
            var visibleStart = Math.Max(0, start);
            var visibleEnd = Math.Min(length, end);
            if (visibleEnd - visibleStart < 1) continue;
            var middle = (visibleStart + visibleEnd) / 2;
            var local = vertical ? new Point(strip.Viewport.Width / 2, middle) : new Point(middle, strip.Viewport.Height / 2);
            var point = strip.TranslatePoint(local, host)!.Value;
            var hit = host.InputHitTest(point) as Visual;
            var complete = start >= -0.5 && end <= length + 0.5;
            if (complete != (hit == button || hit?.GetVisualAncestors().Contains(button) == true))
                throw new Exception($"Taskbar hit mismatch at {start}..{end} in {length}: {hit}");
            if (complete) whole++; else clipped++;
        }
        if (whole == 0 || clipped == 0) throw new Exception("Taskbar test requires whole and partial buttons.");
    }

    internal static void CheckLauncherFeedback(Window host, Button action)
    {
        var presenter = action.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .First(part => part.TemplatedParent == action);
        var bounds = action.Bounds;
        if (!action.IsFocused || presenter.BorderThickness != new Thickness(1) ||
            !ReferenceEquals(presenter.BorderBrush, action.FindResource("FocusRingBrush")))
            throw new Exception($"Missing launcher focus border on {action.Name} ({presenter.BorderThickness}, {presenter.BorderBrush}).");
        var center = action.TranslatePoint(new Point(bounds.Width / 2, bounds.Height / 2), host)!.Value;
        host.MouseMove(center);
        host.UpdateLayout();
        var hover = action.Classes.Contains("wallpaper-app") ? "DesktopIconHoverBrush" : "SurfaceHoverBrush";
        if (!action.IsPointerOver || !ReferenceEquals(presenter.Background, action.FindResource(hover)) ||
            !ReferenceEquals(presenter.BorderBrush, action.FindResource("FocusRingBrush")) || action.Bounds != bounds)
            throw new Exception($"Launcher hover or focus changed unexpectedly at {center} ({presenter.Background}).");
    }

    internal static void CheckBarPointer(Window host, Button button)
    {
        var presenter = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .First(part => part.TemplatedParent == button);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
        var bounds = button.Bounds;
        host.MouseMove(point);
        host.UpdateLayout();
        if (!ReferenceEquals(presenter.Background, button.FindResource("SurfaceHoverBrush")))
            throw new Exception($"Launcher button has no hover feedback at {point}: {presenter.Background}.");
        host.MouseDown(point, MouseButton.Left);
        host.UpdateLayout();
        if (!ReferenceEquals(presenter.Background, button.FindResource("SurfacePressedBrush")) || button.Bounds != bounds)
            throw new Exception($"Launcher press is missing feedback or shifts the layout: {presenter.Background}.");
        var outside = new Point(host.Bounds.Width / 2, host.Bounds.Height / 2);
        host.MouseMove(outside);
        host.MouseUp(outside, MouseButton.Left);
    }

    internal static void CheckBarFocus(Button button)
    {
        var outline = button.GetVisualDescendants().OfType<Border>()
            .Single(part => part.TemplatedParent == button && part.Name == "PART_ActionFocus");
        var ring = button.FindResource("FocusRingBrush");
        if (!button.IsFocused || ring is null || !ReferenceEquals(outline.BorderBrush, ring) ||
            outline.BorderThickness == default || !outline.IsEffectivelyVisible || outline.IsHitTestVisible ||
            outline.Bounds.Size != button.Bounds.Size)
            throw new Exception($"Missing taskbar focus ring on {button.Name}: {outline.BorderBrush}, {outline.Bounds} vs {button.Bounds}.");
    }

    private sealed class LayoutProbe : IWindowLayoutStore
    {
        public string? ReadKey { get; private set; }
        public string? WrittenKey { get; private set; }
        public RelaxKonOS.Core.Primitives.Size? GetSize(string key) { ReadKey = key; return null; }
        public void RecordSize(string key, RelaxKonOS.Core.Primitives.Size size) => WrittenKey = key;
    }

    public static async Task RunAsync(ShellSettings settings, LocalizationService localization, IServiceProvider services)
    {
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var vm = new DesktopShellViewModel(windows, new ApplicationManager(windows, services), settings,
            localization, DispatchProxy.Create<IAuthSession, UnusedPreviewServices>(),
            new SshDesktopSession(null!, new ShellSettings(null!)), () => { },
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null);
        var state = new ShellStateStore();
        state.Publish(vm);
        windows.Attach(new Canvas { Width = 1000, Height = 700 });
        var first = windows.Create(new WindowCreateOptions(new AppId("shell.switch.image"), "Image application",
            new Border(), IconPath: "avares://RelaxKonOS.Client/Assets/AppIcons/explorer.png"));
        if (!first.HasIconImage) throw new Exception("Switch regression requires a real image icon.");
        var second = windows.Create(new WindowCreateOptions(new AppId("shell.switch.glyph"), "Glyph application",
            new Border(), IconGlyph: "G"));
        var host = new Window { Width = 1000, Height = 700 };
        host.Show();
        LauncherDesktopShellBase? previous = null;
        try
        {
            for (var round = 0; round < 2; round++)
            foreach (var next in new LauncherDesktopShellBase[] { new WindowsLikeDesktopShell(), new MacosLikeDesktopShell(), new UbuntuLikeDesktopShell() })
            {
                var registry = new PreviewSurfaceRegistry(windows);
                await next.InitializeAsync(new ShellPresentationContext(state, null!, null!, registry, null!), CancellationToken.None);
                if (previous is not null) await previous.DeactivateAsync(CancellationToken.None);
                windows.Detach();
                host.Content = next.View;
                windows.Attach(registry.Surfaces!.WindowHost);
                windows.AttachFullScreenHost(registry.Surfaces.FullScreenWindowHost);
                await next.ActivateAsync(CancellationToken.None);
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                if (previous is not null) await previous.DisposeAsync();
                previous = next;
                void Move(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    host.KeyPress(key, modifiers, physical, null);
                    host.KeyRelease(key, modifiers, physical, null);
                    Dispatcher.UIThread.RunJobs();
                }
                Button TaskButton(TaskbarGroupViewModel group) => next.View.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.CommandParameter, group));
                void SettleTasks()
                {
                    host.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    host.UpdateLayout();
                }
                SettleTasks();
                foreach (var window in new[] { first, second })
                {
                    var appButton = TaskButton(vm.TaskbarGroups.Single(group => group.Windows.Contains(window)));
                    var symbol = appButton.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("launcher-symbol"));
                    var image = appButton.GetVisualDescendants().OfType<Avalonia.Controls.Image>().Single();
                    if (symbol.IsEffectivelyVisible == window.HasIconImage || image.IsEffectivelyVisible != window.HasIconImage ||
                        (!window.HasIconImage && (symbol.Bounds.Width <= 0 || symbol.Bounds.Width != symbol.Bounds.Height ||
                            symbol.GetVisualDescendants().OfType<TextBlock>().Single().Text != "G")))
                        throw new Exception($"{next.Descriptor.Id} must show exactly the application image or a themed task symbol.");
                }
                if (next is MacosLikeDesktopShell)
                {
                    var find = next.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MacosSearch");
                    find.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    SettleTasks();
                    if (!vm.IsStartOpen || host.FocusManager?.GetFocusedElement() is not TextBox query)
                        throw new Exception("Menu bar search should open Launchpad and focus its query.");
                    host.KeyTextInput("notes");
                    SettleTasks();
                    find.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    SettleTasks();
                    if (!vm.IsStartOpen || !query.IsFocused || query.SelectedText != "notes")
                        throw new Exception("Repeated Search should select the query without closing Launchpad.");
                    host.KeyTextInput("files");
                    SettleTasks();
                    if (query.Text != "files") throw new Exception("Typing should replace the selected search.");
                    Move(Key.Escape, PhysicalKey.Escape);
                    if (vm.IsStartOpen || !find.IsFocused) throw new Exception("Escape should return to menu bar search.");
                    var dockLauncher = next.View.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.Command == vm.ToggleStartCommand &&
                            b.GetVisualAncestors().OfType<ContentControl>().Any(c => c.Name == "DockHost"));
                    foreach (var narrow in new[] { false, true })
                    {
                        dockLauncher.Focus();
                        Move(Key.Enter, PhysicalKey.Enter);
                        SettleTasks();
                        if (!query.IsFocused) throw new Exception("Dock should open Launchpad.");
                        find.Focus();
                        Move(Key.Enter, PhysicalKey.Enter);
                        SettleTasks();
                        if (narrow)
                        {
                            host.Width = 480;
                            SettleTasks();
                        }
                        Move(Key.Escape, PhysicalKey.Escape);
                        var expected = narrow ? next.View.GetVisualDescendants().OfType<Button>()
                            .Single(b => b.IsEffectivelyVisible && b.Command == vm.ToggleStartCommand && b != dockLauncher) : find;
                        if (vm.IsStartOpen || !expected.IsFocused)
                            throw new Exception("Escape should restore the latest visible search entry or the primary launcher.");
                        host.Width = 1000;
                        SettleTasks();
                    }
                    Console.WriteLine("PASS: macOS menu bar search accepts a replacement query and restores focus.");
                    var opener = next.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MacosWindowMenu");
                    var menu = opener.ContextMenu!;
                    var document = windows.Create(new WindowCreateOptions(first.Info.OwnerAppId, "Project notes", new Border()));
                    windows.Minimize(document);
                    SettleTasks();
                    var previousActive = windows.ActiveWindow;
                    find.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    host.KeyTextInput("files");
                    SettleTasks();
                    if (!vm.IsStartOpen || query.Text != "files")
                        throw new Exception("Launchpad should be open before switching documents.");
                    opener.Focus();
                    Move(Key.Up, PhysicalKey.ArrowUp);
                    var entries = menu.Items.OfType<MenuItem>().Where(item => item.Tag is not null).ToArray();
                    if (entries.Length != 3 || !entries[^1].IsFocused)
                        throw new InvalidOperationException("The Window menu must include minimized and grouped windows.");
                    host.KeyTextInput("notes");
                    SettleTasks();
                    if (!entries.Single(item => Equals(item.Tag, document.Info.Id)).IsFocused || windows.ActiveWindow != previousActive)
                        throw new InvalidOperationException("Searching the Window menu should only move menu focus.");
                    if (!vm.IsStartOpen || query.Text != "files")
                        throw new InvalidOperationException("Browsing the Window menu should retain Launchpad search.");
                    Move(Key.Enter, PhysicalKey.Enter);
                    if (vm.IsStartOpen || !document.View.IsEffectivelyVisible)
                        throw new InvalidOperationException("Launchpad must not cover the restored document.");
                    if (menu.IsOpen || windows.ActiveWindow != document)
                        throw new InvalidOperationException("Window menu activation must restore the selected document.");
                    document.Title = "Revised notes";
                    opener.Focus();
                    Move(Key.Up, PhysicalKey.ArrowUp);
                    var row = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, document.Info.Id));
                    if (row.Header is not TextBlock { Text: "Revised notes" })
                        throw new InvalidOperationException("Reopening Window should reflect the renamed document.");
                    windows.ForceClose(document);
                    SettleTasks();
                    var survivor = windows.ActiveWindow;
                    row.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                    SettleTasks();
                    if (menu.IsOpen || survivor is null || windows.ActiveWindow != survivor || windows.Windows.Count != 2)
                        throw new InvalidOperationException("A stale Window command must not activate a replacement window.");
                    opener.Focus();
                    Move(Key.Up, PhysicalKey.ArrowUp);
                    if (menu.Items.OfType<MenuItem>().Any(item => Equals(item.Tag, document.Info.Id)))
                        throw new InvalidOperationException("A closed window remained in the Window menu.");
                    Move(Key.Escape, PhysicalKey.Escape);
                    Console.WriteLine("PASS: macOS Window lists, searches and restores running documents.");
                }
                if (next is UbuntuLikeDesktopShell or MacosLikeDesktopShell)
                {
                    var terminal = next.View.GetVisualDescendants().OfType<Button>()
                        .Single(button => button.Command == vm.OpenTerminalCommand);
                    var pin = new TaskbarGroupViewModel(new AppId("relaxkonos.terminal"), "Terminal", []);
                    pin.SetApplication(null, true);
                    if (!terminal.Focus()) throw new Exception("The default Terminal shortcut must take focus.");
                    vm.TaskbarGroups.Add(pin);
                    SettleTasks();
                    if (terminal.IsEffectivelyVisible || !TaskButton(pin).IsFocused)
                        throw new Exception("Pinning Terminal should replace its shortcut and retain Dock focus.");
                    Move(Key.Apps, PhysicalKey.ContextMenu);
                    if (TaskButton(pin).ContextMenu is not { IsOpen: true } pinMenu ||
                        !pinMenu.Items.OfType<MenuItem>().Single().IsFocused)
                        throw new Exception("The menu key should focus Unpin for an idle Dock app.");
                    Move(Key.Escape, PhysicalKey.Escape);
                    if (pinMenu.IsOpen || !TaskButton(pin).IsFocused)
                        throw new Exception("Escape should restore the idle Dock app.");
                    if (next is MacosLikeDesktopShell)
                    {
                        var remaining = new[] { "explorer", "taskmanager", "settings" }
                            .Select(id => new TaskbarGroupViewModel(new AppId("relaxkonos." + id), id, [])).ToArray();
                        foreach (var item in remaining)
                        {
                            item.SetApplication(null, true);
                            vm.TaskbarGroups.Add(item);
                        }
                        SettleTasks();
                        var divider = next.View.GetVisualDescendants().OfType<Border>()
                            .Single(border => border.Name == "DockGroupDivider");
                        if (divider.IsVisible || !TaskButton(pin).IsFocused)
                            throw new Exception("Pinning all default apps must remove the leading divider and preserve focus.");
                        foreach (var item in remaining) vm.TaskbarGroups.Remove(item);
                        SettleTasks();
                        if (!divider.IsEffectivelyVisible) throw new Exception("Restored shortcuts need a Dock divider.");
                    }
                    vm.TaskbarGroups.Remove(pin);
                    SettleTasks();
                    if (!terminal.IsEffectivelyVisible || !terminal.IsFocused)
                        throw new Exception("Unpinning Terminal should restore the focused shortcut.");
                    var running = windows.Create(new WindowCreateOptions(pin.AppId, "Terminal", new Border()));
                    SettleTasks();
                    var group = vm.TaskbarGroups.Single(item => item.AppId == pin.AppId);
                    if (terminal.IsEffectivelyVisible || !TaskButton(group).IsEffectivelyVisible || windows.ActiveWindow != running)
                        throw new Exception("The running Terminal group must replace the default shortcut without stealing activation.");
                    windows.ForceClose(running);
                    SettleTasks();
                    if (!terminal.IsEffectivelyVisible) throw new Exception("Closing the last Terminal window should restore its shortcut.");
                    Console.WriteLine($"PASS: {next.Descriptor.Id} Dock shows one Terminal entry across pin, unpin, open and close.");
                }
                var normalWidth = host.Width;
                var normalHeight = host.Height;
                host.Width = host.Height = 320;
                registry.Surfaces!.InputBackdrop.Focus();
                var overflow = Enumerable.Range(0, 8).Select(i => windows.Create(new WindowCreateOptions(
                    new AppId($"test.activation{i}"), $"Overflow {i}", new Border()))).ToArray();
                SettleTasks();
                var lastGroup = vm.TaskbarGroups.Single(group => group.AppId == overflow[^1].Info.OwnerAppId);
                var lastTask = TaskButton(lastGroup);
                var viewport = lastTask.FindAncestorOfType<ScrollViewer>()!;
                var position = lastTask.TranslatePoint(default, viewport)!.Value;
                if (lastTask.IsFocused || viewport.Offset == default || position.X < -1 || position.Y < -1 ||
                    position.X + lastTask.Bounds.Width > viewport.Viewport.Width + 1 ||
                    position.Y + lastTask.Bounds.Height > viewport.Viewport.Height + 1)
                    throw new Exception($"{next.Descriptor.Id}: active group outside strip at {position} in {viewport.Viewport}.");
                viewport.Offset = default;
                SettleTasks();
                if (viewport.Offset != default) throw new Exception("The active task overrode manual scrolling.");
                host.Content = null;
                SettleTasks();
                host.Content = next.View;
                SettleTasks();
                if (viewport.Offset == default || viewport.IsKeyboardFocusWithin)
                    throw new Exception($"{next.Descriptor.Id}: reattaching did not reveal the previously active task.");
                windows.Focus(first);
                SettleTasks();
                windows.Focus(overflow[^1]);
                SettleTasks();
                if (viewport.Offset == default || windows.ActiveWindow != overflow[^1] || lastTask.IsFocused)
                    throw new Exception($"{next.Descriptor.Id}: switching back to a running app did not reveal its task.");
                foreach (var window in overflow) windows.ForceClose(window);
                windows.Focus(second);
                host.Width = normalWidth;
                host.Height = normalHeight;
                SettleTasks();
                Console.WriteLine($"PASS: {next.Descriptor.Id} reveals newly active groups without stealing focus.");
                var originalTasks = vm.TaskbarGroups.ToArray();
                var currentTask = originalTasks.First(group => group.IsActive);
                var currentButton = TaskButton(currentTask);
                var status = Avalonia.Automation.AutomationProperties.GetHelpText(currentButton);
                if (string.IsNullOrEmpty(status) || !status.Contains(currentTask.WindowCount.ToString()) ||
                    !status.Contains(RelaxKonOS.Client.Localization.LocalizedText.Get("shell.taskbar.active")) ||
                    (next is not WindowsLikeDesktopShell && !Equals(ToolTip.GetTip(currentButton), currentTask.DisplayName + "\n" + status)))
                    throw new Exception($"Missing taskbar status in {next.Descriptor.Id}: {status}");
                currentButton.Focus();
                Move(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
                if (currentButton.ContextMenu is not { IsOpen: true } taskMenu ||
                    !taskMenu.Items.OfType<MenuItem>().Any(item => item.IsFocused) || vm.IsTaskbarPreviewOpen)
                    throw new Exception($"{next.Descriptor.Id}: Shift+F10 must focus a task command without opening previews.");
                Move(Key.Escape, PhysicalKey.Escape);
                if (taskMenu.IsOpen || !currentButton.IsFocused)
                    throw new Exception($"{next.Descriptor.Id}: dismissing task actions must restore the button.");
                var backdrop = registry.Surfaces!.InputBackdrop;
                void Cycle(bool reverse = false)
                {
                    var mods = reverse ? RawInputModifiers.Shift : RawInputModifiers.None;
                    host.KeyPress(Key.F6, mods, PhysicalKey.F6, null);
                    host.KeyRelease(Key.F6, mods, PhysicalKey.F6, null);
                    SettleTasks();
                }
                if (!second.View.Focus()) throw new Exception("Application frame cannot receive focus.");
                Cycle();
                if (!second.View.IsFocused) throw new Exception($"{next.Descriptor.Id}: shell intercepted application F6.");
                backdrop.Focus();
                Cycle();
                if (host.FocusManager?.GetFocusedElement() is not Button cycleStart || cycleStart.Command != vm.ToggleStartCommand)
                    throw new Exception($"{next.Descriptor.Id}: F6 did not reach the launcher.");
                CheckBarFocus(cycleStart);
                CheckBarPointer(host, cycleStart);
                cycleStart.Focus(NavigationMethod.Directional);
                Cycle();
                if (!TaskButton(originalTasks.First(group => group.IsActive)).IsFocused)
                    throw new Exception($"{next.Descriptor.Id}: F6 did not reach the active application.");
                CheckBarFocus(TaskButton(originalTasks.First(group => group.IsActive)));
                Cycle();
                if (host.FocusManager?.GetFocusedElement() is not Button system || system == cycleStart ||
                    system.CommandParameter is TaskbarGroupViewModel || vm.IsStartOpen)
                    throw new Exception($"{next.Descriptor.Id}: F6 did not reach the system bar.");
                CheckBarFocus(system);
                Cycle();
                if (!backdrop.IsFocused) throw new Exception($"{next.Descriptor.Id}: F6 did not wrap to wallpaper.");
                Cycle(true);
                if (!system.IsFocused) throw new Exception($"{next.Descriptor.Id}: Shift+F6 did not reach the system bar.");
                Cycle(true);
                if (!TaskButton(originalTasks.First(group => group.IsActive)).IsFocused || !second.IsActive)
                    throw new Exception($"{next.Descriptor.Id}: reverse cycle changed the active application.");
                Console.WriteLine($"PASS: {next.Descriptor.Id} shell keyboard regions, round {round + 1}.");
                TaskButton(originalTasks[0]).Focus();
                vm.TaskbarGroups.Move(0, 1);
                SettleTasks();
                if (!TaskButton(originalTasks[0]).IsFocused)
                    throw new Exception($"{next.Descriptor.Id}: reordering a focused task lost keyboard focus.");
                vm.TaskbarGroups.RemoveAt(1);
                SettleTasks();
                if (!TaskButton(originalTasks[1]).IsFocused)
                    throw new Exception($"{next.Descriptor.Id}: removing the focused last task did not focus its neighbor.");
                var groupDivider = next.View.GetVisualDescendants().OfType<Border>()
                    .SingleOrDefault(border => border.Name == "DockGroupDivider");
                if (next is MacosLikeDesktopShell && groupDivider?.IsEffectivelyVisible != true)
                    throw new Exception("The macOS Dock must separate default shortcuts and running groups.");
                vm.TaskbarGroups.Clear();
                if (groupDivider?.IsVisible == true)
                    throw new Exception("The macOS Dock should not leave a divider beside an empty group list.");
                SettleTasks();
                if (host.FocusManager?.GetFocusedElement() is not Button launcher || launcher.Command != vm.ToggleStartCommand)
                    throw new Exception($"{next.Descriptor.Id}: emptying the taskbar did not focus its launcher.");
                var previousWidth = host.Width;
                host.Width = 320;
                SettleTasks();
                Cycle();
                var hasDock = next is MacosLikeDesktopShell or UbuntuLikeDesktopShell;
                Button? dockShortcut = null;
                if (hasDock)
                {
                    dockShortcut = host.FocusManager?.GetFocusedElement() as Button;
                    if (dockShortcut?.Command != vm.OpenFileExplorerCommand || !dockShortcut.IsEffectivelyVisible)
                        throw new Exception($"{next.Descriptor.Id}: F6 skipped pinned Files when no applications were running.");
                    CheckBarFocus(dockShortcut);
                    Cycle();
                }
                if (host.FocusManager?.GetFocusedElement() is not Button compactSystem || compactSystem == launcher ||
                    compactSystem.TranslatePoint(default, host) is not { } trayOrigin ||
                    trayOrigin.X < -1 || trayOrigin.X + compactSystem.Bounds.Width > host.Bounds.Width + 1)
                    throw new Exception($"{next.Descriptor.Id}: empty taskbar did not reach a visible system action at 320 DIP.");
                Cycle(true);
                if (dockShortcut != null)
                {
                    if (!dockShortcut.IsFocused) throw new Exception($"{next.Descriptor.Id}: reverse cycle skipped Dock shortcuts.");
                    Cycle(true);
                }
                if (!launcher.IsFocused) throw new Exception($"{next.Descriptor.Id}: reverse cycle did not return to launcher.");
                host.Width = previousWidth;
                SettleTasks();
                foreach (var originalTask in originalTasks) vm.TaskbarGroups.Add(originalTask);
                SettleTasks();
                if (!launcher.IsFocused) throw new Exception("Restored tasks stole focus from the launcher.");
                if (next is UbuntuLikeDesktopShell)
                {
                    var savedHeight = host.Height;
                    host.Height = 240;
                    SettleTasks();
                    var dockStrip = TaskButton(originalTasks[0]).FindAncestorOfType<ScrollViewer>()!;
                    var pages = next.View.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.Name is "PreviousTaskbarPage" or "NextTaskbarPage").ToArray();
                    if (pages.Append(TaskButton(originalTasks[0])).Any(b => ToolTip.GetPlacement(b) != PlacementMode.Right))
                        throw new Exception("Ubuntu Dock tips must open to the right of the strip.");
                    if (pages.Length != 2 || pages.Any(b => !b.IsEffectivelyVisible || b.Focusable))
                        throw new Exception("Ubuntu Dock needs two pointer actions in overflow.");
                    host.Height = 160;
                    SettleTasks();
                    if (pages.Any(b => b.IsVisible) || dockStrip.Viewport.Height < 48 ||
                        dockStrip.VerticalScrollBarVisibility != Avalonia.Controls.Primitives.ScrollBarVisibility.Auto)
                        throw new Exception($"Short Ubuntu Dock lost its last usable row: {dockStrip.Viewport}.");
                    CheckHiddenTask(host, TaskButton(originalTasks[^1]), dockStrip, vertical: true);
                    launcher.Focus();
                    dockStrip.Offset = default;
                    SettleTasks();
                    CheckFineWheel(host, dockStrip, 48, vertical: true);
                    host.Height = 240;
                    SettleTasks();
                    if (pages.Any(b => !b.IsVisible)) throw new Exception("Ubuntu Dock did not restore paging.");
                    dockStrip.Offset = new Vector(0, 17);
                    SettleTasks();
                    CheckTaskbarHits(host, dockStrip, vertical: true);
                    dockStrip.Offset = default;
                    SettleTasks();
                    var wheel = dockStrip.TranslatePoint(new Point(20, 20), host)!.Value;
                    host.MouseWheel(wheel, new Vector(0, -1), RawInputModifiers.None);
                    SettleTasks();
                    if (dockStrip.Offset.Y != 48) throw new Exception($"Ubuntu wheel advanced {dockStrip.Offset.Y} DIP.");
                    host.MouseWheel(wheel, new Vector(0, 1), RawInputModifiers.None);
                    SettleTasks();
                    if (dockStrip.Offset.Y != 0 || !launcher.IsFocused || !second.IsActive)
                        throw new Exception("Ubuntu Dock scrolling lost the first row or changed focus.");
                    host.Height = savedHeight;
                    SettleTasks();
                }
                if (next is WindowsLikeDesktopShell or MacosLikeDesktopShell)
                {
                    var arrows = next.View.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.Name is "PreviousTaskbarPage" or "NextTaskbarPage").ToArray();
                    if (arrows.Length != 2 || arrows.Any(b => b.IsVisible))
                        throw new Exception("Page controls should be hidden when the desktop can show every app.");
                    var moreTasks = Enumerable.Range(0, 18)
                        .Select(i => new TaskbarGroupViewModel(new AppId($"test.pages{i}"), $"Task {i}", [])).ToArray();
                    foreach (var task in moreTasks) vm.TaskbarGroups.Add(task);
                    SettleTasks();
                    if (arrows.Append(TaskButton(moreTasks[^1])).Any(b => ToolTip.GetPlacement(b) != PlacementMode.Top))
                        throw new Exception("Bottom bar tips must open above paging buttons and new task groups.");
                    var crowded = TaskButton(moreTasks[^1]).FindAncestorOfType<ScrollViewer>()!;
                    CheckHiddenTask(host, TaskButton(moreTasks[^1]), crowded);
                    launcher.Focus();
                    crowded.Offset = default;
                    SettleTasks();
                    CheckFineWheel(host, TaskButton(moreTasks[^1]).FindAncestorOfType<ScrollViewer>()!,
                        next is WindowsLikeDesktopShell ? 40 : 50);
                    if (arrows.Any(b => !b.IsEffectivelyVisible || b.Focusable))
                        throw new Exception("Crowded strips need pointer paging without extra keyboard stops.");
                    if (next is WindowsLikeDesktopShell)
                    {
                        host.Width = 500;
                        SettleTasks();
                        var taskStrip = TaskButton(moreTasks[^1]).FindAncestorOfType<ScrollViewer>()!;
                        taskStrip.Offset = new Vector(17, 0);
                        SettleTasks();
                        CheckTaskbarHits(host, taskStrip);
                        // The live clock can reset the simulated date during a mouse press.
                        // Keep the long-date slot measured at its compact width for the whole gesture.
                        var taskDate = next.View.GetVisualDescendants().OfType<TextBlock>()
                            .Single(t => t.Name == "WindowsTaskbarDate");
                        var savedMinWidth = taskDate.MinWidth;
                        taskDate.MinWidth = 72;
                        var savedClock = vm.Clock;
                        var savedDate = vm.DateText;
                        vm.Clock = "11:59 PM";
                        vm.DateText = "Wednesday, September 30, 2026";
                        host.Width = 320;
                        SettleTasks();
                        var scroller = TaskButton(moreTasks[^1]).FindAncestorOfType<ScrollViewer>()!;
                        scroller.Offset = default;
                        SettleTasks();
                        var forward = arrows.Single(b => b.Name == "NextTaskbarPage");
                        var backward = arrows.Single(b => b.Name == "PreviousTaskbarPage");
                        void CheckPages(Button arrow, IEnumerable<TaskbarGroupViewModel> groups)
                        {
                            bool FullyVisible(Button item)
                            {
                                var x = item.TranslatePoint(default, scroller)!.Value.X;
                                return x >= -0.5 && x + item.Bounds.Width <= scroller.Bounds.Width + 0.5;
                            }
                            foreach (var group in groups)
                            {
                                var item = TaskButton(group);
                                if (FullyVisible(item)) continue;
                                if (!arrow.IsEffectivelyVisible || !arrow.IsEffectivelyEnabled)
                                    throw new Exception($"Missing {arrow.Name} at {scroller.Bounds.Width} DIP.");
                                var center = arrow.TranslatePoint(new Point(arrow.Bounds.Width / 2, arrow.Bounds.Height / 2), host)!.Value;
                                host.MouseDown(center, MouseButton.Left);
                                host.MouseUp(center, MouseButton.Left);
                                SettleTasks();
                                if (!FullyVisible(item)) throw new Exception($"{arrow.Name} skipped a task.");
                            }
                        }
                        var available = scroller.GetVisualParent()!.Bounds.Width;
                        if (scroller.Bounds.Width < (available >= 120 ? 80 : 40))
                            throw new Exception($"Compact bar wastes task space at {available} DIP.");
                        CheckPages(forward, vm.TaskbarGroups);
                        if (forward.IsEffectivelyEnabled) throw new Exception("Next enabled on last page.");
                        CheckPages(backward, vm.TaskbarGroups.Reverse());
                        if (backward.IsEffectivelyEnabled) throw new Exception("Previous enabled on first page.");
                        host.Width = previousWidth;
                        taskDate.MinWidth = savedMinWidth;
                        vm.Clock = savedClock;
                        vm.DateText = savedDate;
                        SettleTasks();
                    }
                    if (next is MacosLikeDesktopShell)
                    {
                        host.Width = 320;
                        SettleTasks();
                        var dockScroll = TaskButton(moreTasks[^1]).FindAncestorOfType<ScrollViewer>()!;
                        dockScroll.Offset = new Vector(23, 0);
                        SettleTasks();
                        CheckTaskbarHits(host, dockScroll);
                        dockScroll.Offset = new Vector(dockScroll.Extent.Width, 0);
                        SettleTasks();
                        CheckTaskbarHits(host, dockScroll);
                        var wheelPoint = dockScroll.TranslatePoint(new Point(dockScroll.Bounds.Width / 2, 24), host)!.Value;
                        var lastButton = TaskButton(moreTasks[^1]);
                        var lastEdge = lastButton.TranslatePoint(new Point(lastButton.Bounds.Width, 0), dockScroll)!.Value.X;
                        if (Math.Abs(lastEdge - dockScroll.Viewport.Width) > 0.5)
                            throw new Exception($"Dock scrolls past the last task by {dockScroll.Viewport.Width - lastEdge} DIP.");
                        foreach (var task in moreTasks.Reverse().Skip(1))
                        {
                            host.MouseWheel(wheelPoint, new Vector(0, 1), RawInputModifiers.None);
                            SettleTasks();
                            var item = TaskButton(task);
                            var edge = item.TranslatePoint(new Point(item.Bounds.Width, 0), dockScroll)!.Value.X;
                            if (Math.Abs(edge - lastEdge) > 0.5)
                                throw new Exception($"Dock wheel drifted by {edge - lastEdge} DIP.");
                        }
                        var divider = next.View.GetVisualDescendants().OfType<Border>()
                            .Single(b => b.Name == "DockLaunchpadDivider");
                        var dividerX = divider.TranslatePoint(default, host)!.Value.X;
                        dockScroll.Offset = default;
                        SettleTasks();
                        if (divider.TranslatePoint(default, host)!.Value.X != dividerX ||
                            dividerX < dockScroll.TranslatePoint(new Point(dockScroll.Bounds.Width, 0), host)!.Value.X)
                            throw new Exception("Launchpad divider moved into the scrollable Dock.");
                        host.Width = previousWidth;
                        SettleTasks();
                    }
                    foreach (var task in moreTasks) vm.TaskbarGroups.Remove(task);
                    SettleTasks();
                    if (arrows.Any(b => b.IsVisible) || !launcher.IsFocused || !second.IsActive)
                        throw new Exception($"{next.Descriptor.Id}: overflow removed, arrows={arrows.Any(b => b.IsVisible)}, launcher focus={launcher.IsFocused}, second active={second.IsActive}.");
                    Console.WriteLine($"PASS: {next.Descriptor.Id} paging appears and disappears with overflow.");
                }
                TaskButton(originalTasks[0]).Focus();
                vm.TaskbarGroups.RemoveAt(0);
                SettleTasks();
                if (!TaskButton(originalTasks[1]).IsFocused)
                    throw new Exception("Removing the first task did not focus its successor.");
                vm.TaskbarGroups.Insert(0, originalTasks[0]);
                SettleTasks();
                TaskButton(originalTasks[0]).Focus();
                vm.TaskbarGroups.Move(0, 1);
                launcher.Focus();
                SettleTasks();
                if (!launcher.IsFocused) throw new Exception("A queued taskbar update stole the user's new focus.");
                vm.TaskbarGroups.Move(1, 0);
                SettleTasks();
                Console.WriteLine($"PASS: {next.Descriptor.Id} taskbar focus follows moves, removals and empty state.");
                var tasks = next.View.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.CommandParameter is TaskbarGroupViewModel).ToArray();
                var vertical = next is UbuntuLikeDesktopShell;
                var active = windows.Windows.SingleOrDefault(window => window.IsActive);
                tasks[0].Focus();
                host.KeyTextInput("application?");
                Move(Key.Back, PhysicalKey.Backspace);
                Move(Key.F3, PhysicalKey.F3);
                if (!tasks[1].IsFocused) throw new Exception($"F3 missed the next task in {next.Descriptor.Id}.");
                Move(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
                if (!tasks[0].IsFocused) throw new Exception("Shift+F3 did not return to the first task.");
                foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
                {
                    Move(Key.G, PhysicalKey.G, modifier);
                    if (!tasks[1].IsFocused) throw new Exception($"{modifier}+G missed the next task in {next.Descriptor.Id}, focused index {Array.FindIndex(tasks, task => task.IsFocused)}.");
                    Move(Key.G, PhysicalKey.G, modifier | RawInputModifiers.Shift);
                    if (!tasks[0].IsFocused) throw new Exception($"{modifier}+Shift+G did not return to the first task.");
                }
                Move(Key.Home, PhysicalKey.Home);
                host.KeyTextInput(((TaskbarGroupViewModel)tasks[^1].CommandParameter!).DisplayName);
                SettleTasks();
                if (!tasks[^1].IsFocused || windows.Windows.SingleOrDefault(window => window.IsActive) != active)
                    throw new Exception($"Typing a task name must only move focus in {next.Descriptor.Id}.");
                host.KeyTextInput("no such task");
                if (!tasks[^1].IsFocused) throw new Exception("Unknown names must preserve taskbar focus.");
                if (next is MacosLikeDesktopShell or UbuntuLikeDesktopShell)
                {
                    var appStrip = tasks[0].FindAncestorOfType<ScrollViewer>()!;
                    var defaults = appStrip.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled &&
                            b.CommandParameter is not TaskbarGroupViewModel && b.Focusable).ToArray();
                    var placement = next is UbuntuLikeDesktopShell ? PlacementMode.Right : PlacementMode.Top;
                    if (defaults.Any(button => ToolTip.GetPlacement(button) != placement))
                        throw new Exception($"Shortcut tips overlap the Dock on {next.Descriptor.Id}.");
                    var firstName = Avalonia.Automation.AutomationProperties.GetName(defaults[0])!;
                    tasks[0].Focus();
                    host.KeyTextInput(firstName);
                    SettleTasks();
                    if (!defaults[0].IsFocused || defaults[0].TranslatePoint(default, appStrip) is not { } point ||
                        point.X < -1 || point.Y < -1)
                        throw new Exception($"Typing {firstName} did not reveal the default shortcut on {next.Descriptor.Id}.");
                    if (!ToolTip.GetIsOpen(defaults[0]) || !Equals(ToolTip.GetTip(defaults[0]), firstName))
                        throw new Exception($"Missing keyboard shortcut label on {next.Descriptor.Id}.");
                    foreach (var shortcut in defaults.Take(2))
                    {
                        var center = shortcut.TranslatePoint(new Point(shortcut.Bounds.Width / 2, shortcut.Bounds.Height / 2), host)!.Value;
                        var hit = host.InputHitTest(center) as Visual;
                        if (hit != shortcut && hit?.GetVisualAncestors().Contains(shortcut) != true)
                            throw new Exception($"Dock label blocks a shortcut on {next.Descriptor.Id}: {hit}.");
                    }
                    if (!defaults[^1].Focus()) throw new Exception("The last default shortcut cannot receive keyboard focus.");
                    SettleTasks();
                    host.KeyTextInput(((TaskbarGroupViewModel)tasks[^1].CommandParameter!).DisplayName);
                    SettleTasks();
                    if (!tasks[^1].IsFocused || windows.Windows.SingleOrDefault(window => window.IsActive) != active)
                        throw new Exception($"Typing from {defaults.Length} shortcuts did not reach the last running group on {next.Descriptor.Id}. Task={Array.FindIndex(tasks, b => b.IsFocused)}, shortcut={Array.FindIndex(defaults, b => b.IsFocused)}, active={windows.ActiveWindow?.Title}.");
                    if (ToolTip.GetIsOpen(defaults[0]) || !ToolTip.GetIsOpen(tasks[^1]))
                        throw new Exception($"Keyboard tip did not follow Dock focus on {next.Descriptor.Id}.");
                    Move(Key.Escape, PhysicalKey.Escape);
                    if (ToolTip.GetIsOpen(tasks[^1]) || !tasks[^1].IsFocused || windows.ActiveWindow != active)
                        throw new Exception($"Escape should dismiss the Dock label in place on {next.Descriptor.Id}.");
                    Console.WriteLine($"PASS: {next.Descriptor.Id} Dock search and keyboard tips cross both groups without activation.");
                }
                tasks[0].Focus();
                Move(vertical ? Key.Down : Key.Right, vertical ? PhysicalKey.ArrowDown : PhysicalKey.ArrowRight);
                if (!tasks[1].IsFocused) throw new Exception($"Cannot reach the next task in {next.GetType().Name}.");
                Move(vertical ? Key.Up : Key.Left, vertical ? PhysicalKey.ArrowUp : PhysicalKey.ArrowLeft);
                if (!tasks[0].IsFocused) throw new Exception("Cannot return to the first task.");
                Move(Key.PageDown, PhysicalKey.PageDown);
                if (!tasks.Skip(1).Any(task => task.IsFocused)) throw new Exception("PageDown did not advance along the taskbar.");
                Move(Key.PageUp, PhysicalKey.PageUp);
                if (!tasks[0].IsFocused) throw new Exception("PageUp did not return to the first task.");
                Move(Key.PageUp, PhysicalKey.PageUp);
                if (!tasks[0].IsFocused) throw new Exception("PageUp escaped the first task.");
                Move(Key.End, PhysicalKey.End);
                if (!tasks[^1].IsFocused) throw new Exception("End did not reach the last task.");
                if (vertical)
                {
                    var dock = tasks[0].FindAncestorOfType<ScrollViewer>()!;
                    var pinned = dock.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible && b.CommandParameter is not TaskbarGroupViewModel).ToArray();
                    var apps = next.View.GetVisualDescendants().OfType<Button>().Single(b => b.Command == vm.ToggleStartCommand && b.IsEffectivelyVisible);
                    Move(Key.Down, PhysicalKey.ArrowDown);
                    if (!apps.IsFocused) throw new Exception("Down did not reach Show applications.");
                    Move(Key.Up, PhysicalKey.ArrowUp);
                    if (!tasks[^1].IsFocused) throw new Exception("Up did not return to the last task.");
                    Move(Key.Home, PhysicalKey.Home);
                    foreach (var shortcut in pinned.Reverse())
                    {
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        if (!shortcut.IsFocused) throw new Exception("Up skipped a pinned shortcut.");
                    }
                    foreach (var shortcut in pinned.Skip(1).Append(tasks[0]))
                    {
                        Move(Key.Down, PhysicalKey.ArrowDown);
                        if (!shortcut.IsFocused) throw new Exception("Down skipped a dock action.");
                    }
                    Console.WriteLine("PASS: Ubuntu Dock arrows traverse pinned shortcuts, running tasks and Show applications.");
                }
                else
                {
                    var row = tasks[0].FindAncestorOfType<ScrollViewer>()!.FindAncestorOfType<Grid>()!;
                    var controls = row.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.Focusable && b.IsEffectivelyVisible && b.IsEffectivelyEnabled).ToArray();
                    var firstIndex = Array.IndexOf(controls, tasks[0]);
                    var lastIndex = Array.IndexOf(controls, tasks[^1]);
                    if (firstIndex < 2 || lastIndex >= controls.Length - 1)
                        throw new Exception("Missing taskbar shortcuts or trailing actions.");
                    Move(Key.Right, PhysicalKey.ArrowRight);
                    if (!controls[lastIndex + 1].IsFocused) throw new Exception("Right did not leave the running group.");
                    Move(Key.Left, PhysicalKey.ArrowLeft);
                    if (!tasks[^1].IsFocused) throw new Exception("Left did not reenter the running group.");
                    Move(Key.Home, PhysicalKey.Home);
                    foreach (var control in controls.Take(firstIndex).Reverse())
                    {
                        Move(Key.Left, PhysicalKey.ArrowLeft);
                        if (!control.IsFocused) throw new Exception("Left skipped a taskbar shortcut.");
                    }
                    foreach (var control in controls.Skip(1).Take(firstIndex))
                    {
                        Move(Key.Right, PhysicalKey.ArrowRight);
                        if (!control.IsFocused) throw new Exception("Right skipped a taskbar shortcut.");
                    }
                    Console.WriteLine($"PASS: {next.GetType().Name} crosses both running group boundaries.");
                }
                Move(Key.Home, PhysicalKey.Home);
                if (!tasks[0].IsFocused || vm.OpenTaskbarGroup is not null ||
                    windows.Windows.SingleOrDefault(window => window.IsActive) != active)
                    throw new Exception("Taskbar navigation must only move focus.");
                Console.WriteLine($"PASS {next.GetType().Name} taskbar focus navigation");
                foreach (var group in vm.TaskbarGroups)
                {
                    var button = next.View.GetVisualDescendants().OfType<Button>()
                        .First(control => ReferenceEquals(control.Command, vm.ToggleTaskbarGroupCommand) && ReferenceEquals(control.CommandParameter, group));
                    button.Command!.Execute(button.CommandParameter);
                    host.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }
                if (windows.Windows.Count != 2) throw new Exception("Shell switching lost a running window.");
                var previews = settings.ShowTaskbarWindowPreviews;
                try
                {
                    settings.ShowTaskbarWindowPreviews = false;
                    var layout = new LayoutProbe();
                    windows.LayoutStore = layout;
                    var extra = windows.Create(new WindowCreateOptions(first.Info.OwnerAppId, "Second document", new Border()));
                    windows.Minimize(extra);
                    var groupButton = next.View.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.CommandParameter is TaskbarGroupViewModel g && g.AppId == first.Info.OwnerAppId);
                    host.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    var mark = groupButton.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "MultipleWindowMark");
                    if (!mark.IsEffectivelyVisible || mark.Bounds.Width < 3 || mark.Bounds.Height < 3)
                        throw new InvalidOperationException("A minimized second window must still show the group indicator.");
                    var point = groupButton.TranslatePoint(new Point(15, 15), host)!.Value;
                    using var frame = host.CaptureRenderedFrame();
                    if (round == 0)
                    {
                        host.MouseDown(point, MouseButton.Left);
                        host.MouseUp(point, MouseButton.Left);
                    }
                    else
                    {
                        groupButton.Focus();
                        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    }
                    Dispatcher.UIThread.RunJobs();
                    var menu = groupButton.ContextMenu!;
                    if (!menu.IsOpen || vm.OpenTaskbarGroup is not null)
                        throw new Exception($"{next.Descriptor.Id}: grouped click did not open the window list.");
                    var choice = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, extra.Info.Id));
                    host.UpdateLayout();
                    if (choice.Icon is not TextBlock { IsEffectivelyVisible: true } indicator || indicator.Bounds.Width <= 0 ||
                        string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetHelpText(choice)))
                        throw new Exception($"{next.Descriptor.Id}: minimized window must show and announce its status.");
                    if (Avalonia.Automation.AutomationProperties.GetName(choice) != extra.Title)
                        throw new Exception("The window menu must announce the current title.");
                    var windowRows = menu.Items.OfType<MenuItem>().Where(item => item.Tag is RelaxKonOS.Core.Windows.WindowId).ToArray();
                    Move(Key.End, PhysicalKey.End);
                    if (!windowRows[^1].IsFocused) throw new Exception($"{next.Descriptor.Id}: End left the window list.");
                    Move(Key.Home, PhysicalKey.Home);
                    if (!windowRows[0].IsFocused) throw new Exception($"{next.Descriptor.Id}: Home missed the first window.");
                    // Both Image application and Second document contain "e".
                    host.KeyTextInput("e");
                    Dispatcher.UIThread.RunJobs();
                    var startMatch = windowRows.Single(row => row.IsFocused);
                    var nextMatch = windowRows.Single(row => row != startMatch);
                    var beforeSearch = windows.Windows.SingleOrDefault(window => window.IsActive);
                    foreach (var modifier in new[] { RawInputModifiers.Control, RawInputModifiers.Meta })
                    {
                        Move(Key.G, PhysicalKey.G, modifier);
                        if (!nextMatch.IsFocused || !menu.IsOpen || extra.IsOnScreen ||
                            windows.Windows.SingleOrDefault(window => window.IsActive) != beforeSearch)
                            throw new Exception($"{next.Descriptor.Id}: {modifier}+G must only move menu focus.");
                        Move(Key.G, PhysicalKey.G, modifier | RawInputModifiers.Shift);
                        if (!startMatch.IsFocused || !menu.IsOpen || extra.IsOnScreen ||
                            windows.Windows.SingleOrDefault(window => window.IsActive) != beforeSearch)
                            throw new Exception($"{next.Descriptor.Id}: {modifier}+Shift+G must return to the previous match.");
                    }
                    Move(Key.Back, PhysicalKey.Backspace);
                    Move(Key.G, PhysicalKey.G, RawInputModifiers.Control);
                    if (!startMatch.IsFocused) throw new Exception("An empty query cycled menu rows.");
                    Console.WriteLine($"PASS: {next.Descriptor.Id} grouped window search preserves activation and minimization.");
                    host.KeyTextInput("missing-title");
                    Move(Key.Enter, PhysicalKey.Enter);
                    Move(Key.Space, PhysicalKey.Space);
                    if (!menu.IsOpen || !startMatch.IsFocused || windows.Windows.SingleOrDefault(window => window.IsActive) != beforeSearch)
                        throw new Exception($"{next.Descriptor.Id}: failed window search activated an old selection.");
                    host.KeyTextInput("SECOND");
                    Dispatcher.UIThread.RunJobs();
                    if (!choice.IsFocused || !menu.IsOpen || extra.IsActive)
                        throw new Exception($"{next.Descriptor.Id}: typing must focus the second document without activating it.");
                    choice.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                    if (menu.IsOpen) throw new Exception("Window list stayed open after activation.");
                    Dispatcher.UIThread.RunJobs();
                    if (!extra.IsOnScreen || !extra.IsActive) throw new Exception("The chosen window was not restored.");
                    extra.Title = "Renamed document";
                    windows.Minimize(extra);
                    windows.Restore(extra);
                    windows.ToggleMaximize(extra);
                    windows.ToggleMaximize(extra);
                    windows.Focus(extra);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    if (extra.Title != "Renamed document" || extra.Info.Title != extra.Title)
                        throw new Exception($"{next.Descriptor.Id}: window state changes reverted the document title.");
                    var grip = extra.View.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_ResizeSE");
                    var start = grip.TranslatePoint(new Point(grip.Bounds.Width / 2, grip.Bounds.Height / 2), host)!.Value;
                    host.MouseDown(start, MouseButton.Left);
                    host.MouseMove(start - new Vector(24, 18));
                    host.MouseUp(start - new Vector(24, 18), MouseButton.Left);
                    if (layout.ReadKey is null || layout.WrittenKey != layout.ReadKey)
                        throw new Exception($"Resize must use the initial layout key: {layout.ReadKey} / {layout.WrittenKey}.");
                    windows.LayoutStore = null;
                    groupButton.Focus();
                    Move(Key.Enter, PhysicalKey.Enter);
                    var renamed = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, extra.Info.Id));
                    if (!renamed.IsFocused || Avalonia.Automation.AutomationProperties.GetName(renamed) != extra.Title)
                        throw new Exception("Reopening a group must focus the renamed active document.");
                    var closeMenu = menu.Items.OfType<MenuItem>().Single(item => item.Items.Count == 2);
                    var closeChoice = closeMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, extra.Info.Id));
                    if (renamed.Icon is not Avalonia.Controls.Shapes.Ellipse { IsEffectivelyVisible: true, Fill: not null } dot ||
                        dot.Bounds.Width <= 0 || closeChoice.Icon is not Avalonia.Controls.Shapes.Ellipse ||
                        string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetHelpText(renamed)) ||
                        Avalonia.Automation.AutomationProperties.GetHelpText(renamed) != Avalonia.Automation.AutomationProperties.GetHelpText(closeChoice))
                        throw new Exception("Active window indicator missing in the taskbar menu.");
                    Console.WriteLine($"PASS: {next.Descriptor.Id} active window indicator and accessible status.");
                    var closeName = Avalonia.Automation.AutomationProperties.GetName(closeChoice);
                    if (closeName == extra.Title || closeName?.Contains(extra.Title) != true)
                        throw new Exception("The close submenu must announce the action and the current document title.");
                    menu.Close();
                    Dispatcher.UIThread.RunJobs();
                    groupButton.Focus();
                    Move(vertical ? Key.Right : Key.Up, vertical ? PhysicalKey.ArrowRight : PhysicalKey.ArrowUp);
                    if (!menu.IsOpen || !menu.Items.OfType<MenuItem>().Any(item => item.IsFocused && Equals(item.Tag, extra.Info.Id))
                        || !extra.IsActive || vm.OpenTaskbarGroup is not null)
                        throw new Exception($"{next.Descriptor.Id}: inward arrow must reveal the active window without switching.");
                    var returnMenu = menu.Items.OfType<MenuItem>().Single(item => item.Items.Count == 2);
                    returnMenu.Focus();
                    Move(Key.Right, PhysicalKey.ArrowRight);
                    if (!returnMenu.IsSubMenuOpen) throw new Exception("Right must enter the close submenu.");
                    var closeTarget = returnMenu.Items.OfType<MenuItem>().First();
                    closeTarget.Focus();
                    host.KeyTextInput("e");
                    Move(Key.G, PhysicalKey.G, RawInputModifiers.Control);
                    if (!closeTarget.IsFocused || !returnMenu.IsSubMenuOpen || !extra.IsActive ||
                        !windows.Windows.Contains(first) || !windows.Windows.Contains(extra))
                        throw new Exception($"{next.Descriptor.Id}: title search reached a close action.");
                    Move(Key.Left, PhysicalKey.ArrowLeft);
                    if (!menu.IsOpen || returnMenu.IsSubMenuOpen || !extra.IsActive)
                        throw new Exception("Left should leave only the close submenu.");
                    Move(Key.Right, PhysicalKey.ArrowRight);
                    closeTarget.Focus();
                    Move(Key.Escape, PhysicalKey.Escape);
                    if (!menu.IsOpen || returnMenu.IsSubMenuOpen || !returnMenu.IsFocused || !extra.IsActive ||
                        !windows.Windows.Contains(first) || !windows.Windows.Contains(extra))
                        throw new Exception($"{next.Descriptor.Id}: Escape must restore the parent close action without changing documents.");
                    Console.WriteLine($"PASS {next.Descriptor.Id} Escape returns from the close submenu to its parent.");
                    if (vertical)
                    {
                        Move(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
                        if (!menu.IsOpen) throw new Exception("Modified Left unexpectedly dismissed the dock menu.");
                    }
                    Move(vertical ? Key.Left : Key.Escape, vertical ? PhysicalKey.ArrowLeft : PhysicalKey.Escape);
                    if (menu.IsOpen || !groupButton.IsFocused || !extra.IsActive || !windows.Windows.Contains(extra))
                        throw new Exception($"{next.Descriptor.Id}: returning from a group changed the active document or lost the opener.");
                    Console.WriteLine($"PASS {next.Descriptor.Id} dock menu returns one level at a time.");
                    if (next is WindowsLikeDesktopShell)
                    {
                        settings.ShowTaskbarWindowPreviews = true;
                        var previewOverflow = Enumerable.Range(0, 32)
                            .Select(i => new TaskbarGroupViewModel(new AppId($"test.preview{i}"), $"Task {i}", [])).ToArray();
                        foreach (var item in previewOverflow) vm.TaskbarGroups.Add(item);
                        SettleTasks();
                        var previewStrip = groupButton.FindAncestorOfType<ScrollViewer>()!;
                        void HideGroup()
                        {
                            groupButton.Focus();
                            SettleTasks();
                            previewStrip.Offset = new Vector(previewStrip.Extent.Width, 0);
                            SettleTasks();
                            if (!groupButton.IsFocused || groupButton.TranslatePoint(default, previewStrip)!.Value.X >= 0)
                                throw new Exception("Expected a focused hidden preview group.");
                        }
                        foreach (var (key, physical) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Space, PhysicalKey.Space) })
                        {
                            HideGroup();
                            host.KeyPress(key, default, physical, null);
                            SettleTasks();
                            Move(key, physical);
                            if (vm.IsTaskbarPreviewOpen || !groupButton.IsFocused ||
                                groupButton.TranslatePoint(default, previewStrip)!.Value.X < -0.5)
                                throw new Exception($"{key} bypassed hidden group reveal.");
                            Move(key, physical);
                            if (!vm.IsTaskbarPreviewOpen) throw new Exception($"{key} failed to open the revealed group.");
                            Move(Key.Escape, PhysicalKey.Escape);
                        }
                        HideGroup();
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        if (!vm.IsTaskbarPreviewOpen || groupButton.TranslatePoint(default, previewStrip)!.Value.X < -0.5)
                            throw new Exception("Up opened a preview with no visible anchor.");
                        previewStrip.Offset = new Vector(previewStrip.Extent.Width, 0);
                        SettleTasks();
                        if (!vm.IsTaskbarPreviewOpen) throw new Exception("Scrolling dismissed a keyboard preview.");
                        var beforeResize = host.Width;
                        host.Width = 340;
                        SettleTasks();
                        if (host.FocusManager?.GetFocusedElement() is not Button previewCard ||
                            !ReferenceEquals(previewCard.Command, vm.ActivateTaskbarWindowCommand) ||
                            previewCard.TranslatePoint(default, host) is not { } cardOrigin ||
                            cardOrigin.X < 0 || cardOrigin.X + previewCard.Bounds.Width > host.Bounds.Width + 1)
                            throw new Exception("Resizing clipped the keyboard preview after scrolling.");
                        host.Width = beforeResize;
                        SettleTasks();
                        Move(Key.Escape, PhysicalKey.Escape);
                        SettleTasks();
                        if (!groupButton.IsFocused || groupButton.TranslatePoint(default, previewStrip)!.Value.X < -0.5)
                            throw new Exception("Esc lost the preview anchor.");
                        launcher.Focus();
                        vm.ShowTaskbarPreview((TaskbarGroupViewModel)groupButton.CommandParameter!);
                        SettleTasks();
                        if (!vm.IsTaskbarPreviewOpen) throw new Exception("Expected a non-keyboard preview.");
                        previewStrip.Offset = new Vector(previewStrip.Extent.Width, 0);
                        SettleTasks();
                        if (vm.IsTaskbarPreviewOpen || !launcher.IsFocused)
                            throw new Exception("Scrolling away left a detached preview or stole focus.");
                        previewStrip.Offset = default;
                        SettleTasks();
                        Console.WriteLine("PASS: Scrolling dismisses only the offscreen pointer preview.");
                        foreach (var item in previewOverflow) vm.TaskbarGroups.Remove(item);
                        SettleTasks();
                        Console.WriteLine("PASS: Keyboard previews respect taskbar scrolling.");
                        var more = Enumerable.Range(1, 8).Select(i =>
                            windows.Create(new WindowCreateOptions(first.Info.OwnerAppId, $"Preview {i}", new Border()))).ToArray();
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        groupButton.Focus();
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        Move(Key.Home, PhysicalKey.Home);
                        ExpectPreview(first);
                        var pathPrefix = "/" + new string('W', 100) + "/";
                        var savedTitle = more[0].Title;
                        more[0].Title = more[6].Title = pathPrefix + "Report.txt";
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        var duplicateNumber = next.View.GetVisualDescendants().OfType<TextBlock>()
                            .Single(block => block.Name == "PreviewNumber" && block.Text == "#2");
                        var numberedActions = next.View.GetVisualDescendants().OfType<Button>()
                            .Where(button => Equals(button.CommandParameter, more[6]) &&
                                Avalonia.Automation.AutomationProperties.GetName(button)?.EndsWith("Report.txt #2") == true &&
                                Equals(ToolTip.GetTip(button), Avalonia.Automation.AutomationProperties.GetName(button))).ToArray();
                        if (duplicateNumber.Bounds.Width <= 0 || numberedActions.Length != 2)
                            throw new Exception("Long duplicate previews need visible numbers and matching open and close labels.");
                        host.KeyTextInput("Report.txt #2");
                        SettleTasks();
                        ExpectPreview(more[6]);
                        Move(Key.Back, PhysicalKey.Backspace);
                        Move(Key.F3, PhysicalKey.F3);
                        ExpectPreview(more[0]);
                        Move(Key.Home, PhysicalKey.Home);
                        ExpectPreview(first);
                        Console.WriteLine("PASS: Preview search follows the visible duplicate number and cycles after Backspace.");
                        more[0].Title = pathPrefix + "North.txt";
                        more[6].Title = pathPrefix + "South.txt";
                        // Dispatch before the queued layout updates the badges.
                        var previewFocus = (Button)host.FocusManager!.GetFocusedElement()!;
                        previewFocus.RaiseEvent(new TextInputEventArgs
                        {
                            RoutedEvent = InputElement.TextInputEvent, Text = "Report.txt #2"
                        });
                        ExpectPreview(first);
                        Move(Key.Home, PhysicalKey.Home);
                        Console.WriteLine("PASS: A renamed preview no longer matches its previous number before layout.");
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        var pathLabel = next.View.GetVisualDescendants().OfType<TextBlock>()
                            .Single(block => block.Name == "PreviewTitle" && block.Text == more[6].Title);
                        if (!string.IsNullOrEmpty(duplicateNumber.Text) || numberedActions.Any(button =>
                            Avalonia.Automation.AutomationProperties.GetName(button)?.EndsWith("South.txt") != true))
                            throw new Exception("Renaming must clear duplicate preview numbers and update both actions.");
                        Console.WriteLine("PASS: Duplicate previews number both actions and clear on rename.");
                        if (pathLabel.TextTrimming != Avalonia.Media.TextTrimming.LeadingCharacterEllipsis)
                            throw new Exception("Shared preview paths hide their filename.");
                        var backupTitle = more[1].Title;
                        more[1].Title = "/backup/Report.txt";
                        more[0].Title = pathPrefix + "North/report.txt";
                        more[6].Title = pathPrefix + "South/report.txt";
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        if (pathLabel.TextTrimming != Avalonia.Media.TextTrimming.LeadingCharacterEllipsis ||
                            !Equals(ToolTip.GetTip(pathLabel), more[6].Title))
                            throw new Exception("Preview must distinguish parent folders while retaining the complete path.");
                        var buildPath = "/" + new string('W', 80) + "/out/report.txt";
                        more[0].Title = pathPrefix + "North" + buildPath;
                        more[6].Title = pathPrefix + "South" + buildPath;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        if (pathLabel.Text != "…/South/…/report.txt" || !Equals(ToolTip.GetTip(pathLabel), more[6].Title))
                            throw new Exception("Preview lost the distinguishing folder between long shared paths.");
                        Console.WriteLine("PASS preview displays the distinguishing middle folder and retains its full tooltip.");
                        var savedPeer = more[2].Title;
                        more[0].Title = pathPrefix + "A/Dev" + buildPath;
                        more[1].Title = pathPrefix + "A/Test" + buildPath;
                        more[2].Title = pathPrefix + "B/Test" + buildPath;
                        more[6].Title = pathPrefix + "B/Dev" + buildPath;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        if (pathLabel.Text != "…/B/Dev/…/report.txt" || !Equals(ToolTip.GetTip(pathLabel), more[6].Title))
                            throw new Exception("Repeated build folders lost their project in the preview.");
                        more[2].Title = savedPeer;
                        more[6].Title = pathPrefix + "South" + buildPath;
                        Console.WriteLine("PASS preview distinguishes repeated build folders by project.");
                        more[1].Title = backupTitle;
                        more[0].Title = savedTitle;
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        if (pathLabel.TextTrimming != Avalonia.Media.TextTrimming.CharacterEllipsis)
                            throw new Exception("Preview retained stale sibling path trimming.");
                        windows.Minimize(more[6]);
                        more[6].Title = new string('W', 80) + "报告";
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        host.KeyTextInput("报告");
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        ExpectPreview(more[6]);
                        var matchTitle = next.View.GetVisualDescendants().OfType<TextBlock>()
                            .Single(block => block.Name == "PreviewTitle" && block.Text == "…报告");
                        var matchStrip = matchTitle.GetVisualAncestors().OfType<ScrollViewer>().First();
                        var matchCard = matchTitle.GetVisualAncestors().OfType<ItemsControl>().First().ContainerFromItem(more[6])!;
                        var statusBadge = matchCard.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PreviewStatus");
                        var previewAction = statusBadge.GetVisualAncestors().OfType<Button>().First();
                        if (!statusBadge.IsEffectivelyVisible || statusBadge.IsHitTestVisible ||
                            statusBadge.Child is not TextBlock { Text: { Length: > 0 } minimizedText } ||
                            Avalonia.Automation.AutomationProperties.GetHelpText(previewAction) != minimizedText ||
                            !Equals(ToolTip.GetTip(previewAction), more[6].Title) || !Equals(ToolTip.GetTip(matchTitle), more[6].Title))
                            throw new Exception("Minimized previews must expose the state and full renamed document title.");
                        if (matchCard.TranslatePoint(default, matchStrip) is not { } matchOrigin || matchOrigin.X < -1 ||
                            matchOrigin.X + matchCard.Bounds.Width > matchStrip.Viewport.Width + 1)
                            throw new Exception("Typing did not reveal the full matching preview.");
                        if (!more[^1].IsActive) throw new Exception("Typing activated the preview.");
                        more[0].Title = new string('W', 80) + "南区 报告";
                        more[6].Title = new string('W', 80) + "北区 报告";
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        void CheckModifiedPreviewActions()
                        {
                            var focused = host.FocusManager!.GetFocusedElement();
                            foreach (var (key, physical) in new[] { (Key.Enter, PhysicalKey.Enter), (Key.Space, PhysicalKey.Space) })
                            {
                                host.KeyPress(key, RawInputModifiers.Control, physical, null);
                                host.KeyPress(key, RawInputModifiers.None, physical, null);
                                host.KeyRelease(key, RawInputModifiers.None, physical, null);
                                Dispatcher.UIThread.RunJobs();
                                if (!ReferenceEquals(focused, host.FocusManager.GetFocusedElement()) ||
                                    !more[^1].IsActive || windows.Windows.Count != 11 || vm.OpenTaskbarGroup is null)
                                    throw new Exception($"Modified {key} or its repeat changed a taskbar preview.");
                            }
                        }
                        CheckModifiedPreviewActions();
                        Move(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
                        ExpectPreview(more[6]);
                        Move(Key.G, PhysicalKey.G, RawInputModifiers.Control);
                        ExpectPreview(more[0]);
                        Move(Key.G, PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
                        ExpectPreview(more[6]);
                        Move(Key.F3, PhysicalKey.F3);
                        ExpectPreview(more[0]);
                        var otherCard = matchTitle.GetVisualAncestors().OfType<ItemsControl>().First().ContainerFromItem(more[0])!;
                        var otherLabel = otherCard.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Name == "PreviewTitle");
                        if (otherLabel.Text?.Contains("南区") != true || !otherLabel.Text.EndsWith("…报告") ||
                            otherCard.TranslatePoint(default, matchStrip) is not { } otherOrigin || otherOrigin.X < -1 ||
                            otherOrigin.X + otherCard.Bounds.Width > matchStrip.Viewport.Width + 1)
                            throw new Exception("F3 did not reveal the distinct matching preview.");
                        Move(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
                        ExpectPreview(more[6]);
                        if (matchTitle.Text?.Contains("北区") != true || otherLabel.Text != more[0].Title ||
                            !more[^1].IsActive || windows.Windows.Count != 11)
                            throw new Exception("Cycling title matches changed windows or left a stale title.");
                        host.KeyTextInput("错");
                        var miss = previewAction.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PreviewNoMatches");
                        if (!miss.IsEffectivelyVisible || miss.Child is not TextBlock { Text.Length: > 0 })
                            throw new Exception("Missing preview search feedback.");
                        Move(Key.Enter, PhysicalKey.Enter);
                        Move(Key.Space, PhysicalKey.Space);
                        ExpectPreview(more[6]);
                        if (!more[^1].IsActive) throw new Exception("A failed search activated the old preview.");
                        Move(Key.Back, PhysicalKey.Backspace);
                        if (miss.IsVisible) throw new Exception("A corrected search retained the failure hint.");
                        ExpectPreview(more[6]);
                        if (matchTitle.Text?.EndsWith("…报告") != true)
                            throw new Exception("Correcting the preview query did not restore the matching title.");
                        host.KeyTextInput("missing");
                        if (matchTitle.Text != more[6].Title) throw new Exception("Unmatched text retained the previous excerpt.");
                        Move(Key.Home, PhysicalKey.Home);
                        ExpectPreview(first);
                        if (matchTitle.Text != more[6].Title || miss.IsVisible) throw new Exception("Preview title was not restored.");
                        host.KeyTextInput("错字");
                        Move(Key.Back, PhysicalKey.Backspace);
                        var firstHint = host.GetVisualDescendants().OfType<Border>()
                            .Single(b => b.Name == "PreviewNoMatches" && b.IsEffectivelyVisible);
                        Move(Key.Back, PhysicalKey.Backspace);
                        if (firstHint.IsVisible) throw new Exception("Clearing the last unmatched character retained the hint.");
                        more[6].Title = "Renamed report";
                        Dispatcher.UIThread.RunJobs();
                        if (matchTitle.Text != more[6].Title) throw new Exception("Preview lost the title binding.");
                        Move(Key.PageDown, PhysicalKey.PageDown);
                        ExpectPreview(more[1]);
                        Move(Key.Tab, PhysicalKey.Tab);
                        host.KeyTextInput("Renamed report");
                        Move(Key.F3, PhysicalKey.F3);
                        Move(Key.F3, PhysicalKey.F3, RawInputModifiers.Shift);
                        var closeFocus = (Button)host.FocusManager!.GetFocusedElement()!;
                        if (!ReferenceEquals(closeFocus.CommandParameter, more[1]) ||
                            !ReferenceEquals(closeFocus.Command, vm.CloseTaskbarWindowCommand))
                            throw new Exception("Tab did not reach the current preview close action.");
                        CheckModifiedPreviewActions();
                        Move(Key.PageDown, PhysicalKey.PageDown);
                        var pagedClose = (Button)host.FocusManager.GetFocusedElement()!;
                        var strip = pagedClose.GetVisualAncestors().OfType<ScrollViewer>().First();
                        var card = pagedClose.GetVisualAncestors().OfType<ItemsControl>().First().ContainerFromItem(more[4])!;
                        if (!ReferenceEquals(pagedClose.Command, closeFocus.Command) ||
                            !ReferenceEquals(pagedClose.CommandParameter, more[4]) ||
                            card.TranslatePoint(default, strip) is not { } origin || origin.X < -1 ||
                            origin.X + card.Bounds.Width > strip.Viewport.Width + 1)
                            throw new Exception("PageDown lost the close action or clipped the destination card.");
                        Move(Key.PageUp, PhysicalKey.PageUp);
                        if (!closeFocus.IsFocused || !more[^1].IsActive || windows.Windows.Count != 11)
                            throw new Exception("Paging previews changed the active window or closed a document.");
                        Move(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control);
                        if (!closeFocus.IsFocused || vm.OpenTaskbarGroup is null)
                            throw new Exception("Modified Down dismissed the preview or moved away from Close.");
                        Move(Key.Down, PhysicalKey.ArrowDown);
                        if (!groupButton.IsFocused || vm.OpenTaskbarGroup != null ||
                            !more[^1].IsActive || windows.Windows.Count != 11)
                            throw new Exception("Down from Close must restore the opener without activating or closing a window.");
                        foreach (var document in more) windows.ForceClose(document);
                        windows.Minimize(first);
                        windows.Focus(second);
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        groupButton.Focus();
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        ExpectPreview(extra);
                        if (!second.IsActive || first.IsOnScreen)
                            throw new Exception("Opening a background preview must not restore or activate windows.");
                        Move(Key.Down, PhysicalKey.ArrowDown);
                        if (!groupButton.IsFocused || vm.OpenTaskbarGroup != null || !second.IsActive || first.IsOnScreen)
                            throw new Exception("Down must leave the background group and its minimized windows unchanged.");
                        Console.WriteLine("PASS Windows preview Down returns to its opener from both actions without switching windows.");
                        windows.Minimize(extra);
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        groupButton.Focus();
                        host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                        host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                        host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                        Dispatcher.UIThread.RunJobs();
                        ExpectPreview(first);
                        if (!second.IsActive || first.IsOnScreen || extra.IsOnScreen)
                            throw new Exception("An entirely minimized group must remain minimized during preview.");
                        Move(Key.Space, PhysicalKey.Space);
                        if (!first.IsActive || !first.IsOnScreen || extra.IsOnScreen || vm.OpenTaskbarGroup != null)
                            throw new Exception("A fresh Space press must restore only the focused preview.");
                        windows.Restore(extra);
                        windows.Focus(extra);
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        groupButton.Focus();
                        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Dispatcher.UIThread.RunJobs();
                        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Dispatcher.UIThread.RunJobs();
                        if (menu.IsOpen || vm.OpenTaskbarGroup != groupButton.CommandParameter)
                            throw new Exception("Windows previews must take priority when enabled.");
                        void ExpectPreview(ManagedWindow target)
                        {
                            if (host.FocusManager?.GetFocusedElement() is not Button focused ||
                                !ReferenceEquals(focused.CommandParameter, target) ||
                                !ReferenceEquals(focused.Command, vm.ActivateTaskbarWindowCommand))
                                throw new Exception($"Preview did not focus {target.Title}.");
                        }
                        ExpectPreview(extra);
                        var focusedCard = ((Button)host.FocusManager!.GetFocusedElement()!).GetVisualAncestors()
                            .OfType<ItemsControl>().First().ContainerFromItem(extra)!;
                        var previewScroll = focusedCard.GetVisualAncestors().OfType<ScrollViewer>().First();
                        void ResizePreview(double width)
                        {
                            host.Width = width;
                            Dispatcher.UIThread.RunJobs();
                            host.UpdateLayout();
                            Dispatcher.UIThread.RunJobs();
                            host.UpdateLayout();
                        }
                        ResizePreview(340);
                        ExpectPreview(extra);
                        Move(Key.PageUp, PhysicalKey.PageUp);
                        ExpectPreview(first);
                        Move(Key.PageDown, PhysicalKey.PageDown);
                        ExpectPreview(extra);
                        var left = focusedCard.TranslatePoint(default, previewScroll)!.Value.X;
                        if (previewScroll.Extent.Width <= previewScroll.Viewport.Width || left < -1 ||
                            left + focusedCard.Bounds.Width > previewScroll.Viewport.Width + 1)
                            throw new Exception($"Focused window preview clipped after resize: {left} / {previewScroll.Viewport.Width}.");
                        previewScroll.Offset = default;
                        Dispatcher.UIThread.RunJobs();
                        host.UpdateLayout();
                        if (previewScroll.Offset.X != 0)
                            throw new Exception("Manual preview scrolling must not snap back to the focused card.");
                        ResizePreview(1000);
                        ExpectPreview(extra);
                        for (var step = 0; step < 4; step++)
                        {
                            Move(Key.Tab, PhysicalKey.Tab);
                            if (host.FocusManager?.GetFocusedElement() is not Button { CommandParameter: ManagedWindow })
                                throw new Exception("Tab escaped the window previews.");
                        }
                        ExpectPreview(extra);
                        Move(Key.Left, PhysicalKey.ArrowLeft);
                        ExpectPreview(first);
                        Move(Key.End, PhysicalKey.End);
                        ExpectPreview(extra);
                        Move(Key.Escape, PhysicalKey.Escape);
                        if (!groupButton.IsFocused || vm.OpenTaskbarGroup is not null)
                            throw new Exception("Esc did not return to the taskbar group.");
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        ExpectPreview(extra);
                        Move(Key.Home, PhysicalKey.Home);
                        ExpectPreview(first);
                        Move(Key.Enter, PhysicalKey.Enter);
                        if (!first.IsActive || vm.OpenTaskbarGroup is not null)
                            throw new Exception("Enter did not activate the selected preview.");
                        groupButton.Focus();
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        ExpectPreview(first);
                        Move(Key.Right, PhysicalKey.ArrowRight);
                        ExpectPreview(extra);
                        Move(Key.Enter, PhysicalKey.Enter);
                        if (!extra.IsActive || vm.OpenTaskbarGroup is not null)
                            throw new Exception("Keyboard switching did not return to the second document.");
                        groupButton.Focus();
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        ExpectPreview(extra);
                        Move(Key.Tab, PhysicalKey.Tab);
                        if (host.FocusManager?.GetFocusedElement() is not Button close ||
                            close.Command != vm.CloseTaskbarWindowCommand || close.CommandParameter != extra)
                            throw new Exception("Tab must reach the selected preview's close button.");
                        if (!Equals(ToolTip.GetTip(close), Avalonia.Automation.AutomationProperties.GetName(close)) ||
                            Avalonia.Automation.AutomationProperties.GetName(close)?.Contains(extra.Title) != true)
                            throw new Exception("Accessible close action must identify the target document.");
                        if (close.Content is not Avalonia.Controls.Shapes.Path { IsHitTestVisible: false, Data: not null } glyph
                            || glyph.Bounds.Width <= 0 || glyph.Bounds.Height <= 0
                            || !Equals(glyph.Stroke, close.Foreground) || close.Bounds.Width != 30 || close.Bounds.Height != 30)
                            throw new Exception("The preview close target must retain its caption mark and hit area.");
                        ResizePreview(340);
                        var closeScroll = close.GetVisualAncestors().OfType<ScrollViewer>().First();
                        var closeLeft = close.TranslatePoint(default, closeScroll)!.Value.X;
                        if (!close.IsFocused || closeLeft < -1 || closeLeft + close.Bounds.Width > closeScroll.Viewport.Width + 1)
                            throw new Exception("The focused close button must remain visible in a narrow preview strip.");
                        ResizePreview(1000);
                        var decision = new TaskCompletionSource<bool>();
                        if (round == 1) extra.CanCloseAsync = () => decision.Task;
                        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Dispatcher.UIThread.RunJobs();
                        if (round == 1)
                        {
                            if (!close.IsFocused || !windows.Windows.Contains(extra))
                                throw new Exception("Pending close must preserve the focused preview.");
                            decision.SetResult(true);
                            Dispatcher.UIThread.RunJobs();
                        }
                        if (windows.Windows.Contains(extra) || !windows.Windows.Contains(first))
                            throw new Exception("Close must remove only the chosen preview.");
                        ExpectPreview(first);
                        host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Dispatcher.UIThread.RunJobs();
                        if (vm.OpenTaskbarGroup is null)
                            throw new Exception("Holding Enter to close a preview must not activate the surviving card.");
                        ExpectPreview(first);
                        Move(Key.Escape, PhysicalKey.Escape);
                        if (!groupButton.IsFocused) throw new Exception("Esc must restore the surviving group.");
                        var prompt = new TextBox();
                        first.CanCloseAsync = () => windows.ShowDialogAsync<bool>(first, "Save changes?", _ => prompt);
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        ExpectPreview(first);
                        Move(Key.Tab, PhysicalKey.Tab);
                        Move(Key.Enter, PhysicalKey.Enter);
                        var confirmation = windows.Windows.Single(w => w.IsModalDialog);
                        if (!prompt.IsFocused || vm.OpenTaskbarGroup is not null)
                            throw new Exception("A close confirmation must take focus from the preview.");
                        windows.Close(confirmation);
                        SpinWait.SpinUntil(() =>
                        {
                            Dispatcher.UIThread.RunJobs();
                            return !windows.Windows.Contains(confirmation);
                        }, 2000);
                        first.CanCloseAsync = null;
                        if (windows.Windows.Contains(confirmation) || !windows.Windows.Contains(first) ||
                            vm.OpenTaskbarGroup is not null)
                            throw new Exception("Cancelling a guarded close must preserve the window without reopening previews.");
                        Console.WriteLine("PASS Windows taskbar preview keyboard navigation, delayed close and confirmation");
                    }
                    else windows.ForceClose(extra);
                    Dispatcher.UIThread.RunJobs();
                    if (mark.IsVisible)
                        throw new InvalidOperationException("Single windows must drop the group indicator.");
                    var group = (TaskbarGroupViewModel)groupButton.CommandParameter!;
                    var attention = groupButton.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NeedsAttention");
                    _ = windows.ShowDialogAsync<bool>(first, "Confirm", _ => new Button());
                    var dialog = windows.Windows.Single(w => w.IsModalDialog);
                    if (!group.IsActive || group.WindowCount != 1 || attention.IsVisible)
                        throw new InvalidOperationException("The active dialog must keep its owner active without adding a task.");
                    windows.Focus(second);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    if (!attention.IsEffectivelyVisible || attention.Background == null || group.IsActive)
                        throw new InvalidOperationException("A background dialog must request attention.");
                    windows.Focus(first);
                    if (!dialog.IsActive || attention.IsVisible || !group.IsActive)
                        throw new InvalidOperationException("Returning to the dialog must clear attention.");
                    windows.Focus(second);
                    windows.ForceClose(dialog);
                    Dispatcher.UIThread.RunJobs();
                    if (attention.IsVisible || group.IsActive)
                        throw new InvalidOperationException("Closing the background dialog must clear attention.");
                    var waiting = windows.Create(new WindowCreateOptions(first.Info.OwnerAppId, "Waiting document", new Border()));
                    _ = windows.ShowDialogAsync<bool>(waiting, "Confirm changes", _ => new Button());
                    var pending = windows.Windows.Single(w => w.IsModalDialog);
                    windows.Focus(first);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var activeMark = groupButton.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "IsActive");
                    if (!group.IsActive || !group.NeedsAttention || !activeMark.IsEffectivelyVisible || !attention.IsEffectivelyVisible ||
                        attention.TranslatePoint(default, activeMark) is not { } offset ||
                        (offset.X < activeMark.Bounds.Width && offset.Y < activeMark.Bounds.Height))
                        throw new Exception("An active document and a sibling's pending dialog need separate visible marks.");
                    windows.Focus(waiting);
                    _ = windows.ShowDialogAsync<bool>(pending, "Nested prompt", _ => new Button());
                    var nestedPrompt = windows.ActiveWindow!;
                    if (nestedPrompt.DialogRootId != waiting.Info.Id || group.NeedsAttention || !group.IsActive)
                        throw new Exception("The active dialog chain must not request attention for its own parent.");
                    _ = windows.ShowDialogAsync<bool>(first, "Other prompt", _ => new Button());
                    var otherPrompt = windows.ActiveWindow!;
                    windows.Focus(waiting);
                    if (!group.NeedsAttention || group.PreferredWindow != waiting || windows.ActiveWindow != nestedPrompt ||
                        group.GetTaskbarWindows().Single(row => row.IsActive).Id != waiting.Info.Id)
                        throw new Exception("A second document's prompt stays visible while the active dialog chain keeps priority.");
                    windows.ForceClose(otherPrompt);
                    windows.ForceClose(nestedPrompt);
                    Dispatcher.UIThread.RunJobs();
                    Console.WriteLine($"PASS {next.Descriptor.Id} active and waiting marks distinguish separate dialog chains.");
                    windows.Focus(second);
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    if (group.Windows.First() == waiting || group.PreferredWindow != waiting)
                        throw new Exception("The pending document must outrank a visible background sibling.");
                    groupButton.Focus();
                    if (next is WindowsLikeDesktopShell)
                    {
                        Move(Key.Up, PhysicalKey.ArrowUp);
                        if (host.FocusManager!.GetFocusedElement() is not Button selectedPreview ||
                            !ReferenceEquals(selectedPreview.CommandParameter, waiting) ||
                            !ReferenceEquals(selectedPreview.Command, vm.ActivateTaskbarWindowCommand))
                            throw new Exception("The preview strip must focus the waiting document's activation button.");
                    }
                    else
                    {
                        Move(Key.Enter, PhysicalKey.Enter);
                        if (!menu.Items.OfType<MenuItem>().Any(row => row.IsFocused && Equals(row.Tag, waiting.Info.Id)))
                            throw new Exception("The dock window list must focus the waiting document.");
                    }
                    if (windows.ActiveWindow != second) throw new Exception("Opening the group activated its dialog prematurely.");
                    Move(Key.Enter, PhysicalKey.Enter);
                    if (windows.ActiveWindow != pending) throw new Exception("Confirming the waiting document did not resume its dialog.");
                    windows.Focus(second);
                    windows.ForceClose(pending);
                    windows.ForceClose(waiting);
                    Dispatcher.UIThread.RunJobs();
                    Console.WriteLine($"PASS {next.Descriptor.Id} background group prioritizes the pending document without activation.");
                    Console.WriteLine($"PASS {next.Descriptor.Id} background dialog attention");
                    Console.WriteLine($"PASS {next.Descriptor.Id} grouped window selection");
                }
                finally { settings.ShowTaskbarWindowPreviews = previews; }
                // Right-click ownership is the same in every built-in shell: the title bar answers with
                // the host window menu, the application body answers with nothing of its own, and only
                // the empty wallpaper answers with the desktop menu.
                var shellId = next.Descriptor.Id;
                var desktopMenu = registry.Surfaces!.InputBackdrop.ContextMenu
                    ?? throw new Exception($"{shellId}: the shell has no desktop context menu.");
                var desktopMenuOpened = 0;
                desktopMenu.Opening += (_, _) => desktopMenuOpened++;
                var activeView = (windows.ActiveWindow ?? first).View;
                var titleBar = activeView.GetVisualDescendants().OfType<Border>()
                    .Single(control => control.Name == "PART_TitleBar");
                var windowMenu = titleBar.ContextMenu
                    ?? throw new Exception($"{shellId}: the title bar has no window menu.");
                var windowMenuOpened = 0;
                windowMenu.Opening += (_, _) => windowMenuOpened++;
                var titlePoint = activeView.TranslatePoint(new Point(160, 15), host)!.Value;
                host.MouseDown(titlePoint, MouseButton.Right); host.MouseUp(titlePoint, MouseButton.Right);
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                if (!windowMenu.IsOpen || desktopMenuOpened != 0)
                    throw new Exception($"{shellId}: a title-bar right click did not answer with the window menu alone.");
                windowMenu.Close();
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var bodyPoint = activeView.TranslatePoint(new Point(160, 120), host)!.Value;
                host.MouseDown(bodyPoint, MouseButton.Right); host.MouseUp(bodyPoint, MouseButton.Right);
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                if (desktopMenuOpened != 0 || windowMenu.IsOpen || windowMenuOpened != 1)
                    throw new Exception($"{shellId}: a right click inside an application window opened a menu it does not own.");
                var wallpaper = registry.Surfaces!.InputBackdrop.TranslatePoint(new Point(4, 4), host)!.Value;
                host.MouseDown(wallpaper, MouseButton.Right); host.MouseUp(wallpaper, MouseButton.Right);
                host.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                if (desktopMenuOpened != 1)
                    throw new Exception($"{shellId}: a right click on the wallpaper did not open the desktop menu.");
                desktopMenu.Close();
                Console.WriteLine($"PASS: {shellId}: title bar answers with the window menu, the application body with nothing, the wallpaper with the desktop menu.");
                Console.WriteLine($"PASS: {next.Descriptor.Id}: switch round {round + 1} preserves image/glyph application windows and renders running-app buttons.");
            }
            // Opening another application while Ubuntu is already attached exercises live template creation.
            var added = windows.Create(new WindowCreateOptions(new AppId("shell.switch.added"), "Added application",
                new Border(), IconPath: "avares://RelaxKonOS.Client/Assets/AppIcons/terminal.png"));
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            windows.Close(added);
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Console.WriteLine("PASS: Ubuntu Dock adds and removes running image applications while attached.");
        }
        finally
        {
            foreach (var window in windows.Windows.ToArray()) windows.ForceClose(window);
            windows.Detach();
            host.Content = null;
            if (previous is not null) await previous.DisposeAsync();
            host.Close();
        }
    }
}
