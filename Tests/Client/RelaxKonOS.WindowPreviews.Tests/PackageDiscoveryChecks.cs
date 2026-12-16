using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.VirtualSystemDrive;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Runtime;

internal static class PackageDiscoveryChecks
{
    private sealed class GrantClock : TimeProvider
    {
        public DateTimeOffset Utc = DateTimeOffset.UnixEpoch;
        public long Ticks;
        public override DateTimeOffset GetUtcNow() => Utc;
        public override long GetTimestamp() => Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public Action? Fire;
        public TimeSpan Due;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Fire = () => callback(state);
            return new Alarm(this);
        }

        private sealed class Alarm(GrantClock owner) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) { owner.Due = dueTime; return true; }
            public void Dispose() => owner.Fire = null;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    internal static async Task RunAsync(string parent)
    {
        var drive = new VirtualSystemDrive(Path.Combine(parent, "discovery"));
        using var services = new ServiceCollection().BuildServiceProvider();
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var apps = new ApplicationManager(windows, services);
        PackageGrantChecks.Run(parent, apps);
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
        const string read = AppPermissions.ServerFilesRead;
        const string write = AppPermissions.ServerFilesWrite;
        var manifest = new DeveloperPackageManifest(id, "Discovery", "1.0.0", "lib/test.dll", typeof(RelaxKonOS.App.SshFiles.SshFilesApp).FullName!,
            RequestedPermissions: [read, write], PermissionModelVersion: 2);
        await drive.WriteJsonAtomicallyAsync(Path.Combine(version, "manifest.json"), manifest);
        var descriptor = new ApplicationDescriptor(ApplicationDescriptorValidator.CurrentSchemaVersion, id,
            ApplicationDescriptorKind.Package, manifest.DisplayName, manifest.Version,
            new ApplicationDescriptorActivation(EntryAssembly: manifest.EntryAssembly, EntryType: manifest.EntryType),
            RequestedPermissions: manifest.RequestedPermissions);
        var descriptorPath = Path.Combine(version, "app.relaxkonos.json");
        await drive.WriteJsonAtomicallyAsync(descriptorPath, descriptor);
        var missing = await scanner.ScanAsync(default);
        Check(missing.Summary.Outcome == ObservationOutcome.Partial && missing.Candidates.Count == 0, "Missing entry accepted.");
        // Non-executable fixture: discovery must never attempt to load or start it.
        await File.WriteAllTextAsync(Path.Combine(version, "lib", "test.dll"), "metadata fixture");
        Check((await scanner.ScanAsync(default)).Candidates.Count == 0, "Invalid executable entry accepted.");
        File.Copy(typeof(RelaxKonOS.App.SshFiles.SshFilesApp).Assembly.Location, Path.Combine(version, "lib", "test.dll"), true);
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
        var partialCommit = await manager.RefreshInstalledAsync();
        Check(!partialCommit.Complete && !partialCommit.CacheSaved && File.ReadAllText(cache) == "{damaged",
            "Partial result overwrote the prior index.");
        await drive.WriteJsonAtomicallyAsync(descriptorPath, descriptor);
        Directory.Move(broken.FullName, Path.Combine(parent, "unreadable-fixture"));
        var complete = await manager.RefreshInstalledAsync();
        var registration = apps.Get(new AppId(id));
        Check(complete.Complete && complete.CacheSaved && registration is not null && manager.InstalledRecords.Count == 1,
            "Complete observation did not rebuild a damaged index.");
        var owner = (IPackageCapabilityLifetime)registration!;
        var previous = owner.Capabilities;
        var appId = new AppId(id);
        var grantRoot = Path.Combine(parent, "discovery-grants");
        var clock = new GrantClock();
        using var store = new JsonAppPermissionManager(apps, grantRoot, clock);
        store.AllowSession(appId, write, TimeSpan.FromSeconds(2));
        Check(store.IsGranted(appId, write) && clock.Due == TimeSpan.FromSeconds(2) && !Directory.Exists(grantRoot),
            "An in-memory grant must schedule its expiry without persisting it.");
        var temporaryRevision = store.GetRevision(appId, write);
        var readRevision = store.GetRevision(appId, read);
        clock.Utc = clock.Utc.AddHours(-1);
        clock.Ticks += TimeSpan.FromSeconds(2).Ticks;
        clock.Fire!();
        Check(clock.Fire is null && !store.IsGranted(appId, write), "Clock rollback extended a temporary grant.");
        Check(store.GetRevision(appId, write) != temporaryRevision && store.GetRevision(appId, read) == readRevision,
            "Temporary expiry must invalidate only the affected permission.");
        store.AllowSession(appId, write, TimeSpan.FromSeconds(1));
        clock.Utc = clock.Utc.AddSeconds(1);
        Check(!store.IsGranted(appId, write), "A grant remained active at its exact deadline.");
        clock.Utc = clock.Utc.AddSeconds(-1);
        Check(!store.IsGranted(appId, write), "An expired grant revived after clock rollback.");
        store.SetGranted(appId, read, true);
        store.AllowSession(appId, write, TimeSpan.FromHours(1));
        Check(store.IsGranted(appId, read) && store.IsGranted(appId, write), "Fixture missing approval.");
        Check(!previous.IsCancellationRequested, "New registration blocked.");
        var rebuilt = File.ReadAllBytes(cache);
        File.Delete(cache);
        Check((await manager.RefreshInstalledAsync()).CacheSaved && ReferenceEquals(registration, apps.Get(new AppId(id)))
            && File.ReadAllBytes(cache).SequenceEqual(rebuilt), "Repeated discovery replaced the registration or changed the index.");
        var assemblyPath = Path.Combine(version, "lib", "test.dll");
        var originalEntry = File.ReadAllBytes(assemblyPath);
        await File.WriteAllBytesAsync(assemblyPath, [.. originalEntry, 0]);
        var drift = await manager.RefreshInstalledAsync();
        Check(!drift.Complete && !drift.CacheSaved && manager.FindInstalled(id) is null &&
            File.ReadAllBytes(cache).SequenceEqual(rebuilt), "Changed entry replayed an existing registration.");
        Check(previous.IsCancellationRequested, "Unverified identity retained its capability lifetime.");
        await File.WriteAllBytesAsync(assemblyPath, originalEntry);
        Check((await manager.RefreshInstalledAsync()).Complete, "Unchanged package identity could not be observed again.");
        Check(previous.IsCancellationRequested && !owner.Capabilities.IsCancellationRequested,
            "A recovered registration must not revive an old context.");
        Check(store.IsGranted(appId, read) && !store.IsGranted(appId, write), "Recovered context revived session approval.");
        store.SetGranted(appId, write, false);
        async Task CheckRestartAsync(bool expectedRead)
        {
            var fresh = new ApplicationManager(windows, services);
            var decisions = new JsonAppPermissionManager(fresh, grantRoot);
            var restarted = new DeveloperPackageManager(fresh, null!, windows, decisions, new RoappCatalogChecks.Diagnostics(), drive);
            Check((await restarted.RefreshInstalledAsync()).Complete && fresh.IsRegistered(appId) && !decisions.StoreUnavailable,
                "Restart did not discover the package or read the permission document.");
            Check(decisions.IsGranted(appId, read) == expectedRead &&
                decisions.GetUserDecision(appId, write) == RelaxKonOS.AppSDK.AppPermissionStatus.Denied,
                "Unexpected grant continuity or lost explicit denial.");
        }
        await CheckRestartAsync(true);
        var extra = Path.Combine(version, "lib", "extra.dll");
        File.Copy(assemblyPath, extra);
        await CheckRestartAsync(false);
        File.Delete(extra);
        var replacement = Path.Combine(root, id, "versions", "v2");
        Directory.Move(version, replacement);
        await drive.WriteJsonAtomicallyAsync(pointer, new ExternalCurrentVersion(1, id, "v2"));
        await CheckRestartAsync(false);
        Directory.Move(replacement, version);
        await drive.WriteJsonAtomicallyAsync(pointer, new ExternalCurrentVersion(1, id, "v1"));
        await CheckRestartAsync(true);
        Console.WriteLine("PASS: Installation identity, dependency drift, durable denial and session revocation.");
        File.Move(pointer, pointer + ".held");
        await manager.LoadInstalledAsync();
        Check(File.Exists(pointer + ".held") && File.ReadAllBytes(cache).SequenceEqual(rebuilt) &&
            File.Exists(Path.Combine(staging.FullName, "part")), "Missing pointer triggered cleanup or overwrote the index.");
        File.Move(pointer + ".held", pointer);
        Directory.Move(root, root + ".offline");
        var reopened = new DeveloperPackageManager(new ApplicationManager(windows, services), null!, windows,
            permissions, new RoappCatalogChecks.Diagnostics(), drive);
        await reopened.LoadInstalledAsync();
        Check(!Directory.Exists(root) && reopened.InstalledRecords.Count == 0 && File.ReadAllBytes(cache).SequenceEqual(rebuilt),
            "Startup recreated a missing root or treated an old index as registration authority.");
        var offline = await manager.RefreshInstalledAsync();
        Check(!offline.Published && offline.Observation.Outcome == ObservationOutcome.Unavailable &&
            File.ReadAllBytes(cache).SequenceEqual(rebuilt), "Unavailable root published an empty cache.");
        Directory.Move(root + ".offline", root);
        File.Delete(cache);
        Directory.CreateDirectory(cache);
        var volatileOnly = await manager.RefreshInstalledAsync();
        Check(volatileOnly.Complete && !volatileOnly.CacheSaved && manager.InstalledRecords.Count == 1 &&
            permissions.Clears == 0, "Cache failure destroyed the in-memory registration or grants.");
        Console.WriteLine("PASS: Package catalog rebuild, stable registration, partial and unavailable roots, read-only index.");
        Console.WriteLine("PASS: Fixed-root package discovery, empty/unavailable/partial states, cancellation and read-only snapshots.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
