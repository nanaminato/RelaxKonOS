using System.Reflection;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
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
            using var frame = new RenderTargetBitmap(new PixelSize(800, 520));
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
