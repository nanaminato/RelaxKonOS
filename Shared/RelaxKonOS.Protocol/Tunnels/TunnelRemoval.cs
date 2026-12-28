namespace RelaxKonOS.Protocol.Tunnels;

// Only one previously displayed definition. No runtime, profile or secret selector.
public sealed record ReviewTunnelRemovalRequest(Guid DefinitionId, Guid ProfileId, long Revision);

public sealed record TunnelRemovalReview(Guid OperationId, string DataId, Guid DefinitionId, Guid ProfileId,
    long Revision, DateTimeOffset ExpiresAt, string Proof)
{
    public const string Target = "tunnels.definitions";
}

public sealed record ApplyTunnelRemovalRequest(TunnelRemovalReview Review, string ConfirmedDataId);
public sealed record TunnelRemovalReceipt(Guid OperationId, string DataId, Guid DefinitionId, long Revision);
