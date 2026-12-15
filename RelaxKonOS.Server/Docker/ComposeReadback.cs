using System.Security.Cryptography;
using System.Text.Json;

namespace RelaxKonOS.Server.Docker;

// The executor must supply a protected, operation-bound completion record. Never construct one
// from a project label, a client request, or the verification scan itself.
internal sealed record ComposeCompletion(Guid Operation, string EngineId, string Fingerprint,
    IReadOnlyList<ComposeMemberProof> Members);

internal sealed record ComposeMemberProof(string Service, string ContainerId, string Digest)
{
    internal static ComposeMemberProof From(EngineFact row)
    {
        var evidence = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id, row.Name, row.ImageId, row.State, row.Compose,
            Mounts = row.Mounts!.OrderBy(m => m.Destination, StringComparer.Ordinal).ToArray(),
            Ports = DockerEngineObservation.OrderedPorts(row)
        });
        return new(row.Compose!.Service, row.Id, Convert.ToHexString(SHA256.HashData(evidence)));
    }
}

internal static class ComposeReadback
{
    internal static async Task<bool> VerifyAsync(IReviewedComposeHost host, DockerReadGrant grant, ComposeEntry entry,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var receipt = await host.ReadCompletionAsync(grant, entry, ct);
        if (receipt == null || receipt.Operation != entry.Id || receipt.EngineId != grant.EngineId ||
            receipt.Fingerprint != entry.Fingerprint || receipt.Members.Count == 0 ||
            receipt.Members.DistinctBy(m => m.ContainerId).Count() != receipt.Members.Count) return false;

        var reader = host.OpenInventory(grant);
        using var cleanup = reader as IDisposable;
        if (await reader.EngineIdAsync(grant, ct) != grant.EngineId) return false;
        var rows = await reader.ReadAsync(grant, EngineResourceKind.Container, ct);
        if (await reader.EngineIdAsync(grant, ct) != grant.EngineId) return false;
        ct.ThrowIfCancellationRequested();
        if (rows.Any(r => r.Kind != EngineResourceKind.Container || !DockerEngineObservation.Valid(r)) ||
            rows.DistinctBy(r => r.Id).Count() != rows.Count) return false;

        var members = rows.Where(r => r.Compose?.Project == entry.Project).ToArray();
        if (members.Length != receipt.Members.Count ||
            !members.Select(ComposeMemberProof.From).ToHashSet().SetEquals(receipt.Members)) return false;
        var groups = members.ToLookup(m => m.Compose!.Service, StringComparer.Ordinal);
        if (groups.Count != entry.Impacts.Length) return false;
        foreach (var impact in entry.Impacts)
        {
            var service = groups[impact.Service].ToArray();
            if (impact.Change == "retain_orphan")
            {
                if (service.Length != impact.ExistingContainers) return false;
                continue;
            }
            if (service.Length != 1 || service[0].State != "running" ||
                service[0].Mounts!.Count(m => m.Type == "volume") != impact.NamedMounts ||
                service[0].Mounts!.Any(m => m.Type != "volume") ||
                service[0].Ports!.Count(p => p.Published.HasValue) < impact.PublishedPorts) return false;
        }
        return true;
    }
}
