using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.AppSDK;

public sealed record DatabaseObservationWorkspace(DatabaseEngineKind Engine, Observation<DatabaseInstanceItem>? Instances);

public interface IServerDatabaseObservation
{
    Task<DatabaseObservationWorkspace> ObserveAsync(DatabaseEngineKind engine, CancellationToken ct);
    bool IsCurrent(DatabaseObservationWorkspace workspace);
    bool CanTestConnection(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance);
    Task<DatabaseConnectionTestResult> TestConnectionAsync(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance,
        Guid credentialRef, CancellationToken ct);
    Task<DatabaseObjectObservation> ObserveObjectsAsync(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance,
        DatabaseConnectionTestResult connection, Guid credentialRef, string? parentRef, CancellationToken ct);
}
