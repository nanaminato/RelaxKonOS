using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// The executor must supply a protected, operation-bound completion record. Never construct one
// from a project label, a client request, or the verification scan itself.
internal sealed record ComposeCompletion(Guid Operation, string EngineId, string Fingerprint,
    IReadOnlyList<ComposeMemberProof> Members, string VolumeDigest)
{
    internal bool Matches(DockerReadGrant grant, ComposeEntry entry)
    {
        if (Operation != entry.Id || EngineId != grant.EngineId || Fingerprint != entry.Fingerprint ||
            VolumeDigest is not { Length: 64 } || !VolumeDigest.All(char.IsAsciiHexDigitUpper) ||
            Members is not { Count: > 0 and <= 4096 }) return false;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var member in Members)
        {
            if (member == null || member.ContainerId is not { Length: 64 } || !member.ContainerId.All(char.IsAsciiHexDigitLower) ||
                member.Digest is not { Length: 64 } || !member.Digest.All(char.IsAsciiHexDigitUpper) ||
                member.Service is not { Length: > 0 and <= 128 } || !ids.Add(member.ContainerId)) return false;
            counts[member.Service] = counts.GetValueOrDefault(member.Service) + 1;
        }
        return counts.Count == entry.Impacts.Length &&
            entry.Impacts.All(i => counts.TryGetValue(i.Service, out var count) &&
                count == (i.Change == "retain_orphan" ? i.ExistingContainers : 1));
    }
}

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
    internal static async Task<bool> VerifyAsync(Func<DockerReadGrant, IDockerInventoryReader> openInventory,
        DockerReadGrant grant, ComposeEntry entry, Func<CancellationToken, Task<bool>>? canObserve, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var receipt = entry.Completion;
        if (receipt == null || !receipt.Matches(grant, entry)) return false;

        // A receipt lookup belongs to its current controller. A worker recording
        // the result of an already dispatched operation has no caller session.
        async Task CheckAsync()
        {
            ct.ThrowIfCancellationRequested();
            if (canObserve != null && !await canObserve(ct)) throw new UnauthorizedAccessException();
            ct.ThrowIfCancellationRequested();
        }

        await CheckAsync();
        var reader = openInventory(grant);
        using var cleanup = reader as IDisposable;
        if (await reader.EngineIdAsync(grant, ct) != grant.EngineId) return false;
        await CheckAsync();
        var rows = await reader.ReadAsync(grant, EngineResourceKind.Container, CheckAsync, ct);
        IReadOnlyList<EngineFact> volumes = [];
        if (entry.Impacts.Any(i => i.NamedMounts > 0))
        {
            await CheckAsync();
            volumes = await reader.ReadAsync(grant, EngineResourceKind.Volume, CheckAsync, ct);
        }
        await CheckAsync();
        if (await reader.EngineIdAsync(grant, ct) != grant.EngineId) return false;
        await CheckAsync();
        if (rows.Any(r => r.Kind != EngineResourceKind.Container || !DockerEngineObservation.Valid(r)) ||
            rows.DistinctBy(r => r.Id).Count() != rows.Count) return false;

        if (receipt.VolumeDigest != ComposeVolumePlan.Evidence(entry.Project, entry.Impacts, rows, volumes)) return false;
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
