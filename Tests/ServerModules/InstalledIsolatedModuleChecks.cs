using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Server.Residency;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.ModuleHost.Protocol;
using RelaxKonOS.Server.Startup;

internal static class InstalledIsolatedModuleChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-data", "installed-isolated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "HostFixture.dll"));
            var entry = "server/" + RelaxKonOS.ServerModules.Packaging.ModulePackagePlatform.CurrentRid + "/HostFixture.dll";
            var manifest = new ModulePackageManifest(3, "server-module", "fixture-host", "fixture-host-release", "1.0.0",
                "fixture", "third-party", RelaxKonOS.ServerModules.Packaging.ModulePackagePlatform.CurrentRid, "2.0.0", "3.0.0", entry,
                "HostFixture.FixtureHostEntry", "fixture-build", new string('a', 40), [], [],
                [new(entry, bytes.Length, Hash(bytes))], "module-host", [ModuleCapabilityFixtures.Service("fixture.service", "restart")],
                new("Fixture", "Isolation test", "", null, "MIT"));
            var metadata = JsonSerializer.SerializeToUtf8Bytes(manifest, ModulePackageJson.Options);
            using var archive = new MemoryStream();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var file = zip.CreateEntry("manifest.json").Open()) file.Write(metadata);
                using (var file = zip.CreateEntry(entry).Open()) file.Write(bytes);
            }
            var record = await InstalledModuleInstaller.InstallVerifiedAsync(root, "fixture", manifest, Hash(metadata),
                Hash(archive.ToArray()), archive, DateTimeOffset.UtcNow);
            check(record.Runtime == "module-host" && InstalledModuleStore.Read(root).Single().Runtime == "module-host",
                "v2 installation durably preserves the explicit runtime");
            var module = InstalledModuleCatalog.Load(root).Single();
            check(module is InstalledIsolatedModule, "v2 third-party package selects metadata-only Core adapter");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = root });
            module.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
            check(!Directory.Exists(Path.Combine(root, "data", "module-data")),
                "Core registration never executes the isolated module entry or storage initialization");
            check(ModuleTrustStore.Read(root, record) is null, "installing bytes alone never silently grants third-party code trust");
            ModuleTrustStore.Set(root, record, "test-administrator", trusted: true);
            check(ModuleTrustStore.Read(root, record)?.Trusted == true
                && ModuleTrustStore.Read(root, record with { ArtifactSha256 = new string('c', 64) }) is null,
                "code trust binds to the exact package and cannot survive changed bytes");
            var nextManifest = manifest with { Version = "2.0.0", ReleaseId = "fixture-host-next" };
            var next = await StageAsync(root, nextManifest, bytes, "fixture-next-source");
            ModuleTrustStore.Set(root, next, "test-administrator", trusted: true, preserve: record);
            check(InstalledModuleStore.Read(root).Single().Version == record.Version
                && InstalledModuleStore.ReadVersions(root, record.ModuleId).Count == 2
                && ModuleTrustStore.Read(root, record)?.Trusted == true && ModuleTrustStore.Read(root, next)?.Trusted == true,
                "staging a trusted candidate leaves the previous version selected and launchable");

            var operation = ModulePackageOperationStore.Record(root, "update", next, record.Version,
                DateTimeOffset.UtcNow, online: true);
            var interrupted = ModulePackageOperationStore.VerifyStartup(root, InstalledModuleStore.Read(root),
                "next-core", DateTimeOffset.UtcNow).Single();
            check(interrupted.OperationId == operation.OperationId && interrupted.State == ModulePackageOperationState.Failed
                && interrupted.ProblemCode == "module-host-update-interrupted",
                "a Core interruption before candidate activation keeps the previous version and records the interrupted update");
            var bad = await StageAsync(root, nextManifest with { Version = "3.0.0", ReleaseId = "fixture-host-unhealthy",
                EntryType = "HostFixture.FixtureUnhealthyHostEntry" }, bytes);
            ModuleTrustStore.Set(root, bad, "test-administrator", trusted: true, preserve: record);
            var obsoleteManifest = nextManifest with { Version = "4.0.0", ReleaseId = "fixture-host-obsolete" };
            var obsolete = await StageAsync(root, obsoleteManifest, bytes);
            var obsoleteRoot = InstalledModuleStore.ResolvePackageRoot(root, obsolete.PackagePath);
            var obsoleteMetadata = JsonSerializer.SerializeToUtf8Bytes(obsoleteManifest with
            {
                HostApiMaximumExclusive = ModuleHostProtocol.HostApiVersion,
            }, ModulePackageJson.Options);
            await File.WriteAllBytesAsync(Path.Combine(obsoleteRoot, "manifest.json"), obsoleteMetadata);
            obsolete = obsolete with { ManifestSha256 = Hash(obsoleteMetadata) };
            InstalledModuleStore.WriteInstallMetadata(obsoleteRoot, obsolete);
            var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { record.ModuleId }, [module]);
            using (var management = new ModuleManagementStore(builder.Configuration, root, [module]))
            {
                modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
                await using var app = builder.Build();
                using var supervisor = new ModuleHostSupervisor(builder.Environment, builder.Configuration,
                    NullLogger<ModuleHostSupervisor>.Instance,
                    app.Services.GetRequiredService<IResidentModuleWorkLeaseSource>(), modules,
                    (packageRoot, id, dataPath, installed) => new(packageRoot, id, dataPath, installed: installed));
                await supervisor.StartAsync(CancellationToken.None);
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    while (supervisor.Snapshot().SingleOrDefault()?.Status != "running")
                        await Task.Delay(25, timeout.Token);
                    try
                    {
                        await supervisor.ReplaceAsync(record, obsolete, () => InstalledModuleInstaller.Activate(root, obsolete), timeout.Token);
                        throw new InvalidOperationException("The supervisor accepted an archived package with an obsolete ABI.");
                    }
                    catch (ModulePackageException error) when (error.ProblemCode == "module-package-host-api-incompatible")
                    {
                        check(supervisor.Snapshot().Single() is { Status: "running", Version: "1.0.0" },
                            "an incompatible ABI is rejected before draining the running module");
                    }
                    try
                    {
                        await InstalledModuleInstaller.RollbackAsync(root, builder.Configuration, obsolete.ModuleId, obsolete.Version, timeout.Token);
                        throw new InvalidOperationException("Rollback selected an archived package with an obsolete ABI.");
                    }
                    catch (ModulePackageException error) when (error.ProblemCode == "module-package-host-api-incompatible")
                    {
                        check(InstalledModuleStore.Read(root).Single().ArtifactSha256 == record.ArtifactSha256,
                            "offline rollback rejects an incompatible ABI without changing the selected package");
                    }
                    var failed = await supervisor.ReplaceAsync(record, bad,
                        () => InstalledModuleInstaller.Activate(root, bad), timeout.Token);
                    check(failed == "module-host-update-rolled-back" && supervisor.Snapshot().Single().Version == record.Version
                        && supervisor.Snapshot().Single().Status == "running" && InstalledModuleStore.Read(root).Single().Version == record.Version,
                        "a real unhealthy candidate exits and the previous package is restarted without committing the candidate");
                    check(supervisor.SnapshotInstalledHealth(record.ModuleId, enabled: true)?.SourceId == record.SourceId,
                        "health reports the restored source after a failed replacement");
                    await CheckServingAsync(supervisor, record.ModuleId, timeout.Token);
                    string previousToken;
                    using (var previousConnection = supervisor.AcquireConnection(record.ModuleId)
                        ?? throw new InvalidOperationException("The restored module did not expose a connection."))
                        previousToken = previousConnection.ServiceToken;
                    ModuleTrustStore.Set(root, next, "test-administrator", trusted: true, preserve: record);
                    var updated = await supervisor.ReplaceAsync(record, next,
                        () => InstalledModuleInstaller.Activate(root, next), timeout.Token);
                    check(updated is null && supervisor.Snapshot().Single().Version == next.Version
                        && supervisor.Snapshot().Single().Status == "running" && InstalledModuleStore.Read(root).Single().Version == next.Version,
                        "a healthy real candidate becomes the active package without restarting Core");
                    var health = supervisor.SnapshotInstalledHealth(record.ModuleId, enabled: true);
                    check(health is { Status: "healthy" } && health.Version == next.Version && health.SourceId == next.SourceId,
                        "health reports the running version and new source together after hot replacement");
                    using (var stale = supervisor.AcquireAuthenticated(previousToken))
                    using (var current = supervisor.AcquireConnection(record.ModuleId))
                    using (var authenticated = current is null ? null : supervisor.AcquireAuthenticated(current.ServiceToken))
                        check(stale is null && authenticated is not null,
                            "hot replacement withdraws the previous generation token and authenticates the running generation");
                    await CheckServingAsync(supervisor, record.ModuleId, timeout.Token);
                    ModuleTrustStore.Set(root, next, "test-administrator", trusted: false, preserve: record);
                    using var revokedConnection = supervisor.AcquireConnection(record.ModuleId);
                    check(supervisor.Snapshot().Single() is { Status: "faulted", ProblemCode: "module-host-trust-revoked" }
                        && supervisor.SnapshotInstalledHealth(record.ModuleId, enabled: true) is { Status: "faulted", Version: null }
                        && revokedConnection is null,
                        "revoking the running version immediately withdraws its health and connection");
                }
                finally { await supervisor.StopAsync(CancellationToken.None); }
            }
            var interruptedAbiUpdate = ModulePackageOperationStore.Record(root, "update", next, obsolete.Version,
                DateTimeOffset.UtcNow);
            ModulePackageStartupGuard.Begin(root, builder.Configuration, "abi-recovery-first");
            ModulePackageStartupGuard.Begin(root, builder.Configuration, "abi-recovery-second");
            check(InstalledModuleStore.Read(root).Single() is { Version: "2.0.0", Quarantined: true }
                && ModulePackageOperationStore.Read(root).Single(item => item.OperationId == interruptedAbiUpdate.OperationId)
                    is { State: ModulePackageOperationState.Failed, ProblemCode: "module-package-operation-startup-rollback-failed-quarantined" },
                "startup recovery quarantines the interrupted update when the archived rollback target has an incompatible ABI");
            ModuleTrustStore.Set(root, record, "test-administrator", trusted: false);
            check(ModuleTrustStore.Read(root, record)?.Trusted == false, "code trust revocation is durable and immediately observable");
            var path = Path.Combine(InstalledModuleStore.ResolvePackageRoot(root, record.PackagePath), "manifest.json");
            await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(manifest with { Runtime = "in-process", Purpose = "official", Privileges = [] }, ModulePackageJson.Options));
            try
            {
                InstalledModuleStore.VerifyPackage(root, record);
                check(false, "runtime tampering rejected");
            }
            catch (ModulePackageException error)
            {
                check(error.ProblemCode == "module-package-installed-integrity", "installed manifest digest prevents runtime downgrade tampering");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task CheckServingAsync(ModuleHostSupervisor supervisor, string moduleId, CancellationToken cancellationToken)
    {
        using var connection = supervisor.AcquireConnection(moduleId)
            ?? throw new InvalidOperationException("The running ModuleHost did not expose its connection.");
        using var client = new HttpClient { BaseAddress = connection.Endpoint };
        client.DefaultRequestHeaders.Add(ModuleHostProtocol.ServiceTokenHeader, connection.ServiceToken);
        if (await client.GetStringAsync("/hello", cancellationToken) != "hello from module host")
            throw new InvalidOperationException("The active ModuleHost generation did not serve its HTTP endpoint.");
    }
    private static async Task<InstalledModuleRecord> StageAsync(string root, ModulePackageManifest manifest, byte[] bytes,
        string sourceId = "fixture")
    {
        var metadata = JsonSerializer.SerializeToUtf8Bytes(manifest, ModulePackageJson.Options);
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var file = zip.CreateEntry("manifest.json").Open()) file.Write(metadata);
            using (var file = zip.CreateEntry(manifest.EntryAssembly).Open()) file.Write(bytes);
        }
        return await InstalledModuleInstaller.InstallVerifiedAsync(root, sourceId, manifest, Hash(metadata),
            Hash(archive.ToArray()), archive, DateTimeOffset.UtcNow, activate: false);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
