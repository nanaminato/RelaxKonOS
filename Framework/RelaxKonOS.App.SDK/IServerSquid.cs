using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Proxy;

namespace RelaxKonOS.AppSDK;

public sealed record SquidWorkspaceObservation(SquidConfigurationObservation? Configuration, SquidRuntimeObservation? Runtime);

public interface IServerSquidObservation
{
    Task<SquidWorkspaceObservation> ObserveAsync(CancellationToken ct);
    bool IsCurrent(SquidWorkspaceObservation observation);
    bool CanPreview(SquidWorkspaceObservation observation);
    Task<SquidListenerReview> PreviewAsync(SquidWorkspaceObservation observation, int desiredPort, CancellationToken ct);
    Task<SquidListenerReceipt> PublishAsync(SquidListenerSubmission submission, CancellationToken ct);
    Task<SquidListenerReceipt> ReceiptAsync(Guid operationId, CancellationToken ct);
    Task<SquidListenerReport> ValidateAsync(SquidListenerReview review, CancellationToken ct);
}

public interface IServerSquid
{
    bool CanManage { get; }
    Task<SquidAccount[]> ReadAccountsAsync(CancellationToken cancellationToken);
    Task<SquidConfigurationSnapshot> ReadAsync(CancellationToken cancellationToken);
    Task<SquidConfigurationPreview> PreviewAsync(SquidConfiguration configuration, CancellationToken cancellationToken);
    Task<SquidNativeValidation> ValidateAsync(SquidConfiguration configuration, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> ChangeAccountAsync(SquidAccountMutation request, string idempotencyKey, CancellationToken cancellationToken);
    Task<ProxyOperationAcceptedDto> RunLifecycleAsync(SquidLifecycleRequest request, string idempotencyKey, CancellationToken cancellationToken);
    Task<ProxyOperationDto> OperationAsync(Guid id, CancellationToken cancellationToken);
}
