using System.Text.Json;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.ServerModule.Docker;

public sealed partial class DockerComposeExecutor
{
    // No Compose command is run here. In particular, a source review must never
    // parse an operator's YAML, invoke down, or remove a volume to become eligible.
    public async Task<DockerProjectImpact> InspectDiscardAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!DockerStackValidation.CanDiscardSource(name)) throw Drift();
        var directory = Path.GetFullPath(Path.Combine(dataDirectory, name));
        if (directory.Contains(',')) throw Drift();
        var endpoint = Environment.GetEnvironmentVariable("DOCKER_HOST");
        if (string.IsNullOrEmpty(endpoint) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_CONTEXT")))
        {
            var context = await RunAsync(["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"], cancellationToken);
            if (!context.Success) throw new DockerStackException(DockerStackProblem.EngineUnavailable, 503);
            endpoint = context.Output.Trim();
        }
        if (endpoint != (OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock"))
            throw new DockerStackException(DockerStackProblem.EngineUnavailable, 503);

        async Task<string[]> Read(params string[] args)
        {
            var result = await RunAsync(["--host", endpoint, .. args], cancellationToken, managed: true);
            if (!result.Success) throw new DockerStackException(DockerStackProblem.EngineUnavailable, 503);
            return result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        }

        var engine = await Read("info", "--format", "{{.ID}}");
        if (engine.Length != 1 || string.IsNullOrWhiteSpace(engine[0])) throw Drift();
        var filter = "label=com.docker.compose.project=" + name;
        async Task RequireUnused()
        {
            if ((await Read("ps", "--all", "--filter", filter, "--quiet")).Length != 0 ||
                (await Read("network", "ls", "--filter", filter, "--quiet")).Length != 0 ||
                (await Read("volume", "ls", "--filter", filter, "--quiet")).Length != 0) throw Drift();
        }
        await RequireUnused();

        // Also account for other project names, plain containers and local
        // bind-backed volumes. A stopped container can still refer to the files.
        var ids = await Read("ps", "--all", "--no-trunc", "--quiet");
        var volumes = await Read("volume", "ls", "--quiet");
        if (ids.Length > 4096 || volumes.Length > 4096 ||
            ids.Any(id => id.Length != 64 || !id.All(char.IsAsciiHexDigit)) ||
            volumes.Any(v => v.Length > 255 || !char.IsAsciiLetterOrDigit(v[0]) ||
                v.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))) throw Drift();
        try
        {
            foreach (var batch in ids.Chunk(64))
            {
                var rows = await Read(["inspect", "--type", "container", "--format",
                    "{{.Id}}\t{{json (index .Config.Labels \"com.docker.compose.project.config_files\")}}\t{{json (index .Config.Labels \"com.docker.compose.project.working_dir\")}}\t{{json .Mounts}}", .. batch]);
                if (rows.Length != batch.Length) throw Drift();
                for (var i = 0; i < rows.Length; i++)
                {
                    var fields = rows[i].Split('\t');
                    if (fields.Length != 4 || fields[0] != batch[i]) throw Drift();
                    var paths = JsonSerializer.Deserialize<string>(fields[1]);
                    if (!string.IsNullOrEmpty(paths))
                        foreach (var path in paths.Split(',')) RequireSeparate(path);
                    var working = JsonSerializer.Deserialize<string>(fields[2]);
                    if (!string.IsNullOrEmpty(working)) RequireSeparate(working);
                    using var mounts = JsonDocument.Parse(fields[3]);
                    foreach (var mount in mounts.RootElement.EnumerateArray())
                        if (mount.GetProperty("Type").GetString() == "bind")
                            RequireSeparate(mount.GetProperty("Source").GetString());
                }
            }
            foreach (var batch in volumes.Chunk(64))
            {
                var rows = await Read(["volume", "inspect", "--format", "{{.Name}}\t{{json .Options}}", .. batch]);
                if (rows.Length != batch.Length) throw Drift();
                for (var i = 0; i < rows.Length; i++)
                {
                    var fields = rows[i].Split('\t');
                    if (fields.Length != 2 || fields[0] != batch[i]) throw Drift();
                    using var options = JsonDocument.Parse(fields[1]);
                    if (options.RootElement.ValueKind != JsonValueKind.Null &&
                        options.RootElement.TryGetProperty("device", out var device) &&
                        device.GetString() is { } path && Path.IsPathFullyQualified(path)) RequireSeparate(path);
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw Drift();
        }
        await RequireUnused();
        var finalEngine = await Read("info", "--format", "{{.ID}}");
        if (!ids.Order().SequenceEqual((await Read("ps", "--all", "--no-trunc", "--quiet")).Order()) ||
            !volumes.Order().SequenceEqual((await Read("volume", "ls", "--quiet")).Order()) ||
            !engine.SequenceEqual(finalEngine)) throw Drift();
        return new(DockerStackValidation.Reference(JsonSerializer.Serialize(new { endpoint, engine, directory })), 0, 0, 0);

        void RequireSeparate(string? path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) throw Drift();
            var other = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (other.Equals(directory, comparison) || other.StartsWith(directory + Path.DirectorySeparatorChar, comparison) ||
                directory.StartsWith(Path.EndsInDirectorySeparator(other) ? other : other + Path.DirectorySeparatorChar, comparison))
                throw Drift();
        }
    }
}
