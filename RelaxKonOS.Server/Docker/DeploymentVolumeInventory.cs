using System.Globalization;
using System.Text.Json;
using RelaxKonOS.Server.ApplicationDeployments;
using Validation = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentValidation;

namespace RelaxKonOS.Server.Docker;

internal sealed partial class LocalDockerInventoryReader
{
    // Docker identifies local volumes by mutable names. Include the daemon, creation
    // time, mountpoint and every ownership label, but never return the host path.
    internal static DeploymentVolumeBinding DeploymentVolume(string engine, Guid id, string key,
        JsonElement row, JsonElement? attached = null)
    {
        var name = Validation.VolumeName(id, key);
        var options = Field(row, "Options");
        var created = Text(row, "CreatedAt");
        var path = Text(row, "Mountpoint");
        if (string.IsNullOrWhiteSpace(engine) || id == Guid.Empty || !Validation.IsValidVolumeName(key)
            || Text(row, "Name") != name || Text(row, "Driver") != "local" || Text(row, "Scope") != "local"
            || row.TryGetProperty("ClusterVolume", out var cluster) && cluster.ValueKind != JsonValueKind.Null
            || options.ValueKind != JsonValueKind.Null && (options.ValueKind != JsonValueKind.Object || options.EnumerateObject().Any())
            || !DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant)
            || instant <= DateTimeOffset.UnixEpoch || !path.StartsWith('/') || path.Contains("/../", StringComparison.Ordinal))
            throw Invalid();
        var labels = Field(row, "Labels");
        if (labels.ValueKind != JsonValueKind.Object || labels.EnumerateObject().Count() != 8
            || Text(labels, Validation.ManagedLabel) != "true" || Text(labels, Validation.OwnerLabel) != Validation.OwnerValue
            || Text(labels, Validation.RoleLabel) != Validation.RoleVolume || Text(labels, Validation.ApplicationIdLabel) != id.ToString("D")
            || !Validation.IsValidName(Text(labels, Validation.ApplicationLabel))
            || !Guid.TryParseExact(Text(labels, Validation.OperationLabel), "D", out var operation) || operation == Guid.Empty
            || !Guid.TryParseExact(Text(labels, Validation.RevisionIdLabel), "D", out var revision) || revision == Guid.Empty
            || !int.TryParse(Text(labels, Validation.RevisionLabel), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number <= 0) throw Invalid();
        if (attached is { } mount && (Text(mount, "Source") != path || Text(mount, "Name") != name
            || Text(mount, "Type") != "volume" || Text(mount, "Driver") != "local")) throw Invalid();
        var identity = Validation.Reference(JsonSerializer.Serialize(new
        {
            engine, name, path, created,
            labels = labels.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => new { p.Name, value = Value(p.Value) })
        }));
        return new(id, key, identity);
    }

    internal async Task<DeploymentVolumeBinding[]> CaptureVolumesAsync(ApplicationRecord app,
        RevisionRecord revision, CancellationToken ct)
    {
        if (app.ContainerId is not { Length: 64 } cid || !cid.All(char.IsAsciiHexDigitLower) ||
            app.CurrentRevisionId != revision.Id || revision.ApplicationId != app.Id) throw Invalid();
        var engine = await ReadIdAsync(endpoint, ct);
        using var container = await GetAsync(endpoint, $"containers/{cid}/json", ct);
        var row = container.RootElement;
        var labels = Field(Field(row, "Config"), "Labels");
        if (Text(row, "Id") != cid || Text(row, "Name") != "/" + Validation.ContainerName(app.Id)
            || Text(labels, Validation.ApplicationIdLabel) != app.Id.ToString("D")
            || Text(labels, Validation.RevisionIdLabel) != revision.Id.ToString("D")
            || Text(labels, Validation.OwnerLabel) != Validation.OwnerValue || Text(labels, Validation.ManagedLabel) != "true")
            throw Invalid();
        var mounts = Array(Field(row, "Mounts")).Where(m => Text(m, "Type") == "volume").ToArray();
        if (mounts.Length != revision.Volumes.Length) throw Invalid();
        var result = new List<DeploymentVolumeBinding>();
        var latest = DateTimeOffset.MinValue;
        foreach (var item in revision.Volumes)
        {
            var name = Validation.VolumeName(app.Id, item.Name);
            var mount = mounts.Single(m => Text(m, "Name") == name);
            if (Text(mount, "Destination") != item.ContainerPath || Field(mount, "RW").GetBoolean() == item.ReadOnly)
                throw Invalid();
            using var volume = await GetAsync(endpoint, "volumes/" + name, ct);
            result.Add(DeploymentVolume(engine, app.Id, item.Name, volume.RootElement, mount));
            var instant = DateTimeOffset.Parse(Text(volume.RootElement, "CreatedAt"), CultureInfo.InvariantCulture);
            if (instant > latest) latest = instant;
        }
        // CreatedAt can have only second precision. Keep the original mount in place
        // until the daemon clock has passed that second before permitting detachment.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var info = await GetAsync(endpoint, "info", ct);
            if (Text(info.RootElement, "ID") != engine) throw Invalid();
            if (DateTimeOffset.Parse(Text(info.RootElement, "SystemTime"), CultureInfo.InvariantCulture) >= latest.AddSeconds(1))
                return [.. result];
            await Task.Delay(550, ct);
        }
        throw Invalid();
    }
}
