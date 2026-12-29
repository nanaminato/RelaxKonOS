using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

/// <summary>Production composition for the one Helper-owned mihomo installation.</summary>
internal sealed class MihomoRuntimeLifecycle(string root, RuntimeArchiveStateStore states, RuntimeSourceStore sources,
    IMihomoArchiveHost host, Action<string> protect, IRuntimeDependencyEnvironment? environment = null,
    IRuntimeArchiveTransport? transport = null, string? resourceDirectory = null,
    IReadOnlyList<MihomoGeoDataFile>? resourceFiles = null, Action<string>? verifyExisting = null)
{
    // Requirements are measured by the Host, never declared by the catalog publisher.
    private readonly IRuntimeDependencyEnvironment _environment = environment ?? new HostDependencyEnvironment();

    internal static MihomoRuntimeLifecycle Create()
    {
        if (!OperatingSystem.IsLinux()) throw new RuntimePolicyException("runtime.platform_unsupported");
        return new MihomoRuntimeLifecycle(LinuxMihomoArchiveHost.Root,
            new RuntimeArchiveStateStore(Path.Combine(LinuxMihomoArchiveHost.Root, "state"), RuntimeSourceProtection.Protect),
            RuntimeSourceProtection.Store(), new LinuxMihomoArchiveHost(), RuntimeSourceProtection.Protect);
    }

    internal async Task<PrivilegedOperationResult> RunDirectServiceAsync(Func<Task<PrivilegedOperationResult>> execute)
    {
        RuntimeArchiveStateStore.Session session;
        try { session = states.Acquire(); }
        catch (Exception error) when (error is RuntimePolicyException or IOException or UnauthorizedAccessException)
        { return DirectServiceConflict(); }
        using (session)
        {
            if (session.State is { } state && (state.Installation.HostId != HostIdentity()
                || state.Installation.RuntimeId != "mihomo" || HasPending(state) || state.Active is not null
                || state.ActiveMihomoTun is not null || state.PendingMihomoTunStart is not null || state.PendingMihomoTunStop is not null
                || state.Installation.Ownership is RuntimeOwnership.Managed or RuntimeOwnership.Unknown))
                return DirectServiceConflict();
            try { await LinuxMihomoArchiveHost.VerifyDirectServiceAsync(); }
            catch (Exception error) when (error is RuntimePolicyException or IOException or UnauthorizedAccessException)
            { return DirectServiceConflict(); }
            return await execute();
        }
    }

    private static PrivilegedOperationResult DirectServiceConflict() =>
        new(false, 1, Error: "Mihomo fixed service ownership requires the original archive owner.", ProblemCode: PrivilegedProblemCode.Conflict);

    internal async Task<MihomoRuntimeResponsibility> QueryResponsibilityAsync(CancellationToken ct)
    {
        // This admission check must not initialize an installation ledger or recover a transaction.
        using var session = states.Acquire();
        if (session.State is { } state)
        {
            if (state.Installation.HostId != HostIdentity() || state.Installation.RuntimeId != "mihomo")
                throw new RuntimePolicyException("runtime.installation_mismatch");
            var pending = state.Pending?.OperationId ?? state.Removal?.OperationId ?? state.Configuration?.OperationId
                ?? state.PendingMihomoTunStart?.OperationId ?? state.PendingMihomoTunStop?.OperationId;
            if (pending is not null || state.ActiveMihomoTun is { })
                return new MihomoRuntimeResponsibility(pending, state.ActiveMihomoTun?.OperationId);
            if (state.Installation.RecoveryRequired || state.Installation.Ownership == RuntimeOwnership.Unknown)
                throw new RuntimePolicyException("runtime.state_unknown");
            if (state.Active is not null)
            {
                var service = await host.ObserveAsync(ct);
                if (!service.Exists || !service.Owned || service.TunOperation is not null)
                    throw new RuntimePolicyException("runtime.state_unknown");
                return new MihomoRuntimeResponsibility(null, null);
            }
        }
        if (session.State?.ConfigurationIdentity is null && (Path.Exists(Path.Combine(root, "active.yaml"))
            || Path.Exists(Path.Combine(root, "mihomo")) || Path.Exists(Path.Combine(root, "installed.json"))))
            throw new RuntimePolicyException("runtime.state_unknown");
        await LinuxMihomoArchiveHost.VerifyDirectServiceAsync();
        return new MihomoRuntimeResponsibility(null, null);
    }

    internal async Task<RuntimeInstallationSnapshot> QueryAsync(CancellationToken ct, Guid? receiptOperationId = null,
        bool includeEnvironment = false)
    {
        var state = await EnsureStateAsync(ct);
        var receipt = state.Receipts.FirstOrDefault(r => r.OperationId == receiptOperationId);
        var launch = state.MihomoTunStarts.FirstOrDefault(item => item.OperationId == receiptOperationId);
        var stop = state.MihomoTunStops.FirstOrDefault(item => item.OperationId == receiptOperationId);
        var action = ReadTunActionReceipt(state, launch, stop);
        var observation = HasPending(state) ? (state.Installation, (string?)null, (bool?)null)
            : await ObserveInstallationAsync(state, ct);
        var verified = observation.Item1.Ownership == RuntimeOwnership.Managed;
        return new RuntimeInstallationSnapshot(observation.Item1, verified ? state.Active?.MeasuredVersion : null, verified ? state.Active?.RevisionId : null, state.ConfigurationIdentity,
            state.Pending?.OperationId ?? state.Removal?.OperationId ?? state.Configuration?.OperationId
                ?? state.PendingMihomoTunStart?.OperationId ?? state.PendingMihomoTunStop?.OperationId,
            state.Pending?.Stage ?? state.Removal?.Stage ?? state.Configuration?.Stage
                ?? (state.PendingMihomoTunStart is null && state.PendingMihomoTunStop is null ? null : InstallationStage.Interrupted),
            state.Pending?.RecoveryProblemCode ?? state.Pending?.ProblemCode
                ?? state.Removal?.RecoveryProblemCode ?? state.Removal?.ProblemCode
                ?? state.Configuration?.RecoveryProblemCode ?? state.Configuration?.ProblemCode ?? observation.Item2,
            receipt is not null ? new RuntimeSwitchResult(receipt.OperationId, receipt.Outcome, receipt.ProblemCode)
                : action is null ? null : new RuntimeSwitchResult(action.OperationId, action.Outcome,
                    action.Outcome == RuntimeSwitchOutcome.Succeeded ? null
                        : stop is null ? "runtime.network_start_unconfirmed" : "runtime.network_stop_unconfirmed"),
            state.Revisions.Select(r => new RuntimeInstalledRelease(r.RevisionId, r.Release.ReleaseId, r.MeasuredVersion)).ToArray(),
            includeEnvironment ? RuntimeDependencyProbe.Environment(_environment, root) : null, states.ReadCommittedWitness(state, receipt),
            verified && !HasPending(state) ? state.ActiveMihomoTun?.OperationId : null, observation.Item3, action);
    }

    private static MihomoTunActionReceipt? ReadTunActionReceipt(RuntimeArchiveState state, RuntimeMihomoTunStart? launch,
        RuntimeMihomoTunStop? stop)
    {
        if (stop is not null)
            return new MihomoTunActionReceipt(stop.OperationId, stop.PublicationId, stop.TargetExecutionId, MihomoTunActionKind.Stop,
                stop.Confirmed ? RuntimeSwitchOutcome.Succeeded : RuntimeSwitchOutcome.RecoveryRequired);
        if (launch is null) return null;
        var target = state.MihomoTunStarts.TakeWhile(item => item.OperationId != launch.OperationId)
            .LastOrDefault(item => item.PublicationId == launch.PublicationId)?.OperationId ?? launch.PublicationId;
        return new MihomoTunActionReceipt(launch.OperationId, launch.PublicationId, target, launch.Restart ? MihomoTunActionKind.Restart : MihomoTunActionKind.Start,
            launch.Stage == RuntimeMihomoTunStartStage.Succeeded ? RuntimeSwitchOutcome.Succeeded : RuntimeSwitchOutcome.RecoveryRequired);
    }

    internal async Task<RuntimePlanResult> PlanAsync(string sourceId, RuntimePlanRequest request, CancellationToken ct)
    {
        await EnsureStateAsync(ct);
        using var session = states.Acquire();
        var state = session.State!;
        if (HasPending(state)) return new RuntimePlanResult(null, ["runtime.recovery_required"]);
        if (state.ActiveMihomoTun is { } tun)
        {
            if (state.PendingMihomoTunStart is not null || state.PendingMihomoTunStop is not null)
                return new RuntimePlanResult(null, ["runtime.recovery_required"]);
            if (request.Change != RuntimeChange.Uninstall) return new RuntimePlanResult(null, ["runtime.network_lifecycle_unverified"]);
            if (!OperatingSystem.IsLinux() || host is not LinuxMihomoArchiveHost linux)
                return new RuntimePlanResult(null, ["runtime.network_platform_unsupported"]);
            try { await linux.ReadCommittedTunIntentAsync(tun, state.Installation, state.CurrentMihomoTunExecution!.Value, stopped: true, ct); }
            catch (RuntimePolicyException error) { return new RuntimePlanResult(null, [error.ProblemCode]); }
        }
        var observation = await ObserveInstallationAsync(state, ct);
        // Non-managed ownership can change outside RelaxKonOS. Reconcile only proven service absence or
        // external ownership under the instance lock, never adopt files or a service as managed. Advancing
        // the revision invalidates any plan made against the previous observation.
        if (state.Active is null && observation.Installation.Ownership is RuntimeOwnership.Absent or RuntimeOwnership.External
            && state.Installation.Ownership != observation.Installation.Ownership)
        {
            session.Save(state with { Installation = observation.Installation with
                { StateRevision = checked(state.Installation.StateRevision + 1) } });
            state = session.State!;
        }
        if (observation.Problem is { } problem) return new RuntimePlanResult(null, [problem]);
        return Plan(sourceId, request, state);
    }

    private static bool HasPending(RuntimeArchiveState state) => state.Pending is not null || state.Removal is not null
        || state.Configuration is not null || state.Installation.RecoveryRequired;

    private async Task<(RuntimeInstallation Installation, string? Problem, bool? TunRunning)> ObserveInstallationAsync(RuntimeArchiveState state, CancellationToken ct)
    {
        try
        {
            if (state.PendingMihomoTunStart is not null)
                throw new RuntimePolicyException("runtime.network_start_unconfirmed");
            if (state.PendingMihomoTunStop is not null)
                throw new RuntimePolicyException("runtime.network_stop_unconfirmed");
            MihomoServiceObservation service;
            bool? tunRunning = null;
            if (state.ActiveMihomoTun is { } tun)
            {
                if (!OperatingSystem.IsLinux() || host is not LinuxMihomoArchiveHost linux)
                    throw new RuntimePolicyException("runtime.network_checkpoint_conflict");
                service = await linux.ObserveCommittedTunAsync(tun, state.Installation, state.CurrentMihomoTunExecution!.Value, ct);
                tunRunning = service.Running;
            }
            else service = await host.ObserveAsync(ct);
            if (service.TunOperation != state.CurrentMihomoTunExecution)
                throw new RuntimePolicyException("runtime.network_checkpoint_conflict");
            if (state.Active is null)
            {
                if (service.Exists) return (state.Installation with { Ownership = RuntimeOwnership.External }, "runtime.external_installation", null);
                switch (state.ConfigurationIdentity)
                {
                    case { } retained when Convert.ToHexString(SHA256.HashData(
                        await MihomoArchiveAdapter.ReadConfigurationAsync(Path.Combine(root, "active.yaml"), ct))) != retained:
                        throw new RuntimePolicyException("runtime.configuration_drift");
                    // Retained published configuration is owned data, not an unknown flat installation.
                    case null when (File.Exists(Path.Combine(root, "active.yaml"))
                                    || File.Exists(Path.Combine(root, "mihomo")) || File.Exists(Path.Combine(root, "installed.json"))):
                        return (state.Installation with { Ownership = RuntimeOwnership.Unknown }, "runtime.state_unknown", null);
                    default:
                        return (state.Installation with { Ownership = RuntimeOwnership.Absent }, null, null);
                }
            }
            var active = state.Active;
            var binary = Path.Combine(root, "versions", active.RevisionId.ToString("N"), active.Release.Artifact.EntryPoint);
            var data = Path.Combine(root, "data", active.RevisionId.ToString("N"));
            if (!service.Owned) return (state.Installation with { Ownership = RuntimeOwnership.External }, "runtime.external_installation", null);
            if (!service.Exists || service.BootEnabled is null || !MihomoArchiveAdapter.SamePath(service.Executable, binary)
                || !MihomoArchiveAdapter.SamePath(service.DataDirectory, data))
                return (state.Installation with { Ownership = RuntimeOwnership.Unknown }, "runtime.state_unknown", null);
            RuntimeSourceStore.RequireNoLinks(data);
            if (!Directory.Exists(data)) throw new RuntimePolicyException("runtime.data_snapshot_missing");
            foreach (var file in active.Release.Artifact.Layout.Files)
            {
                var path = Path.Combine(root, "versions", active.RevisionId.ToString("N"), file.Path);
                RuntimeSourceStore.RequireNoLinks(path);
                await MihomoRuntimeData.RequireRegularFileAsync(path, "runtime.installed_file_drift", ct);
                if (OperatingSystem.IsLinux() && file.Executable && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) == 0)
                    throw new RuntimePolicyException("runtime.installed_file_drift");
                await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length != file.Length || !Convert.ToHexString(await SHA256.HashDataAsync(input, ct)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new RuntimePolicyException("runtime.installed_file_drift");
            }
            var identity = MihomoArchiveAdapter.Hash(await MihomoArchiveAdapter.ReadConfigurationAsync(Path.Combine(root, "active.yaml"), ct));
            if (identity != state.ConfigurationIdentity || service.Running && service.AppliedConfigurationIdentity != identity)
                throw new RuntimePolicyException("runtime.configuration_drift");
            return (state.Installation, null, tunRunning);
        }
        catch (RuntimePolicyException ex)
        {
            return (state.Installation with { Ownership = ex.ProblemCode == "runtime.external_installation" ? RuntimeOwnership.External : RuntimeOwnership.Unknown }, ex.ProblemCode, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return (state.Installation with { Ownership = RuntimeOwnership.Unknown }, "runtime.state_unknown", null); }
    }

    private RuntimePlanResult Plan(string sourceId, RuntimePlanRequest request, RuntimeArchiveState state)
    {
        // Removal must stay possible when the source has expired or been revoked: it needs no release.
        if (request.Change == RuntimeChange.Uninstall)
            return RuntimePlanning.Create(request, state.Installation,
                new RuntimeSourceIdentity(sourceId, string.Empty, false, RuntimeTrust.Unconfirmed, 0),
                new RuntimeCatalog(sourceId, 0, 0, DateTimeOffset.MaxValue, true, []), 0, DateTimeOffset.UtcNow, dependencies: null);
        var source = sources.Read(sourceId) ?? throw new RuntimePolicyException("runtime.source_not_found");
        if (source.Source.RuntimeId != "mihomo") throw new RuntimePolicyException("runtime.source_invalid");
        var catalog = source.Cached?.Catalog ?? throw new RuntimePolicyException("runtime.catalog_missing");
        // Measure the requested release itself; an unresolved release id must not silently skip the probe.
        var requested = catalog.Releases.SingleOrDefault(r => r.ReleaseId == request.ReleaseId);
        var dependencies = requested is null ? null
            : RuntimeDependencyProbe.For(MihomoArchiveAdapter.Requirements(requested), _environment, root);
        var result = RuntimePlanning.Create(request, state.Installation,
            new RuntimeSourceIdentity(source.Source.SourceId, source.Source.Publisher, source.Source.Enabled, RuntimeTrust.Confirmed, source.Source.TrustRevision),
            catalog, source.History.HighWater, DateTimeOffset.UtcNow, dependencies);
        if (result.Plan?.Release is { } release && request.Change == RuntimeChange.Update && state.Active is { } current
            && MihomoNativeValidation.UpdateProblem(current.MeasuredVersion, release.OriginalVersion) is { } problem)
            return new RuntimePlanResult(null, [problem], dependencies);
        return result;
    }

    internal async Task<RuntimeSwitchResult> ExecuteAsync(Guid operationId, RuntimeChangePlan plan,
        RuntimeAuthorizationChannel channel, CancellationToken ct, RuntimeStageReporter? progress = null,
        RuntimeDownloadProxy? downloadProxy = null)
    {
        // The channel descriptor never enters a frozen plan, durable journal, or idempotency hash.
        if (channel.OperationId != operationId || channel.RuntimeId != "mihomo")
            throw new RuntimePolicyException("runtime.authorization_unavailable");
        await EnsureStateAsync(ct);
        // A cancellation request arrives through a second Helper process and is carried into preparation by
        // this token. The transaction itself decides when it is too late to honour it.
        using var cancellation = RuntimeCancellation.Watch(root, operationId, ct);
        // Removal never reads published credentials, so it does not depend on a live authorization channel.
        return plan.Request.Change == RuntimeChange.Uninstall
            ? await Removal(channel, progress).ExecuteAsync(operationId, plan, cancellation.Token)
            : await Switch(channel, progress, plan.Request.Change == RuntimeChange.Install ? plan : null, downloadProxy)
                .ExecuteAsync(operationId, plan, cancellation.Token);
    }

    /// <summary>
    /// Records a cancellation request for one transaction. It reads no state and takes no instance lock, so it
    /// still works while the transaction owns both; the operation's own receipt stays the only authority on
    /// whether the request was early enough to change the outcome.
    /// </summary>
    internal RuntimeCancelRequestResult CancelRequest(Guid operationId)
    {
        if (operationId == Guid.Empty) throw new RuntimePolicyException("runtime.operation_id_invalid");
        RuntimeCancelChannel.Request(root, operationId);
        return new RuntimeCancelRequestResult(operationId, true);
    }

    internal async Task<RuntimeSwitchResult> ConfigureAsync(Guid operationId, RuntimeConfigurationPlan plan,
        RuntimeAuthorizationChannel channel, CancellationToken ct, RuntimeStageReporter? progress = null)
    {
        if (channel.OperationId != operationId || channel.RuntimeId != "mihomo")
            throw new RuntimePolicyException("runtime.authorization_unavailable");
        await EnsureStateAsync(ct);
        using var cancellation = RuntimeCancellation.Watch(root, operationId, ct);
        return await Configuration(channel, progress).ExecuteAsync(operationId, plan, cancellation.Token);
    }

    internal async Task<RuntimeSwitchResult> StopCommittedTunAsync(Guid operationId, Guid publicationId, CancellationToken ct,
        RuntimeStageReporter? progress = null)
    {
        await EnsureStateAsync(ct);
        using var session = states.Acquire();
        var state = session.State!;
        var stop = state.MihomoTunStops.SingleOrDefault(item => item.OperationId == operationId);
        if (state.Receipts.Any(item => item.OperationId == operationId) || state.MihomoTunStarts.Any(item => item.OperationId == operationId)
            || stop is not null && stop.PublicationId != publicationId)
            throw new RuntimePolicyException("runtime.idempotency_conflict");
        if (stop is { Confirmed: true }) return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Succeeded, null);
        if (HasPending(state) || state.PendingMihomoTunStart is not null
            || state.PendingMihomoTunStop is { } pending && pending.OperationId != operationId)
            throw new RuntimePolicyException("runtime.recovery_required");
        if (state.ActiveMihomoTun is not { } ownership || ownership.OperationId != publicationId)
            throw new RuntimePolicyException("runtime.recovery_target_conflict");
        if (!OperatingSystem.IsLinux() || host is not LinuxMihomoArchiveHost linux)
            throw new RuntimePolicyException("runtime.network_platform_unsupported");
        var firstDispatch = stop is null;
        if (stop is null)
        {
            if (state.MihomoTunStops.Length == 256) throw new RuntimePolicyException("runtime.transaction_state_limit");
            var target = state.CurrentMihomoTunExecution!.Value;
            await linux.VerifyCommittedTunAsync(ownership, state.Installation, target, ct);
            stop = new RuntimeMihomoTunStop(operationId, publicationId, target, false);
            session.RecordMihomoTunStop(stop);
        }
        await linux.StopCommittedTunAsync(ownership, state.Installation, stop.TargetExecutionId, progress, ct, firstDispatch);
        session.RecordMihomoTunStop(stop with { Confirmed = true });
        return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Succeeded, null);
    }

    internal async Task<RuntimeSwitchResult> StartCommittedTunAsync(Guid operationId, Guid publicationId, bool restart,
        RuntimeAuthorizationChannel channel, CancellationToken ct, RuntimeStageReporter? progress = null)
    {
        await EnsureStateAsync(ct);
        using var session = states.Acquire();
        var state = session.State!;
        if (!OperatingSystem.IsLinux() || host is not LinuxMihomoArchiveHost linux || root != LinuxMihomoArchiveHost.Root)
            throw new RuntimePolicyException("runtime.network_platform_unsupported");
        if (state.ActiveMihomoTun is not { } owner || owner.OperationId != publicationId || state.Active is not { } revision)
            throw new RuntimePolicyException("runtime.recovery_target_conflict");
        var start = state.MihomoTunStarts.SingleOrDefault(item => item.OperationId == operationId);
        if (start is not null && start.Restart != restart || state.Receipts.Any(item => item.OperationId == operationId)
            || state.MihomoTunStops.Any(item => item.OperationId == operationId))
            throw new RuntimePolicyException("runtime.idempotency_conflict");
        if (start?.Stage == RuntimeMihomoTunStartStage.Succeeded)
            return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Succeeded, null);
        if (HasPending(state) || state.PendingMihomoTunStop is not null
            || state.PendingMihomoTunStart is { } pending && pending.OperationId != operationId)
            throw new RuntimePolicyException("runtime.recovery_required");

        var previous = state.CurrentMihomoTunExecution!.Value;
        var authorization = new Authorization(channel);
        var tools = new MihomoArchiveAdapter(root, states, sources, new RuntimeArchiveTransport(), null, host, authorization, protect);
        var binary = tools.Binary(revision);
        var data = Path.Combine(root, "data", revision.RevisionId.ToString("N"));
        var directory = Path.Combine(root, "operations", operationId.ToString("N"));
        MihomoArchiveAdapter.RequireTrustedRevision(sources, revision);
        await tools.VerifyFilesAsync(revision, ct);
        var material = await RequireTunGrantAsync(owner, authorization, ct);
        MihomoTunIntent? launch = null;
        if (start is null)
        {
            if (state.MihomoTunStarts.Length == 256) throw new RuntimePolicyException("runtime.transaction_state_limit");
            RuntimeSourceStore.RequireNoLinks(directory);
            if (Directory.Exists(directory) || File.Exists(directory))
                throw new RuntimePolicyException("runtime.network_checkpoint_conflict");
            var prior = await linux.ReadCommittedTunIntentAsync(owner, state.Installation, previous, stopped: !restart, ct);
            RequireLaunchScope(prior, material, data);
            start = new RuntimeMihomoTunStart(operationId, publicationId, restart, restart ? RuntimeMihomoTunStartStage.Stopping : RuntimeMihomoTunStartStage.Launching);
            session.RecordMihomoTunStart(start);
            if (!restart) launch = prior;
        }
        if (start.Stage == RuntimeMihomoTunStartStage.Stopping)
        {
            await linux.StopCommittedTunAsync(owner, state.Installation, previous, progress, ct);
            launch = await linux.ReadCommittedTunIntentAsync(owner, state.Installation, previous, stopped: true, ct);
            material = await RequireTunGrantAsync(owner, authorization, ct);
            RequireLaunchScope(launch, material, data);
            start = start with { Stage = RuntimeMihomoTunStartStage.Launching };
            session.RecordMihomoTunStart(start);
        }
        if (launch is not null)
        {
            await ReportTunProgressAsync(progress, InstallationStage.Activating);
            material = await RequireTunGrantAsync(owner, authorization, CancellationToken.None);
            RequireLaunchScope(launch, material, data);
            MihomoArchiveAdapter.RequireTrustedRevision(sources, revision);
            await tools.VerifyFilesAsync(revision, CancellationToken.None);
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            protect(directory);
            await linux.ActivateTunAsync(launch with { OperationId = operationId, RoutingTable = LinuxMihomoTunRoutes.TableFor(operationId) },
                binary, data, CancellationToken.None);
            await ReportTunProgressAsync(progress, InstallationStage.HealthChecking);
        }
        return await ConfirmTunStartAsync(session, linux, owner, start, authorization, CancellationToken.None);
    }

    internal async Task<RuntimeSwitchResult> RecoverNamedTunStartAsync(RuntimeAuthorizationChannel channel,
        Guid executionId, Guid publicationId, CancellationToken ct)
    {
        await EnsureStateAsync(ct);
        using var session = states.Acquire();
        var state = session.State!;
        if (!OperatingSystem.IsLinux() || host is not LinuxMihomoArchiveHost linux || root != LinuxMihomoArchiveHost.Root)
            throw new RuntimePolicyException("runtime.network_platform_unsupported");
        if (HasPending(state) || state.PendingMihomoTunStop is not null
            || state.ActiveMihomoTun is not { } owner || owner.OperationId != publicationId
            || state.Active is not { } revision
            || state.PendingMihomoTunStart is not { Restart: false, Stage: RuntimeMihomoTunStartStage.Launching } start
            || start.OperationId != executionId || start.PublicationId != publicationId)
            return new RuntimeSwitchResult(executionId, RuntimeSwitchOutcome.RecoveryRequired, "runtime.recovery_target_conflict");

        var authorization = new Authorization(channel);
        var tools = new MihomoArchiveAdapter(root, states, sources, new RuntimeArchiveTransport(), null, host, authorization, protect);
        MihomoArchiveAdapter.RequireTrustedRevision(sources, revision);
        await tools.VerifyFilesAsync(revision, ct);
        return await ConfirmTunStartAsync(session, linux, owner, start, authorization, ct);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task<RuntimeSwitchResult> ConfirmTunStartAsync(RuntimeArchiveStateStore.Session session,
        LinuxMihomoArchiveHost linux, RuntimeMihomoTunOwnership owner, RuntimeMihomoTunStart start,
        Authorization authorization, CancellationToken ct)
    {
        var operationId = start.OperationId;
        try
        {
            var material = await RequireTunGrantAsync(owner, authorization, ct);
            await linux.VerifyCommittedLaunchAsync(owner, session.State!.Installation, operationId, material, ct);
        }
        catch (RuntimePolicyException error)
        {
            return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.RecoveryRequired, error.ProblemCode);
        }
        session.RecordMihomoTunStart(start with { Stage = RuntimeMihomoTunStartStage.Succeeded });
        return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Succeeded, null);
    }

    private static async Task ReportTunProgressAsync(RuntimeStageReporter? progress, InstallationStage stage)
    {
        if (progress is null) return;
        try { await progress(stage, false); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private static void RequireLaunchScope(MihomoTunIntent intent, MihomoPublishedRuntime material, string data)
    {
        if (!LinuxMihomoTunScope.Read().Matches(LinuxMihomoArchiveHost.TunNetwork(intent)))
            throw new RuntimePolicyException("runtime.network_scope_changed");
        MihomoConfigurationPolicy.RequireDescriptorTun(material, intent.Device);
        MihomoConfigurationPolicy.VerifyResources(MihomoConfigurationPolicy.Validate(material), data);
    }

    private static async Task<MihomoPublishedRuntime> RequireTunGrantAsync(RuntimeMihomoTunOwnership owner,
        IMihomoArchiveAuthorization authorization, CancellationToken ct)
    {
        var grant = await authorization.ReadAsync(ct);
        var now = DateTimeOffset.UtcNow;
        if (grant.ValidUntil <= now || grant.ValidUntil > now.AddMinutes(5) || grant.Published is not { NetworkTransitionRequired: true } material
            || MihomoArchiveAdapter.Hash(Encoding.UTF8.GetBytes(material.Yaml)) != owner.ConfigurationIdentity)
            throw new RuntimePolicyException("runtime.authorization_changed");
        return material;
    }

    internal async Task<RuntimeSwitchResult?> RecoverAsync(RuntimeAuthorizationChannel channel, Guid operationId, CancellationToken ct,
        RuntimeStageReporter? progress = null)
    {
        if (channel.RuntimeId != "mihomo") throw new RuntimePolicyException("runtime.authorization_unavailable");
        await EnsureStateAsync(ct);
        if (states.Read()?.Receipts.FirstOrDefault(item => item.OperationId == operationId && item.RemovedMihomoTun is not null) is { } removed)
            return new RuntimeSwitchResult(removed.OperationId, removed.Outcome, removed.ProblemCode);
        if (states.Read()?.Configuration is not null)
            return await Configuration(channel, progress).RecoverAsync(operationId, ct);
        return states.Read()?.Removal is not null
            ? await Removal(channel, progress).RecoverAsync(operationId, ct)
            : await Switch(channel, progress, states.Read()?.Pending is { Plan.Request.Change: RuntimeChange.Install } installation
                ? installation.Plan : null, downloadProxy: null).RecoverAsync(operationId, ct);
    }

    /// <summary>
    /// Ledger facts plus the fixed host's live observation. A failed observation is reported as a problem
    /// code rather than guessed: "unknown" must never be rendered as "stopped" or "not installed".
    /// </summary>
    internal async Task<RuntimeRecoverySnapshot> RecoveryAsync(CancellationToken ct)
    {
        var snapshot = RuntimeArchiveRecovery.Describe(await EnsureStateAsync(ct));
        if (!snapshot.Required) return snapshot;
        try
        {
            var observed = await host.ObserveAsync(ct);
            return snapshot with { Service = new RuntimeServiceObservation(observed.Exists, observed.Running, observed.BootEnabled) };
        }
        catch (RuntimePolicyException ex)
        {
            return await RecoveryObservationFailureAsync(snapshot, ex.ProblemCode, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        { return await RecoveryObservationFailureAsync(snapshot, "runtime.service_observation_failed", ct); }
    }

    private async Task<RuntimeRecoverySnapshot> RecoveryObservationFailureAsync(RuntimeRecoverySnapshot snapshot, string problem, CancellationToken ct)
    {
        try { return snapshot with { Service = await host.ObserveRegistrationAsync(ct), ServiceProblem = problem }; }
        catch (Exception observation) when (observation is RuntimePolicyException or IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception) { return snapshot with { ServiceProblem = problem }; }
    }

    /// <summary>
    /// Emergency stop of the managed service only. It reads no published credential, so it keeps working after
    /// they are revoked, and it never touches the transaction ledger: the operation stays unresolved.
    /// </summary>
    internal async Task<RuntimeRecoverySnapshot> StopAsync(Guid operationId, CancellationToken ct)
    {
        await EnsureStateAsync(ct);
        using var session = states.Acquire();
        var snapshot = RuntimeArchiveRecovery.Require(RuntimeArchiveRecovery.Describe(session.State!), operationId);
        using var sender = OperatingSystem.IsLinux() && host is LinuxMihomoArchiveHost
            ? LinuxMihomoArchiveHost.AcquireRestoredStartSenderGate() : null;
        // A unit this installation does not own must not be stopped by its emergency entry.
        var observed = await host.ObserveRegistrationAsync(ct);
        if (observed.Exists)
        {
            await host.StopAsync(CancellationToken.None);
            try { await host.SetBootAsync(false, CancellationToken.None); }
            catch (RuntimePolicyException ex) when (ex.ProblemCode == "runtime.state_unknown") { }
            observed = await host.ObserveRegistrationAsync(ct);
        }
        if (observed.Running) throw new RuntimePolicyException("runtime.recovery_stop_failed");
        return snapshot with { Service = observed };
    }

    /// <summary>Closes an unrecoverable transaction. The stop is re-observed here instead of trusted from an earlier call.</summary>
    internal async Task<RuntimeSwitchResult> CloseAsync(Guid operationId, CancellationToken ct)
    {
        await EnsureStateAsync(ct);
        using var session = states.Acquire();
        // An acknowledged close may already have committed before its response was lost.
        // Only the exact operator-close receipt authorizes a read without current service observation.
        if (session.State?.Receipts.FirstOrDefault(receipt => receipt.OperationId == operationId
            && receipt.Outcome == RuntimeSwitchOutcome.Failed
            && receipt.ProblemCode == RuntimeArchiveRecovery.ClosedProblemCode) is { } closed)
            return new RuntimeSwitchResult(closed.OperationId, closed.Outcome, closed.ProblemCode);
        using var sender = OperatingSystem.IsLinux() && host is LinuxMihomoArchiveHost
            ? LinuxMihomoArchiveHost.AcquireRestoredStartSenderGate() : null;
        var observed = await host.ObserveRegistrationAsync(ct);
        return RuntimeArchiveRecovery.Close(session, operationId, confirmed: true,
            new RuntimeServiceObservation(observed.Exists, observed.Running, observed.BootEnabled));
    }

    internal async Task<RuntimeResourceSnapshot> QueryResourcesAsync(CancellationToken ct)
    {
        // An inventory read on a fresh host must not create an installation, lock or runtime directory.
        // An existing installation still needs the instance lock while measuring its files.
        var observed = await EnsureStateAsync(ct, observeOnly: true);
        if (observed.Installation.InstallationId == Guid.Empty)
        {
            var unmanaged = await ObserveInstallationAsync(observed, ct);
            if (states.ObserveExisting(verifyExisting ?? RuntimeSourceProtection.VerifyExisting) is not null)
                throw new RuntimePolicyException("runtime.instance_busy");
            return new RuntimeResourceSnapshot(null, [], unmanaged.Problem ?? "runtime.installation_absent");
        }
        using var session = states.Acquire();
        var state = session.State ?? throw new RuntimePolicyException("runtime.state_unknown");
        if (HasPending(state)) return new RuntimeResourceSnapshot(state.Active?.RevisionId, [], "runtime.recovery_required");
        var observation = await ObserveInstallationAsync(state, ct);
        if (observation.Problem is { } problem) return new RuntimeResourceSnapshot(null, [], problem);
        if (state.Active is not { } active) return new RuntimeResourceSnapshot(null, [], "runtime.installation_absent");
        var directory = Path.Combine(root, "data", active.RevisionId.ToString("N"));
        var files = new List<RuntimeResourceObservation>();
        foreach (var file in resourceFiles ?? MihomoGeoDataFiles.Bundled)
        {
            var path = Path.Combine(directory, file.Name);
            try
            {
                RuntimeSourceStore.RequireNoLinks(path);
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                    throw new RuntimePolicyException("runtime.resource_digest_mismatch");
                var measured = await MeasureAsync(path, file, ct);
                files.Add(new RuntimeResourceObservation(file.Name, RuntimeResourceState.Verified, measured.Length, measured.Digest));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { files.Add(new RuntimeResourceObservation(file.Name, RuntimeResourceState.Missing)); }
            catch (RuntimePolicyException ex)
            {
                files.Add(new RuntimeResourceObservation(file.Name, ex.ProblemCode == "runtime.resource_digest_mismatch"
                    ? RuntimeResourceState.Invalid : RuntimeResourceState.Unknown, ProblemCode: ex.ProblemCode));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { files.Add(new RuntimeResourceObservation(file.Name, RuntimeResourceState.Unknown, ProblemCode: "runtime.resource_observation_failed")); }
        }
        return new RuntimeResourceSnapshot(active.RevisionId, files);
    }

    /// <summary>
    /// Places the declared GEO resource set into the pre-provisioned data baseline and the active revision.
    /// The bytes come from the package installed beside this Helper and are accepted only when they match the
    /// digests compiled into the Helper: nothing is downloaded, the set is closed, and no client-supplied path
    /// or URL can extend it. Provider, certificate, and key resources remain outside this operation.
    /// </summary>
    internal async Task<RuntimeResourceReport> PrepareResourcesAsync(CancellationToken ct)
    {
        await EnsureStateAsync(ct);
        using var session = states.Acquire();
        var state = session.State ?? throw new RuntimePolicyException("runtime.state_unknown");
        if (HasPending(state)) throw new RuntimePolicyException("runtime.recovery_required");
        var observation = await ObserveInstallationAsync(state, ct);
        if (observation.Problem is { } problem) throw new RuntimePolicyException(problem);
        if (state.Active is not { } active) throw new RuntimePolicyException("runtime.installation_absent");
        var data = Path.Combine(root, "data", active.RevisionId.ToString("N"));
        var seed = Path.Combine(root, "seed-data");
        RuntimeSourceStore.RequireNoLinks(data);
        if (!Directory.Exists(data)) throw new RuntimePolicyException("runtime.data_snapshot_missing");
        var directory = Path.GetFullPath(resourceDirectory ?? BundledResourceDirectory);
        if (!Directory.Exists(directory)) throw new RuntimePolicyException("runtime.resource_source_missing");
        var placed = new List<RuntimeResourceFile>();
        foreach (var file in resourceFiles ?? MihomoGeoDataFiles.Bundled)
        {
            var from = Path.Combine(directory, file.Name);
            var (length, digest) = await MeasureAsync(from, file, ct);
            // The baseline feeds every later revision; the active revision feeds the running service.
            foreach (var target in new[] { seed, data }) await PlaceAsync(from, Path.Combine(target, file.Name), digest, ct);
            placed.Add(new RuntimeResourceFile(file.Name, length, digest));
        }
        // The baseline is fully Helper-owned. Live data may hold process-written cache files, so only the
        // files placed here are mode-restricted rather than re-verifying the whole directory.
        protect(seed);
        return new RuntimeResourceReport(active.RevisionId, placed);
    }

    // The installed Helper is an independent component, not a sibling of the Server directory.
    // Only its own versioned payload supplies resources; no alternative install-root lookup.
    internal static string BundledResourceDirectory => Path.Combine(AppContext.BaseDirectory, "Assets", "Mihomo", "GeoData");

    /// <summary>The declared digest is the only accepted content, so a replaced package asset fails here.</summary>
    private static async Task<(long Length, string Digest)> MeasureAsync(string path, MihomoGeoDataFile file, CancellationToken ct)
    {
        RuntimeSourceStore.RequireNoLinks(path);
        var info = new FileInfo(path);
        if (!info.Exists) throw new RuntimePolicyException("runtime.resource_source_missing");
        if (info.Length is <= 0 or > MihomoGeoDataFiles.MaximumBytes)
            throw new RuntimePolicyException("runtime.resource_digest_mismatch");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(input, ct)).ToLowerInvariant();
        if (!MihomoGeoDataFiles.DigestMatches(file.Sha256, digest))
            throw new RuntimePolicyException("runtime.resource_digest_mismatch");
        return (info.Length, digest);
    }

    /// <summary>Resources are added or replaced whole, so a running service never observes a partial database.</summary>
    private static async Task PlaceAsync(string from, string destination, string digest, CancellationToken ct)
    {
        RuntimeSourceStore.RequireNoLinks(destination);
        if (File.Exists(destination))
        {
            await using var existing = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            if (MihomoGeoDataFiles.DigestMatches(digest, Convert.ToHexString(await SHA256.HashDataAsync(existing, ct)))) return;
        }
        var directory = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(directory))
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".resource");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            await using (var output = new FileStream(temporary, options))
            {
                await input.CopyToAsync(output, ct);
                await output.FlushAsync(ct);
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite
                    | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            RuntimeSourceStore.RequireNoLinks(destination);
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private RuntimeArchiveRemoval Removal(RuntimeAuthorizationChannel channel, RuntimeStageReporter? progress) =>
        new(states, new MihomoRemovalAdapter(root, host, new Authorization(channel), sources, protect), progress);

    private RuntimeArchiveConfiguration Configuration(RuntimeAuthorizationChannel channel, RuntimeStageReporter? progress) =>
        new(states, new MihomoConfigurationAdapter(root, states, sources, host, new ConfigurationAuthorization(channel), protect, _environment), progress);

    private sealed class ConfigurationAuthorization(RuntimeAuthorizationChannel channel) : IMihomoConfigurationAuthorization
    {
        public Task<MihomoConfigurationAuthorization> ReadAsync(CancellationToken ct) =>
            RuntimeAuthorizationClient.ReadAsync<MihomoConfigurationAuthorization>(channel, channel.OperationId, ct);
    }

    private RuntimeArchiveSwitch Switch(RuntimeAuthorizationChannel channel, RuntimeStageReporter? progress,
        RuntimeChangePlan? installationPlan, RuntimeDownloadProxy? downloadProxy) => new(states,
        new MihomoArchiveAdapter(root, states, sources, transport ?? new RuntimeArchiveTransport(), downloadProxy, host,
            installationPlan is null ? new Authorization(channel) : new MihomoInstallationAuthorizationReader(states, installationPlan,
                ct => RuntimeAuthorizationClient.ReadAsync<MihomoInstallationAuthorization>(channel, channel.OperationId, ct)), protect, progress, _environment), progress);

    internal async Task<RuntimeInstallationSnapshot> ObserveComponentAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var state = await EnsureStateAsync(ct, observeOnly: true);
        var installation = state.Installation;
        var problem = state.Pending?.RecoveryProblemCode ?? state.Pending?.ProblemCode
            ?? state.Removal?.RecoveryProblemCode ?? state.Removal?.ProblemCode
            ?? state.Configuration?.RecoveryProblemCode ?? state.Configuration?.ProblemCode;
        if (!HasPending(state))
        {
            var measured = await ObserveInstallationAsync(state, ct);
            installation = measured.Installation;
            problem ??= measured.Problem;
        }
        ct.ThrowIfCancellationRequested();
        return new(installation, installation.Ownership == RuntimeOwnership.Managed ? state.Active?.MeasuredVersion : null,
            state.Active?.RevisionId, state.ConfigurationIdentity,
            state.Pending?.OperationId ?? state.Removal?.OperationId ?? state.Configuration?.OperationId
                ?? state.PendingMihomoTunStart?.OperationId ?? state.PendingMihomoTunStop?.OperationId,
            state.Pending?.Stage ?? state.Removal?.Stage ?? state.Configuration?.Stage
                ?? (state.PendingMihomoTunStart is null && state.PendingMihomoTunStop is null ? null : InstallationStage.Interrupted), problem);
    }

    private async Task<RuntimeArchiveState> EnsureStateAsync(CancellationToken ct, bool observeOnly = false)
    {
        if (!OperatingSystem.IsLinux() || MihomoNativeValidation.ArchitectureName.Length == 0) throw new RuntimePolicyException("runtime.platform_unsupported");
        var target = new RuntimeTarget(MihomoNativeValidation.PlatformName, MihomoNativeValidation.ArchitectureName, null, null,
            RuntimeInstallMode.Archive, OperatingSystem.IsWindows() ? "scm" : "systemd");
        var hostId = HostIdentity();
        var existing = observeOnly ? states.ObserveExisting(verifyExisting ?? RuntimeSourceProtection.VerifyExisting) : states.Read();
        if (existing is not null)
        {
            if (existing.Installation.HostId != hostId || existing.Installation.RuntimeId != "mihomo" || existing.Installation.Target != target)
                throw new RuntimePolicyException("runtime.installation_mismatch");
            return existing;
        }
        if (!observeOnly) protect(root);
        var ownership = await ObserveUnmanagedAsync(ct);
        if (observeOnly)
        {
            // An unregistered observation cannot be submitted as an installation identity.
            if (states.ObserveExisting(verifyExisting ?? RuntimeSourceProtection.VerifyExisting) is not null)
                throw new RuntimePolicyException("runtime.instance_busy");
            return new(new RuntimeInstallation(Guid.Empty, hostId, "mihomo", 0, ownership, target, null, false),
                null, null, [], null, []);
        }
        return states.Initialize(new RuntimeInstallation(Guid.NewGuid(), hostId, "mihomo", 0, ownership, target, null, false), null);
    }

    private async Task<RuntimeOwnership> ObserveUnmanagedAsync(CancellationToken ct)
    {
        var ownership = RuntimeOwnership.Absent;
        try { if ((await host.ObserveAsync(ct)).Exists) ownership = RuntimeOwnership.External; }
        catch (RuntimePolicyException ex) when (ex.ProblemCode == "runtime.external_installation") { ownership = RuntimeOwnership.External; }
        if (ownership == RuntimeOwnership.Absent && (File.Exists(Path.Combine(root, "active.yaml"))
            || File.Exists(Path.Combine(root, OperatingSystem.IsWindows() ? "mihomo.exe" : "mihomo"))
            || File.Exists(Path.Combine(root, "installed.json")))) ownership = RuntimeOwnership.Unknown;
        return ownership;
    }

    private static string HostIdentity()
    {
        string identity;
        if (OperatingSystem.IsLinux()) identity = File.ReadAllText("/etc/machine-id").Trim();
        else if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            identity = key?.GetValue("MachineGuid") as string ?? throw new RuntimePolicyException("runtime.state_unknown");
        }
        else throw new RuntimePolicyException("runtime.platform_unsupported");
        if (OperatingSystem.IsLinux() ? identity.Length != 32 || !identity.All(Uri.IsHexDigit) : !Guid.TryParse(identity, out _))
            throw new RuntimePolicyException("runtime.state_unknown");
        return "host-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private sealed class Authorization(RuntimeAuthorizationChannel channel) : IMihomoArchiveAuthorization
    {
        public Task<MihomoCurrentAuthorization> ReadAsync(CancellationToken ct) => RuntimeAuthorizationClient.ReadAsync<MihomoCurrentAuthorization>(channel, channel.OperationId, ct);
    }
}
