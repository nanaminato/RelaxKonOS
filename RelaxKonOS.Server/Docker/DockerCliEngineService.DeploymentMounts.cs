using System.Text.Json;

namespace RelaxKonOS.Server.Docker;

/// <summary>Private inspection facts for an existing deployment. No host paths or driver options leave the engine.</summary>
public sealed record DockerDeploymentMount(string Name, string Destination, bool ReadOnly,
    string CreatedAt, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<string> ContainerIds);

public sealed record DockerDeploymentSecretMount(string Source, string Destination, string[] Names);

public sealed record DockerDeploymentPort(int ContainerPort, int HostPort);

public sealed partial class DockerCliEngineService
{
    public async Task<IReadOnlyList<DockerDeploymentMount>> InspectDeploymentMountsAsync(
        string containerId, DockerDeploymentSecretMount? secrets, DockerDeploymentPort? port, CancellationToken cancellationToken = default)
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
            if ((secrets is not null || port is not null) && await SelectedLocalEndpointAsync(cancellationToken) is null)
                throw new DockerReadException("docker.connection_failed");
            using var document = JsonDocument.Parse(await Observe(["container", "inspect", containerId, "--format", "{{json .}}"]));
            var root = document.RootElement;
            if (Read(root, "Id") != containerId || !root.TryGetProperty("Mounts", out var mounts)
                || mounts.ValueKind != JsonValueKind.Array || mounts.GetArrayLength() > (secrets is null ? 8 : 9))
                throw new DockerReadException("docker.api_incompatible");
            if (port is not null && !MatchesDeploymentPort(root, port))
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
        // Only a live, local, exclusively loopback-published TCP binding can back a recovered route.
        bool Matches(JsonElement bindings)
        {
            if (bindings.ValueKind != JsonValueKind.Object ||
                !bindings.TryGetProperty($"{expected.ContainerPort}/tcp", out var rows) ||
                rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1) return false;
            return Read(rows[0], "HostIp") == "127.0.0.1"
                && Read(rows[0], "HostPort") == expected.HostPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return Matches(Object(Object(root, "HostConfig"), "PortBindings"))
            && Matches(Object(Object(root, "NetworkSettings"), "Ports"));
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
        var created = Read(volume, "CreatedAt");
        // "local" with driver options can be a bind, network filesystem or device mount.
        if (Read(mount, "Type") != "volume" || Read(mount, "Driver") != "local"
            || !mount.TryGetProperty("RW", out var writable) || writable.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !IsContainerId(name) || Read(volume, "Name") != name || Read(volume, "Driver") != "local"
            || Read(volume, "Scope") != "local" || string.IsNullOrWhiteSpace(created)
            || !volume.TryGetProperty("Options", out var options)
            || !(options.ValueKind == JsonValueKind.Null || options.ValueKind == JsonValueKind.Object && !options.EnumerateObject().Any())
            || string.IsNullOrEmpty(Read(mount, "Source")) || Read(mount, "Source") != Read(volume, "Mountpoint"))
            throw new DockerReadException("docker.api_incompatible");
        return new(name, Read(mount, "Destination"), !writable.GetBoolean(), created, ReadLabels(volume), references);
    }
}
