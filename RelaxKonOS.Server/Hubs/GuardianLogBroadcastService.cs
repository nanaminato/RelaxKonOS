using System.Collections.Concurrent;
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
    private readonly ConcurrentDictionary<string, string> _lastSnapshots = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var subscribedIds = subscriptions.WorkloadIds;
            foreach (var staleId in _lastSnapshots.Keys.Except(subscribedIds).ToArray())
                _lastSnapshots.TryRemove(staleId, out _);

            foreach (var workloadId in subscribedIds)
            {
                try
                {
                    // A previous workload could have blocked for the full IPC timeout.
                    // Validate immediately before this read, even if logs never change.
                    if (!subscriptions.CanPoll(workloadId))
                    {
                        _lastSnapshots.TryRemove(workloadId, out _);
                        continue;
                    }
                    var logs = await guardian.ListLogsAsync(workloadId, stoppingToken);
                    var fingerprint = CreateFingerprint(logs);
                    if (_lastSnapshots.TryGetValue(workloadId, out var prior) && prior == fingerprint) continue;
                    var recipients = subscriptions.Recipients(workloadId);
                    if (recipients.Count == 0) continue;
                    await hub.Clients.Clients(recipients).OnLogSnapshot(logs);
                    _lastSnapshots[workloadId] = fingerprint;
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
