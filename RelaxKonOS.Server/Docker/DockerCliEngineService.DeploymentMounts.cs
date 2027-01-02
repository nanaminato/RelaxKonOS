using System.Text.Json;

namespace RelaxKonOS.Server.Docker;

/// <summary>Private inspection facts for an existing deployment. No host paths or driver options leave the engine.</summary>
public sealed record DockerDeploymentMount(string Name, string Destination, bool ReadOnly,
    string CreatedAt, string MountpointReference, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<string> ContainerIds);

public sealed record DockerDeploymentSecretMount(string Source, string Destination, string[] Names);

public sealed record DockerDeploymentPort(int ContainerPort, int? HostPort, string BindAddress, string State);

public sealed partial class DockerCliEngineService
{
    public async Task<IReadOnlyList<DockerDeploymentMount>> InspectDeploymentMountsAsync(
        string containerId, DockerDeploymentSecretMount? secrets, DockerDeploymentPort port, CancellationToken cancellationToken = default)
    {
        if (containerId.Length != 64 || !containerId.All(char.IsAsciiHexDigitLower))
            throw new DockerReadException("docker.validation_failed");
        async Task<string> Observe(string[] args)
        {
            var result = await RunAsync(writing: false, args, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.Success) throw new DockerReadException(ToProblemCode(result));
            return result.Output;
        }

        try
        {
            if (await SelectedLocalEndpointAsync(cancellationToken) is null)
                throw new DockerReadException("docker.connection_failed");
            using var document = JsonDocument.Parse(await Observe(["container", "inspect", containerId, "--format", "{{json .}}"]));
            var root = document.RootElement;
            if (Read(root, "Id") != containerId || !root.TryGetProperty("Mounts", out var mounts)
                || mounts.ValueKind != JsonValueKind.Array || mounts.GetArrayLength() > (secrets is null ? 8 : 9))
                throw new DockerReadException("docker.api_incompatible");
            if (!MatchesDeploymentPort(root, port))
                throw new DockerReadException("docker.api_incompatible");
            var observations = new List<DockerDeploymentMount>();
            var verifiedBind = false;
            foreach (var mount in mounts.EnumerateArray())
            {
                if (Read(mount, "Type") == "bind" && secrets is not null && !verifiedBind)
                {
                    VerifySecretMount(mount, Object(root, "Config"), secrets);
                    verifiedBind = true;
                    continue;
                }
                var name = Read(mount, "Name");
                if (!IsContainerId(name) || Read(mount, "Type") != "volume" || Read(mount, "Driver") != "local")
                    throw new DockerReadException("docker.api_incompatible");
                using var volume = JsonDocument.Parse(await Observe(["volume", "inspect", name, "--format", "{{json .}}"]));
                var references = await Observe(["ps", "--all", "--no-trunc", "--filter", $"volume={name}", "--format", "{{.ID}}"]);
                observations.Add(DeploymentMount(mount, volume.RootElement,
                    references.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
            }
            if (secrets is not null && !verifiedBind) throw new DockerReadException("docker.api_incompatible");
            return observations;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new DockerReadException("docker.api_incompatible");
        }
    }

    internal static bool MatchesDeploymentPort(JsonElement root, DockerDeploymentPort expected)
    {
        var config = Object(root, "HostConfig");
        var network = Object(root, "NetworkSettings");
        if (expected.State is not ("running" or "created" or "exited") ||
            Read(Object(root, "State"), "Status") != expected.State ||
            !ApplicationDeployments.ApplicationDeploymentValidation.IsValidPort(expected.ContainerPort) ||
            expected.HostPort is < 1 or > 65535 ||
            !ApplicationDeployments.ApplicationDeploymentValidation.IsValidBindAddress(expected.BindAddress) ||
            config.ValueKind != JsonValueKind.Object || network.ValueKind != JsonValueKind.Object ||
            !config.TryGetProperty("PublishAllPorts", out var all) || all.ValueKind != JsonValueKind.False ||
            Read(config, "NetworkMode") is "" or "host" ||
            !config.TryGetProperty("PortBindings", out var configured) ||
            !network.TryGetProperty("Ports", out var live)) return false;

        // Image EXPOSE entries without a host publication appear as null. Stopped
        // containers retain configured bindings but must have no live publications.
        bool Matches(JsonElement bindings, bool published)
        {
            if (bindings.ValueKind == JsonValueKind.Null) return !published;
            if (bindings.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var matched = false;
            foreach (var property in bindings.EnumerateObject())
            {
                if (!seen.Add(property.Name)) return false;
                var rows = property.Value;
                if (rows.ValueKind == JsonValueKind.Null) continue;
                if (!published || property.Name != $"{expected.ContainerPort}/tcp" ||
                    rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 ||
                    Read(rows[0], "HostIp") != expected.BindAddress ||
                    Read(rows[0], "HostPort") != expected.HostPort?.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    return false;
                matched = true;
            }
            return matched == published;
        }
        return Matches(configured, expected.HostPort.HasValue) &&
            Matches(live, expected.HostPort.HasValue && expected.State == "running");
    }

    internal static void VerifySecretMount(JsonElement mount, JsonElement config, DockerDeploymentSecretMount expected)
    {
        if (Read(mount, "Type") != "bind" || Read(mount, "Source") != expected.Source
            || Read(mount, "Destination") != expected.Destination
            || !mount.TryGetProperty("RW", out var writable) || writable.ValueKind != JsonValueKind.False
            || !config.TryGetProperty("Env", out var environment) || environment.ValueKind != JsonValueKind.Array)
            throw new DockerReadException("docker.api_incompatible");
        foreach (var name in expected.Names)
        {
            var prefix = name + "_FILE=";
            var values = environment.EnumerateArray().Select(item => item.GetString())
                .Where(value => value?.StartsWith(prefix, StringComparison.Ordinal) == true);
            if (!values.SequenceEqual([prefix + expected.Destination + "/" + name]))
                throw new DockerReadException("docker.api_incompatible");
        }
    }

    internal static DockerDeploymentMount DeploymentMount(JsonElement mount, JsonElement volume, string[] references)
    {
        var name = Read(mount, "Name");
        var (path, created) = LocalDockerInventoryReader.LocalVolumeMetadata(name, volume, mount);
        if (!IsContainerId(name) || !mount.TryGetProperty("RW", out var writable)
            || writable.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new DockerReadException("docker.api_incompatible");
        return new(name, Read(mount, "Destination"), !writable.GetBoolean(), created,
            ApplicationDeployments.ApplicationDeploymentValidation.Reference(path), ReadLabels(volume), references);
    }
}
