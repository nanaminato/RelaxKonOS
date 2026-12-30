using RelaxKonOS.Protocol.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Stateless;

internal static class GitCredentialRemoval
{
    private const string Target = GitCredentialRemovalReview.Target;

    internal static GitCredentialRemovalReview? Review(IGitBuildService git, BusinessRemovalScope scope, Guid id,
        TimeProvider? clock = null)
    {
        if (git.CredentialRemovalRevision(scope.UserId, id) is not { } revision) return null;
        var plan = GitBuildRemovalProof.Create(revision, clock);
        return new(plan.PlanId, Target, id, plan.ExpiresAt, plan.Protect(scope, Target, id));
    }

    internal static GitCredentialRemovalReceipt? Apply(IGitBuildService git, BusinessRemovalScope scope, Guid id,
        GitCredentialRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        if (request is not { ConfirmedDataId: Target, Review: { DataId: Target } review } ||
            request.ConfirmedCredentialId != id || review.CredentialId != id ||
            GitBuildRemovalProof.Verify(scope, Target, id, review.PlanId, review.ExpiresAt, review.Proof) is not { } plan)
            return null;

        bool Current() => !ct.IsCancellationRequested && authorized() && DateTimeOffset.UtcNow < plan.ExpiresAt;
        if (!Current()) return null;
        if (git.CredentialRemovalReceipt(scope.UserId, scope.WorkspaceId, plan.PlanId) is { } prior)
            return prior.CredentialId == id && Current() ? prior : null;
        if (git.CredentialRemovalRevision(scope.UserId, id) is not { } revision) return null;
        int Commit() => git.RemoveCredential(scope.UserId, scope.WorkspaceId, id, plan.PlanId, plan.Revision, Current, ct) ? 1 : 0;
        return RecordRemovalDriver.Execute(plan.PlanId, plan.ExpiresAt, plan.Revision, revision, 1, Commit, Current, ct,
            RecordRemovalDriver.GitCredential) ? new(plan.PlanId, Target, id) : null;
    }
}
