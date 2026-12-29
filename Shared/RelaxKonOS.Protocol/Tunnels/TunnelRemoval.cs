namespace RelaxKonOS.Protocol.Tunnels;

// Confirm a single stopped draft or an empty profile together with its stored token.
public sealed record ReviewTunnelRemovalRequest(Guid RecordId, Guid ProfileId, long Revision, string DataId);

public sealed record TunnelRemovalReview(Guid OperationId, string DataId, Guid RecordId, Guid ProfileId,
    long Revision, DateTimeOffset ExpiresAt, string Proof)
{
    public const string Definition = "tunnels.definitions";
    public const string Profile = "tunnels.profiles";
}

public sealed record TunnelUninstallAuthorization(Guid OperationId, string DataId, Guid RecordId,
    string AuthorizationId, DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(TunnelUninstallAuthorization);
}

public sealed record RevokeTunnelUninstallRequest(string AuthorizationId)
{
    public override string ToString() => nameof(RevokeTunnelUninstallRequest);
}

public sealed record ApplyTunnelRemovalRequest(TunnelRemovalReview Review, string ConfirmedDataId);
public sealed record TunnelRemovalReceipt(Guid OperationId, string DataId, Guid RecordId, long Revision);
