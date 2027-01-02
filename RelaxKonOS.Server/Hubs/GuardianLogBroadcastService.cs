using Microsoft.AspNetCore.SignalR;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.ProcessGuardian;

namespace RelaxKonOS.Server.Hubs;

/// <summary>Relays changed log snapshots from the isolated Guardian Agent to active SignalR viewers.</summary>
public sealed class GuardianLogBroadcastService(
    IProcessGuardianService guardian,
    GuardianLogSubscriptionRegistry subscriptions,
    IHubContext<GuardianLogsHub, IGuardianLogsHubClient> hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var workloadId in subscriptions.WorkloadIds)
            {
                try
                {
                    await subscriptions.PollAsync(workloadId,
                        () => guardian.ListLogsAsync(workloadId, stoppingToken),
                        (id, logs) => hub.Clients.Client(id).OnLogSnapshot(workloadId, logs),
                        id => hub.Clients.Client(id).OnLogAccessEnded(workloadId), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch
                {
                    // The Agent can be restarted independently; a later polling pass reconnects viewers.
                }
            }
        }
    }

    // The cache must neither retain log text nor confuse delimiters in messages with record boundaries.
    internal static string CreateFingerprint(IReadOnlyList<GuardianLogEntryDto> logs) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(logs)));
}
