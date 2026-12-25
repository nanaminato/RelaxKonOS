using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Runtime;

internal static class StagingInterruptionChecks
{
    private static DeveloperPackageManager Manager(IServiceProvider services, VirtualSystemDrive drive)
    {
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        return new DeveloperPackageManager(new ApplicationManager(windows, services), null!, windows,
            new RoappCatalogChecks.Permissions(), new RoappCatalogChecks.Diagnostics(), drive);
    }

    internal static async Task WorkerAsync(Guid attempt)
    {
        var root = Path.GetFullPath(Path.Combine(".tmp", $"roapp-catalog-{attempt:N}"));
        using var services = new ServiceCollection().BuildServiceProvider();
        var manager = Manager(services, new VirtualSystemDrive(Path.Combine(root, "interruption")));
        await using var archive = File.OpenRead(Path.Combine(root, "packages", "example.roapp"));
        await manager.InstallAsync(archive, false, default, async (_, ct) =>
        {
            Console.WriteLine("STAGED");
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            throw new TimeoutException("The parent did not interrupt the deployment.");
        });
    }

    internal static async Task RunAsync(string root, string packagePath, string id, Func<string, Task> publish)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var drive = new VirtualSystemDrive(Path.Combine(root, "interruption"));
        var original = Manager(services, drive);
        await using (var archive = File.OpenRead(packagePath))
            await original.InstallAsync(archive, false);
        var installed = original.FindInstalled(id) ?? throw new Exception("No original installation.");
        await publish("2.0.0");

        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(StagingInterruptionChecks).Assembly.Location, "--staging-interruption-worker",
                Path.GetFileName(root)["roapp-catalog-".Length..] }
        };
        var staging = Path.Combine(drive.ExternalProgramsDirectory, ".staging");
        var foreign = Path.Combine(staging, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(foreign);
        var sentinel = Path.Combine(foreign, "keep");
        await File.WriteAllTextAsync(sentinel, "unrelated");
        var invalid = Path.Combine(staging, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(invalid);
        await File.WriteAllBytesAsync(invalid + ".lease", Guid.NewGuid().ToByteArray());
        using var worker = Process.Start(start) ?? throw new Exception("Worker did not start.");
        string payload;
        try
        {
            if (await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(12)) != "STAGED")
                throw new Exception("Worker did not reach the deployment check.");
            payload = Directory.GetDirectories(staging).Single(path => path != foreign && path != invalid);
            await VerifyOriginalAsync();
            if (!File.Exists(Path.Combine(payload, "lib", "fixture.dll")) || worker.HasExited)
                throw new Exception("Concurrent startup disturbed the active install.");
        }
        finally
        {
            if (!worker.HasExited) worker.Kill();
            await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }

        await VerifyOriginalAsync();
        if (Directory.Exists(payload) || File.Exists(payload + ".lease")
            || !Directory.Exists(invalid) || !File.Exists(invalid + ".lease")
            || await File.ReadAllTextAsync(sentinel) != "unrelated")
            throw new Exception("Startup did not isolate abandoned staging.");
        await using (var archive = File.OpenRead(packagePath))
            await original.InstallAsync(archive, false);
        var reopened = Manager(services, drive);
        await reopened.LoadInstalledAsync();
        if (reopened.FindInstalled(id)?.Version != "2.0.0")
            throw new Exception("Retry was not committed.");
        Console.WriteLine("PASS live staging survived startup, killed update cleaned, original retained, retry reopened.");

        async Task VerifyOriginalAsync()
        {
            var reader = Manager(services, drive);
            await reader.LoadInstalledAsync();
            if (reader.FindInstalled(id) != installed) throw new Exception("Interrupted update changed current version.");
        }
    }
}
