using System.Text.Json;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

internal sealed partial class LocalDockerInventoryReader
{
    internal const string WindowsEngine = "npipe:////./pipe/docker_engine";

    // The elevated uninstall process never runs a Docker CLI or discovers a
    // different user's context. Read the approved local pipe over one connection.
    internal async Task<DockerProjectImpact> InspectWindowsSourceAsync(string directory, CancellationToken ct)
    {
        var project = Path.GetFileName(directory);
        if (endpoint != WindowsEngine || !DockerStackValidation.CanDiscardSource(project) || directory.Contains(','))
            throw Invalid();
        var engine = await ReadIdAsync(WindowsEngine, ct);
        if (string.IsNullOrWhiteSpace(engine)) throw Invalid();
        var first = await Inventory();
        if (!first.SetEquals(await Inventory()) || engine != await ReadIdAsync(WindowsEngine, ct)) throw Invalid();
        return new(DockerStackValidation.Reference(JsonSerializer.Serialize(new { endpoint, engine, directory })), 0, 0, 0);

        async Task<HashSet<string>> Inventory()
        {
            var identities = new HashSet<string>(StringComparer.Ordinal);
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var route in new[] { "containers/json?all=1", "networks", "volumes" })
            {
                using var document = await GetAsync(WindowsEngine, route, ct);
                var rows = document.RootElement;
                if (route == "volumes")
                {
                    var warnings = Field(rows, "Warnings");
                    if (warnings.ValueKind != JsonValueKind.Null && Array(warnings).Any()) throw Invalid();
                    rows = Field(rows, "Volumes");
                    if (rows.ValueKind == JsonValueKind.Null) continue;
                }
                if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 4096) throw Invalid();
                foreach (var row in Array(rows))
                {
                    ct.ThrowIfCancellationRequested();
                    var key = Text(row, route == "volumes" ? "Name" : "Id");
                    if (string.IsNullOrWhiteSpace(key) || !identities.Add(route + ":" + key)) throw Invalid();
                    var labels = Field(row, "Labels");
                    // Volume names can be reused. Bind both passes to the returned
                    // volume metadata and to path-bearing fields on the other objects.
                    var evidence = route switch
                    {
                        "volumes" => row.GetRawText(),
                        "networks" => labels.GetRawText(),
                        _ => JsonSerializer.Serialize(new { labels, mounts = Field(row, "Mounts") })
                    };
                    found.Add(route + ":" + key + ":" + DockerStackValidation.Reference(evidence));
                    if (labels.ValueKind != JsonValueKind.Null)
                    {
                        if (labels.ValueKind != JsonValueKind.Object) throw Invalid();
                        if (labels.TryGetProperty("com.docker.compose.project", out var owner) &&
                            Value(owner).Equals(project, StringComparison.OrdinalIgnoreCase)) throw Invalid();
                        if (labels.TryGetProperty("com.docker.compose.project.working_dir", out var working))
                            RequireSeparate(Value(working));
                        if (labels.TryGetProperty("com.docker.compose.project.config_files", out var paths))
                            foreach (var path in Value(paths).Split(',')) RequireSeparate(path);
                    }
                    if (route == "volumes")
                    {
                        // Remote drivers and opaque device mappings cannot prove independence.
                        var options = Field(row, "Options");
                        if (Text(row, "Driver") != "local" || (options.ValueKind != JsonValueKind.Null &&
                            (options.ValueKind != JsonValueKind.Object || options.EnumerateObject().Any()))) throw Invalid();
                    }
                    else if (route != "networks")
                    {
                        foreach (var mount in Array(Field(row, "Mounts")))
                        {
                            var type = Text(mount, "Type");
                            if (type == "bind") RequireSeparate(Text(mount, "Source"));
                            else if (type is not ("volume" or "tmpfs")) throw Invalid();
                        }
                    }
                }
            }
            return found;
        }

        void RequireSeparate(string path)
        {
            // Refuse opaque guest paths, UNC/device names, aliases and redirected ancestors.
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
                path.AsSpan(2).ContainsAny(':', '~') || path.Replace('/', '\\').Split('\\').Any(p =>
                    p.EndsWith(' ') || p.EndsWith('.'))) throw Invalid();
            var other = Path.GetFullPath(path);
            if (Stateless.UninstallPlanCoordinator.MayOverlap(directory, other, true)) throw Invalid();
            var current = Path.GetPathRoot(other)!;
            if (new DriveInfo(current).DriveType != DriveType.Fixed) throw Invalid();
            foreach (var part in other[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) throw Invalid();
            }
        }
    }
}
