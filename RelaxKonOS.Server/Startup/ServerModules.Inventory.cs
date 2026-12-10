using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Residency;

namespace RelaxKonOS.Server.Startup;

// Read-only diagnostics for operators and clients: what is listed, what would block a disable, and
// what residency state each enabled module is in. Inventory queries never load a module.
internal sealed partial class ServerModules
{
    internal static Version BundledModuleAssemblyVersion { get; } = typeof(ServerModules).Assembly.GetName().Version!;

    private static readonly Lazy<string?> HostDigest = new(() =>
    {
        var path = typeof(ServerModules).Assembly.Location;
        if (string.IsNullOrEmpty(path)) return null;
        using var file = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)).ToLowerInvariant();
    });
    /// <summary>
    /// Read-only inventory for operators and clients. It answers "what would happen if I disabled
    /// this module" using the current durable state.
    /// </summary>
    internal async Task<IReadOnlyList<ServerModuleDto>> DescribeAsync(IServiceProvider services,
        ServerModuleContext context, CancellationToken cancellationToken)
    {
        var all = _enabled.Concat(_disabled).ToArray();
        var enabled = _enabled.ToHashSet();
        // Reading residency must not load a module: the coordinator answers from its own state only.
        var residency = services.GetService(typeof(ModuleResidencyCoordinator)) as ModuleResidencyCoordinator;
        var management = services.GetService<ModuleManagementStore>();
        var managementState = management?.CaptureInventory();
        var desired = managementState?.EnabledIds ?? ConfiguredIds;
        var observedAt = DateTimeOffset.UtcNow;
        var version = BundledModuleAssemblyVersion.ToString();
        var inventory = new List<ServerModuleDto>(all.Length);
        var hosts = services.GetService<ModuleHostSupervisor>();
        var hostStatuses = hosts?.Snapshot().ToDictionary(host => host.ModuleId, StringComparer.Ordinal);
        var currentPackages = InstalledModuleStore.Read(context.ContentRootPath)
            .ToDictionary(record => record.ModuleId, StringComparer.Ordinal);
        if (all.Any(module => module is IInstalledModuleInfo && !currentPackages.ContainsKey(module.Id)))
        {
            var bundled = Catalog().ToDictionary(module => module.Id, StringComparer.Ordinal);
            all = all.Select(module => module is IInstalledModuleInfo && !currentPackages.ContainsKey(module.Id)
                    ? bundled.GetValueOrDefault(module.Id) : module)
                .OfType<IServerModule>().ToArray();
        }
        foreach (var module in all)
        {
            var isEnabled = enabled.Contains(module);
            // A disabled module cannot be holding live work: that would have failed the startup gate.
            IReadOnlyList<ServerModuleOrphanedWork> work;
            if (!isEnabled || module is not IServerModuleDeactivationGuard guard)
                work = [];
            else
            {
                try { work = await guard.InspectOrphanedWorkAsync(services, context, cancellationToken); }
                catch (Exception exception)
                {
                    // A diagnostic route must not fail because one guard is unhappy, and it must not
                    // report "safe to disable" either. Reporting the failure is the fail-closed answer.
                    work = [new ServerModuleOrphanedWork(module.Id, $"the deactivation guard failed ({exception.GetType().Name}); "
                                                                    + "treat this module as not safe to disable until the cause is understood.")];
                }
            }
            // Only an enabled dependent blocks a disable; a disabled one is already out of the process.
            var requiredBy = all
                .Where(other => enabled.Contains(other) && other.Requires.Contains(module.Id, StringComparer.Ordinal))
                .Select(other => other.Id)
                .ToArray();
            var runtime = isEnabled ? DescribeResidency(module.Id, residency) : null;
            var desiredPolicy = managementState?.Policies.GetValueOrDefault(module.Id);
            var effectivePolicy = management?.EffectivePolicies.GetValueOrDefault(module.Id);
            var recoveryRequired = QuarantinedDependencies.Contains(module.Id)
                || runtime?.BlockedBy == "module-recovery-blocked" || work.Any(item => item.RecoveryRequired);
            var installed = module as IInstalledModuleInfo;
            var host = hostStatuses?.GetValueOrDefault(module.Id);
            var fixedExecutionPackage = module.Id is Modules.TailscaleModule.ModuleId or Modules.TunnelsModule.ModuleId
                or FirewallId or GitId or DockerId or ApplicationDeploymentsId or WebServerId or CertificatesId or ProxyId;
            var package = module is InstalledIsolatedModule || fixedExecutionPackage || module.Id == DatabaseId
                ? currentPackages.GetValueOrDefault(module.Id) : null;
            var awaitingExternalPackage = package is null && installed is null && !HasBundledExecution(module.Id);
            if (management?.RecoveryMode == true && !awaitingExternalPackage)
                work = [new ServerModuleOrphanedWork(module.Id, "module-recovery-host-work-unknown")];
            var moduleVersion = awaitingExternalPackage ? null : package?.Version ?? installed?.InstalledVersion ?? version;
            var databaseReplacement = module.Id == DatabaseId && module is not InstalledIsolatedModule && package?.Runtime == "module-host";
            var executionRestart = databaseReplacement || (fixedExecutionPackage && package is not null
                && package.ArtifactSha256 != installed?.ArtifactDigest);
            var effectiveVersion = module is InstalledIsolatedModule
                ? host is { Status: "running" } ? host.Version : null
                : isEnabled ? installed?.InstalledVersion ?? version : null;
            var activePackage = package ?? (installed is null ? null : currentPackages.GetValueOrDefault(module.Id));
            ServerModuleReleaseDependencyDto[] dependencies = [];
            if (activePackage is { Quarantined: false } && activePackage.Version == effectiveVersion)
            {
                try { dependencies = InstalledModuleStore.ReadDependencyRanges(context.ContentRootPath, activePackage); }
                catch (Exception error) when (error is RelaxKonOS.ModulePackaging.ModulePackageException or IOException or UnauthorizedAccessException)
                { recoveryRequired = true; }
            }
            var capabilities = installed?.TrustState == "quarantined" || QuarantinedDependencies.Contains(module.Id) ? [] : module.Capabilities;
            inventory.Add(new ServerModuleDto(module.Id, isEnabled, capabilities, module.Requires,
                requiredBy, work.Select(item => item.Description).ToArray(),
                runtime,
                DesiredEnabled: desired.Contains(module.Id), Packaging: installed is null && package is null && !awaitingExternalPackage ? "bundled" : "independent",
                InstalledVersion: moduleVersion, DesiredVersion: moduleVersion, EffectiveVersion: effectiveVersion,
                ArtifactDigest: awaitingExternalPackage ? null : package?.ArtifactSha256 ?? installed?.ArtifactDigest ?? HostDigest.Value,
                SourceId: awaitingExternalPackage ? null : package?.SourceId ?? installed?.SourceId ?? "server-release",
                TrustState: (fixedExecutionPackage || databaseReplacement) && package is not null
                    ? package.Quarantined ? "quarantined" : "installed" : installed?.TrustState ?? "host",
                ServiceId: management?.ServiceId, ProcessGeneration: management?.ProcessGeneration,
                DesiredRevision: managementState?.Revision, EffectiveRevision: management?.EffectiveRevision,
                RestartRequired: executionRestart || desired.Contains(module.Id) != isEnabled || desiredPolicy != effectivePolicy, ObservedAt: observedAt,
                PendingOperationId: managementState?.PendingOperations.TryGetValue(module.Id, out var pendingId) == true ? pendingId : null,
                RecoveryState: management?.RecoveryMode == true ? "host-recovery" : recoveryRequired ? "required" : "none",
                ConfigurationOwner: management?.Writable == true ? "managed" : "deployment",
                ConfigurationWritable: management?.Writable == true,
                AllowedActions: management?.Admissions(module is IServerModuleResidency, runtime, desired.Contains(module.Id), recoveryRequired,
                    host is not null, requiredBy.Length > 0,
                    installed is not null, isEnabled, all.Any(other => other.Id != module.Id && other.Requires.Contains(module.Id)
                        && (other is IInstalledModuleInfo || currentPackages.ContainsKey(other.Id) || HasBundledExecution(other.Id))),
                    awaitingExternalPackage), Name: ConfigurationName(module.Id),
                Rid: RelaxKonOS.ModulePackaging.ModulePackagePlatform.CurrentRid,
                HostApiRequirement: version,
                ResourceReleaseLevel: host is not null ? "process" : module is IServerModuleResidency ? "objects" : "none",
                DesiredResidencyPolicy: desiredPolicy, EffectiveResidencyPolicy: effectivePolicy,
                CapabilityContractVersions: module.CapabilityContractVersions) { Dependencies = dependencies });
        }
        return inventory;
    }

    internal string? FindMissingExecutionPackage() => _enabled
        .FirstOrDefault(module => module is not IInstalledModuleInfo && !HasBundledExecution(module.Id))?.Id;

    private static bool HasBundledExecution(string moduleId) => moduleId switch
    {
        ApplicationDeploymentsId => RelaxKonOS.Server.ApplicationDeployments.ApplicationArchiveExecution.BundledAvailable,
        GitId => RelaxKonOS.Server.Git.CollectibleGitExecution.BundledAvailable,
        DockerId => RelaxKonOS.Server.Docker.DockerComposeExecution.BundledAvailable,
        DatabaseId => RelaxKonOS.Server.Databases.BundledDatabaseExecution.BundledAvailable,
        SystemPerformanceId => RelaxKonOS.Server.SystemPerformance.BundledPerformanceSource.BundledAvailable,
        TerminalId => RelaxKonOS.Server.Terminal.BundledTerminalPtyFactory.BundledAvailable,
        CertificatesId => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Certificates", Certificate.AcmeExecution.AssemblyFile)),
        WebServerId => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "WebServer", WebServer.WebServerExecutionCode.AssemblyFile)),
        ProxyId => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Proxy", Proxy.ProxyExecutionLoadContext.AssemblyFile)),
        FirewallId => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Firewall", Firewall.CollectibleFirewallExecution.AssemblyFile)),
        Modules.TailscaleModule.ModuleId => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Tailscale", Tailscale.CollectibleTailscaleExecution.AssemblyFile)),
        Modules.TunnelsModule.ModuleId => File.Exists(Path.Combine(AppContext.BaseDirectory, "Modules", "Tunnels", Tunnels.CollectibleTunnelExecution.AssemblyFile)),
        _ => true,
    };

    /// <summary>
    /// Residency as the process sees it. A module without a release boundary is reported as
    /// <c>resident</c> instead of an empty object: "not releasable" is a fact, not an unknown.
    /// </summary>
    private static ServerModuleResidencyDto DescribeResidency(string moduleId, ModuleResidencyCoordinator? residency)
    {
        var snapshot = residency?.Describe(moduleId) ?? ModuleResidencySnapshot.Resident(moduleId);
        return new ServerModuleResidencyDto(
            snapshot.State.ToString().ToLowerInvariant(),
            snapshot.Releasable,
            snapshot.Strategy.ToString(),
            (int)snapshot.IdleGracePeriod.TotalSeconds,
            snapshot.ActiveLeases,
            snapshot.LastUsedAt,
            snapshot.LastWakeMilliseconds,
            snapshot.BlockedBy,
            snapshot.Failure,
            snapshot.LastReleasedAt);
    }

    /// <summary>
    /// The deactivation gate. A module that owns durable work is asked what it would leave unresolved
    /// while it is not part of this process; anything still queued, running or unknown stops startup
    /// with the operation IDs an operator needs. This deliberately has no override: recovering or
    /// finishing the work is the only way past it, and clearing a ledger to satisfy the gate would be
    /// exactly the silent data loss this design forbids.
    /// </summary>
    internal async Task ValidateDeactivationAsync(IServiceProvider services, ServerModuleContext context,
        CancellationToken cancellationToken)
    {
        var orphaned = new List<ServerModuleOrphanedWork>();
        foreach (var module in _disabled.OfType<IServerModuleDeactivationGuard>())
            orphaned.AddRange(await module.InspectDisabledStartupAsync(services, context, cancellationToken));

        if (orphaned.Count == 0) return;
        var details = string.Join(" ", orphaned.Select(item => $"({item.ModuleId}) {item.Description}"));
        var modules = string.Join(", ", orphaned.Select(item => item.ModuleId).Distinct(StringComparer.Ordinal));
        throw new InvalidOperationException(
            $"Refusing to start with unresolved durable work because {modules} is disabled: {details} " +
            "Re-enable the module, let it reconcile or finish the operation through its normal recovery entry, then disable it again.");
    }
}
