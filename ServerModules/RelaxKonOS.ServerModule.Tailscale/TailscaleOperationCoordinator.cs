using System.Security.Claims;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.ServerModule.Tailscale;

/// <summary>Serializes every mutation and journals intent before IPC. Interrupted writes are never replayed.</summary>
public sealed class TailscaleOperationCoordinator(TailscaleOperationJournal journal, ITailscaleControlHost host,
    ITailscaleControlAuthorization grants, TimeProvider? timeProvider = null) : ITailscaleControl
{
    private DateTimeOffset Now => (timeProvider ?? TimeProvider.System).GetUtcNow();
    public async Task<TailscaleOperation> ExecuteReviewedAsync(ClaimsPrincipal principal, TailscaleScopedExecution execution,
        Func<CancellationToken, Task<TailscaleControlApproval>> revalidate, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (!execution.Confirmed || execution.Plan == null)
            throw new TailscaleControlException(400, "tailscale.confirmation_required");
        var plan = execution.Plan;
        plan.OnDeserialized();
        var intent = plan.Request;
        var action = intent.Action switch
        {
            "connect" => TailscaleAction.Connect,
            "disconnect" => TailscaleAction.Disconnect,
            "preferences" => TailscaleAction.ConfigurePreferences,
            "logout" => TailscaleAction.Logout,
            _ => throw new TailscaleControlException(400, "tailscale.invalid_request")
        };
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        if (journal.Read(intent.OperationId) is { } existing)
        {
            if (existing.Owner != owner || existing.SessionId != session || existing.Review != plan)
                throw new TailscaleControlException(409, "tailscale.idempotency_conflict");
            return Normalize(existing).Operation;
        }
        if (plan.ExpiresAt <= Now) throw new TailscaleControlException(409, "tailscale.plan_expired");
        var baseline = await host.ReadAsync(ct);
        var (revision, fingerprint) = await revalidate(ct);
        var request = new TailscalePrepareRequest(intent.OperationId, revision, action, intent.Preferences, fingerprint);
        if (!request.HasValidExitNodeBinding())
            throw new TailscaleControlException(409, "tailscale.revision_conflict");
        ValidateBaseline(baseline, request);
        if (intent.Preferences is { } desired && (!ValidPreferences(desired) || plan.PreviousPreferences != baseline.Preferences))
            throw new TailscaleControlException(409, "tailscale.revision_conflict");
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        var now = Now;
        if (plan.ExpiresAt <= now) throw new TailscaleControlException(409, "tailscale.plan_expired");
        var operation = new TailscaleOperation(intent.OperationId, action, TailscaleOperationState.Applying, revision,
            plan.ExpiresAt, now, Preferences: intent.Preferences);
        return await DispatchAsync(new(owner, session, operation, baseline, Review: plan), request);
    }

    private async Task<TailscaleOperation> DispatchAsync(StoredTailscaleOperation stored, TailscalePrepareRequest request)
    {
        var operationId = request.OperationId;
        Save(stored, TailscaleOperationState.Applying);
        try
        {
            // Submission becomes independent of HTTP cancellation only after the durable Applying record.
            var result = await host.ExecuteAsync(request, CancellationToken.None);
            if (result.OperationId != operationId || !result.Completed || result.Snapshot is not { } observed
                || !Revision(observed.Revision) || !Matches(request, stored.Baseline, observed))
                return Save(stored, TailscaleOperationState.Unknown, "tailscale.operation.outcome_unknown");
            return Save(stored, TailscaleOperationState.Applied, revision: observed.Revision);
        }
        catch { return Save(stored, TailscaleOperationState.Unknown, "tailscale.operation.outcome_unknown"); }
    }

    public async Task<TailscaleOperation> GetAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct)
    {
        var (owner, _) = TailscaleOperationOwner.Read(principal);
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var result = (await ReconcileAsync(principal, Owned(owner, operationId), ct)).Operation;
        RequireGrant(principal);
        return result;
    }

    private async Task<StoredTailscaleOperation> ReconcileAsync(ClaimsPrincipal principal, StoredTailscaleOperation stored, CancellationToken ct)
    {
        stored = await ReconcileClosureAsync(principal, stored, ct);
        if (stored.Operation.Closure is not null) return stored;
        var operationId = stored.Operation.OperationId;
        if (stored.Operation.State is TailscaleOperationState.Applying or TailscaleOperationState.Unknown)
        {
            var receipt = await host.GetResultAsync(operationId, ct);
            RequireGrant(principal);
            ct.ThrowIfCancellationRequested();
            var operation = stored.Operation;
            var request = new TailscalePrepareRequest(operationId, operation.ExpectedRevision, operation.Action, operation.Preferences);
            if (receipt?.OperationId == operationId && receipt.Completed && receipt.Snapshot is { } observed
                && Revision(observed.Revision) && Matches(request, stored.Baseline, observed))
            {
                stored = stored with { RecoveryPlan = null };
                return stored with { Operation = Save(stored, TailscaleOperationState.Applied, revision: observed.Revision) };
            }
        }
        return Normalize(stored);
    }

    public async Task<TailscaleRecoverySnapshot> ReadRecoveryAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = await ReconcileAsync(principal, Owned(owner, operationId), ct);
        RequireGrant(principal);
        if (stored.Operation.Closure is { } closed) return new TailscaleRecoverySnapshot(operationId, closed.Observation, false, closed);
        if (stored.Operation.State != TailscaleOperationState.Unknown) throw new TailscaleControlException(409, "tailscale.recovery.state_invalid");
        var recovery = await host.ReadRecoveryAsync(operationId, ct);
        RequireGrant(principal);
        if (recovery.OperationId != operationId || recovery.Closure is not null)
            throw new TailscaleControlException(409, "tailscale.recovery.receipt_mismatch");
        var plan = recovery.CanClose && recovery.Observation is { } observation && Revision(observation.Revision)
            && (stored.Operation.Action == TailscaleAction.Logout || observation.CanControl)
            ? new TailscaleRecoveryPlan(session, observation.Revision, Now.AddMinutes(5)) : null;
        journal.Save(stored with { RecoveryPlan = plan });
        return recovery with { CanClose = plan is not null, ExpiresAt = plan?.ExpiresAt };
    }

    public async Task<TailscaleOperation> CloseReviewedAsync(ClaimsPrincipal principal, Guid operationId,
        Func<string, DateTimeOffset, CancellationToken, Task<bool>> verify, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (operationId == Guid.Empty)
            throw new TailscaleControlException(400, "tailscale.confirmation_required");
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = await ReconcileAsync(principal, Owned(owner, operationId), ct);
        RequireGrant(principal);
        if (stored.Operation.Closure != null || stored.RecoveryPlan is not { } plan ||
            plan.SessionId != session || plan.ExpiresAt <= Now ||
            !await verify(plan.ExpectedRevision, plan.ExpiresAt, ct))
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        if (stored.Operation.State != TailscaleOperationState.Unknown)
            throw new TailscaleControlException(409, "tailscale.recovery.state_invalid");
        var request = new TailscaleCloseRequest(operationId, plan.ExpectedRevision, true);
        var preview = await host.ReadRecoveryAsync(request.OperationId, ct);
        if (preview.OperationId != request.OperationId || !preview.CanClose || preview.Closure is not null
            || preview.Observation is not { } closeObservation
            || (!closeObservation.CanControl && stored.Operation.Action != TailscaleAction.Logout)
            || closeObservation.Revision != request.ExpectedRevision)
            throw new TailscaleControlException(409, "tailscale.recovery.not_ready");
        if (!await verify(plan.ExpectedRevision, plan.ExpiresAt, ct))
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (plan.ExpiresAt <= Now) throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        stored = stored with { ClosingRequest = request, RecoveryPlan = null };
        journal.Save(stored);
        var closure = await host.CloseAsync(request, owner.Subject.ToString("D"), CancellationToken.None);
        return AcceptClosure(stored, closure).Operation;
    }

    private async Task<StoredTailscaleOperation> ReconcileClosureAsync(ClaimsPrincipal principal, StoredTailscaleOperation stored, CancellationToken ct)
    {
        if (stored.Operation.Closure is not null || stored.ClosingRequest is null) return stored;
        var closure = await host.GetClosureAsync(stored.Operation.OperationId, ct);
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        return closure is null ? stored : AcceptClosure(stored, closure);
    }
    private StoredTailscaleOperation AcceptClosure(StoredTailscaleOperation stored, TailscaleRecoveryClosure closure)
    {
        if (closure.OperationId != stored.Operation.OperationId || closure.Actor != stored.Owner.Subject.ToString("D")
            || closure.ClosedAt == default || closure.Observation is null || closure.Observation.Preferences is null
            || !closure.Observation.CanControl && stored.Operation.Action != TailscaleAction.Logout
            || stored.ClosingRequest?.ExpectedRevision != closure.Observation.Revision || !Revision(closure.Observation.Revision)
            || stored.Operation.State != TailscaleOperationState.Unknown)
            throw new TailscaleControlException(409, "tailscale.recovery.receipt_mismatch");
        var closed = stored with { Operation = stored.Operation with { Closure = closure, UpdatedAt = closure.ClosedAt }, RecoveryPlan = null };
        journal.Save(closed);
        return closed;
    }

    private StoredTailscaleOperation Normalize(StoredTailscaleOperation stored)
    {
        switch (stored.Operation.State)
        {
            case TailscaleOperationState.Applying:
                return stored with { Operation = Save(stored, TailscaleOperationState.Unknown, "tailscale.operation.interrupted") };
            default:
                return stored;
        }
    }

    private StoredTailscaleOperation Owned(TailscaleOperationOwner owner, Guid id, Guid? session = null)
    {
        var stored = journal.Read(id);
        return stored is not null && stored.Owner == owner && (session == null || stored.SessionId == session)
            ? stored : throw new TailscaleControlException(404, "tailscale.operation.not_found");
    }

    private TailscaleOperation Save(StoredTailscaleOperation stored, TailscaleOperationState state, string? problem = null, string? revision = null)
    {
        var operation = stored.Operation with { State = state, ProblemCode = problem, ObservedRevision = revision, UpdatedAt = Now };
        journal.Save(stored with { Operation = operation });
        return operation;
    }

    private static void ValidateBaseline(TailscaleControlSnapshot snapshot, TailscalePrepareRequest request)
    {
        if (!snapshot.CanControl || !Revision(snapshot.Revision)) throw new TailscaleControlException(409, "tailscale.control_unavailable");
        if (snapshot.Revision != request.ExpectedRevision) throw new TailscaleControlException(409, "tailscale.revision_conflict");
        switch (request.Action)
        {
            case TailscaleAction.Connect when !snapshot.Authenticated:
                throw new TailscaleControlException(409, "tailscale.login_required");
            case TailscaleAction.ConfigurePreferences when snapshot.Preferences is null:
                throw new TailscaleControlException(409, "tailscale.control_unavailable");
            case TailscaleAction.Logout when !snapshot.Authenticated:
                throw new TailscaleControlException(409, "tailscale.control_unavailable");
        }
    }

    private static bool Matches(TailscalePrepareRequest request, TailscaleControlSnapshot baseline, TailscaleControlSnapshot snapshot) => request.Action switch
    {
        TailscaleAction.Connect => snapshot.Connected && snapshot.Authenticated && snapshot.Preferences == baseline.Preferences,
        TailscaleAction.Disconnect => !snapshot.Connected && snapshot.Preferences == baseline.Preferences,
        TailscaleAction.ConfigurePreferences => snapshot.Preferences == request.Preferences
            && snapshot.Connected == baseline.Connected && snapshot.Authenticated,
        TailscaleAction.Logout => !snapshot.Authenticated && !snapshot.Connected,
        _ => false
    };
    private static bool ValidPreferences(TailscalePreferences preferences) => preferences.ExitNode is null or "" or "auto:any"
        || System.Net.IPAddress.TryParse(preferences.ExitNode, out _);
    private void RequireGrant(ClaimsPrincipal principal)
    {
        if (!grants.IsGranted(principal))
            throw new TailscaleControlException(403, "tailscale.elevation_required");
    }
    private static bool Revision(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
