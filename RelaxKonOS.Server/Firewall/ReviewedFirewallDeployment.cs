using RelaxKonOS.Server.Storage;
using RelaxKonOS.Protocol.Firewall;
using static RelaxKonOS.Protocol.Firewall.FirewallOperationPhase;

namespace RelaxKonOS.Server.Firewall;

// The restricted executor seals the original native state before dispatch. No raw commands or caller paths.
internal sealed record FirewallRecoveryPlan(Guid OperationId, VerifiedFirewallChange Approved,
    string ExpectedAfter, string ProtectedOriginal);
internal enum FirewallNativeOutcome { Unknown, Rejected, Applied, Restored }
internal sealed record FirewallNativeReceipt(Guid OperationId, string RecoveryRevision, FirewallNativeOutcome Outcome,
    string NativeRevision);
internal sealed record FirewallChecks(string NativeRevision, bool AllowedPath, bool DeniedPath, bool ManagementPath)
{
    internal bool Passed => AllowedPath && DeniedPath && ManagementPath;
}

internal interface IConditionalFirewallHost
{
    Task<FirewallRecoveryPlan> PrepareAsync(Guid id, VerifiedFirewallChange approved, CancellationToken ct);
    // Re-enumerate and compare under the native lock. Unsupported atomicity must reject before changing anything.
    Task<FirewallNativeReceipt> ApplyIfCurrentAsync(FirewallRecoveryPlan plan, CancellationToken ct);
    Task<FirewallNativeReceipt?> ReadReceiptAsync(FirewallRecoveryPlan plan, CancellationToken ct);
    Task<FirewallChecks> CheckAsync(FirewallRecoveryPlan plan, bool original, CancellationToken ct);
    // Compare with ExpectedAfter under the same native lock before restoring the sealed original.
    Task<FirewallNativeReceipt> RestoreIfCurrentAsync(FirewallRecoveryPlan plan, CancellationToken ct);
}

internal sealed class ReviewedFirewallDeployment(FirewallRuleReview review, FirewallOperationJournal journal,
    IConditionalFirewallHost host, TimeProvider clock, Func<FirewallReadGrant, CancellationToken, Task<bool>> manage,
    Func<FirewallReadGrant, FirewallOperationRequest, CancellationToken, Task<bool>> elevated)
{
    private static FirewallReviewException Conflict() => new("firewall.review_conflict", 409);

    private async Task RequireAsync(FirewallReadGrant grant, FirewallOperationRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await manage(grant, ct) || request != null && !await elevated(grant, request, ct))
            throw new UnauthorizedAccessException();
        ct.ThrowIfCancellationRequested();
    }

    internal async Task<FirewallReceipt> ApplyRuleChangeAsync(FirewallReadGrant grant, FirewallOperationRequest request,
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
        if (lease == null) throw new FirewallReviewException("firewall.busy", 409);
        await RequireAsync(grant, request, ct);
        var approved = await review.RevalidateAsync(grant, request.Change, request.ReviewId, ct);
        var plan = await host.PrepareAsync(id, approved, ct);
        if (plan.OperationId != id || plan.Approved != approved || string.IsNullOrWhiteSpace(plan.ExpectedAfter) ||
            plan.ExpectedAfter == approved.Evidence.NativeRevision || string.IsNullOrWhiteSpace(plan.ProtectedOriginal))
            throw Conflict();

        // The unique pending row excludes other operations and reference changes, including other processes.
        var entry = await journal.ReserveAsync(grant, request, plan, ct);
        try
        {
            await review.RevalidateAsync(grant, request.Change, request.ReviewId, ct);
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
            entry = await RecordAsync(entry, receipt);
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
        if (lease == null || entry == null || !entry.Pending) return entry?.Receipt;
        if (entry.Phase == Prepared) entry = await Advance(entry, NotDispatched);
        else
        {
            // Only durable operation-specific native evidence can resolve an interrupted dispatch.
            var receipt = await host.ReadReceiptAsync(entry.Plan, ct);
            await RequireAsync(grant, null, ct);
            if (entry.Phase is Dispatching or Unconfirmed) entry = await RecordAsync(entry, receipt);
            if (entry.Phase is Restoring or RecoveryRequired && Matches(entry.Plan, receipt, FirewallNativeOutcome.Restored))
                entry = await CheckRestoreAsync(entry, ct);
            else if (entry.Phase is Committed or RecoveryRequired && Matches(entry.Plan, receipt, FirewallNativeOutcome.Applied))
                entry = await VerifyAsync(entry, false, ct);
            else if (entry.Phase is Restoring or Committed)
                entry = await Advance(entry, RecoveryRequired);
        }
        await RequireAsync(grant, null, ct);
        return entry.Receipt;
    }

    private static bool Uncertain(Exception e) => e is IOException or TimeoutException or OperationCanceledException
        or UnauthorizedAccessException or FirewallReviewException or InvalidDataException;

    private Task<FirewallOperation> Advance(FirewallOperation entry, FirewallOperationPhase phase, FirewallChecks? checks = null) =>
        journal.AdvanceAsync(entry, phase, checks, CancellationToken.None);

    private static bool Matches(FirewallRecoveryPlan plan, FirewallNativeReceipt? receipt, FirewallNativeOutcome outcome) =>
        receipt?.OperationId == plan.OperationId && receipt.RecoveryRevision == plan.Approved.Evidence.RecoveryRevision &&
        receipt.Outcome == outcome && receipt.NativeRevision == (outcome == FirewallNativeOutcome.Applied
            ? plan.ExpectedAfter : plan.Approved.Evidence.NativeRevision);

    private Task<FirewallOperation> RecordAsync(FirewallOperation entry, FirewallNativeReceipt? receipt)
    {
        if (Matches(entry.Plan, receipt, FirewallNativeOutcome.Rejected)) return Advance(entry, NotDispatched);
        if (Matches(entry.Plan, receipt, FirewallNativeOutcome.Applied)) return Advance(entry, Committed);
        return entry.Phase == Unconfirmed ? Task.FromResult(entry) : Advance(entry, Unconfirmed);
    }

    private async Task<FirewallOperation> VerifyAsync(FirewallOperation entry, bool live, CancellationToken ct)
    {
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

    private async Task<FirewallOperation> CheckRestoreAsync(FirewallOperation entry, CancellationToken ct)
    {
        var checks = await host.CheckAsync(entry.Plan, true, ct);
        if (checks.NativeRevision == entry.Plan.Approved.Evidence.NativeRevision && checks.Passed)
            return await Advance(entry, Restored, checks);
        return entry.Phase == RecoveryRequired ? entry : await Advance(entry, RecoveryRequired, checks);
    }
}
