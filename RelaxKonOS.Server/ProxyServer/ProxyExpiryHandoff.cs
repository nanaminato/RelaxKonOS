using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.Server.ProxyServer;

// One task per protected inbound ledger. An admission identifies an attempt, not a
// successful revocation. Only the original Helper receipt can settle a pending attempt.
internal sealed record ProxyExpiryClaim(Guid TaskId, string ExecutorId, Guid OperationId,
    string? PreviousExecutorId, Guid? PreviousOperationId)
{
    // Admission alone cannot establish a result. The publication writer records
    // settlement in the same encrypted write that clears the pending candidate.
    public ProxyServerPublicationOutcome Outcome { get; init; } = ProxyServerPublicationOutcome.InFlight;

    internal const string Core = "core";
    internal const string Worker = "proxy-expiry-worker";
}

// The caller holds ProxyPublicationGate across reconciliation, admission, Helper
// dispatch and settlement. Both timers stay armed. Only the due publication changes hands.
internal sealed class ProxyExpiryHandoff(ProxyServerStore store, ProxyServerState before,
    ProxyServerState pending, bool standalone, DateTimeOffset due) : ITaskHandoffHost
{
    private readonly ProxyExpiryClaim _claim = new(before.LastExpiryClaim?.TaskId ?? Guid.NewGuid(),
        standalone ? ProxyExpiryClaim.Worker : ProxyExpiryClaim.Core,
        pending.PendingPublicationOperationId ?? Guid.Empty,
        before.LastExpiryClaim?.ExecutorId, before.LastExpiryClaim?.OperationId);
    private ProxyServerState? _claimed;

    internal async Task<ProxyServerState> ClaimAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_claim.PreviousExecutorId is { } from && from != _claim.ExecutorId)
        {
            var descriptor = new ContinuousTaskDescriptor(_claim.TaskId, ContinuousTaskDomain.ProxyCredentialExpiry,
                from, UserExecution.ServerProcessIdentity.RequireTaskIdentity(), "due published credential", due, null, null, null,
                true, TaskHandoffDisposition.Continue);
            var result = await new ContinuousTaskHandoffCoordinator(this).HandoffAsync(descriptor,
                new(_claim.TaskId, from, _claim.ExecutorId, TaskHandoffDisposition.HandedOff), ct);
            if (result is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff }
                || result.ActiveExecutorId != _claim.ExecutorId)
                throw new ProxyServerException("proxy_server.recovery_required");
        }
        else if (!Settled() || !await ActivateExecutorAsync(_claim.TaskId, _claim.ExecutorId, ct) ||
                 !await VerifyNextTriggerAsync(_claim.TaskId, _claim.ExecutorId, CancellationToken.None))
            throw new ProxyServerException("proxy_server.recovery_required");
        return _claimed!;
    }

    private bool Settled() => before.PendingPublication is null && before.PendingPublicationOperationId is null &&
        !before.PendingRollback && !before.PendingQueuedPublication && before.PendingPreviousHash is null &&
        (before.LastExpiryClaim is not { } previous || previous.TaskId != Guid.Empty &&
            previous.ExecutorId is ProxyExpiryClaim.Core or ProxyExpiryClaim.Worker &&
            previous.OperationId != Guid.Empty && previous.OperationId != _claim.OperationId);

    private bool Original(Guid id, string executor) => id == _claim.TaskId && executor == _claim.PreviousExecutorId;

    public async Task<bool> FreezeExecutorAsync(Guid id, string executor, CancellationToken ct) =>
        Original(id, executor) && await store.MatchesAsync(before, ct);

    public Task<bool> VerifyLastBatchCompletedAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(Original(id, executor) && Settled());

    public Task<bool> VerifyTargetReadyAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(id == _claim.TaskId && executor == _claim.ExecutorId && _claim.OperationId != Guid.Empty &&
            _claimed == null && !ct.IsCancellationRequested && pending.PendingPublication != null &&
            !pending.PendingQueuedPublication && !pending.PendingRollback && before.Published != null &&
            pending.PendingPublication.Credentials.Count < before.Published.Credentials.Count);

    public async Task<bool> ActivateExecutorAsync(Guid id, string executor, CancellationToken ct)
    {
        if (!Settled() || !await VerifyTargetReadyAsync(id, executor, ct) || !await store.MatchesAsync(before, ct))
            return false;
        _claimed = pending with { LastExpiryClaim = _claim };
        await store.WriteAsync(_claimed, ct);
        return true;
    }

    public async Task<bool> VerifyNextTriggerAsync(Guid id, string executor, CancellationToken ct) =>
        id == _claim.TaskId && executor == _claim.ExecutorId && _claimed != null &&
        await store.MatchesAsync(_claimed, ct);

    public async Task<bool> ResumeExecutorAsync(Guid id, string executor, CancellationToken ct) =>
        Original(id, executor) && _claimed == null && await store.MatchesAsync(before, ct);
}
