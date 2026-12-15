using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Server.WebServer.Native;

// Complete inventory is an execution-side assertion. Never build coverage from the subset
// displayed in a caller's window. No paths or other instances' identities are sent to clients.
internal sealed record NginxFileCoverage(string InstanceStamp, string GraphRevision,
    string InventoryStamp, IReadOnlySet<string> ExclusiveFiles)
{
    internal static NginxFileCoverage? Build(Observation<NginxInstance> inventory,
        IReadOnlyDictionary<string, NginxGraph> graphs, NginxInstance target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (inventory.Summary.Outcome != ObservationOutcome.Complete || graphs.Count != inventory.Items.Count
            || !graphs.TryGetValue(target.Stamp, out var current) || current.Revision == null
            || !inventory.Items.Any(i => i.Stamp == target.Stamp)
            || inventory.Items.Select(i => i.Stamp).Distinct(StringComparer.Ordinal).Count() != graphs.Count) return null;
        var owners = new Dictionary<string, int>(StringComparer.Ordinal);
        var inputs = new List<string>();
        foreach (var instance in inventory.Items.OrderBy(i => i.Stamp, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (instance.Diverged || instance.Prefix == null || !graphs.TryGetValue(instance.Stamp, out var graph)
                || graph.Outcome != ObservationOutcome.Complete || graph.Revision == null
                || graph.FileIdentities.Count == 0) return null;
            inputs.Add(instance.Stamp);
            inputs.Add(graph.Revision);
            foreach (var identity in graph.FileIdentities)
                owners[identity] = owners.GetValueOrDefault(identity) + 1;
        }
        var exclusive = current.FileIdentities.Where(id => owners[id] == 1).ToHashSet(StringComparer.Ordinal);
        return new(target.Stamp, current.Revision,
            Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(inputs))), exclusive);
    }
}
