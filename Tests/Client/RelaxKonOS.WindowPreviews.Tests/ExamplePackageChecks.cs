using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;
using WindowManager = RelaxKonOS.WindowManager.WindowManager;

internal static class ExamplePackageChecks
{
    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new InvalidOperationException("The package preview must remain offline.");
    }

    // Windows keeps loaded DLLs locked until the preview host exits.
    public static void RunIsolated(string image, string monitor)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing test host.");
        var start = new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ExamplePackageChecks).Assembly.Location);
        var root = Directory.CreateTempSubdirectory("RelaxKonOS-example-");
        try
        {
            start.ArgumentList.Add("--example-packages-worker");
            start.ArgumentList.Add(root.FullName);
            start.ArgumentList.Add(Path.GetFullPath(image));
            start.ArgumentList.Add(Path.GetFullPath(monitor));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the preview host.");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Console.Write(output.GetAwaiter().GetResult());
            Console.Error.Write(errors.GetAwaiter().GetResult());
            if (process.ExitCode != 0) throw new InvalidOperationException($"Package check failed ({process.ExitCode}).");
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("PASS: removed the temporary package drive after host exit.");
    }

    public static void Run(ShellSettings settings, ISystemLanguage language, string root, string image, string monitor)
    {
        var task = CheckAsync(settings, language, root, image, monitor);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _ = task.ContinueWith(_ => timeout.Cancel(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.UIThread.MainLoop(timeout.Token);
        if (!task.IsCompleted) throw new TimeoutException("Example package launch timed out.");
        task.GetAwaiter().GetResult();
    }

    private static async Task CheckAsync(ShellSettings settings, ISystemLanguage language, string root, string image, string monitor)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var windows = new WindowManager();
        var apps = new ApplicationManager(windows, services);
        var permissions = new RoappCatalogChecks.Permissions();
        var auth = DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        var memory = new UsageMemoryStore(Path.Combine(root, "memory.json"));
        var ssh = new SshDesktopSession(null!, settings, root);
        using var http = new HttpClient(new OfflineHandler());
        var context = new ExternalAppContextFactory(permissions, null!, language, settings, null!, auth, null!,
            windows, new RelaxKonOS.Client.Apps.TaskManager.TaskManagerClient(http, auth), new ExplorerClient(http, auth, memory), ssh, new SshExplorerClient(ssh),
            DispatchProxy.Create<ISettingsNavigation, UnusedPreviewServices>(), null!, null!, apps, memory,
            null!, null!, null!, null!);
        var packages = new DeveloperPackageManager(apps, context, windows, permissions,
            new RoappCatalogChecks.Diagnostics(), new VirtualSystemDrive(Path.Combine(root, "drive")), root);
        var canvas = new Canvas();
        var host = new Window { Width = 1100, Height = 800, Content = canvas };
        try
        {
            host.Show();
            windows.Attach(canvas);
            windows.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 1100, 800));
            await Verify(image, "com.relaxkonos.example.image-viewer", "EmptyHint");
            await Verify(monitor, "com.relaxkonos.example.server-monitor", "OpenPermissions");
        }
        finally
        {
            foreach (var window in windows.Windows.ToArray()) windows.ForceClose(window);
            host.Close();
        }

        static string LocalPath(string path) => OperatingSystem.IsWindows() && path.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? path[4..] : path;

        async Task Verify(string path, string id, string expected)
        {
            await using var archive = File.OpenRead(path);
            var installed = await packages.InstallAsync(archive, launch: false);
            if (installed.Id != id || windows.Windows.Count != 0 || !await packages.LaunchAsync(id))
                throw new InvalidOperationException($"Failed to install and start {id}.");
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            var window = windows.Windows.Single();
            var view = (Control)window.View.Content!;
            var assembly = view.GetType().Assembly;
            if (AssemblyLoadContext.GetLoadContext(assembly)?.IsCollectible != true ||
                !LocalPath(assembly.Location).StartsWith(Path.TrimEndingDirectorySeparator(LocalPath(installed.InstallationPath))
                    + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected view for {id}: {assembly.Location} under {installed.InstallationPath}, collectible={AssemblyLoadContext.GetLoadContext(assembly)?.IsCollectible}");
            if (view.FindControl<Control>(expected) is not { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 })
                throw new InvalidOperationException($"Missing visible {expected} in {id}.");
            if (expected == "EmptyHint" && (view.FindControl<TextBlock>(expected)?.Text is not { Length: > 0 } ||
                view.FindControl<LayoutTransformControl>("OrientedImage") is null))
                throw new InvalidOperationException("Expected the current image viewer with rotation and an empty-state message.");
            if (expected == "OpenPermissions" && view.FindControl<Button>(expected)?.IsEffectivelyEnabled != true)
                throw new InvalidOperationException("Permission recovery is disabled.");
            windows.Close(window);
            if (windows.Windows.Count != 0 || !await packages.UninstallAsync(id) || packages.FindInstalled(id) != null ||
                apps.IsRegistered(new AppId(id)))
                throw new InvalidOperationException($"Failed to close and uninstall {id}.");
            Console.WriteLine($"PASS: installed {id}, rendered {expected} from its package and uninstalled it.");
        }
    }
}
