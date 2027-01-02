using System.Globalization;
using RelaxKonOS.ServerModule.Docker.Contracts;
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
            || labels.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != 8
            || !Validation.IsDeploymentVolume(labels.EnumerateObject().ToDictionary(p => p.Name, p => Value(p.Value),
                StringComparer.Ordinal), id)) throw Invalid();
        return new(id, key, DeploymentVolumeIdentity(engine, name, row, attached));
    }

    internal static (string Path, string Created) LocalVolumeMetadata(string name, JsonElement row, JsonElement? attached)
    {
        var options = Field(row, "Options");
        var created = Text(row, "CreatedAt");
        var path = Text(row, "Mountpoint");
        if (Text(row, "Name") != name || Text(row, "Driver") != "local" || Text(row, "Scope") != "local"
            || row.TryGetProperty("ClusterVolume", out var cluster) && cluster.ValueKind != JsonValueKind.Null
            || options.ValueKind != JsonValueKind.Null && (options.ValueKind != JsonValueKind.Object || options.EnumerateObject().Any())
            || !DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant)
            || instant <= DateTimeOffset.UnixEpoch || path.Length <= 1 || !path.StartsWith('/') || path.Contains("//", StringComparison.Ordinal)
            || path.Split('/').Any(part => part is "." or ".."))
            throw Invalid();
        if (attached is { } mount && (Text(mount, "Source") != path || Text(mount, "Name") != name
            || Text(mount, "Type") != "volume" || Text(mount, "Driver") != "local")) throw Invalid();
        return (path, created);
    }

    private static string DeploymentVolumeIdentity(string engine, string name, JsonElement row, JsonElement? attached = null)
    {
        if (string.IsNullOrWhiteSpace(engine)) throw Invalid();
        var (path, created) = LocalVolumeMetadata(name, row, attached);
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

    private static void RequireVolumeIdentity(string engine, DeploymentVolumeBinding binding, JsonElement row)
    {
        if (!binding.Valid) throw Invalid();
        if (binding.ManagedCompose)
        {
            ComposeOwner(binding.ApplicationId, row, "volume", binding.Key);
            if (DeploymentVolumeIdentity(engine, binding.Name, row) != binding.Identity) throw Invalid();
        }
        else if (DeploymentVolume(engine, binding.ApplicationId, binding.Key, row) != binding) throw Invalid();
    }

    internal async Task<string> CheckComposeRetirementAsync(Guid id, DeploymentVolumeBinding[] claims, CancellationToken ct)
    {
        var engine = await CheckDetachedVolumesAsync(id, claims, managedCompose: true, complete: true, ct);
        return Validation.Reference(engine);
    }

    private Task<string> CheckDetachedVolumeAsync(DeploymentVolumeBinding binding, CancellationToken ct) =>
        CheckDetachedVolumesAsync(binding.ApplicationId, [binding], binding.ManagedCompose, complete: false, ct);

    // Retirement verifies the complete retained set, including an intentionally empty set.
    // A later single-volume decision permits the other original volumes to remain or be gone.
    private async Task<string> CheckDetachedVolumesAsync(Guid id, DeploymentVolumeBinding[] claims,
        bool managedCompose, bool complete, CancellationToken ct)
    {
        var engine = await ReadIdAsync(endpoint, ct);
        if (string.IsNullOrWhiteSpace(engine) || id == Guid.Empty) throw Invalid();
        var project = DeploymentVolumeBinding.Project(id);
        var targets = new Dictionary<string, DeploymentVolumeBinding>(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var claim in claims)
        {
            if (!claim.Valid || claim.ApplicationId != id || claim.ManagedCompose != managedCompose ||
                !targets.TryAdd(claim.Name, claim)) throw Invalid();
            paths.Add(claim.Name, await MatchAsync(claim));
        }
        if (managedCompose) await CheckNetworksAsync();
        // Docker Desktop reports host bind sources as drive paths even when the
        // daemon and the managed volumes live in the Linux VM. Establish that
        // boundary from this connection, never from the spelling of a path alone.
        var desktopDrives = false;
        if (OperatingSystem.IsWindows() && endpoint is WindowsEngine or DesktopLinuxEngine &&
            paths.Count > 0 && paths.All(p => p.Value == $"/var/lib/docker/volumes/{p.Key}/_data"))
        {
            using var info = await GetAsync(endpoint, "info", ct);
            var daemon = info.RootElement;
            desktopDrives = Text(daemon, "ID") == engine && Text(daemon, "OSType") == "linux" &&
                Text(daemon, "OperatingSystem") == "Docker Desktop" && Text(daemon, "DockerRootDir") == "/var/lib/docker";
        }
        var observed = new DetachedMounts(paths, desktopDrives);
        await DetachedDeploymentOnConnectionAsync(id, ct, observed.Check, managedCompose);
        using var volumes = await GetAsync(endpoint, "volumes", ct);
        var list = volumes.RootElement;
        if (list.TryGetProperty("Warnings", out var warnings) && warnings.ValueKind != JsonValueKind.Null &&
            Array(warnings).Any()) throw Invalid();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = Field(list, "Volumes");
        JsonElement[] all = rows.ValueKind == JsonValueKind.Null ? [] : Array(rows).ToArray();
        foreach (var row in all)
        {
            var name = Text(row, "Name");
            observed.CheckVolume(name, Text(row, "Mountpoint"));
            if (targets.TryGetValue(name, out var binding))
            {
                RequireVolumeIdentity(engine, binding, row);
                if (!seen.Add(name)) throw Invalid();
            }
            else if (complete && Related(row)) throw Invalid();
            var options = Field(row, "Options");
            if (options.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw Invalid();
            foreach (var (own, path) in paths)
            {
                if (name == own) continue;
                if (Overlaps(Text(row, "Mountpoint"), path) ||
                    options.ValueKind == JsonValueKind.Object && options.TryGetProperty("device", out var device) &&
                    Value(device).StartsWith('/') && Overlaps(Value(device), path)) throw Invalid();
            }
        }
        if (seen.Count != targets.Count || !observed.Complete) throw Invalid();
        foreach (var claim in claims)
            if (await MatchAsync(claim) != paths[claim.Name]) throw Invalid();
        if (managedCompose) await CheckNetworksAsync();
        if (await ReadIdAsync(endpoint, ct) != engine) throw Invalid();
        return engine;

        async Task<string> MatchAsync(DeploymentVolumeBinding binding)
        {
            using var doc = await GetAsync(endpoint, "volumes/" + binding.Name, ct);
            RequireVolumeIdentity(engine, binding, doc.RootElement);
            return Text(doc.RootElement, "Mountpoint");
        }

        async Task CheckNetworksAsync()
        {
            using var networks = await GetAsync(endpoint, "networks", ct);
            if (Array(networks.RootElement).Any(Related)) throw Invalid();
        }

        bool Related(JsonElement row)
        {
            if (Text(row, "Name").StartsWith(project, StringComparison.Ordinal)) return true;
            var labels = Field(row, "Labels");
            if (labels.ValueKind == JsonValueKind.Null) return false;
            if (labels.ValueKind != JsonValueKind.Object) throw Invalid();
            return labels.TryGetProperty(Validation.ApplicationIdLabel, out var app) && Guid.TryParse(Value(app), out var owner) && owner == id ||
                labels.TryGetProperty(DockerStackValidation.ComposeProjectLabel, out var label) && Value(label) == project;
        }
    }

    // The Engine can leave Source empty for a named volume in /containers/json.
    // Require the same destination and volume on both lists and the intervening
    // inspect. Only inspect can supply the path, which must also match /volumes.
    internal sealed class DetachedMounts(IReadOnlyDictionary<string, string> targets, bool desktopDrives = false)
    {
        private readonly record struct Mount(string Volume, string Source);
        private readonly Dictionary<string, (int Pass, Dictionary<string, Mount> Mounts)> snapshots = new();
        private readonly Dictionary<string, string> inspected = new();
        private readonly HashSet<string> verified = new();

        private static bool HostDrive(string path)
        {
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
                path[2] is not ('/' or '\\') || path.Any(char.IsControl)) return false;
            return path[3..].Split('/', '\\').All(part => part.Length > 0 && !part.EndsWith('.') &&
                !part.EndsWith(' ') && !part.Contains(':'));
        }

        internal void Check(JsonElement row, bool summary)
        {
            var id = Text(row, "Id");
            var mounts = new Dictionary<string, Mount>(StringComparer.Ordinal);
            foreach (var mount in Array(Field(row, "Mounts")))
            {
                var type = Text(mount, "Type");
                if (type == "tmpfs") continue;
                if (type is not ("bind" or "volume")) throw Invalid();
                var volume = type == "volume" ? Text(mount, "Name") : "";
                if (type == "volume" && (string.IsNullOrWhiteSpace(volume) || targets.ContainsKey(volume))) throw Invalid();
                var source = Text(mount, "Source");
                // Linux summaries use the VM path while inspect returns the original
                // drive path. Compare every segment after translating only the drive.
                if (desktopDrives && type == "bind" && HostDrive(source))
                    source = $"/run/desktop/mnt/host/{char.ToLowerInvariant(source[0])}/{source[3..].Replace('\\', '/')}";
                var destination = Text(mount, "Destination");
                if (string.IsNullOrWhiteSpace(destination) || !mounts.TryAdd(destination, new(volume, source))) throw Invalid();
                if (summary && volume.Length != 0 && source.Length == 0) continue;
                if (!source.StartsWith('/') || targets.Values.Any(path => Overlaps(source, path))) throw Invalid();
                if (!summary && volume.Length != 0 && !inspected.TryAdd(volume, source) && inspected[volume] != source)
                    throw Invalid();
            }
            if (!snapshots.TryGetValue(id, out var prior))
            {
                if (!summary) throw Invalid();
                snapshots.Add(id, (1, mounts));
                return;
            }
            if (prior.Pass != (summary ? 2 : 1) || mounts.Count != prior.Mounts.Count) throw Invalid();
            foreach (var (destination, current) in mounts)
            {
                if (!prior.Mounts.TryGetValue(destination, out var old) || old.Volume != current.Volume ||
                    old.Source.Length != 0 && current.Source.Length != 0 && old.Source != current.Source)
                    throw Invalid();
            }
            snapshots[id] = (prior.Pass + 1, mounts);
        }

        internal void CheckVolume(string name, string path)
        {
            if (inspected.TryGetValue(name, out var source) && (source != path || !verified.Add(name))) throw Invalid();
        }

        internal bool Complete => verified.Count == inspected.Count && snapshots.Values.All(row => row.Pass == 3);
    }

    // An ordinary uninstall can include volumes from previous revisions. Freeze their
    // identities before stopping the workload, then reuse this single Engine connection.
    internal async Task<DeploymentVolumeBinding[]> CapturePurgeAsync(Guid id, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var engine = await ReadIdAsync(endpoint, ct);
        var latest = DateTimeOffset.MinValue;
        var bindings = new List<DeploymentVolumeBinding>();
        foreach (var key in keys)
        {
            var name = Validation.VolumeName(id, key);
            using var volume = await GetAsync(endpoint, "volumes/" + name, ct);
            var row = volume.RootElement;
            bindings.Add(DeploymentVolume(engine, id, key, row));
            var created = DateTimeOffset.Parse(Text(row, "CreatedAt"), CultureInfo.InvariantCulture);
            if (created > latest) latest = created;
        }
        await RequireElapsedVolumeSecondAsync(engine, latest, ct);
        return [.. bindings];
    }

    internal async Task PurgeAsync(Guid id, DeploymentVolumeBinding[] bindings, CancellationToken ct)
    {
        // Refuse drift anywhere in the set before the first DELETE. Each dispatch
        // still rechecks the individual binding and all consumers immediately before removal.
        await CheckDetachedVolumesAsync(id, bindings, managedCompose: false, complete: true, ct);
        foreach (var binding in bindings)
            if (await RemoveDetachedVolumeAsync(binding, ct.ThrowIfCancellationRequested, ct) != RetainedVolumeOutcome.Removed)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.VolumeRemoveFailed);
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

    internal async Task CheckReinstallVolumesAsync(Guid id, string expectedEngine,
        DeploymentVolumeBinding[] claims, CancellationToken ct)
    {
        var engine = await CheckDetachedVolumesAsync(id, claims, managedCompose: false, complete: false, ct);
        if (Validation.Reference(engine) != expectedEngine) throw Invalid();
    }

    internal sealed record ReinstallCandidate(Guid Operation, string? SecretSource);

    internal async Task<DeploymentVolumeBinding[]> ReadMountedVolumesAsync(ApplicationRecord app,
        RevisionRecord revision, string? containerId, ReinstallCandidate? candidate, CancellationToken ct)
    {
        if (containerId is not { Length: 64 } cid || !cid.All(char.IsAsciiHexDigitLower) ||
            app.CurrentRevisionId != revision.Id || revision.ApplicationId != app.Id) throw Invalid();
        var engine = await ReadIdAsync(endpoint, ct);
        using var container = await GetAsync(endpoint, $"containers/{cid}/json", ct);
        var row = container.RootElement;
        var labels = Field(Field(row, "Config"), "Labels");
        var expectedName = candidate != null ? Validation.CandidateContainerName(app.Id) : Validation.ContainerName(app.Id);
        if (Text(row, "Id") != cid || Text(row, "Name") != "/" + expectedName
            || (candidate is { Operation: var operation } && Text(labels, Validation.OperationLabel) != operation.ToString("D"))
            || Text(labels, Validation.RoleLabel) != Validation.RoleCandidate
            || Text(labels, Validation.ApplicationIdLabel) != app.Id.ToString("D")
            || Text(labels, Validation.RevisionIdLabel) != revision.Id.ToString("D")
            || Text(labels, Validation.OwnerLabel) != Validation.OwnerValue || Text(labels, Validation.ManagedLabel) != "true")
            throw Invalid();
        var all = Array(Field(row, "Mounts")).ToArray();
        var mounts = all.Where(m => Text(m, "Type") == "volume").ToArray();
        if (candidate != null)
        {
            var source = candidate.SecretSource;
            if (revision.Configuration.Any(e => e.IsSecret) != (source != null) ||
                all.Length != mounts.Length + (source == null ? 0 : 1)) throw Invalid();
            if (source != null)
            {
                var bind = all.Single(m => Text(m, "Type") != "volume");
                if (Text(bind, "Type") != "bind" || Text(bind, "Source") != source ||
                    Text(bind, "Destination") != ApplicationDeploymentService.SecretsMountPath ||
                    Field(bind, "RW").ValueKind != JsonValueKind.False) throw Invalid();
            }
        }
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
