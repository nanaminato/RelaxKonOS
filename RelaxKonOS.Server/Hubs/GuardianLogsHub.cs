using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.ProcessGuardian;
using RelaxKonOS.Server.Endpoints;

namespace RelaxKonOS.Server.Hubs;

/// <summary>Authenticated subscriptions for sanitized Guardian workload logs.</summary>
[Authorize(Policy = ProcessGuardianEndpoints.ReadPolicy)]
public sealed class GuardianLogsHub(
    IProcessGuardianService guardian,
    GuardianLogSubscriptionRegistry subscriptions) : Hub<IGuardianLogsHubClient>
{
    public async Task<IReadOnlyList<GuardianLogEntryDto>> Subscribe(string workloadId)
    {
        if (string.IsNullOrWhiteSpace(workloadId)) throw new HubException("A workload ID is required.");
        if (Context.User is not { } viewer || !subscriptions.CanObserve(viewer))
            throw new HubException("Workspace session expired.");
        IReadOnlyList<GuardianLogEntryDto> logs;
        try { logs = await guardian.ListLogsAsync(workloadId, Context.ConnectionAborted); }
        catch (GuardianReadException exception) { throw new HubException(exception.ProblemCode); }
        Context.ConnectionAborted.ThrowIfCancellationRequested();
        if (!subscriptions.Subscribe(Context.ConnectionId, workloadId, viewer))
            throw new HubException("Workspace session expired.");
        return logs;
    }

    public Task Unsubscribe(string workloadId)
    {
        if (!string.IsNullOrWhiteSpace(workloadId)) subscriptions.Unsubscribe(Context.ConnectionId, workloadId);
        return Task.CompletedTask;
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.RemoveConnection(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
