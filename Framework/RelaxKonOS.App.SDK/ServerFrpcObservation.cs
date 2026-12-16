using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.AppSDK;

public sealed record FrpcWorkspace(Observation<FrpcInstanceDto>? Instances, IReadOnlyList<FrpcDraftDto>? Drafts);

public interface IServerFrpcObservation
{
    Task<FrpcWorkspace> ObserveAsync(CancellationToken ct);
    bool IsCurrent(FrpcWorkspace workspace);
    bool CanBind(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto draft);
    bool CanUnbind(FrpcWorkspace workspace, FrpcInstanceDto instance);
    bool CanPublish(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto draft);
    Task<FrpcProxyView> DetailsAsync(FrpcWorkspace workspace, FrpcInstanceDto instance, CancellationToken ct);
    Task<FrpcBindingReceipt> BindAsync(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto draft, CancellationToken ct);
    Task<FrpcBindingReceipt> UnbindAsync(FrpcWorkspace workspace, FrpcInstanceDto instance, CancellationToken ct);
    Task<FrpcPublishReviewDto> PreviewPublishAsync(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto draft, CancellationToken ct);
    Task<FrpcPublishReceiptDto> ApplyPublishAsync(FrpcWorkspace workspace, FrpcPublishReviewDto review, CancellationToken ct);
    Task<FrpcPublishReceiptDto> QueryPublicationAsync(Guid operationId, CancellationToken ct);
}
