using RelaxKonOS.Server.Storage;
using RelaxKonOS.Protocol.Firewall;
using static RelaxKonOS.Protocol.Firewall.FirewallOperationPhase;

namespace RelaxKonOS.Server.Firewall;

// The restricted executor seals the original native state before dispatch. No raw commands or caller paths.
internal sealed record FirewallRecoveryPlan<TApproval>(Guid OperationId, TApproval Approved,
    string ExpectedAfter, string ProtectedOriginal);
internal enum FirewallNativeOutcome { Unknown, Rejected, Applied, Restored, RemovalObserved }
internal sealed record FirewallNativeReceipt(Guid OperationId, string RecoveryRevision, FirewallNativeOutcome Outcome,
    string NativeRevision)
{
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? RemovedAt { get; init; }
}
internal sealed record FirewallChecks(string NativeRevision, bool AllowedPath, bool DeniedPath, bool ManagementPath)
{
    internal bool Passed => AllowedPath && DeniedPath && ManagementPath;
}

internal interface IConditionalFirewallHost<TApproval>
{
    Task<FirewallRecoveryPlan<TApproval>> PrepareAsync(Guid id, TApproval approved, CancellationToken ct);
    // Re-enumerate and compare under the native lock. Unsupported atomicity must reject before changing anything.
    Task<FirewallNativeReceipt> ApplyIfCurrentAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct);
    Task<FirewallNativeReceipt?> ReadReceiptAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct);
    Task<FirewallChecks> CheckAsync(FirewallRecoveryPlan<TApproval> plan, bool original, CancellationToken ct);
    // Compare with ExpectedAfter under the same native lock before restoring the sealed original.
    Task<FirewallNativeReceipt> RestoreIfCurrentAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct);
}

internal interface IVerifiedFirewallChange
{
    string NativeRevision { get; }
    string RecoveryRevision { get; }
    DateTimeOffset ExpiresAt { get; }
}

internal sealed class ReviewedFirewallDeployment(FirewallRuleReview review,
    FirewallOperationJournal<VerifiedFirewallChange> journal, IConditionalFirewallHost<VerifiedFirewallChange>? host,
    TimeProvider clock, Func<FirewallReadGrant, CancellationToken, Task<bool>> manage,
    Func<FirewallReadGrant, FirewallOperationRequest, CancellationToken, Task<bool>> elevated)
    : FirewallDeployment<FirewallOperationRequest, VerifiedFirewallChange>(journal, host, clock, manage, elevated)
{
    protected override Task<VerifiedFirewallChange> ValidateAsync(FirewallReadGrant grant,
        FirewallOperationRequest request, CancellationToken ct) =>
        review.RevalidateAsync(grant, request.Change, request.ReviewId, ct);

    internal Task<FirewallReceipt> ApplyRuleChangeAsync(FirewallReadGrant grant, FirewallOperationRequest request,
        CancellationToken ct) => DispatchAsync(grant, request, ct);
}

internal sealed class ReviewedPolicyDeployment(FirewallPolicyReview review,
    FirewallOperationJournal<VerifiedFirewallPolicy> journal, IConditionalFirewallHost<VerifiedFirewallPolicy>? host,
    TimeProvider clock, Func<FirewallReadGrant, CancellationToken, Task<bool>> manage,
    Func<FirewallReadGrant, RelaxKonOS.Protocol.Privileged.HostElevationCapability, string, CancellationToken, Task<bool>> elevated)
    : FirewallDeployment<FirewallPolicyRequest, VerifiedFirewallPolicy>(journal, host, clock, manage,
        (grant, request, ct) => elevated(grant, request.Capability(), request.ElevationTarget(), ct))
{
    protected override async Task<VerifiedFirewallPolicy> ValidateAsync(FirewallReadGrant grant,
        FirewallPolicyRequest request, CancellationToken ct) =>
        new(request.Change, await review.RevalidateAsync(grant, request.Change, request.ReviewId, ct));

    internal Task<FirewallReceipt> ApplyPolicyAsync(FirewallReadGrant grant, FirewallPolicyRequest request,
        CancellationToken ct) => DispatchAsync(grant, request, ct);
}

internal abstract class FirewallDeployment<TRequest, TApproval>(
    FirewallOperationJournal<TApproval> journal,
    IConditionalFirewallHost<TApproval>? host, TimeProvider clock, Func<FirewallReadGrant, CancellationToken, Task<bool>> manage,
    Func<FirewallReadGrant, TRequest, CancellationToken, Task<bool>> elevated)
    where TRequest : class, IFirewallOperationRequest
    where TApproval : class, IVerifiedFirewallChange
{
    protected abstract Task<TApproval> ValidateAsync(FirewallReadGrant grant, TRequest request, CancellationToken ct);

    private static FirewallReviewException Conflict() => new("firewall.review_conflict", 409);

    private async Task RequireAsync(FirewallReadGrant grant, TRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await manage(grant, ct) || request != null && !await elevated(grant, request, ct))
            throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();
    }

    protected async Task<FirewallReceipt> DispatchAsync(FirewallReadGrant grant, TRequest request,
        CancellationToken ct)
    {
        var id = request.OperationId;
        if (id == Guid.Empty) throw new FirewallReviewException("firewall.invalid_operation", 400);
        await RequireAsync(grant, null, ct);
        using var lease = HostOperationLease.TryEnter("Firewall", id);
        var existing = await journal.FindAsync(grant, id, request, ct);
        if (existing != null)
        {
            await RequireAsync(grant, null, ct);
            return existing.Receipt;
        }
        if (host == null) throw new FirewallReviewException("firewall.operation_unavailable", 503);
        if (lease == null) throw new FirewallReviewException("firewall.busy", 409);
        await RequireAsync(grant, request, ct);
        var approved = await ValidateAsync(grant, request, ct);
        var plan = await host.PrepareAsync(id, approved, ct);
        if (plan.OperationId != id || !EqualityComparer<TApproval>.Default.Equals(plan.Approved, approved) || string.IsNullOrWhiteSpace(plan.ExpectedAfter) ||
            plan.ExpectedAfter == approved.NativeRevision || string.IsNullOrWhiteSpace(plan.ProtectedOriginal))
            throw Conflict();

        // The unique pending row excludes other operations and reference changes, including other processes.
        var entry = await journal.ReserveAsync(grant, request, plan, ct);
        try
        {
            await ValidateAsync(grant, request, ct);
            await RequireAsync(grant, request, ct);
            if (approved.ExpiresAt <= clock.GetUtcNow()) throw Conflict();
        }
        catch
        {
            await journal.AdvanceAsync(entry, NotDispatched, null, CancellationToken.None);
            throw;
        }

        entry = await journal.AdvanceAsync(entry, Dispatching, null, ct);
        // Losing the HTTP connection after dispatch cannot cancel readback or trigger another write.
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            var receipt = await host.ApplyIfCurrentAsync(plan, budget.Token);
            if (Matches(plan, receipt, FirewallNativeOutcome.Restored))
            {
                entry = await Advance(entry, Restoring);
                entry = await CheckRestoreAsync(entry, budget.Token);
            }
            else entry = await RecordAsync(entry, receipt);
            if (entry.Phase == Committed) entry = await VerifyAsync(entry, true, budget.Token);
        }
        catch (Exception e) when (Uncertain(e))
        {
            // Re-read the durable state: the failure could have occurred after a successful transition.
            entry = await journal.FindAsync(grant, id, request, CancellationToken.None) ?? throw new InvalidDataException();
            if (entry.Phase == Dispatching) entry = await Advance(entry, Unconfirmed);
            else if (entry.Phase is Committed or Restoring) entry = await Advance(entry, RecoveryRequired);
        }
        await RequireAsync(grant, null, ct);
        return entry.Receipt;
    }

    internal async Task<FirewallReceipt?> GetOperationAsync(FirewallReadGrant grant, Guid id, CancellationToken ct)
    {
        await RequireAsync(grant, null, ct);
        using var lease = HostOperationLease.TryEnter("Firewall", id, 200);
        var entry = await journal.FindAsync(grant, id, null, ct);
        await RequireAsync(grant, null, ct);
        if (host == null || lease == null || entry == null || !entry.Pending) return entry?.Receipt;
        if (entry.Phase == Prepared) entry = await Advance(entry, NotDispatched);
        else
        {
            // Only durable operation-specific native evidence can resolve an interrupted dispatch.
            var receipt = await host.ReadReceiptAsync(entry.Plan, ct);
            await RequireAsync(grant, null, ct);
            // The independent host may have finished compensating before Core could
            // persist either the apply acknowledgement or the restoration checkpoint.
            if (Matches(entry.Plan, receipt, FirewallNativeOutcome.Restored))
            {
                if (!entry.RestorationStarted) entry = await Advance(entry, Restoring);
                entry = await CheckRestoreAsync(entry, ct);
            }
            else
            {
                if (entry.Phase is Dispatching or Unconfirmed) entry = await RecordAsync(entry, receipt);
                if (entry.Phase is Committed or RecoveryRequired && !entry.RestorationStarted &&
                    Matches(entry.Plan, receipt, FirewallNativeOutcome.Applied))
                    entry = await VerifyAsync(entry, false, ct);
                else if (entry.Phase is Restoring or Committed)
                    entry = await Advance(entry, RecoveryRequired);
            }
        }
        await RequireAsync(grant, null, ct);
        return entry.Receipt;
    }

    private static bool Uncertain(Exception e) => e is IOException or TimeoutException or OperationCanceledException
        or UnauthorizedAccessException or FirewallReviewException or InvalidDataException;

    private Task<FirewallOperation<TApproval>> Advance(FirewallOperation<TApproval> entry, FirewallOperationPhase phase, FirewallChecks? checks = null) =>
        journal.AdvanceAsync(entry, phase, checks, CancellationToken.None);

    private static bool Matches(FirewallRecoveryPlan<TApproval> plan, FirewallNativeReceipt? receipt, FirewallNativeOutcome outcome) =>
        receipt?.OperationId == plan.OperationId && receipt.RecoveryRevision == plan.Approved.RecoveryRevision &&
        receipt.Outcome == outcome && receipt.NativeRevision == (outcome == FirewallNativeOutcome.Applied
            ? plan.ExpectedAfter : plan.Approved.NativeRevision);

    private Task<FirewallOperation<TApproval>> RecordAsync(FirewallOperation<TApproval> entry, FirewallNativeReceipt? receipt)
    {
        if (Matches(entry.Plan, receipt, FirewallNativeOutcome.Rejected)) return Advance(entry, NotDispatched);
        if (Matches(entry.Plan, receipt, FirewallNativeOutcome.Applied)) return Advance(entry, Committed);
        return entry.Phase == Unconfirmed ? Task.FromResult(entry) : Advance(entry, Unconfirmed);
    }

    private async Task<FirewallOperation<TApproval>> VerifyAsync(FirewallOperation<TApproval> entry, bool live, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        var checks = await host.CheckAsync(entry.Plan, false, ct);
        if (checks.NativeRevision == entry.Plan.ExpectedAfter)
        {
            if (checks.Passed) return await Advance(entry, Verified, checks);
            if (live)
            {
                entry = await Advance(entry, Restoring, checks);
                var restored = await host.RestoreIfCurrentAsync(entry.Plan, ct);
                if (Matches(entry.Plan, restored, FirewallNativeOutcome.Restored)) return await CheckRestoreAsync(entry, ct);
            }
        }
        return entry.Phase == RecoveryRequired ? entry : await Advance(entry, RecoveryRequired, checks);
    }

    private async Task<FirewallOperation<TApproval>> CheckRestoreAsync(FirewallOperation<TApproval> entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        var checks = await host.CheckAsync(entry.Plan, true, ct);
        if (checks.NativeRevision == entry.Plan.Approved.NativeRevision && checks.Passed)
            return await Advance(entry, Restored, checks);
        return entry.Phase == RecoveryRequired ? entry : await Advance(entry, RecoveryRequired, checks);
    }
}
