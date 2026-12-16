using System.Security.Claims;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.ServerModule.Tailscale;

/// <summary>
/// Binds one first-login attempt to the authenticated account, login session and host installation.
/// The challenge URL is returned once and never enters the durable operation record.
/// </summary>
public sealed class TailscaleLoginCoordinator(TailscaleLoginJournal journal, ITailscaleLoginHost host,
    ITailscaleControlAuthorization grants, Func<Guid> readHostId, TimeProvider? timeProvider = null) : ITailscaleLogin
{
    private static readonly TimeSpan PlanLifetime = TimeSpan.FromMinutes(5);
    private DateTimeOffset Now => (timeProvider ?? TimeProvider.System).GetUtcNow();

    public async Task<TailscaleLoginOperation> PrepareAsync(ClaimsPrincipal principal, TailscaleLoginPrepareRequest request, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (request.OperationId == Guid.Empty) throw new TailscaleControlException(400, "tailscale.invalid_request");
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        if (journal.Read(request.OperationId) is { } existing)
        {
            if (existing.Owner != owner || existing.SessionId != session || existing.HostId != HostId()) throw NotFound();
            return Normalize(existing).Operation;
        }
        var observation = await host.ObserveAsync(ct);
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (observation.BackendState != "NeedsLogin" || !observation.CanStart || !Valid(observation))
            throw new TailscaleControlException(409, "tailscale.login.not_available");
        var now = Now;
        var operation = new TailscaleLoginOperation(request.OperationId, TailscaleLoginState.Prepared, observation.Revision,
            now.Add(PlanLifetime), now);
        journal.Save(new StoredTailscaleLoginOperation(owner, session, HostId(), operation, observation));
        return operation;
    }

    public async Task<TailscaleLoginOperation> ExecuteAsync(ClaimsPrincipal principal, Guid operationId, bool confirmed, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        using var lease = await journal.AcquireAsync(ct);
        var stored = Owned(owner, session, operationId);
        if (stored.Operation.State != TailscaleLoginState.Prepared) return Normalize(stored).Operation;
        if (!confirmed) throw new TailscaleControlException(400, "tailscale.confirmation_required");
        if (stored.Operation.ExpiresAt <= Now) return SaveState(stored, TailscaleLoginState.Rejected, "tailscale.plan_expired").Operation;
        RequireGrant(principal);
        // Observe before writing Applying: a changed host or an already-running login never starts a native command here.
        var observation = await host.ObserveAsync(ct);
        if (observation.BackendState != "NeedsLogin" || !Valid(observation) || !observation.CanStart || observation.Revision != stored.Operation.ExpectedRevision)
            return SaveState(stored, TailscaleLoginState.Rejected, "tailscale.login.state_changed").Operation;
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (stored.Operation.ExpiresAt <= Now)
            return SaveState(stored, TailscaleLoginState.Rejected, "tailscale.plan_expired").Operation;
        return await DispatchAsync(stored);
    }

    public async Task<TailscaleLoginOperation> ExecuteReviewedAsync(ClaimsPrincipal principal, TailscaleScopedExecution execution,
        Func<CancellationToken, Task<string>> revalidate, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (!execution.Confirmed || execution.Plan == null)
            throw new TailscaleControlException(400, "tailscale.confirmation_required");
        var plan = execution.Plan;
        plan.OnDeserialized();
        if (plan.Request.Action != "login") throw new TailscaleControlException(400, "tailscale.invalid_request");
        var id = plan.Request.OperationId;
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var hostId = HostId();
        if (journal.Read(id) is { } existing)
        {
            if (existing.Owner != owner || existing.SessionId != session || existing.HostId != hostId) throw NotFound();
            if (existing.Review != plan) throw new TailscaleControlException(409, "tailscale.idempotency_conflict");
            return Normalize(existing).Operation;
        }
        if (plan.ExpiresAt <= Now) throw new TailscaleControlException(409, "tailscale.plan_expired");
        var observation = await host.ObserveAsync(ct);
        if (!Valid(observation) || !observation.CanStart || observation.BackendState != "NeedsLogin" ||
            observation.Revision != await revalidate(ct) || HostId() != hostId)
            throw new TailscaleControlException(409, "tailscale.login.state_changed");
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        var now = Now;
        if (plan.ExpiresAt <= now) throw new TailscaleControlException(409, "tailscale.plan_expired");
        var operation = new TailscaleLoginOperation(id, TailscaleLoginState.Applying, observation.Revision,
            plan.ExpiresAt, now);
        return await DispatchAsync(new(owner, session, hostId, operation, observation, Review: plan));
    }

    private async Task<TailscaleLoginOperation> DispatchAsync(StoredTailscaleLoginOperation stored)
    {
        var operationId = stored.Operation.OperationId;
        stored = SaveState(stored, TailscaleLoginState.Applying);
        TailscaleLoginReceipt receipt;
        try { receipt = await host.BeginAsync(new TailscaleLoginCommand(Intent(stored), true), CancellationToken.None); }
        catch { return SaveState(stored, TailscaleLoginState.Unknown, "tailscale.login.outcome_unknown").Operation; }
        if (receipt.OperationId != operationId || receipt.State is not (TailscaleLoginState.Issued or TailscaleLoginState.Completed or TailscaleLoginState.ApprovalRequired))
            return SaveState(stored, TailscaleLoginState.Unknown, "tailscale.login.outcome_unknown").Operation;
        return SaveState(stored, receipt.State).Operation;
    }

    public async Task<TailscaleLoginOperation> GetAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        using var lease = await journal.AcquireAsync(ct);
        return (await ReconcileAsync(Normalize(Owned(owner, session, operationId, sameSession: false)), ct)).Operation;
    }

    public Task<TailscaleLoginChallengeResponse> ReadChallengeAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct) =>
        TakeChallengeAsync(principal, operationId, null, ct);

    public Task<TailscaleLoginChallengeResponse> ReadReviewedChallengeAsync(ClaimsPrincipal principal, Guid operationId, string scopeRef, CancellationToken ct) =>
        TakeChallengeAsync(principal, operationId, scopeRef ?? throw NotFound(), ct);

    private async Task<TailscaleLoginChallengeResponse> TakeChallengeAsync(ClaimsPrincipal principal, Guid operationId, string? scopeRef, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        var stored = Normalize(Owned(owner, session, operationId));
        RequireGrant(principal);
        if (stored.Review?.Request.ScopeRef != scopeRef) throw NotFound();
        if (stored.ChallengeClaimed || stored.Operation.State != TailscaleLoginState.Issued || stored.Operation.Closure is not null)
            throw new TailscaleControlException(409, "tailscale.login.challenge_unavailable");
        if (stored.Operation.ExpiresAt <= Now)
            throw new TailscaleControlException(409, "tailscale.plan_expired");
        var challenge = await host.ReadChallengeAsync(Intent(stored), ct);
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (stored.Operation.ExpiresAt <= Now)
            throw new TailscaleControlException(409, "tailscale.plan_expired");
        if (challenge.OperationId != operationId || !TailscaleLoginUrl.IsOfficial(challenge.AuthenticationUrl)
            || !Valid(challenge.Observation) || challenge.Observation.BackendState != "NeedsLogin"
            || challenge.Observation.PreferencesRevision != stored.Baseline.PreferencesRevision)
            throw new TailscaleControlException(409, "tailscale.login.challenge_unavailable");
        // Native status can remain readable. Claim under the lease before releasing the reviewed response.
        if (stored.Review != null) journal.Save(stored with { ChallengeClaimed = true });
        return new TailscaleLoginChallengeResponse(operationId, challenge.AuthenticationUrl, stored.Operation.ExpiresAt);
    }

    public async Task<TailscaleLoginRecoverySnapshot> ReadRecoveryAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = await ReconcileAsync(Normalize(Owned(owner, session, operationId, sameSession: false)), ct);
        RequireGrant(principal);
        if (stored.Operation.Closure is { } closed) return new TailscaleLoginRecoverySnapshot(operationId, closed.Observation, false, closed);
        if (stored.Operation.State is not (TailscaleLoginState.Unknown or TailscaleLoginState.Issued or TailscaleLoginState.ApprovalRequired))
            throw new TailscaleControlException(409, "tailscale.login.recovery.state_invalid");
        var observation = await host.ReadRecoveryAsync(Intent(stored), ct);
        RequireGrant(principal);
        if (!Valid(observation)) throw new TailscaleControlException(409, "tailscale.login.recovery.receipt_mismatch");
        var plan = new TailscaleLoginRecoveryPlan(session, observation.Revision, Now.Add(PlanLifetime));
        journal.Save(stored with { RecoveryPlan = plan });
        return new TailscaleLoginRecoverySnapshot(operationId, observation, true, ExpiresAt: plan.ExpiresAt);
    }

    public Task<TailscaleLoginOperation> CloseAsync(ClaimsPrincipal principal, TailscaleLoginCloseRequest request, CancellationToken ct) =>
        CloseCoreAsync(principal, request.OperationId, request, null, ct);

    public Task<TailscaleLoginOperation> CloseReviewedAsync(ClaimsPrincipal principal, Guid operationId,
        Func<string, DateTimeOffset, CancellationToken, Task<bool>> verify, CancellationToken ct) =>
        CloseCoreAsync(principal, operationId, null, verify, ct);

    private async Task<TailscaleLoginOperation> CloseCoreAsync(ClaimsPrincipal principal, Guid operationId, TailscaleLoginCloseRequest? request,
        Func<string, DateTimeOffset, CancellationToken, Task<bool>>? verify, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (operationId == Guid.Empty || request != null && (!request.Confirmed || !Revision(request.ExpectedRevision)))
            throw new TailscaleControlException(400, "tailscale.confirmation_required");
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = await ReconcileAsync(Normalize(Owned(owner, session, operationId, sameSession: false)), ct);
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
        if (stored.Operation.State is not (TailscaleLoginState.Unknown or TailscaleLoginState.Issued or TailscaleLoginState.ApprovalRequired))
            throw new TailscaleControlException(409, "tailscale.login.recovery.state_invalid");
        if (stored.RecoveryPlan is not { } plan || plan.SessionId != session || plan.ExpiresAt <= Now || plan.ExpectedRevision != request.ExpectedRevision)
            throw new TailscaleControlException(409, "tailscale.login.recovery.preview_required");
        var preview = await host.ReadRecoveryAsync(Intent(stored), ct);
        if (preview.Revision != request.ExpectedRevision)
            throw new TailscaleControlException(409, "tailscale.login.recovery.not_ready");
        if (verify != null && !await verify(plan.ExpectedRevision, plan.ExpiresAt, ct))
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (plan.ExpiresAt <= Now) throw new TailscaleControlException(409, "tailscale.login.recovery.preview_required");
        stored = stored with { ClosingRequest = request, RecoveryPlan = verify == null ? stored.RecoveryPlan : null };
        journal.Save(stored);
        var closure = await host.CloseAsync(Intent(stored), request, CancellationToken.None);
        return AcceptClosure(stored, closure).Operation;
    }

    private async Task<StoredTailscaleLoginOperation> ReconcileAsync(StoredTailscaleLoginOperation stored, CancellationToken ct)
    {
        if (stored.Operation.Closure is not null) return stored;
        if (stored.ClosingRequest is not null)
        {
            var closure = await host.GetClosureAsync(Intent(stored), ct);
            if (closure != null) return AcceptClosure(stored, closure);
        }
        return await ReconcileReceiptAsync(stored, ct);
    }

    /// <summary>A Helper receipt recorded before a Server crash is accepted once; it is never replayed.</summary>
    private async Task<StoredTailscaleLoginOperation> ReconcileReceiptAsync(StoredTailscaleLoginOperation stored, CancellationToken ct)
    {
        if (stored.Operation.Closure is not null
            || stored.Operation.State is not (TailscaleLoginState.Unknown or TailscaleLoginState.Issued or TailscaleLoginState.ApprovalRequired))
            return stored;
        var receipt = await host.GetReceiptAsync(Intent(stored), ct);
        return receipt is not null && receipt.OperationId == stored.Operation.OperationId && receipt.RecordedAt != default
            && receipt.State is (TailscaleLoginState.Issued or TailscaleLoginState.Completed or TailscaleLoginState.ApprovalRequired)
            && receipt.State != stored.Operation.State ? SaveState(stored with { RecoveryPlan = null }, receipt.State) : stored;
    }

    private StoredTailscaleLoginOperation AcceptClosure(StoredTailscaleLoginOperation stored, TailscaleLoginClosure closure)
    {
        if (closure.Intent != Intent(stored) || closure.ClosedAt == default
            || !Valid(closure.Observation) || stored.ClosingRequest?.ExpectedRevision != closure.Observation.Revision)
            throw new TailscaleControlException(409, "tailscale.login.recovery.receipt_mismatch");
        var updated = stored with
        {
            Operation = stored.Operation with { Closure = closure, UpdatedAt = closure.ClosedAt },
            RecoveryPlan = null,
            ClosingRequest = null,
        };
        journal.Save(updated);
        return updated;
    }

    private StoredTailscaleLoginOperation Normalize(StoredTailscaleLoginOperation stored)
    {
        switch (stored.Operation.State)
        {
            case TailscaleLoginState.Applying:
                return SaveState(stored, TailscaleLoginState.Unknown, "tailscale.operation.interrupted");
            case TailscaleLoginState.Prepared when stored.Operation.ExpiresAt <= Now:
                return SaveState(stored, TailscaleLoginState.Rejected, "tailscale.plan_expired");
            default:
                return stored;
        }
    }

    private StoredTailscaleLoginOperation SaveState(StoredTailscaleLoginOperation stored, TailscaleLoginState state, string? problem = null)
    {
        var updated = stored with
        {
            Operation = stored.Operation with { State = state, ProblemCode = problem, UpdatedAt = Now },
            RecoveryPlan = state is TailscaleLoginState.Rejected ? null : stored.RecoveryPlan,
        };
        journal.Save(updated);
        return updated;
    }

    // Only dispatch and challenge delivery require the original session. An owner may recover durable
    // evidence after reconnecting; recovery still demands a fresh grant and preserves the original intent.
    private StoredTailscaleLoginOperation Owned(TailscaleOperationOwner owner, Guid session, Guid id, bool sameSession = true) =>
        journal.Read(id) is { } stored && stored.Owner == owner && stored.HostId == HostId() && (!sameSession || stored.SessionId == session)
            ? stored : throw NotFound();

    private TailscaleLoginIntent Intent(StoredTailscaleLoginOperation stored) =>
        new(stored.Operation.OperationId, stored.HostId, stored.Owner.Subject, stored.SessionId,
            stored.Operation.ExpectedRevision, stored.Operation.ExpiresAt);

    private Guid HostId() => readHostId() is var id && id != Guid.Empty
        ? id : throw new TailscaleControlException(503, "tailscale.login.unavailable");

    private void RequireGrant(ClaimsPrincipal principal)
    {
        if (!grants.IsGranted(principal))
            throw new TailscaleControlException(403, "tailscale.elevation_required");
    }

    private static TailscaleControlException NotFound() => new(404, "tailscale.operation.not_found");
    private static bool Revision(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static bool Valid(TailscaleLoginObservation observation) => Revision(observation.Revision)
        && Revision(observation.PreferencesRevision)
        && observation.BackendState is "NeedsLogin" or "NeedsMachineAuth" or "Running" or "Stopped";
}
