using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.VirtualSystemDrive;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Runtime;

internal static class PackageDiscoveryChecks
{
    internal static async Task RunAsync(string parent)
    {
        var drive = new VirtualSystemDrive(Path.Combine(parent, "discovery"));
        using var services = new ServiceCollection().BuildServiceProvider();
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var apps = new ApplicationManager(windows, services);
        var permissions = new RoappCatalogChecks.Permissions();
        var manager = new DeveloperPackageManager(apps, null!, windows, permissions, new RoappCatalogChecks.Diagnostics(), drive);
        var scanner = manager.Scanner;
        var root = drive.ExternalProgramsDirectory;
        var empty = await scanner.ScanAsync(default);
        Check(empty.Summary.Outcome == ObservationOutcome.Complete && empty.Candidates.Count == 0, "Confirmed empty root.");
        Directory.Move(root, root + ".offline");
        var unavailable = await scanner.ScanAsync(default);
        Check(unavailable.Summary.Outcome == ObservationOutcome.Unavailable && !Directory.Exists(root), "Missing root was recreated.");
        Directory.Move(root + ".offline", root);

        const string id = "example.discovery";
        var version = Path.Combine(root, id, "versions", "v1");
        Directory.CreateDirectory(Path.Combine(version, "lib"));
        var pointer = Path.Combine(root, id, "current.json");
        await drive.WriteJsonAtomicallyAsync(pointer, new ExternalCurrentVersion(1, id, "v1"));
        var manifest = new DeveloperPackageManifest(id, "Discovery", "1.0.0", "lib/test.dll", "Fixture.App", PermissionModelVersion: 2);
        await drive.WriteJsonAtomicallyAsync(Path.Combine(version, "manifest.json"), manifest);
        var descriptor = new ApplicationDescriptor(ApplicationDescriptorValidator.CurrentSchemaVersion, id,
            ApplicationDescriptorKind.Package, manifest.DisplayName, manifest.Version,
            new ApplicationDescriptorActivation(EntryAssembly: manifest.EntryAssembly, EntryType: manifest.EntryType));
        var descriptorPath = Path.Combine(version, "app.relaxkonos.json");
        await drive.WriteJsonAtomicallyAsync(descriptorPath, descriptor);
        var missing = await scanner.ScanAsync(default);
        Check(missing.Summary.Outcome == ObservationOutcome.Partial && missing.Candidates.Count == 0, "Missing entry accepted.");
        // Non-executable fixture: discovery must never attempt to load or start it.
        await File.WriteAllTextAsync(Path.Combine(version, "lib", "test.dll"), "metadata fixture");
        var staging = Directory.CreateDirectory(Path.Combine(root, ".staging", "pending"));
        await File.WriteAllTextAsync(Path.Combine(staging.FullName, "part"), "do not clean");
        var cache = drive.ResolveRootChild("System/external-catalog.json");
        await File.WriteAllTextAsync(cache, "{damaged");
        var broken = Directory.CreateDirectory(Path.Combine(root, "example.broken"));
        await File.WriteAllTextAsync(Path.Combine(broken.FullName, "current.json"), "null");
        string[] Snapshot() => Directory.EnumerateFiles(drive.Root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path => path + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
        var before = Snapshot();
        var partial = await scanner.ScanAsync(default);
        var next = await scanner.ScanAsync(default);
        Check(partial.Summary.Outcome == ObservationOutcome.Partial && partial.Issues.Single().AppId == "example.broken" &&
            partial.Candidates.Single().Record.Id == id && next.Generation > partial.Generation &&
            next.Candidates.Single().PointerHash == partial.Candidates.Single().PointerHash, "Partial discovery lost its healthy sibling.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await scanner.ScanAsync(cancelled.Token); throw new Exception("Cancellation was swallowed."); }
        catch (OperationCanceledException) { }
        Check(Snapshot().SequenceEqual(before) && manager.InstalledRecords.Count == 0 &&
            !apps.IsRegistered(new AppId(id)) && permissions.Clears == 0, "Observation changed disk, registrations or grants.");
        await drive.WriteJsonAtomicallyAsync(descriptorPath, descriptor with { Version = "2.0.0" });
        Check((await scanner.ScanAsync(default)).Candidates.Count == 0, "Different descriptor version accepted.");
        Console.WriteLine("PASS: Fixed-root package discovery, empty/unavailable/partial states, cancellation and read-only snapshots.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
