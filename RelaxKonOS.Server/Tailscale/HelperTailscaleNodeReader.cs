using System.Text.Json;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.Tailscale;

// Only the authenticated Helper transport can supply a service instance and a status from the same host.
internal sealed class HelperTailscaleNodeReader(IPrivilegedOperationTransport transport) : ITailscaleNodeReader
{
    public Task<TailscaleControlSnapshot> ReadControlAsync(CancellationToken ct) =>
        new HelperTailscaleControlHost(transport).ReadAsync(ct);

    public Task<TailscaleLoginObservation> ReadLoginAsync(CancellationToken ct) =>
        new HelperTailscaleLoginHost(transport).ObserveAsync(ct);

    public async Task<TailscaleNodeSample> ReadAsync(CancellationToken ct)
    {
        static TailscaleNodeSample Gap(TailscaleNodeState state) =>
            new(state, TailscaleServiceState.Unknown, null, null, false, false);

        ct.ThrowIfCancellationRequested();
        try
        {
            var response = await transport.ExecuteAsync(new(PrivilegedOperationKind.TailscaleObserveNode,
                OperationId: Guid.NewGuid()), ct);
            ct.ThrowIfCancellationRequested();
            if (!response.Success) return Gap(response.ProblemCode == PrivilegedProblemCode.TimedOut
                ? TailscaleNodeState.TimedOut : TailscaleNodeState.Unreachable);
            if (response.TailscaleNode is not { } node || response != new PrivilegedOperationResult(true, TailscaleNode: node))
                return Gap(TailscaleNodeState.InvalidResponse);
            node.OnDeserialized();
            return node;
        }
        catch (Exception error) when (error is IOException or TimeoutException or JsonException or UnauthorizedAccessException)
        {
            ct.ThrowIfCancellationRequested();
            return Gap(error switch
            {
                TimeoutException => TailscaleNodeState.TimedOut,
                JsonException => TailscaleNodeState.InvalidResponse,
                _ => TailscaleNodeState.Unreachable
            });
        }
    }
}
