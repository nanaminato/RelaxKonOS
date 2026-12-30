using System.Text.Json;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    private sealed record PackageChangeReceipt(Guid OperationId, ComponentPackageChange Change,
        ComponentPackageTarget? Target, bool WasRunning, bool WasEnabled, bool Committed, ComponentInstalledPackage? ResultIdentity = null);
    private static string PackageChangePath(HostPackageDefinition definition) => Path.Combine(ComponentPackageRoot, definition.ComponentId, "change.json");
    private static PackageChangeReceipt? ReadPackageChange(HostPackageDefinition definition)
    {
        var path = PackageChangePath(definition); RequirePackagePath(path);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 262144) throw new IOException("Invalid package change receipt.");
        var result = JsonSerializer.Deserialize<PackageChangeReceipt>(File.ReadAllBytes(path)) ?? throw new IOException("Invalid package change receipt.");
        if (result.OperationId == Guid.Empty || !result.Change.ValidStorageScope(definition.ComponentId)
                                             || !PackageIdentityPolicy.Valid(result.Change.InstalledPackage)
                                             || result.Change.InstalledPackage.PackageName != definition.PackageName
                                             || result.ResultIdentity is { } resultIdentity
                                             && (resultIdentity.PackageName != definition.PackageName || !PackageIdentityPolicy.Valid(resultIdentity))
                                             || result.Change.Change is not (RuntimeChange.Update or RuntimeChange.Uninstall)
                                             || result.Change.Change == RuntimeChange.Update && (result.Target?.PackageName != definition.PackageName || !AptPackageResolution.IsUsableExpectation(result.Target)))
            throw new IOException("Invalid package change identity.");
        return result;
    }
    private static void WritePackageChange(HostPackageDefinition definition, PackageChangeReceipt receipt)
    {
        var path = PackageChangePath(definition); RequirePackagePath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                JsonSerializer.Serialize(stream, receipt); stream.Flush(true);
            }
            File.Move(temporary, path, true);
            SyncSquidPackageReceipt(definition);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static async Task<PrivilegedOperationResult> ChangeComponentPackageAsync(string? componentId,
        ComponentPackageTarget? expected, ComponentPackageChange? change, Guid? operationId)
    {
        if (!OperatingSystem.IsLinux() || HostPackageDefinitions.Find(componentId) is not { } definition
                                       || change is null || !change.ValidStorageScope(definition.ComponentId)
                                       || change.Change is not (RuntimeChange.Update or RuntimeChange.Uninstall)
                                       || !PackageIdentityPolicy.Valid(change.InstalledPackage) || operationId is null || operationId == Guid.Empty
                                       || change.Change == RuntimeChange.Update && (!AptPackageResolution.IsUsableExpectation(expected) || expected!.PackageName != definition.PackageName)
                                       || change.InstalledPackage.PackageName != definition.PackageName)
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid package change");
        using var nativeGate = definition.ComponentId == ComponentIds.Tailscale
            ? await RelaxKonOS.PrivilegedHelper.TailscaleControlOperations.AcquireLifecycleAsync() : null;
        RequirePackagePath(ComponentPackageRoot);
        Directory.CreateDirectory(ComponentPackageRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(ComponentPackageRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var directory = Path.GetDirectoryName(PackageReceiptPath(definition))!; RequirePackagePath(directory);
        Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var lockPath = Path.Combine(directory, "lock"); RequirePackagePath(lockPath);
        using var gate = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        File.SetUnixFileMode(lockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var priorChange = ReadPackageChange(definition);
        if (priorChange?.OperationId == operationId)
        {
            if (priorChange.Change != change || (change.Change == RuntimeChange.Update && !AptPackageResolution.MatchesExpectation(priorChange.Target, expected)))
                return Fail(65, PrivilegedProblemCode.Conflict, "package change identity changed");
            var replay = await QueryComponentPackageAsync(componentId);
            return priorChange.Committed && replay.ComponentPackage is { RecoveryRequired: false, CommittedOperationId: var id } && id == operationId
                ? replay : Fail(65, PrivilegedProblemCode.Conflict, "package change requires recovery");
        }
        if (priorChange is { Committed: false }) return Fail(65, PrivilegedProblemCode.Conflict, "package recovery required");
        if (definition.ComponentId == ComponentIds.Tailscale && RelaxKonOS.PrivilegedHelper.TailscaleControlOperations.HasPendingOperations())
            return Fail(65, PrivilegedProblemCode.Conflict, "Tailscale operation requires recovery");
        var before = await QueryComponentPackageAsync(componentId);
        var original = ReadPackageReceipt(definition);
        if (before.ComponentPackage is not { RecoveryRequired: false, InstalledPackage: not null } state
            || state.InstalledPackage != change.InstalledPackage
            || state.InstalledVersion != change.InstalledPackage.Version || !await OwnsPackageServiceAsync(definition))
            return Fail(65, PrivilegedProblemCode.Conflict, "package ownership or revision changed");
        if (change.Change == RuntimeChange.Update)
        {
            if (!HostPackageDefinitions.SupportsVersion(definition.ComponentId, expected!.Version))
                return Fail(65, PrivilegedProblemCode.Conflict, "package version is outside the supported native configuration range");
            if (!AptPackageResolution.MatchesExpectation(expected, state.Candidate))
                return Fail(65, PrivilegedProblemCode.Conflict, "package candidate changed");
            var newer = await RunFixedCommandAsync("/usr/bin/dpkg", ["--compare-versions", expected.Version, "gt", state.InstalledVersion], TimeSpan.FromSeconds(30), "package is not an update");
            if (!newer.Success) return newer;
        }
        var audit = await RunFixedCommandWithOutputAsync("/usr/bin/dpkg", ["--audit"], "package audit failed");
        if (!audit.Success || !string.IsNullOrWhiteSpace(DecodeUtf8(audit.OutputBase64)))
            return Fail(65, PrivilegedProblemCode.Conflict, "package database needs repair");
        using var domainGate = definition.ComponentId == ComponentIds.Squid ? OpenSquidPackageGate() : null;
        if (definition.ComponentId == ComponentIds.Squid && RelaxKonOS.PrivilegedHelper.SquidOperations.HasPendingConfigurationOrControl())
            return Fail(65, PrivilegedProblemCode.Conflict, "configuration recovery required");
        var wasRunning = false; var wasEnabled = false;
        if (definition.Service.Length != 0)
        {
            var serviceState = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl", ["is-active", definition.Service], "service state unavailable");
            var bootState = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl", ["is-enabled", definition.Service], "boot state unavailable");
            if (!serviceState.Success && (serviceState.ExitCode != 3 || DecodeUtf8(serviceState.OutputBase64) != "inactive")
                || !bootState.Success && (bootState.ExitCode != 1 || DecodeUtf8(bootState.OutputBase64) != "disabled"))
                return Fail(65, PrivilegedProblemCode.Conflict, "service state unknown");
            wasRunning = serviceState.Success; wasEnabled = bootState.Success;
        }
        var pending = new PackageChangeReceipt(operationId.Value, change, expected, wasRunning, wasEnabled, false);
        WritePackageChange(definition, pending);
        if (change.Change == RuntimeChange.Uninstall)
        {
            if (definition.Service.Length != 0)
            {
                var stop = await RunFixedCommandAsync("/usr/bin/systemctl", ["stop", definition.Service], TimeSpan.FromSeconds(90), "package service stop failed");
                if (!stop.Success) return stop;
            }
            // dpkg refuses reverse dependencies and removes only this exact package. Never purge,
            // autoremove or let an APT resolver remove unrelated applications/data.
            async Task<PrivilegedOperationResult> RemoveVerifiedAsync()
            {
                var result = await RunFixedCommandAsync("/usr/bin/dpkg", ["--remove", definition.PackageName],
                    TimeSpan.FromMinutes(10), "package removal failed");
                if (!result.Success) return result;
                var (failure, removed) = await ResolveComponentPackageAsync(definition);
                return failure is not null || removed == null || removed.InstalledVersion is not null || File.Exists(definition.Executable)
                    ? Fail(65, PrivilegedProblemCode.Conflict, "package removal verification failed") : result;
            }
            var remove = change.NginxManagedStorage == true
                ? await WithNginxInventoryAsync(true, RemoveVerifiedAsync) : await RemoveVerifiedAsync();
            if (!remove.Success) return remove;
            File.Delete(PackageReceiptPath(definition));
            File.Delete(RegistrationPath(definition));
        }
        else
        {
            var updateArguments = new List<string> { "install", "--yes", "--no-remove", "--no-install-recommends", "-o", "Dpkg::Options::=--force-confold", definition.PackageName + "=" + expected!.Version };
            updateArguments.AddRange(definition.ExtraPackages);
            var install = await RunAptAsync(updateArguments, TimeSpan.FromMinutes(10), "package update failed");
            if (!install.Success) return install;
            var (failure, updated) = await ResolveComponentPackageAsync(definition);
            if (failure is not null || updated?.InstalledVersion != expected.Version
                                    || VerifiedPackageExecutable(definition) is not { } executable || !await OwnsPackageServiceAsync(definition))
                return Fail(65, PrivilegedProblemCode.Conflict, "package update identity mismatch");
            var health = definition.ComponentId switch
            {
                ComponentIds.Nginx => await RunFixedCommandAsync(executable, ["-t"], TimeSpan.FromSeconds(30), "Nginx configuration invalid"),
                ComponentIds.Squid => await RunFixedCommandAsync(executable, ["-k", "parse"], TimeSpan.FromSeconds(30), "Squid configuration invalid"),
                ComponentIds.Samba => await RunFixedCommandAsync("/usr/bin/testparm", ["-s"], TimeSpan.FromSeconds(30), "Samba configuration invalid"),
                ComponentIds.SingBox or ComponentIds.Mihomo => await RunFixedCommandAsync(executable, ["version"], TimeSpan.FromSeconds(30), "runtime version unavailable"),
                ComponentIds.Tailscale => await RunFixedCommandAsync(executable, ["version"], TimeSpan.FromSeconds(30), "Tailscale version unavailable"),
                _ => await RunFixedCommandAsync(executable, ["--version"], TimeSpan.FromSeconds(30), "version unavailable")
            };
            if (!health.Success) return health;
            if (definition.Service.Length != 0)
            {
                var boot = await RunFixedCommandAsync("/usr/bin/systemctl", [wasEnabled ? "enable" : "disable", definition.Service], TimeSpan.FromSeconds(60), "boot state restore failed");
                if (!boot.Success) return boot;
                var service = await RunFixedCommandAsync("/usr/bin/systemctl", [wasRunning ? "restart" : "stop", definition.Service], TimeSpan.FromSeconds(90), "service state restore failed");
                if (!service.Success) return service;
                var healthState = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl", ["is-active", definition.Service], "service health unavailable");
                if (wasRunning ? !healthState.Success : healthState.ExitCode != 3 || DecodeUtf8(healthState.OutputBase64) != "inactive")
                    return Fail(65, PrivilegedProblemCode.Conflict, "service health mismatch");
            }
        }
        var resultIdentity = change.Change == RuntimeChange.Update ? await VerifyInstalledPackageAsync(definition) : null;
        switch (change.Change)
        {
            case RuntimeChange.Update when resultIdentity is null:
                return Fail(65, PrivilegedProblemCode.Conflict, "updated package verification failed");
            case RuntimeChange.Update when state.Managed:
            {
                var registration = ReadPackageRegistration(definition);
                if (registration is not null)
                {
                    if (!PackageIdentityPolicy.SamePackage(registration.Identity, resultIdentity!))
                        return Fail(65, PrivilegedProblemCode.Conflict, "updated package identity changed");
                    WritePackageRegistration(definition, registration.Acknowledge(resultIdentity!));
                }
                // The receipt proves this operation's exact identity, never the externally observed one.
                WritePackageReceipt(definition, new PackageReceipt(definition.ComponentId, operationId.Value, expected!, true, resultIdentity!.ExecutableSha256));
                break;
            }
        }

        WritePackageChange(definition, pending with { Committed = true, ResultIdentity = resultIdentity });
        return await QueryComponentPackageAsync(componentId);
    }
}