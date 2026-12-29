using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.ServerModule.Docker.Contracts;
using Validation = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentValidation;

namespace RelaxKonOS.Server.Docker;

// Internal only. The coordinator holds the project lock until both the native commands
// and the observation have drained. No Compose source or user-selected resource name.
internal sealed record ManagedComposeRetention(ManagedComposePlan Plan, RevisionRecord Revision,
    ManagedComposeBinding Binding, Func<CancellationToken, Task<LocalDockerInventoryReader>> OpenInventory)
{
    internal async Task CheckAsync(bool detached, CancellationToken ct)
    {
        using var inventory = await OpenInventory(ct);
        await inventory.CheckComposeSetAsync(this, detached, ct);
    }

    internal async Task<DockerStackMutationResult> DetachAsync(CancellationToken ct)
    {
        using var inventory = await OpenInventory(ct);
        await inventory.DetachComposeAsync(this, ct);
        return new(true, "", []);
    }
}

internal sealed partial class LocalDockerInventoryReader
{
    internal async Task CheckComposeSetAsync(ManagedComposeRetention target, bool detached, CancellationToken ct)
    {
        var (plan, revision, binding, _) = target;
        var engine = await ReadIdAsync(endpoint, ct);
        if (string.IsNullOrWhiteSpace(engine) || Validation.Reference(engine) != binding.Engine ||
            plan.InstanceId != binding.ApplicationId || revision.Id != binding.RevisionId ||
            revision.ApplicationId != plan.InstanceId || revision.InputReference != binding.Definition ||
            !binding.Containers.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(plan.Services.Select(s => s.Id)) ||
            binding.Containers.Values.Distinct().Count() != plan.Services.Count) throw Invalid();

        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var volumes = plan.Services.SelectMany(s => s.Volumes).ToDictionary(v => plan.VolumeName(v.Name));
        if (volumes.Count != binding.Volumes.Count) throw Invalid();
        using var list = await GetAsync(endpoint, "volumes", ct);
        var root = list.RootElement;
        if (root.TryGetProperty("Warnings", out var warnings) && warnings.ValueKind != JsonValueKind.Null &&
            Array(warnings).Any()) throw Invalid();
        var rows = Field(root, "Volumes");
        JsonElement[] all = rows.ValueKind == JsonValueKind.Null ? [] : Array(rows).ToArray();
        var latest = DateTimeOffset.MinValue;
        foreach (var row in all)
        {
            var name = Text(row, "Name");
            if (volumes.TryGetValue(name, out var spec))
            {
                if (ComposeVolumeIdentity(engine, plan, spec, row) != binding.Volumes.GetValueOrDefault(spec.Name) ||
                    !paths.TryAdd(name, Text(row, "Mountpoint"))) throw Invalid();
                var created = DateTimeOffset.Parse(Text(row, "CreatedAt"), System.Globalization.CultureInfo.InvariantCulture);
                if (created > latest) latest = created;
            }
            else if (Related(row, name)) throw Invalid();
        }
        if (paths.Count != volumes.Count) throw Invalid();
        if (!detached && paths.Count > 0) await RequireElapsedVolumeSecondAsync(engine, latest, ct);
        foreach (var row in all)
        {
            var name = Text(row, "Name");
            var options = Field(row, "Options");
            foreach (var (own, path) in paths)
            {
                if (name == own) continue;
                if (Overlaps(Text(row, "Mountpoint"), path) ||
                    options.ValueKind == JsonValueKind.Object && options.TryGetProperty("device", out var device) &&
                    Value(device).StartsWith('/') && Overlaps(Value(device), path)) throw Invalid();
            }
        }

        using var networks = await GetAsync(endpoint, "networks", ct);
        var count = 0;
        foreach (var network in Array(networks.RootElement))
        {
            var id = Text(network, "Id");
            var name = Text(network, "Name");
            if (id != binding.Network && name != plan.NetworkName && !Related(network, name)) continue;
            if (detached || id != binding.Network || name != plan.NetworkName || ++count != 1) throw Invalid();
        }
        if (!detached && count != 1) throw Invalid();

        var remaining = binding.Containers.Values.ToHashSet(StringComparer.Ordinal);
        using var containers = await GetAsync(endpoint, "containers/json?all=1", ct);
        foreach (var row in Array(containers.RootElement))
        {
            var id = Text(row, "Id");
            if (!detached && remaining.Remove(id)) continue;
            if (binding.Containers.ContainsValue(id) || Array(Field(row, "Names")).Select(Value).Any(name =>
                Related(row, name.TrimStart('/')))) throw Invalid();
            foreach (var mount in Array(Field(row, "Mounts")))
            {
                var type = Text(mount, "Type");
                if (type == "tmpfs") continue;
                if (type is not ("bind" or "volume") ||
                    type == "volume" && paths.ContainsKey(Text(mount, "Name")) ||
                    paths.Values.Any(path => Overlaps(Text(mount, "Source"), path))) throw Invalid();
            }
        }
        if (!detached)
        {
            if (remaining.Count != 0) throw Invalid();
            var observed = await CaptureComposeAsync(plan, revision, binding.Containers, binding.ActivationId, ct);
            if (observed.Network != binding.Network || observed.Engine != binding.Engine ||
                !binding.SameData(observed)) throw Invalid();
        }
        if (engine != await ReadIdAsync(endpoint, ct)) throw Invalid();

        bool Related(JsonElement row, string name)
        {
            if (name.StartsWith(plan.Project, StringComparison.Ordinal)) return true;
            var labels = Field(row, "Labels");
            if (labels.ValueKind == JsonValueKind.Null) return false;
            if (labels.ValueKind != JsonValueKind.Object) throw Invalid();
            return labels.TryGetProperty(Validation.ApplicationIdLabel, out var app) &&
                Guid.TryParse(Value(app), out var id) && id == plan.InstanceId ||
                labels.TryGetProperty(DockerStackValidation.ComposeProjectLabel, out var project) && Value(project) == plan.Project;
        }
    }

    internal async Task DetachComposeAsync(ManagedComposeRetention target, CancellationToken ct)
    {
        await CheckComposeSetAsync(target, false, ct);
        var remaining = target.Plan.Services.ToList();
        while (remaining.Count != 0)
        {
            var service = remaining.FirstOrDefault(s => !remaining.Any(other => other.DependsOn.Contains(s.Id))) ?? throw Invalid();
            remaining.Remove(service);
            var resource = "containers/" + target.Binding.Containers[service.Id];
            using var stop = await http.PostAsync(resource + "/stop?t=10", null, ct);
            if (stop.StatusCode != HttpStatusCode.NoContent) throw Invalid();
            using var remove = await http.DeleteAsync(resource, ct);
            if (remove.StatusCode != HttpStatusCode.NoContent) throw Invalid();
        }
        using var network = await http.DeleteAsync("networks/" + target.Binding.Network, ct);
        if (network.StatusCode != HttpStatusCode.NoContent) throw Invalid();
        await CheckComposeSetAsync(target, true, ct);
    }
}
