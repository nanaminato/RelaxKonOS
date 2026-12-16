using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.Tailscale;

// Only the authenticated Helper transport can supply a service instance and a status from the same host.
internal sealed class HelperTailscaleNodeReader(IPrivilegedOperationTransport transport)
{
    internal async Task<TailscaleNodeEvidence> ReadAsync(CancellationToken ct)
    {
        static TailscaleNodeEvidence Gap(TailscaleNodeState state) =>
            new(state, new(TailscaleServiceState.Unknown, null));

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
            return new(node.State, new(node.Service, node.Instance), node.Status, node.PeersComplete, node.PendingChallenge);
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
