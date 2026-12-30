using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Stateless;

internal static class GitCredentialRemoval
{
    private const string Target = GitCredentialRemovalReview.Target;
    private sealed record Approval(string PlanId, string Revision, DateTimeOffset ExpiresAt);

    private static readonly IDataProtector Proofs = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Git.BuildCredentialRemoval.v1");

    private static IDataProtector Protector(BusinessRemovalScope scope, Guid id) =>
        Proofs.CreateProtector(scope.Binding).CreateProtector(id.ToString("N"));

    internal static GitCredentialRemovalReview? Review(IGitBuildService git, BusinessRemovalScope scope, Guid id,
        TimeProvider? clock = null)
    {
        if (git.CredentialRemovalRevision(scope.UserId, id) is not { } revision) return null;
        var plan = new Approval($"uplan-{Guid.NewGuid():N}", revision, (clock ?? TimeProvider.System).GetUtcNow().AddMinutes(2));
        return new(plan.PlanId, Target, id, plan.ExpiresAt, Protector(scope, id).Protect(JsonSerializer.Serialize(plan)));
    }

    internal static GitCredentialRemovalReceipt? Apply(IGitBuildService git, BusinessRemovalScope scope, Guid id,
        GitCredentialRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        if (request is not { ConfirmedDataId: Target, Review: { DataId: Target, Proof.Length: > 0 and <= 2048 } review } ||
            request.ConfirmedCredentialId != id || review.CredentialId != id || review.ExpiresAt <= DateTimeOffset.UtcNow ||
            !GitApiRoutes.IsBuildCredentialRemovalPlan(review.PlanId)) return null;
        Approval? plan;
        try { plan = JsonSerializer.Deserialize<Approval>(Protector(scope, id).Unprotect(review.Proof)); }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException) { return null; }
        if (plan == null || plan.PlanId != review.PlanId || plan.ExpiresAt != review.ExpiresAt) return null;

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
