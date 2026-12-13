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
        LocalizationService localization, DesktopShellViewModel workspace)
    {
        var drive = new VirtualSystemDrive(Path.Combine(AppContext.BaseDirectory, "preview-qa", "startup", Guid.NewGuid().ToString("N")));
        var packages = new DeveloperPackageManager(applications, null!, windows,
            new RoappCatalogChecks.Permissions(), new RoappCatalogChecks.Diagnostics(), drive);
        using var stream = File.OpenRead(path);
        var installed = Wait(packages.InstallAsync(stream, launch: false));
        var catalog = new ShellCatalog(packages, localization);
        const string requested = "com.example.windows11-desktop";
        if (!catalog.TryGet(requested, out var descriptor) || !descriptor.IsAvailable)
            throw new InvalidOperationException("The installed Windows 11 package was not discovered.");
        var settings = new ShellSettings(null!);
        settings.SelectShell(descriptor);
        var selection = settings.ShellSelection;
        var store = new ShellPreferenceStore(drive);
        Wait(store.SaveAsync(requested, descriptor.PackageId, descriptor.Version));
        using var overview = new WindowOverviewController(windows);
        using var coordinator = new SystemUiCoordinator(windows, overview);
        var runtime = new ShellRuntime(catalog, windows, settings, store, null!, coordinator);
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
            if (!Wait(runtime.SelectDesktopStyleAsync(requested)) || runtime.FailedShellId is not null || runtime.ActiveShellId != requested ||
                host.Content is not Control view || AssemblyLoadContext.GetLoadContext(view.GetType().Assembly)?.IsCollectible != true ||
                !string.Equals(view.GetType().Assembly.Location, entry, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The installed package did not replace the fallback.");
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
            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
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
            Press(Key.Escape, PhysicalKey.Escape);
            if (!view.FindControl<Button>("SearchButton")!.IsFocused)
                throw new InvalidOperationException("Compact Start failed to return focus to Search.");
            Console.WriteLine("PASS: the installed taskbar opens host task view and switches to the requested window.");
            Console.WriteLine("PASS: Retry loaded the installed Windows 11 view in its package context.");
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
