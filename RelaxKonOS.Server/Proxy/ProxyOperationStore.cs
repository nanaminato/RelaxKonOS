using Microsoft.Data.Sqlite;
using System.Text.Json;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Abstractions;

namespace RelaxKonOS.Server.Proxy;

public delegate Task ProxyOperationStageReporter(string stage);

/// <summary>
/// Durable, host-global operation ledger for typed Proxy mutations.  It queues delegates supplied
/// by domain services only; it is deliberately not a generic command executor.
/// </summary>
public sealed partial class ProxyOperationStore(IProxyPlatformPaths paths, ILogger<ProxyOperationStore> logger,
    IProxyWorkLeaseSource workLeases, MihomoPublicationStore? publication = null,
    IProxySubscriptionRepository? subscriptions = null, IMihomoRuntimeReceiptReader? mihomoReceipts = null,
    IServiceScopeFactory? scopes = null) : IHostedService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new()
        { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private bool _stopping;
    private bool _recoveryBlocked;
    private readonly Dictionary<Guid, TaskCompletionSource> _running = [];

    public async Task<IReadOnlyList<string>> InspectResponsibilitiesAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var facts = new List<string>();
            if (_running.Count != 0) facts.Add("Proxy execution, cleanup or terminal confirmation is still owned by this host.");
            if (_recoveryBlocked) facts.Add("Proxy task cleanup or terminal confirmation requires recovery.");
            facts.AddRange(await InspectPersistedResponsibilitiesAsync(paths, ct));
            return facts;
        }
        finally { _gate.Release(); }
    }

    public static async Task<IReadOnlyList<string>> InspectPersistedResponsibilitiesAsync(IProxyPlatformPaths paths, CancellationToken ct)
    {
        try
        {
            var entries = await ReadEntriesAsync(paths, ct);
            return entries.Where(IsUnresolved)
                .Select(entry => $"Proxy operation {entry.Operation.OperationId} has unresolved execution or interruption responsibility.").ToArray();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
        { return ["Proxy operation ledger cannot be read or verified; task responsibility is unknown."]; }
    }

    // Same ordering as queue reconciliation. No new work can enter between
    // checking the durable ledger and committing a subscription removal.
    internal async Task<T?> WithIdlePublicationAsync<T>(Func<T?> action, CancellationToken ct) where T : class
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (publication == null || Volatile.Read(ref _stopping) || _recoveryBlocked || _running.Count != 0 ||
                (await ReadEntriesAsync(paths, ct)).Any(IsUnresolved)) return null;
            await publication.Gate.WaitAsync(ct);
            try
            {
                var state = await publication.ReadAsync(ct);
                if (state.Pending != null || state.DirectReload != null || Volatile.Read(ref _stopping)) return null;
                ct.ThrowIfCancellationRequested();
                return action();
            }
            finally { publication.Gate.Release(); }
        }
        finally { _gate.Release(); }
    }

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    // The Host owns the service graph. A caller may stop waiting, but Host shutdown must
    // keep the graph alive until admitted work has finished cleanup and terminal persistence.
    Task IHostedService.StopAsync(CancellationToken ct) => StopAsync(CancellationToken.None);

    public async Task StopAsync(CancellationToken ct)
    {
        Volatile.Write(ref _stopping, true);
        Task[] pending;
        await _gate.WaitAsync(ct);
        try { pending = _running.Values.Select(item => item.Task).ToArray(); }
        finally { _gate.Release(); }
        await Task.WhenAll(pending).WaitAsync(ct);
    }

    internal async Task<ProxyOperationDto> EnqueueIdentifiedAsync(string idempotencyKey, string kind,
        Func<Guid, ProxyOperationStageReporter, Action<IDisposable>, CancellationToken, Task<string?>> operation, CancellationToken cancellationToken,
        string? requestIdentity = null, Func<Task<bool>>? canAdmit = null)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 200)
            throw new ProxyOperationValidationException(ProxyProblemCodes.IdempotencyKeyRequired);
        await _gate.WaitAsync(cancellationToken);
        ProxyOperationDto item;
        IModuleWorkLease? work = null;
        try
        {
            var entries = await ReadEntriesAsync(paths, cancellationToken);
            if (entries.Any(NeedsReconciliation))
                await ReconcileRefreshesAsync(entries, null, cancellationToken);
            var prior = entries.FirstOrDefault(entry => entry.IdempotencyKey == idempotencyKey);
            if (prior is not null)
            {
                if (canAdmit != null && !await canAdmit())
                    throw new ProxyOperationValidationException(ProxyProblemCodes.PermissionDenied);
                if (prior.Operation.Kind != kind || prior.RequestIdentity != requestIdentity)
                    throw new ProxyOperationValidationException(ProxyProblemCodes.IdempotencyConflict);
                return Visible(prior.Operation);
            }
            if (Volatile.Read(ref _stopping) || _recoveryBlocked || entries.Any(entry => IsUnresolved(entry)
                && (!_running.ContainsKey(entry.Operation.OperationId)
                    || kind.StartsWith("squid.", StringComparison.Ordinal)
                        && (entry.Operation.Kind == SquidGatewayService.PublicationKind
                            || SquidGatewayService.LifecycleAction(entry.Operation.Kind) is not null
                            || SquidGatewayService.IsAccountAction(entry.Operation.Kind)))))
                throw new ProxyOperationValidationException(ProxyProblemCodes.OperationInterrupted);
            work = await workLeases.AcquireAsync(cancellationToken);
            item = new ProxyOperationDto(Guid.NewGuid(), kind, ProxyOperationState.Queued, "queued", "", null, null);
            await SaveAsync([.. entries, new Entry(idempotencyKey, item, kind == RefreshBatchKind ? [] : null, requestIdentity)], cancellationToken, canAdmit);
            _running.Add(item.OperationId, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        catch { work?.Dispose(); throw; }
        finally { _gate.Release(); }

        logger.LogInformation("Proxy operation {OperationId} queued: {OperationKind}.", item.OperationId, kind);
        _ = ExecuteTrackedAsync(item, (stage, holdExecution, token) => operation(item.OperationId, stage, holdExecution, token), work!);
        return item;
    }

    internal async Task<ProxyOperationDto?> ResumeInboundPublicationAsync(Guid? pending, IReadOnlySet<Guid> known,
        Func<Guid, CancellationToken, Task<string?>> recover, Func<Task<bool>> canAdmit, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        IModuleWorkLease? work = null;
        ProxyOperationDto original;
        try
        {
            var entries = await ReadEntriesAsync(paths, ct);
            var item = entries.FirstOrDefault(entry =>
                (entry.Operation.OperationId == pending || known.Contains(entry.Operation.OperationId))
                && (IsUnresolved(entry) || entry.Operation.OperationId == pending && entry.Operation.State == ProxyOperationState.Failed))?.Operation;
            if (item is null) return null;
            if (item.Kind is not ("proxy_server.configuration.apply" or "proxy_server.configuration.rollback"))
                throw new ProxyOperationValidationException(ProxyProblemCodes.OperationInterrupted);
            original = item;
            var id = original.OperationId;
            if (_running.ContainsKey(id)) return original;
            if (Volatile.Read(ref _stopping) || _recoveryBlocked
                || entries.Any(entry => entry.Operation.OperationId != id && IsUnresolved(entry)
                    && !_running.ContainsKey(entry.Operation.OperationId) && entry.Operation.OperationId != pending
                    && !known.Contains(entry.Operation.OperationId)))
                throw new ProxyOperationValidationException(ProxyProblemCodes.OperationInterrupted);
            work = await workLeases.AcquireAsync(ct);
            if (!await canAdmit()) throw new ProxyOperationValidationException(ProxyProblemCodes.PermissionDenied);
            ct.ThrowIfCancellationRequested();
            _running.Add(id, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        catch { work?.Dispose(); throw; }
        finally { _gate.Release(); }
        _ = ExecuteTrackedAsync(original, (_, _, token) => recover(original.OperationId, token), work!);
        return original;
    }

    private async Task ExecuteTrackedAsync(ProxyOperationDto original, Func<ProxyOperationStageReporter, Action<IDisposable>, CancellationToken, Task<string?>> operation, IModuleWorkLease work)
    {
        var id = original.OperationId;
        Exception? failure = null;
        IDisposable? execution = null;
        try
        {
            try { await ExecuteAsync(original, (stage, token) => operation(stage, HoldExecution, token), work); }
            finally { execution?.Dispose(); }
        }
        catch (Exception exception)
        {
            // The original generation owns the failed resource. Keep only a neutral shutdown failure in the queue.
            failure = exception is ProxyOperationCleanupException ? new ProxyOperationCleanupException() : exception;
            logger.LogError(exception, "Proxy operation did not finish cleanly; recovery ownership is retained. OperationId={OperationId}", id);
        }
        await _gate.WaitAsync();
        try
        {
            var completion = _running[id];
            // Publication/scope cleanup and terminal persistence finish before releasing the work claim.
            if (failure is not null) work.RequireRecovery();
            work.Dispose();
            if (failure is null) { _running.Remove(id); completion.TrySetResult(); }
            else { _recoveryBlocked = true; completion.TrySetException(failure); _ = completion.Task.Exception; }
        }
        finally { _gate.Release(); }

        void HoldExecution(IDisposable code)
        {
            if (execution is not null)
            {
                code.Dispose();
                throw new InvalidOperationException("Proxy operation already owns execution code.");
            }
            execution = code;
        }
    }

    public async Task<ProxyOperationDto?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        Entry[]? entries = null;
        try
        {
            entries = await ReadEntriesAsync(paths, cancellationToken);
            var index = Array.FindIndex(entries, entry => entry.Operation.OperationId == id);
            if (index < 0) return null;
            if (NeedsReconciliation(entries[index])) await ReconcileRefreshesAsync(entries, id, cancellationToken);
            return Visible(entries[index].Operation);
        }
        finally { entries = null; _gate.Release(); }
    }

    private bool IsInterruptedSubscriptionPublication(ProxyOperationDto operation) =>
        IsSubscriptionPublication(operation.Kind) && !_running.ContainsKey(operation.OperationId)
        && (operation.State == ProxyOperationState.Running
            || operation.State == ProxyOperationState.Interrupted && operation.Stage == "publication_pending"
                && operation.ProblemCode == ProxyProblemCodes.OperationInterrupted);

    private bool NeedsReconciliation(Entry entry) => IsInterruptedSubscriptionPublication(entry.Operation)
        || IsPendingNativeStage(entry.Operation.Stage) && !_running.ContainsKey(entry.Operation.OperationId)
        || entry.Batch is not null && !_running.ContainsKey(entry.Operation.OperationId)
            && (entry.Operation.State is ProxyOperationState.Queued or ProxyOperationState.Running || entry.Operation.Stage == BatchPending);

    // The queue gate comes first. Draft writers release the publication gate before recording queue progress.
    private async Task ReconcileRefreshesAsync(Entry[] entries, Guid? requested, CancellationToken ct)
    {
        if (Volatile.Read(ref _stopping) || _recoveryBlocked) return;
        MihomoPublicationState? state = null;
        var mihomoReadable = true;
        try { state = publication is null ? null : await publication.ReadAsync(ct); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
        { mihomoReadable = false; }
        using var work = await workLeases.AcquireAsync(ct);
        var changed = false;
        for (var index = 0; index < entries.Length; index++)
        {
            var entry = entries[index];
            var operation = entry.Operation;
            if (!NeedsReconciliation(entry) || requested is not null && requested != operation.OperationId)
                continue;

            if (operation.Stage is SquidGatewayService.PublicationPending or SquidGatewayService.LifecyclePending or SquidGatewayService.AccountPending)
            {
                if (scopes is null) continue;
                var scope = scopes.CreateAsyncScope();
                var verified = false;
                string? failure = null;
                try
                {
                    var squid = scope.ServiceProvider.GetRequiredService<SquidGatewayService>();
                    switch (operation.Stage)
                    {
                        case SquidGatewayService.PublicationPending when operation.Kind == SquidGatewayService.PublicationKind:
                            var publicationReceipt = await squid.RecoverPublicationAsync(operation.OperationId, ct);
                            verified = publicationReceipt is not null;
                            if (publicationReceipt is { Applied: false }) failure = SquidGatewayService.RolledBack;
                            break;
                        case SquidGatewayService.LifecyclePending when SquidGatewayService.LifecycleAction(operation.Kind) is { } action:
                            verified = await squid.RecoverLifecycleAsync(operation.OperationId, action);
                            break;
                        case SquidGatewayService.AccountPending when SquidGatewayService.IsAccountAction(operation.Kind) && entry.RequestIdentity is { } identity:
                            var accountReceipt = await squid.RecoverAccountAsync(operation.OperationId, identity);
                            verified = accountReceipt is not null;
                            failure = accountReceipt?.Problem;
                            break;
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                    or JsonException or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
                { logger.LogWarning(error, "Original Squid operation could not be verified. OperationId={OperationId}", operation.OperationId); }
                finally
                {
                    await DisposeRecoveryScopeAsync(scope, work, operation.OperationId);
                }
                if (!verified) continue;
                entries[index] = entry with { Operation = operation with
                {
                    State = failure is null ? ProxyOperationState.Succeeded : ProxyOperationState.Failed,
                    Stage = failure is null ? "completed" : "failed",
                    ProblemCode = failure ?? "",
                    CompletedAt = DateTimeOffset.UtcNow
                } };
                changed = true;
                continue;
            }

            if (!mihomoReadable) continue;

            switch (operation.Stage)
            {
                case MihomoManagedTunOperations.ActionQueueStage:
                {
                    if (!await HasConfirmedTunActionAsync(operation, work, ct)) continue;
                    entries[index] = entry with { Operation = operation with
                    {
                        State = ProxyOperationState.Succeeded,
                        Stage = "completed",
                        ProblemCode = "",
                        CompletedAt = DateTimeOffset.UtcNow
                    } };
                    changed = true;
                    continue;
                }
                case MihomoManagedTunOperations.QueueStage:
                {
                    if (state?.LastConfiguration is not { } complete || complete.OperationId != operation.OperationId)
                        continue;
                    entries[index] = entry with { Operation = operation with
                    {
                        State = complete.Confirmed ? ProxyOperationState.Succeeded : ProxyOperationState.Failed,
                        Stage = complete.Confirmed ? "completed" : "failed",
                        ProblemCode = complete.Confirmed ? "" : ProxyProblemCodes.ConfigApplyFailed,
                        CompletedAt = DateTimeOffset.UtcNow
                    } };
                    changed = true;
                    continue;
                }
            }

            if (entry.Batch is not null)
            {
                var reconciled = await ReconcileBatchAsync(entry, state, ct);
                if (reconciled == entry) continue;
                entries[index] = reconciled;
                changed = true;
                continue;
            }

            if (state is not null && ReadSubscriptionCompletion(state, operation) is { } proof)
                operation = operation with
                {
                    State = proof.Confirmed ? ProxyOperationState.Succeeded : ProxyOperationState.Failed,
                    Stage = proof.Confirmed ? "completed" : "failed",
                    ProblemCode = proof.Confirmed ? "" : ProxyProblemCodes.ConfigApplyFailed,
                    CompletedAt = proof.CompletedAt
                };
            else
            {
                var draft = state is not null && HasPendingSubscriptionPublication(state, operation)
                    ? (Pending: true, Receipt: (ProxyDraftRefreshReceipt?)null)
                    : operation.Kind == "subscription.refresh" ? await ReconcileDraftAsync(operation.OperationId, null, ct) : default;
                if (draft.Receipt is { } receipt)
                    operation = operation with
                    {
                        State = receipt.Applied ? ProxyOperationState.Succeeded : ProxyOperationState.Failed,
                        Stage = receipt.Applied ? "completed" : "failed",
                        ProblemCode = receipt.Applied ? "" : ProxyProblemCodes.ConfigApplyFailed,
                        CompletedAt = receipt.Applied ? DateTimeOffset.UtcNow : receipt.At
                    };
                else if (draft.Pending)
                    operation = operation with
                    {
                        State = ProxyOperationState.Interrupted,
                        Stage = "publication_pending",
                        ProblemCode = ProxyProblemCodes.OperationInterrupted,
                        CompletedAt = null
                    };
            }

            if (operation == entry.Operation) continue;
            entries[index] = entry with { Operation = operation };
            changed = true;
        }
        if (!changed) return;
        try { await SaveAsync(entries, CancellationToken.None); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _recoveryBlocked = true;
            work.RequireRecovery();
            logger.LogError(error, "Proxy reconciliation could not persist the original operation ledger.");
            throw new RelaxKonOS.Server.Residency.ModuleUnavailableException("module-recovery-blocked", 30,
                "Proxy recovery could not persist the original operation ledger.", error);
        }
    }

    private async ValueTask DisposeRecoveryScopeAsync(AsyncServiceScope scope, IModuleWorkLease work, Guid operationId)
    {
        try { await scope.DisposeAsync(); }
        catch (Exception error)
        {
            _recoveryBlocked = true;
            workLeases.RetainFailedResource(work, scope);
            work.RequireRecovery();
            logger.LogError(error, "Original Proxy recovery scope could not be cleaned up. OperationId={OperationId}", operationId);
            throw new ModuleUnavailableException("module-recovery-blocked", 30,
                "Proxy recovery could not clean up the original operation scope.", error);
        }
    }

    private async Task<bool> HasConfirmedTunActionAsync(ProxyOperationDto operation, IModuleWorkLease work, CancellationToken ct)
    {
        if (mihomoReceipts is null) return false;
        var expected = operation.Kind switch
        {
            "tun.enable" => MihomoTunActionKind.Start,
            "tun.disable" or "tun.emergency-disable" => MihomoTunActionKind.Stop,
            _ => (MihomoTunActionKind?)null
        };
        if (expected is null) return false;
        try
        {
            var observed = await mihomoReceipts.QueryHelperAsync(ct, operation.OperationId);
            if (expected == MihomoTunActionKind.Start && observed.PendingOperationId == operation.OperationId
                && observed.MihomoTunAction is { Action: MihomoTunActionKind.Start, Outcome: RuntimeSwitchOutcome.RecoveryRequired } pending
                && pending.OperationId == operation.OperationId && pending.PublicationId != Guid.Empty)
            {
                if (scopes is null) return false;
                var scope = scopes.CreateAsyncScope();
                try
                {
                    var recovery = scope.ServiceProvider.GetRequiredService<MihomoNamedTunStartRecovery>();
                    if (!await recovery.TryRecoverAsync(operation.OperationId, pending.PublicationId, ct)) return false;
                }
                finally { await DisposeRecoveryScopeAsync(scope, work, operation.OperationId); }
                observed = await mihomoReceipts.QueryHelperAsync(CancellationToken.None, operation.OperationId);
                if (observed.MihomoTunAction?.PublicationId != pending.PublicationId) return false;
            }
            return observed.MihomoTunAction is { Outcome: RuntimeSwitchOutcome.Succeeded } receipt
                && receipt.OperationId == operation.OperationId && receipt.Action == expected;
        }
        catch (Exception error) when (error is RuntimeLifecycleException or IOException or UnauthorizedAccessException
            or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
        { return false; }
    }

    private Task<(bool Pending, ProxyDraftRefreshReceipt? Receipt)> ReconcileDraftAsync(Guid id, Guid? subscription, CancellationToken ct) =>
        subscriptions is not null && publication is not null
            ? new ProxyDraftRefreshRecovery(paths, subscriptions, publication).ReconcileAsync(id, subscription, ct)
            : Task.FromResult<(bool, ProxyDraftRefreshReceipt?)>(default);

    private static bool HasPendingRefresh(MihomoPublicationState state, Guid id) =>
        (state.Pending?.OperationId == id && state.Pending.Profile?.Refresh is not null)
        || (state.DirectReload?.OperationId == id && state.DirectReload.Profile?.Refresh is not null);

    private static bool IsSubscriptionPublication(string kind) => kind is "subscription.refresh" or "subscription.activate";

    private static bool HasPendingSubscriptionPublication(MihomoPublicationState state, ProxyOperationDto operation) =>
        operation.Kind == "subscription.activate"
            ? state.Pending?.OperationId == operation.OperationId && state.Pending.Profile?.ActivationSubscriptionId is not null
                || state.DirectReload?.OperationId == operation.OperationId && state.DirectReload.Profile?.ActivationSubscriptionId is not null
            : HasPendingRefresh(state, operation.OperationId);

    private static MihomoSubscriptionPublicationCompletion? ReadSubscriptionCompletion(MihomoPublicationState state, ProxyOperationDto operation) =>
        (operation.Kind == "subscription.activate" ? state.SubscriptionActivationCompletions : state.SubscriptionRefreshCompletions)
        ?.GetValueOrDefault(operation.OperationId);

    private ProxyOperationDto Visible(ProxyOperationDto operation)
    {
        if (operation.State is not (ProxyOperationState.Queued or ProxyOperationState.Running)
            || _running.ContainsKey(operation.OperationId))
            return operation;
        var pendingNative = IsPendingNativeStage(operation.Stage);
        return operation with
        {
            State = ProxyOperationState.Interrupted,
            Stage = pendingNative ? operation.Stage : "interrupted",
            ProblemCode = ProxyProblemCodes.OperationInterrupted,
            CompletedAt = pendingNative ? null : DateTimeOffset.UtcNow
        };
    }

    private async Task ExecuteAsync(ProxyOperationDto original, Func<ProxyOperationStageReporter, CancellationToken, Task<string?>> operation,
        IModuleWorkLease work)
    {
        var id = original.OperationId;
        try
        {
            var lastStage = "";
            await UpdateAsync(id, item => item with { State = ProxyOperationState.Running, Stage = "running",
                StartedAt = item.StartedAt ?? DateTimeOffset.UtcNow, CompletedAt = null });
            var problem = await operation(async stage =>
            {
                logger.LogDebug("Proxy operation {OperationId} entered stage {Stage}.", id, stage);
                await UpdateAsync(id, item => item with { Stage = stage });
                lastStage = stage;
            }, CancellationToken.None);
            var publicationPending = false;
            var batchPending = original.Kind == RefreshBatchKind && problem == ProxyProblemCodes.RecoveryRequired;
            var pendingNative = MihomoManagedTunOperations.IsPendingStage(lastStage) && problem == ProxyProblemCodes.RecoveryRequired
                || lastStage == SquidGatewayService.PublicationPending && SquidGatewayService.IsPublicationUnconfirmed(problem)
                || lastStage == SquidGatewayService.LifecyclePending && SquidGatewayService.IsLifecycleUnconfirmed(problem)
                || lastStage == SquidGatewayService.AccountPending && SquidGatewayService.IsAccountUnconfirmed(problem);
            if (IsSubscriptionPublication(original.Kind) && problem == ProxyProblemCodes.RecoveryRequired && publication is not null)
            {
                try
                {
                    var state = await publication.ReadAsync(CancellationToken.None);
                    publicationPending = HasPendingSubscriptionPublication(state, original) || ReadSubscriptionCompletion(state, original) is not null
                        || original.Kind == "subscription.refresh" && subscriptions is not null
                            && await subscriptions.ReadDraftRefreshIntentAsync(id, CancellationToken.None) is not null;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
                { publicationPending = true; }
                if (publicationPending) problem = ProxyProblemCodes.OperationInterrupted;
            }
            if (!string.IsNullOrEmpty(problem))
                logger.LogWarning("Proxy operation {OperationId} failed with {ProblemCode}.", id, problem);
            else
                logger.LogInformation("Proxy operation {OperationId} completed.", id);
            await UpdateAsync(id, item => item with
            {
                State = publicationPending || batchPending || pendingNative ? ProxyOperationState.Interrupted
                    : string.IsNullOrEmpty(problem) ? ProxyOperationState.Succeeded : ProxyOperationState.Failed,
                Stage = pendingNative ? lastStage
                    : batchPending ? BatchPending : publicationPending ? "publication_pending" : string.IsNullOrEmpty(problem) ? "completed" : "failed",
                ProblemCode = batchPending ? ProxyProblemCodes.OperationInterrupted : problem ?? "",
                CompletedAt = publicationPending || batchPending || pendingNative ? null : DateTimeOffset.UtcNow,
            });
        }
        catch (Exception exception)
        {
            if (exception is ProxyOperationCleanupException { Resource: { } resource })
            {
                await _gate.WaitAsync();
                try
                {
                    _recoveryBlocked = true;
                    workLeases.RetainFailedResource(work, resource);
                }
                finally { _gate.Release(); }
            }
            logger.LogWarning(exception, "Proxy operation {OperationId} failed.", id);
            await UpdateEntryAsync(id, entry =>
            {
                var pendingStep = exception is not ProxyOperationCleanupException
                    && entry.Batch?.Any(step => step.State == RefreshStepState.Running) == true;
                var pendingNative = IsPendingNativeStage(entry.Operation.Stage);
                return entry with { Operation = entry.Operation with
                {
                    State = pendingStep || pendingNative ? ProxyOperationState.Interrupted : ProxyOperationState.Failed,
                    Stage = pendingNative ? entry.Operation.Stage : pendingStep ? BatchPending : "failed",
                    ProblemCode = ProxyProblemCodes.OperationInterrupted,
                    CompletedAt = pendingStep || pendingNative ? null : DateTimeOffset.UtcNow
                } };
            });
            if (exception is ProxyOperationCleanupException) throw;
        }
    }

    private async Task UpdateAsync(Guid id, Func<ProxyOperationDto, ProxyOperationDto> update)
        => await UpdateEntryAsync(id, entry => entry with { Operation = update(entry.Operation) });

    private async Task UpdateEntryAsync(Guid id, Func<Entry, Entry> update)
    {
        await _gate.WaitAsync();
        try
        {
            var entries = await ReadEntriesAsync(paths, CancellationToken.None);
            var index = Array.FindIndex(entries, entry => entry.Operation.OperationId == id);
            if (index < 0) throw new InvalidDataException("Proxy operation responsibility disappeared before terminal confirmation.");
            entries[index] = update(entries[index]);
            await SaveAsync(entries, CancellationToken.None);
        }
        finally { _gate.Release(); }
    }

    private static bool IsUnresolved(Entry entry) => !IsSettledBatchInterruption(entry) && IsUnresolved(entry.Operation);

    private static bool IsPendingNativeStage(string stage) => MihomoManagedTunOperations.IsPendingStage(stage)
        || stage is SquidGatewayService.PublicationPending or SquidGatewayService.LifecyclePending or SquidGatewayService.AccountPending;

    private static bool IsUnresolved(ProxyOperationDto operation) =>
        operation.State is ProxyOperationState.Queued or ProxyOperationState.Running or ProxyOperationState.Interrupted
        || operation.State == ProxyOperationState.Failed && (operation.ProblemCode == ProxyProblemCodes.OperationInterrupted
            || operation.Kind == SquidGatewayService.PublicationKind && SquidGatewayService.IsPublicationUnconfirmed(operation.ProblemCode));

    internal const int MaximumLedgerBytes = 32 * 1024 * 1024;
    internal const string LedgerFileName = "proxy-operations.json";

    internal static bool SettledForPurge(ReadOnlyMemory<byte> bytes) => !DecodeEntries(bytes).Any(IsUnresolved);

    private static async Task<Entry[]> ReadEntriesAsync(IProxyPlatformPaths paths, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(paths.GetStateDirectory(), LedgerFileName);
        RelaxKonOS.ManagedRuntimes.RuntimeSourceStore.RequireNoLinks(path);
        byte[] bytes;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is 0 or > MaximumLedgerBytes) throw new InvalidDataException("Invalid Proxy operation ledger size.");
            bytes = new byte[checked((int)stream.Length)]; await stream.ReadExactlyAsync(bytes, ct);
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        return DecodeEntries(bytes);
    }

    private static Entry[] DecodeEntries(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        RejectDuplicates(document.RootElement);
        var entries = JsonSerializer.Deserialize<Entry[]>(bytes.Span, Json)
            ?? throw new InvalidDataException("Invalid Proxy operation ledger.");
        var keys = new HashSet<string>(StringComparer.Ordinal); var ids = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.IdempotencyKey) || entry.IdempotencyKey.Length > 200
                || !keys.Add(entry.IdempotencyKey) || entry.Operation is not { } item || item.OperationId == Guid.Empty
                || !ids.Add(item.OperationId) || !Enum.IsDefined(item.State) || string.IsNullOrEmpty(item.Kind)
                || item.Stage is null || item.ProblemCode is null || !IsValidBatch(entry)
                || entry.RequestIdentity is { } identity && (identity.Length != 64 || !identity.All(Uri.IsHexDigit)))
                throw new InvalidDataException("Invalid Proxy operation ledger entry.");
            if (entry.Batch is { } steps && steps.Any(step => !ids.Add(step.OperationId)))
                throw new InvalidDataException("Duplicate Proxy refresh operation ID.");
        }
        return entries;
    }

    private static void RejectDuplicates(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate Proxy operation ledger property.");
                    RejectDuplicates(property.Value);
                }

                break;
            }
            case JsonValueKind.Array:
            {
                foreach (var item in value.EnumerateArray()) RejectDuplicates(item);
                break;
            }
        }
    }

    private async Task SaveAsync(Entry[] entries, CancellationToken cancellationToken, Func<Task<bool>>? canAdmit = null)
    {
        var dir = paths.GetStateDirectory(); Directory.CreateDirectory(dir); SetPrivateDirectory(dir);
        var path = Path.Combine(dir, LedgerFileName); var temporary = path + ".new";
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, entries, cancellationToken: cancellationToken);
            if (stream.Length > MaximumLedgerBytes) throw new InvalidDataException("Proxy operation ledger requires retention maintenance.");
        }
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        if (canAdmit != null)
        {
            // Only admission depends on the request. Never retain this callback
            // in the accepted operation or require a live client at completion.
            try
            {
                if (!await canAdmit())
                    throw new ProxyOperationValidationException(ProxyProblemCodes.PermissionDenied);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                File.Delete(temporary);
                throw;
            }
        }
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record Entry(string IdempotencyKey, ProxyOperationDto Operation,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        RefreshStep[]? Batch = null, string? RequestIdentity = null);

    private static void SetPrivateDirectory(string path)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}

public sealed class ProxyOperationValidationException(string problemCode) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
}
