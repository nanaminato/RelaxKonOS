using System.Text.Json;

namespace RelaxKonOS.Server.Docker;

/// <summary>Private inspection facts for an existing deployment. No host paths or driver options leave the engine.</summary>
public sealed record DockerDeploymentMount(string Name, string Destination, bool ReadOnly,
    string CreatedAt, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<string> ContainerIds);

public sealed partial class DockerCliEngineService
{
    public async Task<IReadOnlyList<DockerDeploymentMount>> InspectDeploymentMountsAsync(
        string containerId, CancellationToken cancellationToken = default)
    {
        if (containerId.Length != 64 || !containerId.All(char.IsAsciiHexDigitLower))
            throw new DockerReadException("docker.validation_failed");
        async Task<string> Observe(string[] args)
        {
            var result = await RunAsync(args, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.Success) throw new DockerReadException(ToProblemCode(result));
            return result.Output;
        }

        try
        {
            using var document = JsonDocument.Parse(await Observe(["container", "inspect", containerId, "--format", "{{json .}}"]));
            var root = document.RootElement;
            if (Read(root, "Id") != containerId || !root.TryGetProperty("Mounts", out var mounts)
                || mounts.ValueKind != JsonValueKind.Array || mounts.GetArrayLength() > 8)
                throw new DockerReadException("docker.api_incompatible");
            var observations = new List<DockerDeploymentMount>();
            foreach (var mount in mounts.EnumerateArray())
            {
                var name = Read(mount, "Name");
                if (!IsContainerId(name) || Read(mount, "Type") != "volume" || Read(mount, "Driver") != "local")
                    throw new DockerReadException("docker.api_incompatible");
                using var volume = JsonDocument.Parse(await Observe(["volume", "inspect", name, "--format", "{{json .}}"]));
                var references = await Observe(["ps", "--all", "--no-trunc", "--filter", $"volume={name}", "--format", "{{.ID}}"]);
                observations.Add(DeploymentMount(mount, volume.RootElement,
                    references.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
            }
            return observations;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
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
