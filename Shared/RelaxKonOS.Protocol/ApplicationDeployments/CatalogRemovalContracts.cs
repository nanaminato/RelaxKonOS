using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.ApplicationDeployments;

/// <summary>One retained catalog instance. Docker volumes are separate resources and are never deleted.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CatalogRemovalReview(
    string PlanId, Guid ApplicationId, string Name, Guid RevisionId,
    int RevisionCount, int SecretVersionCount, int PreservedVolumeCount, DateTimeOffset ExpiresAt, string Proof)
{
    public override string ToString() => nameof(CatalogRemovalReview);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CatalogRemovalRequest(CatalogRemovalReview Review, Guid ConfirmedApplicationId, string ConfirmedName);

public sealed record CatalogRemovalReceipt(string PlanId, Guid ApplicationId, DateTimeOffset CommittedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CatalogUninstallAuthorization(string PlanId, Guid ApplicationId, string AuthorizationId, DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(CatalogUninstallAuthorization);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CatalogUninstallRevoke(string AuthorizationId)
{
    public override string ToString() => nameof(CatalogUninstallRevoke);
}
