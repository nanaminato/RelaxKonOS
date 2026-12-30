using RelaxKonOS.Protocol.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Stateless;

internal static class GitHistoryRemoval
{
    private const string Target = GitHistoryRemovalReview.Target;

    internal static GitHistoryRemovalReview? Review(IGitBuildService git, BusinessRemovalScope scope, Guid id,
        TimeProvider? clock = null)
    {
        if (git.HistoryRemovalRevision(scope.UserId, id) is not { } revision) return null;
        var plan = GitBuildRemovalProof.Create(revision, clock);
        return new(plan.PlanId, Target, id, plan.ExpiresAt, plan.Protect(scope, Target, id));
    }

    internal static GitHistoryRemovalReceipt? Apply(IGitBuildService git, BusinessRemovalScope scope, Guid id,
        GitHistoryRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        if (request is not { ConfirmedDataId: Target, Review: { DataId: Target } review } ||
            request.ConfirmedOperationId != id || review.OperationId != id ||
            GitBuildRemovalProof.Verify(scope, Target, id, review.PlanId, review.ExpiresAt, review.Proof) is not { } plan)
            return null;

        bool Current() => !ct.IsCancellationRequested && authorized() && DateTimeOffset.UtcNow < plan.ExpiresAt;
        if (!Current()) return null;
        if (git.HistoryRemovalReceipt(scope.UserId, scope.WorkspaceId, plan.PlanId) is { } prior)
            return prior.OperationId == id && Current() ? prior : null;
        if (git.HistoryRemovalRevision(scope.UserId, id) is not { } revision) return null;
        int Commit() => git.RemoveHistory(scope.UserId, scope.WorkspaceId, id, plan.PlanId, plan.Revision, Current, ct) ? 1 : 0;
        return RecordRemovalDriver.Execute(plan.PlanId, plan.ExpiresAt, plan.Revision, revision, 1, Commit, Current, ct,
            RecordRemovalDriver.GitHistory) ? new(plan.PlanId, Target, id) : null;
    }
}
