using System.Text.Json;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Databases;

// Registered only by the enabled Docker manager. Never start a stopped Engine for SQL discovery.
internal sealed class DatabaseContainerDiscovery(
    Func<CancellationToken, Task<DockerDaemonObservation?>> daemon,
    Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
    Func<DockerReadGrant, CancellationToken, Task<DockerResourceCatalog?>> read)
{
    internal static DatabaseContainerDiscovery Local(IServiceProvider services) => new(
        services.GetRequiredService<DockerEngineControlService>().ObserveAsync,
        (scope, ct) => services.GetRequiredService<DockerEndpointReader>().Authorize(scope, false, ct),
        (grant, ct) => LocalDockerInventoryReader.CatalogAsync(grant, services.GetService<DockerApiHealth>(), ct));

    internal async Task<IReadOnlyList<DatabaseNativeCandidate>?> ReadAsync(DatabaseEngineKind engine,
        ObservationScope scope, Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        if (scope.Policy != ObservationPolicy.Docker || scope.SessionId == null || !await current(ct))
            throw new UnauthorizedAccessException();
        try
        {
            var service = await daemon(ct);
            if (service is not { Running: true }) return null;
            if (!await current(ct)) throw new UnauthorizedAccessException();
            var grant = await authorize(scope, ct);
            if (grant == null) return null;
            if (grant.Scope != scope || !await current(ct)) throw new UnauthorizedAccessException();
            var catalog = await read(grant, ct);
            if (catalog == null) return null;
            catalog.OnDeserialized();
            var rows = new List<DatabaseNativeCandidate>();
            var repository = engine == DatabaseEngineKind.MySql ? "mysql" : "postgres";
            foreach (var row in catalog.Containers)
            {
                ct.ThrowIfCancellationRequested();
                // Only canonical Docker Hub repositories. Image names are hints, never proof of a database.
                var separator = row.Image.IndexOfAny([':', '@']);
                if (separator >= 0 && (separator == row.Image.Length - 1 || row.Image.AsSpan(separator).Contains('/'))) continue;
                var image = separator < 0 ? row.Image : row.Image[..separator];
                if (image != repository && image != "library/" + repository &&
                    image != "docker.io/library/" + repository && image != "docker.io/" + repository) continue;
                var state = row.State switch
                {
                    "running" => DatabaseServiceState.Running,
                    "exited" or "created" or "dead" => DatabaseServiceState.Stopped,
                    _ => DatabaseServiceState.Unknown
                };
                var name = row.Names.Length <= 128 && !row.Names.Any(char.IsControl) ? row.Names : repository;
                rows.Add(new(engine, DatabaseInstanceSource.Container,
                    JsonSerializer.Serialize(new { grant.Endpoint, grant.EngineId, row.Id }), name, null, state,
                    DatabaseCredentialState.Missing, DatabaseMaintenanceEvidence.None, DatabaseBackupState.None,
                    JsonSerializer.Serialize(new { row.Image, row.State, name })));
            }
            if (!await current(ct) || await daemon(ct) != service || await authorize(scope, ct) != grant ||
                !await current(ct)) throw new UnauthorizedAccessException();
            return rows;
        }
        catch (Exception error) when (error is IOException or TimeoutException or DockerReadException or JsonException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
