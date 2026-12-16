using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// Only the default local Compose volume format is admitted. A name or a label alone
// cannot grant permission to attach an existing host volume to a different workload.
internal sealed record ComposeVolumeIdentity(string Project, string Key);
internal sealed record ComposeVolumeMount(string Service, EngineMount Mount);
internal sealed record ComposeVolumePlan(string Project, IReadOnlyList<ComposeVolumeMount> Mounts)
{
    internal static ComposeVolumePlan Parse(string project, JsonElement root, JsonElement services)
    {
        var result = new List<ComposeVolumeMount>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("volumes", out var definitions))
            foreach (var definition in definitions.EnumerateObject())
            {
                var name = project + "_" + definition.Name;
                if (definition.Value.EnumerateObject().Any(p => p.Name != "name") ||
                    !definition.Value.TryGetProperty("name", out var resolved) || resolved.GetString() != name)
                    throw new InvalidDataException();
                names.Add(definition.Name, name);
            }

        foreach (var service in services.EnumerateObject())
        {
            if (!service.Value.TryGetProperty("volumes", out var mounts)) continue;
            var targets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mount in mounts.EnumerateArray())
            {
                if (!mount.TryGetProperty("source", out var source) || source.GetString() is not { Length: > 0 } key ||
                    !names.TryGetValue(key, out var name) ||
                    !mount.TryGetProperty("target", out var target) || target.GetString() is not { } path ||
                    !path.StartsWith('/') || !targets.Add(path)) throw new InvalidDataException();
                var writable = !mount.TryGetProperty("read_only", out var ro) || !ro.GetBoolean();
                result.Add(new(service.Name, new("volume", name, path, writable)));
            }
        }
        if (names.Count != result.Select(m => m.Mount.Source).Distinct(StringComparer.Ordinal).Count())
            throw new InvalidDataException();
        return new(project, result);
    }

    internal Dictionary<string, EngineFact> Check(IReadOnlyList<EngineFact> facts, bool before)
    {
        var planned = Mounts.Select(m => m.Mount.Source).ToHashSet(StringComparer.Ordinal);
        var existing = facts.Where(f => f.Kind == EngineResourceKind.Volume && planned.Contains(f.Name))
            .ToDictionary(v => v.Name, StringComparer.Ordinal);
        var consumers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var volume in existing.Values)
            if (volume.Driver != "local" || volume.Scope != "local" || volume.VolumeIdentity is not { } identity ||
                identity.Project != Project || Project + "_" + identity.Key != volume.Name) throw Conflict();

        foreach (var container in facts.Where(f => f.Kind == EngineResourceKind.Container))
            foreach (var mount in container.Mounts!)
            {
                if (mount.Type != "volume" || !planned.Contains(mount.Source)) continue;
                if (!existing.ContainsKey(mount.Source) || container.Compose?.Project != Project ||
                    !Mounts.Contains(new(container.Compose.Service, mount))) throw Conflict();
                consumers.Add(mount.Source);
            }
        if (!consumers.SetEquals(existing.Keys) || !before && !planned.SetEquals(existing.Keys)) throw Conflict();
        return existing;
    }

    internal void CheckApplied(IReadOnlyList<EngineFact> facts, IReadOnlyList<ComposeServiceImpact> impacts,
        Dictionary<string, EngineFact> previous)
    {
        var volumes = Check(facts, false);
        if (previous.Any(pair => volumes.GetValueOrDefault(pair.Key) != pair.Value)) throw Conflict();
        foreach (var service in impacts.Where(i => i.Change != "retain_orphan"))
        {
            var rows = facts.Where(f => f.Kind == EngineResourceKind.Container &&
                f.Compose?.Project == Project && f.Compose.Service == service.Service).ToArray();
            var expected = Mounts.Where(m => m.Service == service.Service).Select(m => m.Mount).ToHashSet();
            if (rows.Length != 1 || expected.Count != service.NamedMounts ||
                !expected.SetEquals(rows[0].Mounts!)) throw Conflict();
        }
    }

    // Stable across process restarts. Only the digest goes into the protected receipt.
    internal static string? Evidence(string project, IReadOnlyList<ComposeServiceImpact> impacts,
        IReadOnlyList<EngineFact> containers, IReadOnlyList<EngineFact> volumes)
    {
        var services = impacts.Where(i => i.Change != "retain_orphan").Select(i => i.Service).ToHashSet(StringComparer.Ordinal);
        bool Selected(EngineFact c) => c.Compose?.Project == project && services.Contains(c.Compose.Service);
        var names = containers.Where(Selected).SelectMany(c => c.Mounts!).Where(m => m.Type == "volume")
            .Select(m => m.Source).ToHashSet(StringComparer.Ordinal);
        if (containers.Any(c => !Selected(c) && c.Mounts!.Any(m => m.Type == "volume" && names.Contains(m.Source)))) return null;
        var rows = volumes.Where(v => names.Contains(v.Name)).OrderBy(v => v.Name, StringComparer.Ordinal).ToArray();
        if (rows.Length != names.Count || !names.SetEquals(rows.Select(v => v.Name)) ||
            rows.Any(v => v.Kind != EngineResourceKind.Volume || !DockerEngineObservation.Valid(v))) return null;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows.Select(v =>
            new { v.Name, v.Created, v.Driver, v.Scope, v.VolumeIdentity }))));
    }

    private static DockerReadException Conflict() => new("docker.source_conflict");
}
