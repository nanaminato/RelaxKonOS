using System.Reflection;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using RelaxKonOS.Core.Applications;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Avalonia.Threading;
using RelaxKonOS.App.Settings.Views;
using RelaxKonOS.Client.Apps.Settings;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Runtime;
using RelaxKonOS.Shell;
using RelaxKonOS.WindowManager;

internal static class ShellPackageStartupChecks
{
    public static void Run(string path, WindowManager windows, ApplicationManager applications,
        LocalizationService localization, DesktopShellViewModel workspace, ShellSettings workspaceSettings)
    {
        var drive = new VirtualSystemDrive(Path.Combine(AppContext.BaseDirectory, "preview-qa", "startup", Guid.NewGuid().ToString("N")));
        var packages = new DeveloperPackageManager(applications, null!, windows,
            new RoappCatalogChecks.Permissions(), new RoappCatalogChecks.Diagnostics(), drive);
        using var stream = File.OpenRead(path);
        var installed = Wait(packages.InstallAsync(stream, launch: false));
        var catalog = new ShellCatalog(packages, localization);
        const string requested = "com.example.windows11-desktop";
        var manifestPath = Path.Combine(installed.InstallationPath, "manifest.json");
        var original = File.ReadAllBytes(manifestPath);
        try
        {
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();
            var assembly = Path.Combine(installed.InstallationPath, manifest["entryAssembly"]!.GetValue<string>());
            foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
            {
                var resource = Path.Combine(Path.GetDirectoryName(assembly)!, "Localization", culture + ".json");
                var bundle = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(resource))!.AsObject();
                if (bundle["culture"]?.GetValue<string>() != culture)
                    throw new InvalidOperationException($"Wrong installed language bundle for {culture}.");
                var labels = bundle["strings"]!.AsObject();
                var active = labels["taskbar.active_window"]?.GetValue<string>();
                var minimized = labels["taskbar.minimized"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(active) || string.IsNullOrWhiteSpace(minimized) || active == minimized)
                    throw new InvalidOperationException($"Missing or ambiguous taskbar window states for {culture}.");
                Console.WriteLine($"PASS: Installed {culture} taskbar states: {active}, {minimized}.");
            }
            foreach (var incompatible in new[] { "1.3", "1.5", "1.7", "1.8", "1.9", "99.0" })
            {
                manifest["shellApiVersion"] = incompatible;
                File.WriteAllText(manifestPath, manifest.ToJsonString());
                catalog.Discover();
                if (!catalog.TryGet(requested, out var unavailable) || unavailable.IsAvailable ||
                    catalog.TryCreate(requested, out _, out var error) || error != unavailable.UnavailableReason ||
                    error?.Contains(ShellApi.Version, StringComparison.Ordinal) != true)
                    throw new InvalidOperationException($"Incompatible Shell API {incompatible} must identify the required host API.");
                Console.WriteLine($"PASS: Shell API {incompatible} rejected before activation with guidance for {ShellApi.Version}.");
            }
        }
        finally
        {
            File.WriteAllBytes(manifestPath, original);
            catalog.Discover();
        }
        if (!catalog.TryGet(requested, out var descriptor) || !descriptor.IsAvailable)
            throw new InvalidOperationException("The installed Windows 11 package was not discovered.");
        var settings = new ShellSettings(null!);
        settings.SelectShell(descriptor);
        var selection = settings.ShellSelection;
        var store = new ShellPreferenceStore(drive);
        Wait(store.SaveAsync(requested, descriptor.PackageId, descriptor.Version));
        using var overview = new WindowOverviewController(windows);
        using var coordinator = new SystemUiCoordinator(windows, overview);
        var overlays = new DesktopShellOverlayService();
        overlays.ConfigureDisplay(workspace, applications);
        var runtime = new ShellRuntime(catalog, windows, settings, store, overlays, coordinator);
        var host = new ContentControl();
        var window = new Window { Width = 800, Height = 520, Content = host };
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(ShellRuntime).GetField("_host", fields)!.SetValue(runtime, host);
        var state = (ShellStateStore)typeof(ShellRuntime).GetField("_state", fields)!.GetValue(runtime)!;
        using var adapter = new DesktopShellStateAdapter(workspace, state, catalog);
        state.Publish(workspace, adapter.Current);
        var failures = 0;
        runtime.ShellActivationFailed += (_, _) => failures++;
        var entry = Path.Combine(installed.InstallationPath, "lib", "net10.0", "RelaxKonOS.Example.Windows11DesktopShell.dll");
        void Capture(string stage)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            if (!host.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && button.Bounds.Width > 0 && button.Bounds.Height > 0))
                throw new InvalidOperationException("No desktop controls were laid out.");
            // The offline clock timer resets to placeholders. Publish the sample after pumping it.
            if (stage.StartsWith("installed", StringComparison.Ordinal))
            {
                workspace.Clock = "09:41";
                workspace.DateText = "2026/12/13";
                window.UpdateLayout();
                var shell = (Control)host.Content!;
                if (shell.FindControl<TextBlock>("TrayTime")!.Text != "09:41" ||
                    shell.FindControl<TextBlock>("TrayDate")!.Text != "2026/12/13")
                    throw new InvalidOperationException("The installed taskbar missed a clock update.");
            }
            using var frame = new RenderTargetBitmap(new PixelSize((int)host.Bounds.Width, (int)host.Bounds.Height));
            frame.Render(host);
            frame.Save(Path.Combine(AppContext.BaseDirectory, "preview-qa", "startup", stage + ".png"),
                new PngBitmapEncoderOptions());
        }
        window.Show();
        try
        {
            using (File.Open(entry, FileMode.Open, FileAccess.Read, FileShare.None))
                Wait(runtime.ActivateInitialShellAsync(host, requested, default));
            window.UpdateLayout();
            if (failures != 1 || runtime.FailedShellId != requested || runtime.ActiveShellId != ShellApi.DefaultShellId ||
                host.Content is not Control { Bounds.Width: > 0 } || settings.ShellSelection != selection ||
                Wait(store.LoadAsync()).ShellId != requested)
                throw new InvalidOperationException($"Fallback failed: failures={failures}, active={runtime.ActiveShellId}, content={host.Content}");
            Capture("fallback");
            Console.WriteLine("PASS: An unreadable desktop package falls back without overwriting the saved choice.");
            var fallback = host.Content;
            if (!Wait(runtime.SelectDesktopStyleAsync(ShellApi.DefaultShellId)) ||
                !ReferenceEquals(fallback, host.Content) || runtime.FailedShellId is not null ||
                settings.SelectedShellId != ShellApi.DefaultShellId || Wait(store.LoadAsync()).ShellId != ShellApi.DefaultShellId)
                throw new InvalidOperationException("Explicitly keeping the fallback did not commit its identity.");
            Console.WriteLine("PASS: Explicitly keeping the fallback saves its identity without reloading.");
            using var source = new DesktopPersonalizationSource(settings, catalog, new SystemStyleRegistry(),
                runtime.SelectDesktopStyleAsync);
            var saves = 0;
            using var editor = new SettingsPackagePresentation().CreatePersonalization(source, localization, localization.Get, () => saves++);
            var page = new PersonalizationLayoutView { DataContext = editor };
            var initialSettings = windows.Create(new WindowCreateOptions(new AppId("relaxkonos.settings"), "Layout", page,
                new RelaxKonOS.Core.Primitives.Rect(90, 60, 460, 360)));
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var layoutPicker = page.GetVisualDescendants().OfType<ComboBox>().Single();
            // Inject the failure before the first successful load. The runtime may reuse a mapped assembly later.
            using (File.Open(entry, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                layoutPicker.SelectedItem = layoutPicker.Items.OfType<RelaxKonOS.Settings.Contracts.PersonalizationOption>()
                    .Single(option => option.Id == requested);
                WaitForSwitch();
                Dispatcher.UIThread.RunJobs();
                if (runtime.FailedShellId != requested || runtime.ActiveShellId != ShellApi.DefaultShellId ||
                    !ReferenceEquals(host.Content, fallback) || !Equals(layoutPicker.SelectedValue, ShellApi.DefaultShellId) ||
                    Wait(store.LoadAsync()).ShellId != ShellApi.DefaultShellId || saves != 0 ||
                    editor.LayoutError is null || !editor.CanRetryLayout)
                    throw new InvalidOperationException("Failed Windows 11 activation changed the running desktop.");
                Capture("roundtrip-retry");
                var displayed = layoutPicker.GetVisualDescendants().OfType<TextBlock>()
                    .Where(label => label.IsEffectivelyVisible).Select(label => label.Text).ToArray();
                if (!displayed.Contains(editor.ShellChoices.Single(option => option.Id == ShellApi.DefaultShellId).SelectionDisplayName))
                    throw new InvalidOperationException($"Stale layout caption: {string.Join(", ", displayed)}, item={layoutPicker.SelectedItem}, value={layoutPicker.SelectedValue}.");
            }
            var retry = page.FindControl<Button>("RetryLayout")!;
            if (!retry.Focus()) throw new InvalidOperationException("Cannot reach the installed layout retry.");
            Press(Key.Enter, PhysicalKey.Enter);
            WaitForSwitch();
            if (saves != 1 || editor.LayoutError != null || runtime.FailedShellId is not null || runtime.ActiveShellId != requested ||
                host.Content is not Control view || AssemblyLoadContext.GetLoadContext(view.GetType().Assembly)?.IsCollectible != true ||
                !string.Equals(view.GetType().Assembly.Location, entry, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The installed package did not replace the fallback.");
            Pump();
            if (!layoutPicker.IsFocused)
                throw new InvalidOperationException($"Retry did not restore the picker. Focus: {window.FocusManager?.GetFocusedElement()}");
            windows.Close(initialSettings);
            Console.WriteLine("PASS: failed activation kept the fallback and Enter retried the installed desktop once.");
            Capture("installed");

            void Pump()
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
            void Click(string name)
            {
                var button = view.FindControl<Button>(name)!;
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump();
            }
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump();
            }

            Click("StartButton");
            var search = view.FindControl<TextBox>("LauncherSearch")!;
            if (!search.IsFocused) throw new InvalidOperationException("Installed Start did not focus search.");
            if (view.FindControl<Border>("StartFooter")!.IsEffectivelyVisible)
                throw new InvalidOperationException("The account footer should collapse when disconnected.");
            Capture("installed-start");
            window.KeyTextInput("proxy-server");
            Pump();
            Capture("installed-results");
            Press(Key.Down, PhysicalKey.ArrowDown);
            if (!view.FindControl<ItemsControl>("AppTiles")!.IsKeyboardFocusWithin)
                throw new InvalidOperationException("Installed Start did not reach the matching application.");
            Press(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            if (!search.IsFocused || search.SelectedText != "proxy-server")
                throw new InvalidOperationException("Installed Start did not select the query from a result.");
            workspaceSettings.OnlyReadyApplications = true;
            Pump();
            var filter = view.FindControl<Button>("ConfigureLauncherFilter")!;
            Press(Key.Up, PhysicalKey.ArrowUp);
            var reason = Avalonia.Automation.AutomationProperties.GetHelpText(filter);
            if (!filter.IsFocused || string.IsNullOrWhiteSpace(reason) ||
                !view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == reason))
                throw new InvalidOperationException("Installed filter action did not expose the visible reason.");
            void CheckFilterAlignment()
            {
                var field = search.TranslatePoint(default, window)!.Value;
                var action = filter.TranslatePoint(default, window)!.Value;
                if (Math.Abs(field.X - action.X) > 1 || action.Y + filter.Bounds.Height > window.Bounds.Height)
                    throw new InvalidOperationException($"Misaligned filter action at {action} under search at {field}.");
            }
            CheckFilterAlignment();
            Capture("installed-filter");
            Press(Key.Down, PhysicalKey.ArrowDown);
            if (!search.IsFocused || search.Text != "proxy-server")
                throw new InvalidOperationException("Installed filter navigation lost the query.");
            workspaceSettings.OnlyReadyApplications = false;
            Pump();
            Press(Key.Down, PhysicalKey.ArrowDown);
            if (!view.FindControl<ItemsControl>("AppTiles")!.IsKeyboardFocusWithin)
                throw new InvalidOperationException("Installed results did not return after removing the filter.");
            Console.WriteLine("PASS: installed launcher selects the query, explains hidden results and restores matches.");
            Press(Key.Escape, PhysicalKey.Escape);
            if (!view.FindControl<Button>("StartButton")!.IsFocused || view.FindControl<Grid>("StartLayer")!.IsVisible)
                throw new InvalidOperationException("Installed Start did not restore its opener.");
            Click("QuickSettingsButton");
            if (!view.FindControl<Border>("QuickPanel")!.IsKeyboardFocusWithin)
                throw new InvalidOperationException("Installed quick settings did not take focus.");
            Capture("installed-quick");
            Press(Key.Escape, PhysicalKey.Escape);
            if (!view.FindControl<Button>("QuickSettingsButton")!.IsFocused)
                throw new InvalidOperationException("Installed quick settings lost its opener.");
            Console.WriteLine("PASS: installed Start search and quick settings restore taskbar focus.");

            var bounds = new RelaxKonOS.Core.Primitives.Rect(0, 0, 320, 220);
            var first = windows.Create(new WindowCreateOptions(new AppId("test.no-component"), "First", new Border(), bounds));
            var second = windows.Create(new WindowCreateOptions(new AppId("relaxkonos.settings"), "Second", new Border(), bounds));
            Pump();
            Click("TaskViewButton");
            if (!coordinator.IsOverviewVisible || coordinator.Cards.Count != 2 || windows.ActiveWindow != second)
                throw new InvalidOperationException("Installed task view did not open on the current window.");
            if (overview.SelectedWindowId != first.Info.Id)
                throw new InvalidOperationException("Task view must preselect the previous window.");
            coordinator.HandleKey(Key.Enter, KeyModifiers.None);
            Pump();
            if (coordinator.IsOverviewVisible || windows.ActiveWindow != first)
                throw new InvalidOperationException("Installed task view failed to switch windows.");
            windows.Close(first);
            var twin = windows.Create(new WindowCreateOptions(second.Info.OwnerAppId, second.Title, new Border(), bounds));
            Pump();

            TaskbarWindowMenu OpenGroup()
            {
                var button = view.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.DataContext is ShellTaskbarEntry entry && entry.Id == second.Info.OwnerAppId);
                button.Focus();
                Press(Key.Apps, PhysicalKey.ContextMenu);
                return button.ContextMenu is TaskbarWindowMenu { IsOpen: true } menu ? menu :
                    throw new InvalidOperationException("Installed taskbar could not open the grouped window menu.");
            }

            var switchRows = OpenGroup().Items.OfType<MenuItem>().Where(row => row.Tag != null &&
                (Equals(row.Tag, second.Info.Id) || Equals(row.Tag, twin.Info.Id))).ToArray();
            if (switchRows.Length != 2 || !Equals(switchRows[0].Tag, second.Info.Id) ||
                Avalonia.Automation.AutomationProperties.GetName(switchRows[0]) != "Second #1" ||
                Avalonia.Automation.AutomationProperties.GetName(switchRows[1]) != "Second #2")
                throw new InvalidOperationException("Installed taskbar lost the numbers for identical titles.");
            switchRows[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            if (windows.ActiveWindow != second)
                throw new InvalidOperationException("The first numbered action activated the wrong window.");
            var closeTwin = OpenGroup().Items.OfType<MenuItem>().SelectMany(row => row.Items.OfType<MenuItem>())
                .Single(row => Equals(row.Tag, twin.Info.Id));
            if (Avalonia.Automation.AutomationProperties.GetName(closeTwin)?.EndsWith("Second #2") != true)
                throw new InvalidOperationException("Activation changed the duplicate number in the close menu.");
            closeTwin.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            if (windows.Windows.Contains(twin) || windows.ActiveWindow != second)
                throw new InvalidOperationException("Closing the second numbered window must preserve the first.");
            Console.WriteLine("PASS: installed Windows 11 switched and closed identical titles by stable window ID.");
            windows.Close(second);
            window.Width = 320;
            window.Height = 360;
            Pump();
            Click("SearchButton");
            if (!search.IsFocused) throw new InvalidOperationException("Compact taskbar search is unreachable.");
            window.KeyTextInput("proxy-server");
            Pump();
            Press(Key.Down, PhysicalKey.ArrowDown);
            var focused = view.FindControl<ItemsControl>("AppTiles")!.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsFocused);
            Capture("installed-compact");
            var results = view.FindControl<ScrollViewer>("AppResults")!;
            var origin = focused.TranslatePoint(default, results)!.Value;
            if (origin.X < 0 || origin.Y < 0 || origin.X + focused.Bounds.Width > results.Viewport.Width + 1 ||
                origin.Y + focused.Bounds.Height > results.Viewport.Height + 1)
                throw new InvalidOperationException($"Compact Start clipped the selected application: {origin} {focused.Bounds.Size} in {results.Viewport}.");
            workspaceSettings.OnlyReadyApplications = true;
            Pump();
            Press(Key.Down, PhysicalKey.ArrowDown);
            if (!filter.IsFocused) throw new InvalidOperationException("Compact filter action is unreachable.");
            CheckFilterAlignment();
            Capture("installed-filter-compact");
            if (!Equals(filter.Content, RelaxKonOS.Client.Localization.LocalizedText.Get("shell.launcher.adjust_filter")))
                throw new InvalidOperationException("Installed filter action does not identify its destination.");
            Press(Key.Enter, PhysicalKey.Enter);
            Pump();
            var display = window.GetVisualDescendants().OfType<DesktopDisplayDialogs>().Single();
            var ready = display.FindControl<CheckBox>("ReadyAppsToggle")!;
            if (!ready.IsFocused || ready.IsChecked != true || view.FindControl<Grid>("StartLayer")!.IsVisible)
                throw new InvalidOperationException("Installed Start did not focus the active readiness filter.");
            Capture("installed-filter-settings");
            Press(Key.Escape, PhysicalKey.Escape);
            Pump();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (display.IsAttachedToVisualTree() && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(1); }
            if (!workspaceSettings.OnlyReadyApplications || display.IsAttachedToVisualTree())
                throw new InvalidOperationException("Cancelling the filter changed the desktop or left the dialog open.");
            workspaceSettings.OnlyReadyApplications = false;
            Pump();
            if (!view.FindControl<Button>("SearchButton")!.IsFocused)
                throw new InvalidOperationException("Compact Start failed to return focus to Search.");
            Console.WriteLine("PASS: installed filtered search focuses the readiness toggle and Escape restores Search.");
            Console.WriteLine("PASS: the installed taskbar opens host task view and switches to the requested window.");
            Console.WriteLine("PASS: Retry loaded the installed Windows 11 view in its package context.");

            window.Width = 960;
            window.Height = 640;
            Pump();
            foreach (var (opener, action) in new[] { ("StartButton", "StartDisplaySettings"), ("QuickSettingsButton", "QuickDisplaySettings") })
            {
                Click(opener);
                var button = view.FindControl<Button>(action)!;
                if (!button.IsEffectivelyVisible || !button.Focus())
                    throw new InvalidOperationException($"Installed {action} cannot take focus.");
                Press(Key.Enter, PhysicalKey.Enter);
                var regular = window.GetVisualDescendants().OfType<DesktopDisplayDialogs>().Single();
                if (regular.FindControl<CheckBox>("ReadyAppsToggle")!.IsFocused)
                    throw new InvalidOperationException($"Regular {action} jumped to the readiness filter.");
                Press(Key.Escape, PhysicalKey.Escape);
                deadline = DateTime.UtcNow.AddSeconds(3);
                while (regular.IsAttachedToVisualTree() && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(1); }
                if (regular.IsAttachedToVisualTree() || !view.FindControl<Button>(opener)!.IsFocused)
                    throw new InvalidOperationException($"Closing {action} did not restore {opener}.");
                Console.WriteLine($"PASS: installed {action} restores {opener}.");
            }
            var draft = new TextBox { Text = "Unsaved draft", ClearSelectionOnLostFocus = false };
            var document = windows.Create(new WindowCreateOptions(new AppId("test.no-component"), "Draft", draft, bounds));
            Pump();
            draft.Focus();
            draft.SelectionStart = 2;
            draft.SelectionEnd = 7;
            page = new PersonalizationLayoutView { DataContext = editor };
            var preferences = windows.Create(new WindowCreateOptions(new AppId("relaxkonos.settings"), "Layout", page,
                new RelaxKonOS.Core.Primitives.Rect(350, 20, 460, 360)));
            Pump();
            var picker = page.GetVisualDescendants().OfType<ComboBox>().Single();
            var originalStyle = settings.SystemStyleId;
            foreach (var target in new[] { BuiltInShells.Windows, BuiltInShells.Macos, BuiltInShells.Ubuntu, descriptor })
            {
                var previous = (Control)host.Content!;
                var expectedSaves = saves + 1;
                var choice = picker.Items.OfType<RelaxKonOS.Settings.Contracts.PersonalizationOption>()
                    .Single(option => option.Id == target.Id);
                if (!picker.Focus()) throw new InvalidOperationException("The layout picker is unreachable.");
                picker.SelectedItem = choice;
                WaitForSwitch();
                Pump();
                if (!picker.IsFocused)
                    throw new InvalidOperationException($"{target.Id} lost layout focus: {window.FocusManager?.GetFocusedElement()}");
                var saved = Wait(store.LoadAsync());
                if (runtime.ActiveShellId != target.Id || settings.SelectedShellId != target.Id ||
                    !Equals(picker.SelectedValue, target.Id) || saved.ShellId != target.Id ||
                    saved.PackageId != target.PackageId || saved.PackageVersion != (target.PackageId == null ? null : target.Version) ||
                    editor.LayoutError != null || saves != expectedSaves || settings.SystemStyleId != originalStyle)
                    throw new InvalidOperationException($"Layout mismatch for {target.Id}: {runtime.ActiveShellId}, {saved}, {editor.LayoutError}, saves={saves}.");
                if (ReferenceEquals(host.Content, previous) || TopLevel.GetTopLevel(previous) != null ||
                    windows.ActiveWindow != preferences || windows.Windows.Count != 2 ||
                    !host.IsVisualAncestorOf(page) || !host.IsVisualAncestorOf(draft) ||
                    draft.Text != "Unsaved draft" || draft.SelectedText != "saved")
                    throw new InvalidOperationException($"Switching to {target.Id} lost the workspace or selection.");
                Capture("roundtrip-" + target.Id);
                Console.WriteLine($"PASS: Settings switched to {target.Id} with two live windows and preserved the draft.");
            }
            windows.Close(preferences);
            windows.Close(document);
            Pump();
            view = (Control)host.Content!;
            if (AssemblyLoadContext.GetLoadContext(view.GetType().Assembly)?.IsCollectible != true ||
                !string.Equals(view.GetType().Assembly.Location, entry, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The round trip did not return to the installed package.");
            Click("QuickSettingsButton");
            workspace.Clock = "11:59 PM";
            workspace.DateText = "9/30";
            workspace.FullDateText = "Wednesday, September 30, 2026";
            workspace.HostZoneText = "UTC+05:45 · Asia/Kathmandu";
            window.UpdateLayout();
            var date = view.FindControl<TextBlock>("QuickDate")!;
            var clock = view.FindControl<TextBlock>("QuickClock")!;
            if (!clock.IsEffectivelyVisible || clock.Text != workspace.Clock ||
                !date.IsEffectivelyVisible || date.Text != workspace.FullDateText)
                throw new InvalidOperationException("The reactivated package lost live clock updates.");
            var zone = view.FindControl<TextBlock>("QuickHostZone")!;
            if (!Equals(ToolTip.GetTip(view.FindControl<TextBlock>("TrayDate")!),
                    workspace.FullDateText + Environment.NewLine + workspace.HostZoneText))
                throw new InvalidOperationException("The installed tray lost the full date or host zone.");
            if (!zone.IsEffectivelyVisible || zone.Text != workspace.HostZoneText)
                throw new InvalidOperationException("The installed shell lost the remote time zone.");
            window.Width = 320;
            window.Height = 210;
            Pump();
            var compactScroll = view.FindControl<ScrollViewer>("QuickScroll")!;
            var clockPoint = clock.TranslatePoint(default, compactScroll)!.Value;
            var datePoint = date.TranslatePoint(default, compactScroll)!.Value;
            if (!clock.IsEffectivelyVisible || clockPoint.Y < 0 ||
                clockPoint.Y + clock.Bounds.Height > compactScroll.Viewport.Height + 1 ||
                datePoint.X + date.Bounds.Width > clockPoint.X || date.TextLayout.TextLines.Any(line => line.HasCollapsed))
                throw new InvalidOperationException("The installed compact clock overlaps the long date or scrolls out of view.");
            Console.WriteLine("PASS: installed short quick settings show both the clock and the long date.");
            workspace.HostZoneText = "";
            window.UpdateLayout();
            if (zone.IsVisible || !string.IsNullOrEmpty(zone.Text))
                throw new InvalidOperationException("The installed shell retained a stale time zone.");
            Press(Key.Escape, PhysicalKey.Escape);
            if (!view.FindControl<Button>("QuickSettingsButton")!.IsFocused)
                throw new InvalidOperationException("The reactivated package lost tray focus.");

            void WaitForSwitch()
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while (editor.IsSwitchingShell && elapsed.Elapsed < TimeSpan.FromSeconds(30))
                {
                    Pump();
                    Thread.Sleep(5);
                }
                if (editor.IsSwitchingShell) throw new TimeoutException("Layout switch timed out.");
            }
        }
        finally
        {
            Wait(runtime.DetachHostAsync(host));
            if (typeof(ShellRuntime).GetField("_active", fields)!.GetValue(runtime) is IDesktopShell active)
                Wait(active.DisposeAsync().AsTask());
            window.Close();
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    private static void Wait(Task task)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (!task.IsCompleted && elapsed.Elapsed < TimeSpan.FromSeconds(30))
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        if (!task.IsCompleted) throw new TimeoutException("Desktop package startup timed out.");
        task.GetAwaiter().GetResult();
    }
}
