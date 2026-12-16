using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.AppSDK;

public sealed record TailscaleWorkspaceObservation(Observation<TailscaleNodeItem> Status, TailscaleControlView? Control);

/// <summary>Observation pilot. Reading does not request elevation or initiate a login.</summary>
public interface IServerTailscaleObservation
{
    Task<TailscaleWorkspaceObservation> ObserveAsync(CancellationToken ct);
    Task<bool> RequestAccessAsync(CancellationToken ct);
    Task<TailscaleScopedPlan> PrepareAsync(TailscaleWorkspaceObservation observation, Guid operationId,
        string action, TailscalePreferences? preferences, CancellationToken ct);
    Task<TailscaleScopedReceipt> ExecuteAsync(TailscaleScopedExecution execution, CancellationToken ct);
    Task<TailscaleScopedLoginReceipt> ExecuteLoginAsync(TailscaleScopedExecution execution, CancellationToken ct);
    Task<TailscaleScopedRecovery> ReadRecoveryAsync(Guid operationId, bool login, CancellationToken ct);
    Task<TailscaleScopedReceipt> CloseAsync(TailscaleScopedRecovery preview, bool confirmed, CancellationToken ct);
    Task<TailscaleScopedLoginReceipt> CloseLoginAsync(TailscaleScopedRecovery preview, bool confirmed, CancellationToken ct);
    Task<TailscaleScopedReceipt> GetReceiptAsync(Guid operationId, CancellationToken ct);
    Task<TailscaleScopedLoginReceipt> GetLoginReceiptAsync(Guid operationId, CancellationToken ct);
    Task<TailscaleLoginChallengeResponse> ReadLoginChallengeAsync(Guid operationId, CancellationToken ct);
}

public interface IServerTailscale
{
    event EventHandler? SessionChanged;
    HostSettingsConnection CaptureConnection();
    bool IsCurrent(HostSettingsConnection connection);
    Task<TailscaleStatusDto> GetStatusAsync(HostSettingsConnection connection, CancellationToken ct);
    Task<TailscaleControlSnapshot> GetControlAsync(HostSettingsConnection connection, CancellationToken ct);
    Task<TailscaleOperation> PrepareAsync(HostSettingsConnection connection, TailscalePrepareRequest request, CancellationToken ct);
    Task<TailscaleOperation> ExecuteAsync(HostSettingsConnection connection, Guid operationId, CancellationToken ct);
    Task<TailscaleOperation> GetOperationAsync(HostSettingsConnection connection, Guid operationId, CancellationToken ct);
    Task<TailscaleRecoverySnapshot> ReadRecoveryAsync(HostSettingsConnection connection, Guid operationId, CancellationToken ct);
    Task<TailscaleOperation> CloseAsync(HostSettingsConnection connection, TailscaleCloseRequest request, CancellationToken ct);
}

public interface IExternalTailscale : IServerTailscale
{
    ITailscaleOperationReferences OperationReferences { get; }
    ITailscaleOperationReferences LoginReferences { get; }
    Task<bool> RequestPeerAccessAsync(HostSettingsConnection connection, CancellationToken cancellationToken);
    Task<TailscaleControlSnapshot> ReadAuthorizedControlAsync(HostSettingsConnection connection, CancellationToken cancellationToken);
}
