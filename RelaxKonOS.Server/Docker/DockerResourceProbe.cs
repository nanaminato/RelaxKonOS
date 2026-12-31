using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// A configured target authorizes one fixed local GET. Never discover a target
// from an interactive session, enumerate candidates or retain response data.
internal sealed class DockerResourceProbe
{
    private DockerResourceProbe(string path, Func<JsonElement, bool> accepts)
    {
        Path = path;
        Accepts = accepts;
    }

    internal string Path { get; }
    internal Func<JsonElement, bool> Accepts { get; }

    internal static DockerResourceProbe? ContainerInspect(string? id) =>
        !HasContainerId(id) ? null : new($"containers/{id}/json", row =>
            Matches(row, "Id", id!) && row.TryGetProperty("State", out var state) &&
            state.ValueKind == JsonValueKind.Object && state.TryGetProperty("Status", out var status) &&
            status.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(status.GetString()));

    internal static DockerResourceProbe? ContainerStats(string? id) =>
        !HasContainerId(id) ? null : new($"containers/{id}/stats?stream=false&one-shot=true", row =>
            Matches(row, "id", id!) && row.TryGetProperty("read", out var read) &&
            read.ValueKind == JsonValueKind.String && read.TryGetDateTimeOffset(out var at) && at > DateTimeOffset.UnixEpoch &&
            row.TryGetProperty("cpu_stats", out var cpu) && cpu.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty("memory_stats", out var memory) && memory.ValueKind == JsonValueKind.Object);

    internal static DockerResourceProbe? ImageInspect(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (!DockerImageRemoval.FullId(id))
            throw new InvalidOperationException("Docker probes require a full sha256 image ID.");
        return new($"images/{id}/json", row =>
            Matches(row, "Id", id) && row.TryGetProperty("Size", out var size) &&
            size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var bytes) && bytes >= 0 &&
            row.TryGetProperty("RootFS", out var root) && Matches(root, "Type", "layers"));
    }

    internal static DockerResourceProbe? VolumeInspect(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (name.Length is < 2 or > 255 || !char.IsAsciiLetterOrDigit(name[0]) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
            throw new InvalidOperationException("Invalid Docker probe volume name.");
        return new($"volumes/{name}", row =>
            Matches(row, "Name", name) && Matches(row, "Driver", "local") && Matches(row, "Scope", "local"));
    }

    private static bool HasContainerId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigitLower))
            throw new InvalidOperationException("Docker probes require a full lowercase container ID.");
        return true;
    }

    private static bool Matches(JsonElement row, string field, string expected) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) &&
        value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);
}
