using System.Text.Json;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Databases;

// Registered only by the enabled Docker manager. Never start a stopped Engine for SQL discovery.
internal sealed class DatabaseContainerDiscovery(
    Func<CancellationToken, Task<DockerDaemonObservation?>> daemon,
    Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
    Func<DockerReadGrant, Func<CancellationToken, Task<bool>>, CancellationToken, Task<IReadOnlyList<DockerContainerCandidate>?>> read)
{
    internal static DatabaseContainerDiscovery Local(IServiceProvider services) => new(
        services.GetRequiredService<DockerEngineControlService>().ObserveAsync,
        (scope, ct) => services.GetRequiredService<DockerEndpointReader>().Authorize(scope, false, ct),
        LocalDockerInventoryReader.ContainerCandidatesAsync);

    // Match only the official repository with an optional tag and/or SHA-256 digest.
    // Registry ports, malformed tags and arbitrary digest suffixes are not SQL hints.
    internal static bool MatchesImage(string reference, string repository)
    {
        if (!DockerImageReference.IsValid(reference)) return false;
        var digest = reference.IndexOf('@');
        if (digest >= 0) reference = reference[..digest];
        var separator = reference.IndexOf(':');
        if (separator >= 0)
        {
            var tag = reference[(separator + 1)..];
            if (tag.Length is 0 or > 128 || tag[0] is '.' or '-' || tag.Contains('/') || tag.Contains(':')) return false;
            reference = reference[..separator];
        }
        return reference == repository || reference == "library/" + repository ||
            reference == "docker.io/library/" + repository || reference == "docker.io/" + repository;
    }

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
            if (grant.Scope != scope || grant.Generation != scope.SessionId || !await current(ct))
                throw new UnauthorizedAccessException();
            var containers = await read(grant, current, ct);
            if (containers == null) return null;
            var rows = new List<DatabaseNativeCandidate>();
            var repository = engine == DatabaseEngineKind.MySql ? "mysql" : "postgres";
            foreach (var row in containers)
            {
                ct.ThrowIfCancellationRequested();
                // Only canonical Docker Hub repositories. Image names are hints, never proof of a database.
                if (!MatchesImage(row.Image, repository)) continue;
                var state = row.State switch
                {
                    "running" => DatabaseServiceState.Running,
                    "exited" or "created" or "dead" => DatabaseServiceState.Stopped,
                    _ => DatabaseServiceState.Unknown
                };
                var name = row.Name.Length <= 128 && !row.Name.Any(char.IsControl) ? row.Name : repository;
                rows.Add(new(engine, DatabaseInstanceSource.Container,
                    JsonSerializer.Serialize(new { grant.Endpoint, grant.EngineId, row.Id }), name, null, state,
                    DatabaseCredentialState.Missing, DatabaseMaintenanceEvidence.None, DatabaseBackupState.None,
                    JsonSerializer.Serialize(new { row.Image, row.ImageId, row.State, name })));
            }
            if (!await current(ct) || await daemon(ct) != service || !await current(ct) ||
                await authorize(scope, ct) != grant ||
                !await current(ct)) throw new UnauthorizedAccessException();
            return rows;
        }
        catch (Exception error) when (error is IOException or TimeoutException or DockerReadException or JsonException or NotSupportedException
            || error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
