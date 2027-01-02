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
        stored = SaveState(stored, TailscaleLoginState.Applying);
        TailscaleLoginReceipt receipt;
        try { receipt = await host.BeginAsync(new TailscaleLoginCommand(Intent(stored), true), CancellationToken.None); }
        catch { return SaveState(stored, TailscaleLoginState.Unknown, "tailscale.login.outcome_unknown").Operation; }
        if (!stored.Accepts(receipt))
            return SaveState(stored, TailscaleLoginState.Unknown, "tailscale.login.outcome_unknown").Operation;
        return SaveState(stored with { Receipt = receipt }, receipt.State).Operation;
    }

    public async Task<TailscaleLoginOperation> GetAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var result = (await ReconcileAsync(principal, Normalize(Owned(owner, session, operationId, sameSession: false)), ct)).Operation;
        RequireGrant(principal);
        return result;
    }

    public async Task<TailscaleLoginChallengeResponse> ReadReviewedChallengeAsync(ClaimsPrincipal principal, Guid operationId,
        string scopeRef, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = Normalize(Owned(owner, session, operationId));
        RequireGrant(principal);
        if (stored.Review.Request.ScopeRef != scopeRef) throw NotFound();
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
            || stored.Receipt is not { } receipt || receipt.ChallengeFingerprint != TailscaleLoginUrl.Fingerprint(challenge.AuthenticationUrl)
            || challenge.Observation is null || challenge.Observation.Revision != receipt.ObservedRevision
            || !Valid(challenge.Observation) || challenge.Observation.BackendState != "NeedsLogin"
            || challenge.Observation.PreferencesRevision != stored.Baseline.PreferencesRevision)
            throw new TailscaleControlException(409, "tailscale.login.challenge_unavailable");
        // Native status can remain readable. Claim under the lease before releasing the reviewed response.
        journal.Save(stored with { ChallengeClaimed = true });
        return new TailscaleLoginChallengeResponse(operationId, challenge.AuthenticationUrl, stored.Operation.ExpiresAt);
    }

    public async Task<TailscaleLoginRecoverySnapshot> ReadRecoveryAsync(ClaimsPrincipal principal, Guid operationId, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = await ReconcileAsync(principal, Normalize(Owned(owner, session, operationId, sameSession: false)), ct);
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

    public async Task<TailscaleLoginOperation> CloseReviewedAsync(ClaimsPrincipal principal, Guid operationId,
        Func<string, DateTimeOffset, CancellationToken, Task<bool>> verify, CancellationToken ct)
    {
        var (owner, session) = TailscaleOperationOwner.Read(principal);
        if (operationId == Guid.Empty)
            throw new TailscaleControlException(400, "tailscale.confirmation_required");
        RequireGrant(principal);
        using var lease = await journal.AcquireAsync(ct);
        RequireGrant(principal);
        var stored = await ReconcileAsync(principal, Normalize(Owned(owner, session, operationId, sameSession: false)), ct);
        RequireGrant(principal);
        if (stored.Operation.Closure != null || stored.RecoveryPlan is not { } plan ||
            plan.SessionId != session || plan.ExpiresAt <= Now ||
            !await verify(plan.ExpectedRevision, plan.ExpiresAt, ct))
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        if (stored.Operation.State is not (TailscaleLoginState.Unknown or TailscaleLoginState.Issued or TailscaleLoginState.ApprovalRequired))
            throw new TailscaleControlException(409, "tailscale.recovery.state_invalid");
        var request = new TailscaleLoginCloseRequest(operationId, plan.ExpectedRevision, true);
        var preview = await host.ReadRecoveryAsync(Intent(stored), ct);
        if (preview.Revision != request.ExpectedRevision)
            throw new TailscaleControlException(409, "tailscale.login.recovery.not_ready");
        if (!await verify(plan.ExpectedRevision, plan.ExpiresAt, ct))
            throw new TailscaleControlException(409, "tailscale.recovery.preview_required");
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        if (plan.ExpiresAt <= Now) throw new TailscaleControlException(409, "tailscale.login.recovery.preview_required");
        stored = stored with { ClosingRequest = request, RecoveryPlan = null };
        journal.Save(stored);
        var closure = await host.CloseAsync(Intent(stored), request, CancellationToken.None);
        return AcceptClosure(stored, closure).Operation;
    }

    private async Task<StoredTailscaleLoginOperation> ReconcileAsync(ClaimsPrincipal principal, StoredTailscaleLoginOperation stored, CancellationToken ct)
    {
        if (stored.Operation.Closure is not null) return stored;
        if (stored.ClosingRequest is not null)
        {
            var closure = await host.GetClosureAsync(Intent(stored), ct);
            RequireGrant(principal);
            ct.ThrowIfCancellationRequested();
            if (closure != null) return AcceptClosure(stored, closure);
        }
        return await ReconcileReceiptAsync(principal, stored, ct);
    }

    /// <summary>A Helper receipt recorded before a Server crash is accepted once; it is never replayed.</summary>
    private async Task<StoredTailscaleLoginOperation> ReconcileReceiptAsync(ClaimsPrincipal principal, StoredTailscaleLoginOperation stored, CancellationToken ct)
    {
        // The dispatch receipt is immutable. Later native state belongs to the recovery review.
        if (stored.Operation.Closure is not null || stored.Operation.State != TailscaleLoginState.Unknown) return stored;
        var receipt = await host.GetReceiptAsync(Intent(stored), ct);
        RequireGrant(principal);
        ct.ThrowIfCancellationRequested();
        return stored.Accepts(receipt)
            ? SaveState(stored with { Receipt = receipt, RecoveryPlan = null }, receipt!.State) : stored;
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
