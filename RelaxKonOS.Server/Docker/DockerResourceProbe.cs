using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// A configured target authorizes one fixed local GET. Never discover a target
// from an interactive session, enumerate candidates or retain response data.
internal sealed class DockerResourceProbe
{
    private DockerResourceProbe(string path, Func<JsonElement, bool>? accepts)
    {
        Path = path;
        _accepts = accepts;
    }

    internal string Path { get; }
    private readonly Func<JsonElement, bool>? _accepts;
    internal bool ExpectsEmptyLogStream => _accepts == null;
    internal bool Accepts(JsonElement row) => _accepts?.Invoke(row) == true;

    internal static DockerResourceProbe? ContainerInspect(string? id) =>
        !HasFullId(id, "container") ? null : new($"containers/{id}/json", row =>
            Matches(row, "Id", id!) && row.TryGetProperty("State", out var state) &&
            state.ValueKind == JsonValueKind.Object && state.TryGetProperty("Status", out var status) &&
            status.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(status.GetString()));

    internal static DockerResourceProbe? ContainerStats(string? id) =>
        !HasFullId(id, "container") ? null : new($"containers/{id}/stats?stream=false&one-shot=true", row =>
            Matches(row, "id", id!) && row.TryGetProperty("read", out var read) &&
            read.ValueKind == JsonValueKind.String && read.TryGetDateTimeOffset(out var at) && at > DateTimeOffset.UnixEpoch &&
            row.TryGetProperty("cpu_stats", out var cpu) && cpu.ValueKind == JsonValueKind.Object &&
            row.TryGetProperty("memory_stats", out var memory) && memory.ValueKind == JsonValueKind.Object);

    internal static DockerResourceProbe? ContainerLogs(string? id) =>
        !HasFullId(id, "container") ? null : new($"containers/{id}/logs?stdout=true&stderr=true&follow=false&tail=0", accepts: null);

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

    internal static DockerResourceProbe? TargetNetworkInspect(string? id) =>
        !HasFullId(id, "network") ? null : new($"networks/{id}", row =>
            Matches(row, "Id", id!) && Matches(row, "Scope", "local") &&
            HasText(row, "Name") && HasText(row, "Driver") &&
            (!row.TryGetProperty("Containers", out var containers) || containers.ValueKind == JsonValueKind.Object));

    private static bool HasText(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);

    private static bool HasFullId(string? id, string resource)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigitLower))
            throw new InvalidOperationException($"Docker probes require a full lowercase {resource} ID.");
        return true;
    }

    private static bool Matches(JsonElement row, string field, string expected) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) &&
        value.ValueKind == JsonValueKind.String && value.ValueEquals(expected);
}
