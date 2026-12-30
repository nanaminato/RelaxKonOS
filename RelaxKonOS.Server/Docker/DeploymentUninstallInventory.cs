using System.Text.Json;
using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.Server.ApplicationDeployments;

namespace RelaxKonOS.Server.Docker;

internal sealed partial class LocalDockerInventoryReader
{
    // Never resolve the uninstalling administrator's CLI context. A second list
    // on the same connection must agree with every individual inspection.
    internal static async Task<string> DetachedDeploymentAsync(Guid id, CancellationToken ct, DeploymentVolumeBinding[]? compose = null)
    {
        var local = OperatingSystem.IsWindows() ? WindowsEngine : "unix:///var/run/docker.sock";
        using var reader = Open(local);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        return compose is null ? await reader.DetachedDeploymentOnConnectionAsync(id, limit.Token)
            : await reader.CheckComposeRetirementAsync(id, compose, limit.Token);
    }

    internal async Task<string> DetachedDeploymentOnConnectionAsync(Guid id, CancellationToken ct,
        Action<JsonElement, bool>? checkMounts = null, bool managedCompose = false)
    {
        var stem = ApplicationDeploymentValidation.ContainerName(id);
        var project = DeploymentVolumeBinding.Project(id);
        var engine = await ReadIdAsync(endpoint, ct);
        if (string.IsNullOrWhiteSpace(engine)) throw Invalid();
        var first = await ListAsync();
        foreach (var (key, name) in first)
        {
            using var doc = await GetAsync(endpoint, $"containers/{key}/json", ct);
            var row = doc.RootElement;
            if (Text(row, "Id") != key || Text(row, "Name") != name) throw Invalid();
            CheckLabels(Field(row, "Config"));
            checkMounts?.Invoke(row, false);
        }
        var last = await ListAsync();
        if (first.Count != last.Count || first.Any(kv => last.GetValueOrDefault(kv.Key) != kv.Value) ||
            engine != await ReadIdAsync(endpoint, ct)) throw Invalid();
        return ApplicationDeploymentValidation.Reference(engine);

        async Task<Dictionary<string, string>> ListAsync()
        {
            using var doc = await GetAsync(endpoint, "containers/json?all=1", ct);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in Array(doc.RootElement))
            {
                var key = Text(row, "Id");
                var names = Array(Field(row, "Names")).Select(Value).ToArray();
                if (key.Length != 64 || !key.All(char.IsAsciiHexDigitLower) || names is not [var name] ||
                    name.Length < 2 || name[0] != '/' || name[1..] == stem ||
                    managedCompose && name.StartsWith("/" + project, StringComparison.Ordinal) ||
                    name.StartsWith("/" + stem + "-", StringComparison.Ordinal) || !result.TryAdd(key, name)) throw Invalid();
                CheckLabels(row);
                checkMounts?.Invoke(row, true);
            }
            return result;
        }

        void CheckLabels(JsonElement row)
        {
            var labels = Field(row, "Labels");
            if (labels.ValueKind == JsonValueKind.Null) return;
            if (labels.ValueKind != JsonValueKind.Object) throw Invalid();
            if (managedCompose && labels.TryGetProperty(DockerStackValidation.ComposeProjectLabel, out var ownerProject)
                && Value(ownerProject) == project) throw Invalid();
            foreach (var field in labels.EnumerateObject())
                if (field.NameEquals(ApplicationDeploymentValidation.ApplicationIdLabel)
                    && Guid.TryParse(Value(field.Value), out var owner) && owner == id) throw Invalid();
        }
    }
}
