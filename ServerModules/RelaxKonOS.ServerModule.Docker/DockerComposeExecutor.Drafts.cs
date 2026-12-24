using System.Text.Json;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.ServerModule.Docker;

public sealed partial class DockerComposeExecutor
{
    private const string OwnershipFile = "compose.receipt";
    private sealed record DraftSnapshot(string Revision, string? Source, string[] ContainerIds, int Networks, int Volumes);
    private static DockerStackException Drift() => new(DockerStackProblem.DefinitionChanged);

    // Never follow a path obtained from Compose labels. External projects belong to the
    // independent source-selection workflow, even if their project name is familiar.
    private async Task<DraftSnapshot> ObserveDraftAsync(string name, CancellationToken ct)
    {
        if (!DockerStackValidation.IsValidProjectName(name) || !char.IsAsciiLetterOrDigit(name[0]) ||
            name.Any(char.IsAsciiLetterUpper) || DockerStackValidation.IsApplicationResourceName(name))
            throw new DockerStackException(DockerStackProblem.InvalidName, 400);
        var directory = Path.GetFullPath(Path.Combine(dataDirectory, name));
        var source = Path.Combine(directory, SourceFile);
        var resolved = Path.Combine(directory, ResolvedFile);
        var proof = Path.Combine(directory, OwnershipFile);
        for (var parent = new DirectoryInfo(directory); parent is not null; parent = parent.Parent)
            if (parent.LinkTarget != null || (parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw Drift();
        if (directory.Contains(',') || File.Exists(Path.Combine(directory, ".env"))) throw Drift();

        async Task<string?> ReadAsync(string path, int limit)
        {
            var info = new FileInfo(path);
            if (info.LinkTarget != null || Directory.Exists(path)) throw Drift();
            if (!info.Exists) return null;
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length < 1 || info.Length > limit)
                throw Drift();
            return await File.ReadAllTextAsync(path, ct);
        }

        var yaml = await ReadAsync(source, MaximumComposeBytes);
        var config = await ReadAsync(resolved, MaximumComposeBytes * 8);
        var receipt = await ReadAsync(proof, 64);
        var owned = yaml != null && config != null && receipt == Ownership(name, yaml, config);
        if (!owned && (yaml != null || config != null || receipt != null)) throw Drift();

        async Task<string[]> ReadEngineAsync(params string[] args)
        {
            var result = await RunAsync(args, ct);
            if (!result.Success) throw new DockerStackException(DockerStackProblem.EngineUnavailable, 503);
            return result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Order(StringComparer.Ordinal).ToArray();
        }
        var engine = await ReadEngineAsync("info", "--format", "{{.ID}}");
        if (engine.Length != 1 || string.IsNullOrWhiteSpace(engine[0])) throw Drift();
        var filter = "label=com.docker.compose.project=" + name;
        var rows = await ReadEngineAsync("ps", "--all", "--no-trunc", "--filter", filter, "--format",
            "{{.ID}}\t{{.State}}\t{{json (.Label \"com.docker.compose.project.config_files\")}}\t{{json (.Label \"com.docker.compose.service\")}}");
        var networks = await ReadEngineAsync("network", "ls", "--no-trunc", "--filter", filter, "--quiet");
        var volumes = await ReadEngineAsync("volume", "ls", "--filter", filter, "--quiet");
        if (!owned && (rows.Length != 0 || networks.Length != 0 || volumes.Length != 0)) throw Drift();
        var containers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var fields = row.Split('\t');
            if (fields.Length != 4 || fields[0].Length != 64 || !fields[0].All(char.IsAsciiHexDigit) ||
                !containers.Add(fields[0]) || string.IsNullOrWhiteSpace(fields[1])) throw Drift();
            try
            {
                if (JsonSerializer.Deserialize<string>(fields[2]) != resolved ||
                    string.IsNullOrWhiteSpace(JsonSerializer.Deserialize<string>(fields[3]))) throw Drift();
            }
            catch (JsonException) { throw Drift(); }
        }
        // A restart can leave ID, labels and status unchanged. Bind the review
        // to the specific process lifetime without exposing any inspect payload.
        var lifetimes = new List<string>();
        foreach (var batch in containers.Order(StringComparer.Ordinal).Chunk(128))
        {
            var observed = await ReadEngineAsync(["inspect", "--type", "container", "--format",
                "{{.Id}}\t{{.State.Status}}\t{{.State.StartedAt}}\t{{.State.FinishedAt}}\t{{.RestartCount}}", .. batch]);
            if (observed.Length != batch.Length) throw Drift();
            for (var i = 0; i < batch.Length; i++)
            {
                var fields = observed[i].Split('\t');
                if (fields.Length != 5 || fields[0] != batch[i] || fields.Any(string.IsNullOrWhiteSpace) ||
                    !rows.Any(row => row.StartsWith(fields[0] + "\t" + fields[1] + "\t", StringComparison.Ordinal)))
                    throw Drift();
            }
            lifetimes.AddRange(observed);
        }
        var revision = DockerStackValidation.Reference(JsonSerializer.Serialize(new { engine, directory, receipt, rows, lifetimes, networks, volumes }));
        return new DraftSnapshot(revision, yaml, containers.Order(StringComparer.Ordinal).ToArray(), networks.Length, volumes.Length);
    }

    public async Task<DockerProjectImpact> InspectActionAsync(string name, CancellationToken cancellationToken = default)
    {
        var project = await ObserveDraftAsync(name, cancellationToken);
        if (project.Source == null) throw new DockerStackException(DockerStackProblem.NotFound, 404);
        return new(project.Revision, project.ContainerIds.Length, project.Networks, project.Volumes);
    }

    private static string Ownership(string name, string yaml, string config) =>
        DockerStackValidation.Reference(DockerStackValidation.DefinitionVersion(name, yaml) + DockerStackValidation.Reference(config));
}
