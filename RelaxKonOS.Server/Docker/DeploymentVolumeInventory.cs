using System.Globalization;
using System.Net;
using RelaxKonOS.Protocol.ApplicationDeployments;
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
        if (id == Guid.Empty || !Validation.IsValidVolumeName(key)) throw Invalid();
        var labels = Field(row, "Labels");
        if (labels.ValueKind != JsonValueKind.Object || labels.EnumerateObject().Count() != 8
            || Text(labels, Validation.ManagedLabel) != "true" || Text(labels, Validation.OwnerLabel) != Validation.OwnerValue
            || Text(labels, Validation.RoleLabel) != Validation.RoleVolume || Text(labels, Validation.ApplicationIdLabel) != id.ToString("D")
            || !Validation.IsValidName(Text(labels, Validation.ApplicationLabel))
            || !Guid.TryParseExact(Text(labels, Validation.OperationLabel), "D", out var operation) || operation == Guid.Empty
            || !Guid.TryParseExact(Text(labels, Validation.RevisionIdLabel), "D", out var revision) || revision == Guid.Empty
            || !int.TryParse(Text(labels, Validation.RevisionLabel), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number <= 0) throw Invalid();
        return new(id, key, DeploymentVolumeIdentity(engine, name, row, attached));
    }

    private static string DeploymentVolumeIdentity(string engine, string name, JsonElement row, JsonElement? attached = null)
    {
        var options = Field(row, "Options");
        var created = Text(row, "CreatedAt");
        var path = Text(row, "Mountpoint");
        if (string.IsNullOrWhiteSpace(engine)
            || Text(row, "Name") != name || Text(row, "Driver") != "local" || Text(row, "Scope") != "local"
            || row.TryGetProperty("ClusterVolume", out var cluster) && cluster.ValueKind != JsonValueKind.Null
            || options.ValueKind != JsonValueKind.Null && (options.ValueKind != JsonValueKind.Object || options.EnumerateObject().Any())
            || !DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant)
            || instant <= DateTimeOffset.UnixEpoch || !path.StartsWith('/') || path.Contains("/../", StringComparison.Ordinal))
            throw Invalid();
        if (attached is { } mount && (Text(mount, "Source") != path || Text(mount, "Name") != name
            || Text(mount, "Type") != "volume" || Text(mount, "Driver") != "local")) throw Invalid();
        var labels = Field(row, "Labels");
        return Validation.Reference(JsonSerializer.Serialize(new
        {
            engine, name, path, created,
            labels = labels.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => new { p.Name, value = Value(p.Value) })
        }));
    }

    private static bool Overlaps(string source, string path)
    {
        if (!source.StartsWith('/') || source.Contains("//", StringComparison.Ordinal) ||
            source.Split('/').Any(segment => segment is "." or "..")) throw Invalid();
        source = source.TrimEnd('/') + "/";
        path = path.TrimEnd('/') + "/";
        return source.StartsWith(path, StringComparison.Ordinal) || path.StartsWith(source, StringComparison.Ordinal);
    }

    private async Task<string> CheckDetachedVolumeAsync(DeploymentVolumeBinding binding, CancellationToken ct)
    {
        var engine = await ReadIdAsync(endpoint, ct);
        var path = await MatchAsync();
        await DetachedDeploymentOnConnectionAsync(binding.ApplicationId, ct, row =>
        {
            foreach (var mount in Array(Field(row, "Mounts")))
            {
                var type = Text(mount, "Type");
                if (type == "tmpfs") continue;
                if (type is not ("bind" or "volume") ||
                    type == "volume" && Text(mount, "Name") == binding.Name ||
                    Overlaps(Text(mount, "Source"), path)) throw Invalid();
            }
        });
        using var volumes = await GetAsync(endpoint, "volumes", ct);
        var list = volumes.RootElement;
        if (list.TryGetProperty("Warnings", out var warnings) && warnings.ValueKind != JsonValueKind.Null &&
            Array(warnings).Any()) throw Invalid();
        int matches = 0;
        foreach (var row in Array(Field(list, "Volumes")))
        {
            if (Text(row, "Name") == binding.Name)
            {
                if (DeploymentVolume(engine, binding.ApplicationId, binding.Key, row) != binding) throw Invalid();
                matches++;
                continue;
            }
            if (Overlaps(Text(row, "Mountpoint"), path)) throw Invalid();
            var options = Field(row, "Options");
            if (options.ValueKind == JsonValueKind.Null) continue;
            if (options.ValueKind != JsonValueKind.Object) throw Invalid();
            if (options.TryGetProperty("device", out var device) && Value(device).StartsWith('/') &&
                Overlaps(Value(device), path)) throw Invalid();
        }
        if (matches != 1 || await ReadIdAsync(endpoint, ct) != engine || await MatchAsync() != path) throw Invalid();
        return engine;

        async Task<string> MatchAsync()
        {
            using var doc = await GetAsync(endpoint, "volumes/" + binding.Name, ct);
            if (DeploymentVolume(engine, binding.ApplicationId, binding.Key, doc.RootElement) != binding) throw Invalid();
            return Text(doc.RootElement, "Mountpoint");
        }
    }

    internal Task ReviewVolumeAsync(DeploymentVolumeBinding binding, CancellationToken ct) =>
        CheckDetachedVolumeAsync(binding, ct);

    internal async Task<RetainedVolumeOutcome> RemoveDetachedVolumeAsync(DeploymentVolumeBinding binding,
        Action reserve, CancellationToken ct)
    {
        var engine = await CheckDetachedVolumeAsync(binding, ct);
        ct.ThrowIfCancellationRequested();
        reserve();
        // The request can outlive the client. Never reconnect, force removal or infer
        // success from a subsequent 404 without a 204 on this very connection.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var path = "volumes/" + binding.Name;
        using var response = await http.DeleteAsync(path, limit.Token);
        if (response.StatusCode == HttpStatusCode.Conflict) return RetainedVolumeOutcome.Rejected;
        if (response.StatusCode != HttpStatusCode.NoContent) return RetainedVolumeOutcome.Unverified;
        using var probe = await http.GetAsync(path, limit.Token);
        return probe.StatusCode == HttpStatusCode.NotFound && await ReadIdAsync(endpoint, limit.Token) == engine
            ? RetainedVolumeOutcome.Removed : RetainedVolumeOutcome.Unverified;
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
        await RequireElapsedVolumeSecondAsync(engine, latest, ct);
        return [.. result];
    }

    private async Task RequireElapsedVolumeSecondAsync(string engine, DateTimeOffset latest, CancellationToken ct)
    {
        // CreatedAt can have only second precision. Keep the original mount in place
        // until the daemon clock has passed that second before permitting detachment.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var info = await GetAsync(endpoint, "info", ct);
            if (Text(info.RootElement, "ID") != engine) throw Invalid();
            if (!DateTimeOffset.TryParse(Text(info.RootElement, "SystemTime"), CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var now)) throw Invalid();
            if (now - latest >= TimeSpan.FromSeconds(1)) return;
            await Task.Delay(550, ct);
        }
        throw Invalid();
    }
}
