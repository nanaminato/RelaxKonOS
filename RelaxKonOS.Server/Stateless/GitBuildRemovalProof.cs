using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.Server.Stateless;

internal sealed record GitBuildRemovalProof(string PlanId, string Revision, DateTimeOffset ExpiresAt)
{
    private static readonly IDataProtector Proofs = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Git.BuildRemoval.v1");

    private static IDataProtector Protector(BusinessRemovalScope scope, string target, Guid id) =>
        Proofs.CreateProtector(target).CreateProtector(scope.Binding).CreateProtector(id.ToString("N"));

    internal static GitBuildRemovalProof Create(string revision, TimeProvider? clock) =>
        new($"uplan-{Guid.NewGuid():N}", revision, (clock ?? TimeProvider.System).GetUtcNow().AddMinutes(2));

    internal string Protect(BusinessRemovalScope scope, string target, Guid id) =>
        Protector(scope, target, id).Protect(JsonSerializer.Serialize(this));

    internal static GitBuildRemovalProof? Verify(BusinessRemovalScope scope, string target, Guid id,
        string planId, DateTimeOffset expiresAt, string proof)
    {
        if (expiresAt <= DateTimeOffset.UtcNow || !GitApiRoutes.IsBuildRemovalPlan(planId) ||
            proof is not { Length: > 0 and <= 2048 }) return null;
        try
        {
            var plan = JsonSerializer.Deserialize<GitBuildRemovalProof>(Protector(scope, target, id).Unprotect(proof));
            return plan != null && plan.PlanId == planId && plan.ExpiresAt == expiresAt ? plan : null;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException) { return null; }
    }
}
