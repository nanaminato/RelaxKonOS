using System.Security.Claims;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.ServerModule.Tailscale;

/// <summary>Serializes every mutation and journals intent before IPC. Interrupted writes are never replayed.</summary>
public sealed class TailscaleOperationCoordinator(TailscaleOperationJournal journal, ITailscaleControlHost host,
    ITailscaleControlAuthorization grants, TimeProvider? timeProvider = null) : ITailscaleControl
{
    private DateTimeOffset Now => (timeProvider ?? TimeProvider.System).GetUtcNow();
    // Viewing the connection snapshot is an observation, not a host change: any authenticated
    // account may read whether the daemon is connected and which preferences it uses. Peer
    // identities stay restricted by the status route, and every mutation still requires a
    // fresh HostNetworkChange/host/tailscale grant below.
    public Task<TailscaleControlSnapshot> ReadAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        TailscaleOperationOwner.Read(principal);
        return host.ReadAsync(ct);
    }

    public async Task<TailscaleOperation> PrepareAsync(ClaimsPrincipal principal, TailscalePrepareRequest request, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (request.OperationId == Guid.Empty || !Revision(request.ExpectedRevision) || !Enum.IsDefined(request.Action)
            || (request.Action == TailscaleAction.Configure) != (request.Configuration is not null)
            || (request.Action == TailscaleAction.ConfigurePreferences) != (request.Preferences is not null)
            || request.Configuration is not null && request.Action != TailscaleAction.Configure
            || request.Preferences is { } requested && !ValidPreferences(requested))
            throw new TailscaleControlException(400, "tailscale.invalid_request");
        request = request.Preferences is { } preferences
            ? request with { Preferences = preferences with { ExitNode = NormalizeExitNode(preferences.ExitNode) } }
            : request;
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        if (journal.Read(request.OperationId) is { } existing)
        {
            if (existing.Owner != owner || existing.SessionId != session || existing.Operation.Action != request.Action
                || existing.Operation.ExpectedRevision != request.ExpectedRevision || existing.Operation.Configuration != request.Configuration
                || existing.Operation.Preferences != request.Preferences)
                throw new TailscaleControlException(409, "tailscale.idempotency_conflict");
            return Normalize(existing).Operation;
        }
        var snapshot = await host.ReadAsync(ct);
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        ValidateBaseline(snapshot, request);
        var now = Now;
        var operation = new TailscaleOperation(request.OperationId, request.Action, TailscaleOperationState.Prepared,
            request.ExpectedRevision, now.AddMinutes(5), now, request.Configuration, Preferences: request.Preferences);
        journal.Save(new StoredTailscaleOperation(owner, session, operation, snapshot));
        return operation;
    }

    public async Task<TailscaleOperation> ExecuteAsync(ClaimsPrincipal principal, Guid operationId, bool confirmed, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        using var lease = await journal.AcquireAsync(ct);
        var stored = Owned(owner, operationId, session);
        if (stored.Operation.State != TailscaleOperationState.Prepared) return Normalize(stored).Operation;
        if (!confirmed) throw new TailscaleControlException(400, "tailscale.confirmation_required");
        if (stored.Operation.ExpiresAt <= Now) return Save(stored, TailscaleOperationState.Rejected, "tailscale.plan_expired");
        RequireGrant(principal);
        var operation = stored.Operation;
        var request = new TailscalePrepareRequest(operationId, operation.ExpectedRevision, operation.Action, operation.Configuration, operation.Preferences);
        ValidateBaseline(await host.ReadAsync(ct), request);
        // A prepared plan grants no authority: re-check after waiting for the lock and baseline read.
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (stored.Operation.ExpiresAt <= Now) return Save(stored, TailscaleOperationState.Rejected, "tailscale.plan_expired");
        return await DispatchAsync(stored, request);
    }

    public async Task<TailscaleOperation> ExecuteReviewedAsync(ClaimsPrincipal principal, TailscaleScopedExecution execution,
        Func<CancellationToken, Task<string>> revalidate, CancellationToken ct)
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
        var revision = await revalidate(ct);
        var request = new TailscalePrepareRequest(intent.OperationId, revision, action, Preferences: intent.Preferences);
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
        using var lease = await journal.AcquireAsync(ct);
        return (await ReconcileAsync(Owned(owner, operationId), ct)).Operation;
    }

    private async Task<StoredTailscaleOperation> ReconcileAsync(StoredTailscaleOperation stored, CancellationToken ct)
    {
        stored = await ReconcileClosureAsync(stored, ct);
        if (stored.Operation.Closure is not null) return stored;
        var operationId = stored.Operation.OperationId;
        if (stored.Operation.State is TailscaleOperationState.Applying or TailscaleOperationState.Unknown)
        {
            var receipt = await host.GetResultAsync(operationId, ct);
            var operation = stored.Operation;
            var request = new TailscalePrepareRequest(operationId, operation.ExpectedRevision, operation.Action, operation.Configuration, operation.Preferences);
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
        var stored = await ReconcileAsync(Owned(owner, operationId), ct);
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

    public Task<TailscaleOperation> CloseAsync(ClaimsPrincipal principal, TailscaleCloseRequest request, CancellationToken ct) =>
        CloseCoreAsync(principal, request.OperationId, request, null, ct);

    public Task<TailscaleOperation> CloseReviewedAsync(ClaimsPrincipal principal, Guid operationId,
        Func<string, DateTimeOffset, CancellationToken, Task<bool>> verify, CancellationToken ct) =>
        CloseCoreAsync(principal, operationId, null, verify, ct);

    private async Task<TailscaleOperation> CloseCoreAsync(ClaimsPrincipal principal, Guid operationId, TailscaleCloseRequest? request,
        Func<string, DateTimeOffset, CancellationToken, Task<bool>>? verify, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (operationId == Guid.Empty || request != null && (!request.Confirmed || !Revision(request.ExpectedRevision)))
            throw new TailscaleControlException(400, "tailscale.confirmation_required");
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = await ReconcileAsync(Owned(owner, operationId), ct);
        RequireGrant(principal);
        if (request == null)
        {
            if (verify == null || stored.Review == null || stored.RecoveryPlan is not { } previewPlan ||
                previewPlan.SessionId != session || previewPlan.ExpiresAt <= Now ||
                !await verify(previewPlan.ExpectedRevision, previewPlan.ExpiresAt, ct))
                throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
            request = new(operationId, previewPlan.ExpectedRevision, true);
        }
        else if (stored.Review != null)
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        if (stored.Operation.Closure is { } existing)
        {
            if (existing.Observation.Revision != request.ExpectedRevision) throw new TailscaleControlException(409, "tailscale.revision_conflict");
            return stored.Operation;
        }
        if (stored.Operation.State != TailscaleOperationState.Unknown || stored.RecoveryPlan is not { } plan
            || plan.SessionId != session || plan.ExpiresAt <= Now || plan.ExpectedRevision != request.ExpectedRevision)
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        var preview = await host.ReadRecoveryAsync(request.OperationId, ct);
        if (preview.OperationId != request.OperationId || !preview.CanClose || preview.Closure is not null
            || preview.Observation is not { } closeObservation
            || (!closeObservation.CanControl && stored.Operation.Action != TailscaleAction.Logout)
            || closeObservation.Revision != request.ExpectedRevision)
            throw new TailscaleControlException(409, "tailscale.recovery.not_ready");
        if (verify != null && !await verify(plan.ExpectedRevision, plan.ExpiresAt, ct))
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (plan.ExpiresAt <= Now) throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        stored = stored with { ClosingRequest = request, RecoveryPlan = verify == null ? stored.RecoveryPlan : null };
        journal.Save(stored);
        var closure = await host.CloseAsync(request, owner.Subject.ToString("D"), CancellationToken.None);
        return AcceptClosure(stored, closure).Operation;
    }

    private async Task<StoredTailscaleOperation> ReconcileClosureAsync(StoredTailscaleOperation stored, CancellationToken ct)
    {
        if (stored.Operation.Closure is not null || stored.ClosingRequest is null) return stored;
        var closure = await host.GetClosureAsync(stored.Operation.OperationId, ct);
        return closure is null ? stored : AcceptClosure(stored, closure);
    }
    private StoredTailscaleOperation AcceptClosure(StoredTailscaleOperation stored, TailscaleRecoveryClosure closure)
    {
        if (closure.OperationId != stored.Operation.OperationId || closure.Actor != stored.Owner.Subject.ToString("D")
            || closure.ClosedAt == default || closure.Observation is null || closure.Observation.Configuration is null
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
            case TailscaleOperationState.Prepared when stored.Operation.ExpiresAt <= Now:
                return stored with { Operation = Save(stored, TailscaleOperationState.Rejected, "tailscale.plan_expired") };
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
        TailscaleAction.Connect => snapshot.Connected && snapshot.Authenticated && snapshot.Configuration == baseline.Configuration,
        TailscaleAction.Disconnect => !snapshot.Connected && snapshot.Configuration == baseline.Configuration,
        TailscaleAction.Configure => snapshot.Configuration == request.Configuration && snapshot.Connected == baseline.Connected,
        TailscaleAction.ConfigurePreferences => snapshot.Preferences == request.Preferences
            && snapshot.Connected == baseline.Connected && snapshot.Authenticated,
        TailscaleAction.Logout => !snapshot.Authenticated && !snapshot.Connected,
        _ => false
    };
    private static bool ValidPreferences(TailscalePreferences preferences) => preferences.ExitNode is null or "" or "auto:any"
        || System.Net.IPAddress.TryParse(preferences.ExitNode, out _);
    private static string? NormalizeExitNode(string? value) => value == "auto:any" ? "auto:any"
        : value is { Length: > 0 } && System.Net.IPAddress.TryParse(value, out var address) ? address.ToString() : null;
    private void RequireGrant(ClaimsPrincipal principal)
    {
        if (!grants.IsGranted(principal))
            throw new TailscaleControlException(403, "tailscale.elevation_required");
    }
    private static bool Revision(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
