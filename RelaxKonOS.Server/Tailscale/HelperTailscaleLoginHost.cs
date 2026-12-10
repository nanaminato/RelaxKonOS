using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.ServerModule.Tailscale.Contracts;

namespace RelaxKonOS.Server.Tailscale;

/// <summary>The Helper is the only producer of login evidence and of the official browser challenge.</summary>
public sealed class HelperTailscaleLoginHost(IPrivilegedOperationTransport transport) : ITailscaleLoginHost
{
    public async Task<TailscaleLoginObservation> ObserveAsync(CancellationToken cancellationToken)
    {
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleLoginObserve, OperationId: Guid.NewGuid()), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result.Success && result.Version == PrivilegedOperationProtocol.Version && result.TailscaleLoginObservation is { } observation
            ? observation : throw new TailscaleControlException(503, "tailscale.login.unavailable");
    }

    public async Task<TailscaleLoginReceipt> BeginAsync(TailscaleLoginCommand command, CancellationToken cancellationToken)
    {
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleLoginBegin,
            OperationId: command.Intent.OperationId, TailscaleLogin: command), cancellationToken);
        return result.Success && result.Version == PrivilegedOperationProtocol.Version && result.TailscaleLoginReceipt is { } receipt
            && receipt.OperationId == command.Intent.OperationId ? receipt : throw Failure(result);
    }

    public async Task<TailscaleLoginReceipt?> GetReceiptAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken)
    {
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleLoginReceipt,
            OperationId: intent.OperationId, TailscaleLoginIdentity: intent), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result.Success && result.Version == PrivilegedOperationProtocol.Version
            && result.TailscaleLoginReceipt is { } receipt && receipt.OperationId == intent.OperationId ? receipt : null;
    }

    public async Task<TailscaleLoginChallenge> ReadChallengeAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken)
    {
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleLoginChallenge,
            OperationId: intent.OperationId, TailscaleLoginIdentity: intent), cancellationToken);
        return result.Success && result.Version == PrivilegedOperationProtocol.Version && result.TailscaleLoginChallenge is { } challenge
            && challenge.OperationId == intent.OperationId && challenge.AuthenticationUrl.Length is > 0 and <= 512 ? challenge : throw Failure(result);
    }

    public async Task<TailscaleLoginObservation> ReadRecoveryAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken)
    {
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleLoginRecoveryRead,
            OperationId: intent.OperationId, TailscaleLoginIdentity: intent), cancellationToken);
        return result.Success && result.Version == PrivilegedOperationProtocol.Version && result.TailscaleLoginRecovery is { } recovery
            && recovery.OperationId == intent.OperationId && recovery.Observation is { } observation ? observation : throw Failure(result);
    }

    public async Task<TailscaleLoginClosure> CloseAsync(TailscaleLoginIntent intent, TailscaleLoginCloseRequest request, CancellationToken cancellationToken)
    {
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleLoginClose,
            OperationId: intent.OperationId, TailscaleLoginIdentity: intent, TailscaleLoginClose: request), cancellationToken);
        return result.Success && result.Version == PrivilegedOperationProtocol.Version && result.TailscaleLoginClosure is { } closure
            && closure.Intent.OperationId == request.OperationId ? closure : throw Failure(result);
    }

    public async Task<TailscaleLoginClosure?> GetClosureAsync(TailscaleLoginIntent intent, CancellationToken cancellationToken)
    {
        var result = await transport.ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleLoginRecoveryReceipt,
            OperationId: intent.OperationId, TailscaleLoginIdentity: intent), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return result.Success && result.Version == PrivilegedOperationProtocol.Version
            && result.TailscaleLoginClosure is { } closure && closure.Intent.OperationId == intent.OperationId ? closure : null;
    }

    private static TailscaleControlException Failure(PrivilegedOperationResult result) =>
        result.ProblemCode == PrivilegedProblemCode.Conflict
            ? new TailscaleControlException(409, "tailscale.login.state_conflict")
            : new TailscaleControlException(503, "tailscale.login.unavailable");
}
