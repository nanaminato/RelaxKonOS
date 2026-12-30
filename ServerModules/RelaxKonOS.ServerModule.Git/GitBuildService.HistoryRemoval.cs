using RelaxKonOS.Protocol.Git;
using RelaxKonOS.ServerModule.Git.Contracts;
using static RelaxKonOS.ServerModule.Git.Contracts.GitBuildLedger;

namespace RelaxKonOS.ServerModule.Git;

public sealed partial class GitBuildService
{
    // Called under the ledger lock both before and after remote preflight. A delayed
    // retry must never dispatch a second build after the user removed its history.
    private BuildEntry? FindReplay(string keyHash)
    {
        if (_ledger.HistoryRemovals.Any(r => string.Equals(r.KeyHash, keyHash, StringComparison.OrdinalIgnoreCase)))
            throw new GitBuildProblem("git-build.idempotency-conflict");
        return _ledger.Builds.FirstOrDefault(x => string.Equals(x.KeyHash, keyHash, StringComparison.OrdinalIgnoreCase));
    }

    private bool HasRemoval(string planId) =>
        _ledger.CredentialRemovals.Any(r => r.PlanId == planId) || _ledger.HistoryRemovals.Any(r => r.PlanId == planId);

    private BuildEntry? RemovableHistory(Guid owner, Guid id) =>
        _recoveryRequired || _active.Count != 0 ? null :
            _ledger.Builds.SingleOrDefault(b => b.Operation.Id == id && b.Owner == owner && !IsUnsettled(b));

    public string? HistoryRemovalRevision(Guid owner, Guid operationId)
    {
        lock (_gate)
        {
            Ensure();
            return RemovableHistory(owner, operationId) != null && IsCurrent() ? _revision : null;
        }
    }

    public bool RemoveHistory(Guid owner, Guid workspace, Guid operationId, string planId,
        string revision, Func<bool> canCommit, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Ensure();
            if (owner == Guid.Empty || workspace == Guid.Empty || !GitApiRoutes.IsBuildRemovalPlan(planId) ||
                HasRemoval(planId) || revision != _revision ||
                RemovableHistory(owner, operationId) is not { } entry || !IsCurrent()) return false;
            bool Current() => !cancellationToken.IsCancellationRequested && canCommit();
            if (!Current()) return false;
            return Save(_ledger with
            {
                Builds = [.. _ledger.Builds.Where(b => b.Operation.Id != operationId)],
                HistoryRemovals = [.. _ledger.HistoryRemovals, new HistoryRemoval(owner, workspace, planId, operationId, entry.KeyHash)]
            }, Current);
        }
    }

    public GitHistoryRemovalReceipt? HistoryRemovalReceipt(Guid owner, Guid workspace, string planId)
    {
        lock (_gate)
        {
            Ensure();
            var entry = _ledger.HistoryRemovals.SingleOrDefault(r =>
                r.Owner == owner && r.Workspace == workspace && r.PlanId == planId);
            return entry != null && IsCurrent()
                ? new(planId, GitHistoryRemovalReview.Target, entry.OperationId) : null;
        }
    }
}
