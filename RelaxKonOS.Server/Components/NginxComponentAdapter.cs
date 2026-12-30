using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Installations;

namespace RelaxKonOS.Server.Components;

/// <summary>
/// Nginx is installed differently per platform and is not a ledgered runtime, so this adapter never
/// reuses the archive lifecycle. On Linux it freezes the distribution package the host's own package
/// manager resolves and can install exactly that identity through the Web Server application's own
/// managed-install flow. On Windows the declared mode is a managed archive, which this build does not
/// implement, and it says so instead of offering the Linux path.
/// </summary>
internal sealed class NginxComponentAdapter(IPrivilegedNginxOperations nginx, NginxWebServerManager manager,
    IPrivilegedOperationTransport helper, IRuntimeDownloadProxyProvider downloadProxy) : IComponentLifecycleAdapter
{
    private const string Linux = "linux";
    private const string Windows = "windows";

    public string ComponentId => ComponentIds.Nginx;

    public IReadOnlyList<ComponentModeSupport> Modes => DeclaredModes;

    /// <summary>What this build can do for nginx on this host, decided without touching the host.</summary>
    internal static IReadOnlyList<ComponentModeSupport> DeclaredModes { get; } = OperatingSystem.IsWindows()
        ? [new ComponentModeSupport(ComponentSourceMode.ManagedArchive, Windows, true, null)]
        : [new ComponentModeSupport(ComponentSourceMode.SystemPackage, Linux, true, null, "apt")];

    public async Task<ComponentObservationFacts> ReadFactsAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            var result = await helper.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxArchiveQuery), ct);
            if (!result.Success || result.ComponentArchive is not { } archive)
                return new ComponentObservationFacts(ComponentId, null, Modes, [ComponentProblemCodes.StateUnavailable]).From("nginxArchive");
            var observed = MapArchive(archive, Environment.MachineName,
                System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant());
            var revision = ComponentRevision.Of(archive.Releases.Select(pin => pin.ReleaseId + "|" + pin.SourceUri).ToArray());
            var facts = new ComponentObservationFacts(ComponentId, observed, Modes, [], archive.Releases, revision, archive.CommittedOperationId).From("nginxArchive");
            if (archive.Installed) return facts;
            var candidates = await manager.ListIntegrationCandidatesAsync(ct);
            return facts with
            {
                State = candidates.Count == 0 ? observed : observed with { Ownership = RuntimeOwnership.External },
                Sources = [.. facts.Sources, new("integrationCandidates", RelaxKonOS.Protocol.Common.ObservationSourceStatus.Succeeded, [])]
            };
        }
        if (!OperatingSystem.IsLinux())
            return new ComponentObservationFacts(ComponentId, null, [], [ComponentProblemCodes.PlatformUnsupported]).From("systemPackage");
        try
        {
            var resolution = await ResolveAsync(ct);
            return new HostPackageComponentAdapter(ComponentId, helper).PackageFacts(resolution);
        }
        catch (ComponentLifecycleException ex) { return new ComponentObservationFacts(ComponentId, null, Modes, [ex.ProblemCode]).From("systemPackage"); }
        catch (RuntimeLifecycleException) { return new ComponentObservationFacts(ComponentId, null, Modes, [ComponentProblemCodes.StateUnavailable]).From("systemPackage"); }
    }

    /// <summary>
    /// Package operations are frozen against host resolution. Update and removal
    /// use the package transaction and its durable operation receipt.
    /// </summary>
    public async Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct)
    {
        if (!string.Equals(request.ComponentId, ComponentId, StringComparison.Ordinal))
            throw new ComponentLifecycleException(ComponentProblemCodes.UnknownComponent);
        if (OperatingSystem.IsWindows())
        {
            var view = await ReadFactsAsync(ct);
            if (view.State is not { } windowsState) return new ComponentPlanResult(null, null, null, [ComponentProblemCodes.StateUnavailable], []);
            var problems = new List<string>();
            if (request.HostId != windowsState.HostId || string.IsNullOrWhiteSpace(request.IdempotencyKey)) problems.Add(ComponentProblemCodes.RequestInvalid);
            if (request.Mode != ComponentSourceMode.ManagedArchive) problems.Add(ComponentProblemCodes.SourceModeUnsupported);
            if (request.Change != RuntimeChange.Install) problems.Add(ComponentProblemCodes.ExecutionUnavailable);
            if (windowsState.Ownership != RuntimeOwnership.Absent) problems.Add(ComponentProblemCodes.PackageAlreadyInstalled);
            if (windowsState.RecoveryRequired) problems.Add(ComponentProblemCodes.RecoveryRequired);
            if (request.ExpectedRevision != windowsState.Revision || request.ExpectedSourceRevision != view.PinRevision)
                problems.Add(ComponentProblemCodes.StateRevisionConflict);
            if (request.ExpectedTrustRevision != 0 || !request.KeepData
                || request.ReleaseId is not null && request.SourceId != "host-pins") problems.Add(ComponentProblemCodes.RequestInvalid);
            var pin = view.PinnedArchives?.SingleOrDefault(pin => pin.ReleaseId == request.ReleaseId && pin.Version == request.RequestedVersion);
            if (pin is null) problems.Add(view.PinnedArchives is not { Count: > 0 }
                ? ComponentProblemCodes.HostPolicyRequired : ComponentProblemCodes.PackageUnresolved);
            return new ComponentPlanResult(request, windowsState, pin is null ? null : ComponentFrozenTarget.FromPin(pin), problems, []);
        }
        if (!OperatingSystem.IsLinux())
            return new ComponentPlanResult(null, null, null, [OperatingSystem.IsWindows()
                ? ComponentProblemCodes.ExecutionUnavailable : ComponentProblemCodes.PlatformUnsupported], []);
        if (request.Mode != ComponentSourceMode.SystemPackage)
            return new ComponentPlanResult(null, null, null, [ComponentProblemCodes.SourceModeUnsupported], []);
        if (request.Change == RuntimeChange.Configure || string.IsNullOrWhiteSpace(request.IdempotencyKey)
            || request.IdempotencyKey.Length > 128
            || request.SourceId is { } sourceId && !RuntimeValidation.Identifier(sourceId))
            return new ComponentPlanResult(null, null, null, [ComponentProblemCodes.RequestInvalid], []);

        var state = await ReadStateAsync(ct);
        if (!string.IsNullOrWhiteSpace(request.HostId) && !string.Equals(request.HostId, state.HostId, StringComparison.Ordinal))
            return new ComponentPlanResult(null, state, null, [ComponentProblemCodes.RequestInvalid], []);
        return NginxPackagePlan.Evaluate(request, state, await ResolveAsync(ct), executionAvailable: true);
    }

    /// <summary>
    /// Installs the identity that was frozen and shown. The host is measured again first: a revision,
    /// candidate, repository or digest that moved since the plan refuses the whole call, and the
    /// Helper re-resolves independently before it touches the package manager.
    /// </summary>
    public async Task<ComponentExecutionResult> ExecuteAsync(ComponentExecuteRequest request, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            var progress = InstallationExecutionContext.Progress.Value;
            if (progress is null || request.ComponentId != ComponentId || request.Expected?.Pin is not { } windowsExpected)
                return Failed(ComponentProblemCodes.ExecutionNotRequested, null);
            var plan = await PlanAsync(request.Request, ct);
            if (!plan.Allowed || plan.Target?.Pin is not { } current || current.ReleaseId != windowsExpected.ReleaseId
                || current.Sha256 != windowsExpected.Sha256 || current.Version != windowsExpected.Version || current.SourceUri != windowsExpected.SourceUri
                || current.Rid != windowsExpected.Rid || current.Format != windowsExpected.Format || current.MaximumBytes != windowsExpected.MaximumBytes
                || !current.AffectedComponents.SequenceEqual(windowsExpected.AffectedComponents))
                return Failed(ComponentProblemCodes.PackageExpectationChanged, null);
            await progress.ReportAsync(new InstallationProgress(RelaxKonOS.Protocol.Installations.InstallationStage.Installing, Cancellable: false), ct);
            var installed = await helper.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxArchiveInstall,
                ArchiveExpectation: windowsExpected, OperationId: progress.OperationId, DownloadProxy: await downloadProxy.ResolveAsync(ct)), CancellationToken.None);
            var observed = await helper.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxArchiveQuery), CancellationToken.None);
            if (!installed.Success || observed.ComponentArchive is not { Managed: true, RecoveryRequired: false } windowsResult
                || windowsResult.CommittedOperationId != progress.OperationId || windowsResult.Version != windowsExpected.Version)
                return Failed(ComponentProblemCodes.InstallFailed, null);
            return new ComponentExecutionResult(ComponentId, ComponentExecutionOutcome.Succeeded, [], [],
                MapArchive(windowsResult, Environment.MachineName, System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()), windowsResult.Version);
        }
        if (OperatingSystem.IsLinux() && request.Request.Change == RuntimeChange.Uninstall)
        {
            // The package adapter rechecks the frozen package, lock and operation
            // receipt. Release only the marker held across that exact transaction.
            var root = manager.ManagedStorageRoot;
            using var marker = NginxPackageMarker.Acquire(root);
            if (marker == null && !NginxManagedPaths.MarkerAbsent(Path.Combine(root, NginxManagedPaths.MarkerName)))
                return Failed(ComponentProblemCodes.PackageExpectationChanged, "webserver.configuration_changed");
            var removal = await new HostPackageComponentAdapter(ComponentId, helper,
                marker != null && root == LinuxNginxRetention.DefaultRoot).ExecuteAsync(request, ct);
            if (removal.Outcome == ComponentExecutionOutcome.Succeeded && marker != null &&
                (LinuxNginxRetention.BinaryPresent() || !marker.Release()))
                return Failed(ComponentProblemCodes.RecoveryRequired, "webserver.configuration_changed");
            return removal;
        }
        if (OperatingSystem.IsLinux() && request.Request.Change == RuntimeChange.Update)
            return await new HostPackageComponentAdapter(ComponentId, helper).ExecuteAsync(request, ct);
        if (NginxPackagePlan.PrecheckExecute(request, OperatingSystem.IsLinux()) is { } refused) return refused;
        var expected = request.Expected!.Package!;
        var state = await ReadStateAsync(ct);
        if (NginxPackagePlan.PrecheckFrozen(request, state, await ResolveAsync(ct)) is { } moved) return moved;

        WebServerOperationResult result;
        try { result = await manager.InstallComponentPackageAsync(expected, ct); }
        catch (RuntimeLifecycleException) { return Failed(ComponentProblemCodes.InstallFailed, null); }
        catch (UnauthorizedAccessException) { return Failed(ComponentProblemCodes.InstallFailed, "webserver.install_elevation_required"); }
        catch (IOException) { return Failed(ComponentProblemCodes.InstallFailed, "webserver.install_layout_invalid"); }

        var after = await ReadStateAsync(ct);
        if (result.ProblemCode.Length > 0)
            return new ComponentExecutionResult(ComponentId, ComponentExecutionOutcome.Failed, [ComponentProblemCodes.InstallFailed],
                [ComponentProblemCodes.RollbackUnsupported], after, after.ActiveVersion, result.ProblemCode);
        // The Helper already compared the installed version; this is the Server's own independent look.
        if (!string.Equals(after.ActiveVersion, expected.Version, StringComparison.Ordinal))
            return new ComponentExecutionResult(ComponentId, ComponentExecutionOutcome.Failed, [ComponentProblemCodes.InstalledVersionMismatch],
                [ComponentProblemCodes.RollbackUnsupported], after, after.ActiveVersion, null);
        return new ComponentExecutionResult(ComponentId, ComponentExecutionOutcome.Succeeded, [], [ComponentProblemCodes.RollbackUnsupported],
            after, after.ActiveVersion);
    }

    internal static ComponentState MapArchive(ComponentArchiveHostSnapshot archive, string hostId, string architecture) =>
        new(ComponentIds.Nginx, hostId, ComponentRevision.Of(archive.Installed.ToString(), archive.Managed.ToString(),
            archive.Version, archive.CommittedOperationId?.ToString(), archive.RecoveryRequired.ToString()),
            archive.Managed ? RuntimeOwnership.Managed : archive.Installed ? RuntimeOwnership.External : RuntimeOwnership.Absent,
            ComponentSourceMode.ManagedArchive, new RuntimeTarget("windows", architecture, null, null, RuntimeInstallMode.Archive, "scm"),
            archive.Version, archive.RecoveryRequired);

    private ComponentExecutionResult Failed(string problem, string? detail) =>
        new(ComponentId, ComponentExecutionOutcome.Failed, [problem], [ComponentProblemCodes.RollbackUnsupported],
            null, null, detail);

    private async Task<ComponentState> ReadStateAsync(CancellationToken ct)
    {
        var resolution = await ResolveAsync(ct);
        return new HostPackageComponentAdapter(ComponentId, helper).Map(resolution);
    }

    private async Task<ComponentPackageResolution> ResolveAsync(CancellationToken ct)
    {
        var result = await nginx.QueryPackageAsync(ct);
        if (!result.Success && result.ProblemCode == PrivilegedProblemCode.UnsupportedOperation)
            throw new ComponentLifecycleException(OperatingSystem.IsLinux()
                ? ComponentProblemCodes.StateUnavailable : ComponentProblemCodes.PlatformUnsupported);
        if (!result.Success || result.ComponentPackage is not { } resolution)
            throw new ComponentLifecycleException(ComponentProblemCodes.PackageIndexUnavailable);
        if (!string.Equals(resolution.PackageName, AptPackageResolution.PackageName, StringComparison.Ordinal))
            throw new ComponentLifecycleException(ComponentProblemCodes.PackageUnresolved);
        return resolution;
    }
}
