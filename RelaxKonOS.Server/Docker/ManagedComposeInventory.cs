using System.Text.Json;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.ServerModule.Docker.Contracts;
using Validation = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentValidation;

namespace RelaxKonOS.Server.Docker;

internal sealed partial class LocalDockerInventoryReader
{
    // Read all physical identities on one connection. The CLI service views used for
    // readiness do not identify a replacement network, a remounted volume or its mode.
    internal async Task<ManagedComposeBinding> CaptureComposeAsync(ManagedComposePlan plan, RevisionRecord revision,
        IReadOnlyDictionary<string, string> expectedIds, Guid activationId, CancellationToken ct)
    {
        var engine = await ReadIdAsync(endpoint, ct);
        if (string.IsNullOrWhiteSpace(engine) || revision.ApplicationId != plan.InstanceId ||
            revision.ManagedImages?.Length != plan.Services.Count || expectedIds.Count != plan.Services.Count)
            throw Invalid();

        using var net = await GetAsync(endpoint, "networks/" + plan.NetworkName, ct);
        var network = net.RootElement;
        var networkId = Text(network, "Id");
        var members = Field(network, "Containers");
        if (!FullId(networkId) || Text(network, "Name") != plan.NetworkName ||
            Text(network, "Driver") != "bridge" || Text(network, "Scope") != "local" ||
            members.ValueKind != JsonValueKind.Object || members.EnumerateObject().Count() != plan.Services.Count)
            throw Invalid();
        ComposeOwner(plan.InstanceId, network, "network", "private");

        var containers = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var volumes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var service in plan.Services)
        {
            var name = plan.ContainerName(service.Id);
            if (!expectedIds.TryGetValue(service.Id, out var id) || !FullId(id) ||
                Text(Field(members, id), "Name") != name || !containers.TryAdd(service.Id, id)) throw Invalid();
            using var detail = await GetAsync(endpoint, $"containers/{id}/json", ct);
            var row = detail.RootElement;
            var config = Field(row, "Config");
            var networks = Field(Field(row, "NetworkSettings"), "Networks");
            if (Text(row, "Id") != id || Text(row, "Name") != "/" + name ||
                Text(config, "Image") != service.ImageReference ||
                Text(row, "Image") != revision.ManagedImages.Single(x => x.Service == service.Id).ImageId ||
                Text(Field(row, "State"), "Status") != "running" ||
                Text(Field(networks, plan.NetworkName), "NetworkID") != networkId ||
                networks.EnumerateObject().Count() != 1) throw Invalid();
            ComposeOwner(plan.InstanceId, config, "service", service.Id);

            var mounts = Array(Field(row, "Mounts")).ToArray();
            if (mounts.Length != service.Volumes.Count) throw Invalid();
            foreach (var spec in service.Volumes)
            {
                var volumeName = plan.VolumeName(spec.Name);
                var found = mounts.Where(m => Text(m, "Destination") == spec.Path).ToArray();
                if (found is not [var mount] || Text(mount, "Type") != "volume" || Text(mount, "Driver") != "local" ||
                    Text(mount, "Name") != volumeName ||
                    Field(mount, "RW").ValueKind != (spec.ReadOnly ? JsonValueKind.False : JsonValueKind.True))
                    throw Invalid();
                using var volume = await GetAsync(endpoint, "volumes/" + volumeName, ct);
                if (Text(volume.RootElement, "Mountpoint") != Text(mount, "Source") ||
                    !volumes.TryAdd(spec.Name, ComposeVolumeIdentity(engine, plan, spec, volume.RootElement)))
                    throw Invalid();
            }
        }
        if (await ReadIdAsync(endpoint, ct) != engine) throw Invalid();
        return new(plan.InstanceId, revision.Id, activationId, revision.InputReference, Validation.Reference(engine), networkId, containers, volumes);

        static bool FullId(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitLower);
    }

    private static void ComposeOwner(Guid applicationId, JsonElement row, string kind, string key)
    {
        var labels = Field(row, "Labels");
        if (Text(labels, Validation.ManagedLabel) != "true" || Text(labels, Validation.OwnerLabel) != Validation.OwnerValue ||
            Text(labels, Validation.ApplicationIdLabel) != applicationId.ToString("D") ||
            Text(labels, DockerStackValidation.ComposeProjectLabel) != DeploymentVolumeBinding.Project(applicationId) ||
            Text(labels, "com.docker.compose." + kind) != key) throw Invalid();
    }

    private static string ComposeVolumeIdentity(string engine, ManagedComposePlan plan, ManagedComposeVolume spec, JsonElement row)
    {
        ComposeOwner(plan.InstanceId, row, "volume", spec.Name);
        return DeploymentVolumeIdentity(engine, plan.VolumeName(spec.Name), row);
    }
}
