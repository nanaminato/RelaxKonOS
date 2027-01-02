using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Databases;

internal sealed record DatabaseNativeCandidate(
    DatabaseEngineKind Engine,
    DatabaseInstanceSource Source,
    string NativeIdentity,
    string DisplayName,
    string? Version,
    DatabaseServiceState ServiceState,
    DatabaseCredentialState CredentialState,
    DatabaseMaintenanceEvidence MaintenanceEvidence,
    DatabaseBackupState BackupState,
    string ConfigFingerprint,
    [property: System.Text.Json.Serialization.JsonIgnore] DatabaseLogin? Login = null,
    [property: System.Text.Json.Serialization.JsonIgnore] string? MySqlCaFile = null);

internal sealed record DatabaseDiscoveryResult(
    ObservationSourceStatus Status,
    IReadOnlyList<DatabaseNativeCandidate> Candidates,
    IReadOnlyList<ObservationIssue> Issues);

internal sealed record DatabaseConnectionProbe(
    DatabaseConnectionState State,
    string? ServerIdentity,
    string? ServerVersion);

internal sealed record DatabaseObjectQueryResult(
    ObservationSourceStatus Status,
    IReadOnlyList<(string Kind, string Name, string? Owner)> Items,
    string? ProblemCode);

internal interface IDatabaseObservationSource
{
    Task<DatabaseDiscoveryResult> DiscoverAsync(ObservationScope scope, DatabaseEngineKind engine, CancellationToken ct);
    Task<DatabaseConnectionProbe> VerifyConnectionAsync(DatabaseNativeCandidate target, Guid credentialRef, CancellationToken ct);
    Task<DatabaseObjectQueryResult> QueryObjectsAsync(DatabaseNativeCandidate target, string expectedServerIdentity,
        Guid credentialRef, string? parentRef, CancellationToken ct);
}

internal sealed class DatabaseObserver(IDatabaseObservationSource source, TimeProvider? clock = null)
{
    private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    private static string Hex(byte[] data) => Convert.ToHexString(data);

    private byte[] ScopeKey(ObservationScope scope, DatabaseEngineKind engine, Guid? generation)
    {
        if (scope.Policy != ObservationPolicy.Databases || string.IsNullOrWhiteSpace(scope.HostId) ||
            scope.SubjectId == Guid.Empty || scope.WorkspaceId == Guid.Empty || scope.DeviceId == Guid.Empty ||
            scope.SessionId is not Guid session || session == Guid.Empty)
            throw new UnauthorizedAccessException();
        return HMACSHA256.HashData(secret, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "database/scope/v1", scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId,
            session, scope.AppId, engine, generation
        }));
    }

    private static string InstanceRefFor(byte[] key, DatabaseNativeCandidate c)
    {
        var locator = Hex(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "database/locator/v1", c.Engine, c.Source, c.NativeIdentity
        })));
        var identity = Hex(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "database/native/v1", c.Engine, c.Source, c.NativeIdentity
        })));
        return locator + identity;
    }

    private static Guid? CredentialRefFor(byte[] key, DatabaseNativeCandidate candidate)
    {
        if (candidate.Source == DatabaseInstanceSource.Container || candidate.CredentialState != DatabaseCredentialState.Available ||
            candidate.ServiceState is DatabaseServiceState.Stopped or DatabaseServiceState.Unavailable or DatabaseServiceState.Unsupported)
            return null;
        var mac = HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "database/profile/v1", Revision = RevisionFor(key, candidate)
        }));
        return new Guid(mac.AsSpan(0, 16));
    }

    private static string RevisionFor(byte[] key, DatabaseNativeCandidate c) =>
        Hex(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "database/revision/v1", c.Engine, c.Source, c.NativeIdentity, c.Version,
            c.ServiceState, c.CredentialState, c.MaintenanceEvidence, c.BackupState, c.ConfigFingerprint
        })));

    private static string ConnectionRefFor(byte[] key, string instanceRef, string serverIdentity, Guid credentialRef)
    {
        var serverMac = Hex(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "database/connection/v1", instanceRef, serverIdentity
        })));
        var credMac = Hex(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "database/credential/v1", instanceRef, credentialRef
        })));
        return serverMac + credMac;
    }

    internal async Task<Observation<DatabaseInstanceItem>> ObserveInstancesAsync(
        ObservationScope scope, DatabaseEngineKind engine, bool canMaintain,
        Func<CancellationToken, Task<bool>> permitted, CancellationToken ct, Guid? generation = null,
        Func<CancellationToken, Task<IReadOnlyList<DatabaseNativeCandidate>?>>? containers = null)
    {
        if (!Enum.IsDefined(engine) || !await permitted(ct)) throw new UnauthorizedAccessException();
        var key = ScopeKey(scope, engine, generation);
        try
        {
            var discovery = await source.DiscoverAsync(scope, engine, ct);
            if (!await permitted(ct)) throw new UnauthorizedAccessException();
            var sourceId = engine == DatabaseEngineKind.PostgreSql ? "database.postgresql" : "database.mysql";
            // A healthy container read cannot change the result of native discovery, even
            // when the container list is empty. Do not disclose ungranted sources.
            var sources = new List<ObservationSource> { new(sourceId, discovery.Status, discovery.Issues) };
            if (discovery.Candidates.Any(c => c.Source == DatabaseInstanceSource.Container))
                throw new UnauthorizedAccessException();
            IEnumerable<DatabaseNativeCandidate> candidates = discovery.Candidates;
            if (containers != null)
            {
                var rows = await containers(ct);
                if (!await permitted(ct)) throw new UnauthorizedAccessException();
                var containerId = sourceId + ".containers";
                if (rows == null)
                    sources.Add(new(containerId, ObservationSourceStatus.Failed,
                        [new(containerId, "database.containerSourceUnavailable", true)]));
                else
                {
                    sources.Add(new(containerId, ObservationSourceStatus.Succeeded, []));
                    if (rows.Any(c => c.Source != DatabaseInstanceSource.Container || c.Engine != engine))
                        throw new UnauthorizedAccessException();
                    candidates = candidates.Concat(rows);
                }
            }
            var items = new List<DatabaseInstanceItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in candidates)
            {
                if (c.Engine != engine || string.IsNullOrWhiteSpace(c.NativeIdentity)) continue;
                var instanceRef = InstanceRefFor(key, c);
                if (!seen.Add(instanceRef)) continue;
                var testReason = c.ServiceState is DatabaseServiceState.Stopped or DatabaseServiceState.Unavailable or DatabaseServiceState.Unsupported
                    ? "database.serviceUnavailable"
                    : c.CredentialState == DatabaseCredentialState.KeyUnavailable
                        ? "database.keyUnavailable"
                        : c.CredentialState is DatabaseCredentialState.Missing or DatabaseCredentialState.Revoked
                            ? "database.credentialRequired"
                            : null;
                var test = ActionDecisionEvaluator.Evaluate("database.testConnection", true, true, false, testReason);
                var observe = ActionDecisionEvaluator.Evaluate("database.observeObjects", true, true, false, testReason);
                // Maintenance is strictly limited to native services with verified maintenance evidence.
                // Connection capability never implies filesystem or host maintenance authority.
                var maintainReason = c.Source != DatabaseInstanceSource.NativeService
                    ? "database.externalInstance"
                    : c.MaintenanceEvidence != DatabaseMaintenanceEvidence.Verified
                        ? "database.maintenanceEvidenceRequired"
                        : null;
                var maintenance = ActionDecisionEvaluator.Evaluate("database.maintenance",
                    canMaintain, true, true, maintainReason);
                var item = new DatabaseInstanceItem(
                    instanceRef, c.Engine, c.Source, c.DisplayName, c.Version,
                    c.ServiceState, DatabaseConnectionState.NotTested, c.CredentialState,
                    c.MaintenanceEvidence, c.BackupState, RevisionFor(key, c),
                    test, observe, maintenance, CredentialRefFor(key, c));
                item.OnDeserialized();
                items.Add(item);
            }
            var summary = ObservationSummary.Create(time.GetUtcNow(), sources);
            return new(summary, items);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal async Task<DatabaseConnectionTestResult?> TestConnectionAsync(
        ObservationScope scope, DatabaseEngineKind engine, string instanceRef, Guid credentialRef,
        Func<CancellationToken, Task<bool>> permitted, CancellationToken ct, Guid? generation = null)
    {
        if (!DatabaseInstanceItem.ValidReference(instanceRef) || credentialRef == Guid.Empty || !await permitted(ct))
            throw new UnauthorizedAccessException();
        var key = ScopeKey(scope, engine, generation);
        try
        {
            var discovery = await source.DiscoverAsync(scope, engine, ct);
            if (!await permitted(ct)) throw new UnauthorizedAccessException();
            var target = discovery.Candidates.SingleOrDefault(c => c.Engine == engine && InstanceRefFor(key, c) == instanceRef);
            if (target == null) return null;
            if (CredentialRefFor(key, target) is not Guid expected)
                return new(instanceRef, null, DatabaseConnectionState.AuthRequired, null, false);
            if (expected != credentialRef) return null;
            var probe = await source.VerifyConnectionAsync(target, credentialRef, ct);
            if (!await permitted(ct)) throw new UnauthorizedAccessException();
            if (probe.State != DatabaseConnectionState.Verified || string.IsNullOrWhiteSpace(probe.ServerIdentity))
                return new(instanceRef, null, probe.State == DatabaseConnectionState.Verified
                    ? DatabaseConnectionState.Failed : probe.State, probe.ServerVersion, false);
            var connRef = ConnectionRefFor(key, instanceRef, probe.ServerIdentity, credentialRef);
            var result = new DatabaseConnectionTestResult(instanceRef, connRef, DatabaseConnectionState.Verified,
                probe.ServerVersion, true);
            result.OnDeserialized();
            return result;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal async Task<DatabaseObjectObservation?> ObserveObjectsAsync(
        ObservationScope scope, DatabaseEngineKind engine, string instanceRef, string connectionRef,
        Guid credentialRef, string? parentRef, Func<CancellationToken, Task<bool>> permitted, CancellationToken ct, Guid? generation = null)
    {
        if (!DatabaseInstanceItem.ValidReference(instanceRef) || !DatabaseInstanceItem.ValidReference(connectionRef) ||
            credentialRef == Guid.Empty || !await permitted(ct))
            throw new UnauthorizedAccessException();
        var key = ScopeKey(scope, engine, generation);
        try
        {
            var discovery = await source.DiscoverAsync(scope, engine, ct);
            if (!await permitted(ct)) throw new UnauthorizedAccessException();
            var target = discovery.Candidates.SingleOrDefault(c => c.Engine == engine && InstanceRefFor(key, c) == instanceRef);
            if (target == null || CredentialRefFor(key, target) != credentialRef) return null;
            var probe = await source.VerifyConnectionAsync(target, credentialRef, ct);
            if (!await permitted(ct)) throw new UnauthorizedAccessException();
            // Reject stale connection references if a different instance now listens on the same port.
            if (probe.State != DatabaseConnectionState.Verified || string.IsNullOrWhiteSpace(probe.ServerIdentity) ||
                ConnectionRefFor(key, instanceRef, probe.ServerIdentity, credentialRef) != connectionRef)
                return null;
            var query = await source.QueryObjectsAsync(target, probe.ServerIdentity, credentialRef, parentRef, ct);
            if (!await permitted(ct)) throw new UnauthorizedAccessException();
            if (query.ProblemCode == "database.identityChanged") return null;
            var sourceId = engine == DatabaseEngineKind.PostgreSql ? "database.postgresql.objects" : "database.mysql.objects";
            var issues = query.ProblemCode != null
                ? new[] { new ObservationIssue(sourceId, query.ProblemCode, query.Status != ObservationSourceStatus.Succeeded) }
                : Array.Empty<ObservationIssue>();
            var objects = new List<DatabaseObjectItem>();
            if (query.Status == ObservationSourceStatus.Succeeded)
            {
                foreach (var (kind, name, owner) in query.Items)
                {
                    var objRef = Hex(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        Domain = "database/object/v1", instanceRef, parentRef, kind, name
                    })));
                    var obj = new DatabaseObjectItem(objRef, kind, name, owner);
                    obj.OnDeserialized();
                    objects.Add(obj);
                }
            }
            var summary = ObservationSummary.Create(time.GetUtcNow(), [new(sourceId, query.Status, issues)]);
            return new(instanceRef, connectionRef, new(summary, objects));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}

internal enum BackupClaimState { Pending, Completed, Failed }
internal sealed record BackupClaimRow(Guid ScheduleId, Guid InstanceId, long DueAtUtc, Guid OperationId, string State, string? ManifestDigest, string? ExecutorId, long? DueAtUtcTicks)
{
    internal DateTimeOffset? ExactDue => DueAtUtcTicks is long ticks && ticks > 0 && ticks <= DateTime.MaxValue.Ticks &&
        new DateTimeOffset(ticks, TimeSpan.Zero).ToUnixTimeSeconds() == DueAtUtc
        ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
}

// Durable deduplication ledger for scheduled PostgreSQL backups.
// Guarantees at most one valid backup claim per (ScheduleId, InstanceId, DueAtUtc) across
// dual schedulers, disconnects and restarts. Unresolved Pending claims pause rather than re-run.
internal sealed class PostgreSqlBackupClaimLedger(RelaxKonOsDbContext db)
{
    internal async Task ProvisionAsync(CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS db_backup_claims (
                ScheduleId TEXT NOT NULL,
                InstanceId TEXT NOT NULL,
                DueAtUtc INTEGER NOT NULL,
                OperationId TEXT NOT NULL UNIQUE,
                State TEXT NOT NULL CHECK(State IN ('Pending','Completed','Failed')),
                ManifestDigest TEXT,
                PRIMARY KEY(ScheduleId, InstanceId, DueAtUtc));
            CREATE TABLE IF NOT EXISTS db_backup_executors (
                InstanceId TEXT NOT NULL PRIMARY KEY,
                OperationId TEXT NOT NULL UNIQUE REFERENCES db_backup_claims(OperationId),
                ExecutorId TEXT NOT NULL CHECK(ExecutorId IN ('postgresql.core','postgresql.offline')),
                DueAtUtcTicks INTEGER);
            """, ct);
        // Preserve settled history. A pending receipt without exact queue evidence
        // must remain unresolved, never synthesize ticks from the coarse slot.
        Task<bool> HasTicks() => db.Database.SqlQueryRaw<int>(
            "SELECT 1 AS Value FROM pragma_table_info('db_backup_executors') WHERE name='DueAtUtcTicks'").AnyAsync(ct);
        if (await HasTicks()) return;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await HasTicks())
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE db_backup_executors ADD COLUMN DueAtUtcTicks INTEGER", ct);
        await tx.CommitAsync(ct);
    }

    // SQLite text length and GLOB stop at an embedded NUL. Check the byte length too.
    // Both queue admission and platform purge must use the same terminal evidence.
    internal const string Unsettled = """
        (State IS NULL OR State COLLATE BINARY NOT IN ('Completed','Failed')
         OR (State='Failed' AND ManifestDigest IS NOT NULL)
         OR (State='Completed' AND (typeof(ManifestDigest) <> 'text'
            OR length(CAST(ManifestDigest AS BLOB)) <> 64 OR length(ManifestDigest) <> 64
            OR ManifestDigest GLOB '*[^0-9A-F]*')))
        """;

    internal bool TryClaim(Guid scheduleId, Guid instanceId, DateTimeOffset dueAt,
        Guid operationId)
    {
        if (scheduleId == Guid.Empty || instanceId == Guid.Empty || operationId == Guid.Empty) return false;
        var due = dueAt.ToUnixTimeSeconds();
        // Policy replacement and a later due time must not bypass an unresolved backup.
        // Check and reserve in one SQLite write, including races with a different scheduler.
        const string reserve = """
            INSERT OR IGNORE INTO db_backup_claims (ScheduleId, InstanceId, DueAtUtc, OperationId, State, ManifestDigest)
            SELECT {0}, {1}, {2}, {3}, 'Pending', NULL
            WHERE NOT EXISTS (
                SELECT 1 FROM db_backup_claims WHERE InstanceId={1} COLLATE NOCASE AND (
                    InstanceId COLLATE BINARY <> {1}
                    OR (ScheduleId={0} COLLATE NOCASE AND DueAtUtc >= {2})
                    OR
            """ + Unsettled + "))";
        var changed = db.Database.ExecuteSqlRaw(reserve, scheduleId, instanceId, due, operationId);
        return changed == 1;
    }

    internal Task<bool> IsCompletedAsync(Guid operationId, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM db_backup_claims
            WHERE OperationId={operationId} AND State COLLATE BINARY='Completed'
              AND typeof(ManifestDigest)='text' AND length(CAST(ManifestDigest AS BLOB))=64
              AND length(ManifestDigest)=64 AND ManifestDigest NOT GLOB '*[^0-9A-F]*'
            """).AnyAsync(ct);

    private const string Rows = """
        SELECT c.ScheduleId, c.InstanceId, c.DueAtUtc, c.OperationId, c.State, c.ManifestDigest, e.ExecutorId,
               CASE WHEN typeof(e.DueAtUtcTicks)='integer' THEN e.DueAtUtcTicks END AS DueAtUtcTicks
        FROM db_backup_claims c LEFT JOIN db_backup_executors e
            ON e.InstanceId=c.InstanceId AND e.OperationId=c.OperationId
        """;

    internal Task<List<BackupClaimRow>> PendingAsync(Guid instanceId, CancellationToken ct) =>
        db.Database.SqlQueryRaw<BackupClaimRow>(Rows + " WHERE c.InstanceId={0} AND c.State='Pending'", instanceId)
            .ToListAsync(ct);

    internal Task<BackupClaimRow?> InspectSlotAsync(Guid scheduleId, Guid instanceId, DateTimeOffset dueAt, CancellationToken ct) =>
        db.Database.SqlQueryRaw<BackupClaimRow>(Rows + " WHERE c.ScheduleId={0} AND c.InstanceId={1} AND c.DueAtUtc={2}",
            scheduleId, instanceId, dueAt.ToUnixTimeSeconds()).SingleOrDefaultAsync(ct);

    internal async Task<bool> CompleteAsync(BackupClaimRow claim, BackupClaimState state, string? manifestDigest, CancellationToken ct)
    {
        if (claim.OperationId == Guid.Empty || claim.InstanceId == Guid.Empty || claim.ScheduleId == Guid.Empty ||
            claim.State != "Pending" || claim.ManifestDigest != null || claim.ExactDue == null ||
            claim.ExecutorId is not ("postgresql.core" or "postgresql.offline") ||
            state is not (BackupClaimState.Completed or BackupClaimState.Failed) ||
            state == BackupClaimState.Failed && manifestDigest != null) return false;
        if (state == BackupClaimState.Completed &&
            (manifestDigest is not { Length: 64 } || !manifestDigest.All(char.IsAsciiHexDigitUpper)))
            return false;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE db_backup_claims SET State={state.ToString()}, ManifestDigest={manifestDigest}
            WHERE OperationId={claim.OperationId} AND InstanceId={claim.InstanceId} AND ScheduleId={claim.ScheduleId}
                AND DueAtUtc={claim.DueAtUtc} AND State='Pending' AND ManifestDigest IS NULL
                AND EXISTS (SELECT 1 FROM db_backup_executors WHERE InstanceId={claim.InstanceId}
                    AND OperationId={claim.OperationId} AND ExecutorId={claim.ExecutorId}
                    AND DueAtUtcTicks={claim.DueAtUtcTicks})
            """, ct);
        return changed == 1;
    }
}

internal sealed record BackupRestoreTrialRequest(
    Guid SourceInstanceId, Guid TargetInstanceId, string ExpectedManifestDigest,
    IReadOnlyList<string> RequiredObjects, IReadOnlyList<string> RequiredGrants);

internal sealed record BackupRestoreTrialEvidence(
    bool TargetWasEmpty, string ActualManifestDigest,
    IReadOnlySet<string> RestoredObjects, IReadOnlySet<string> RestoredGrants);

// Enforces P3-06 exit rule: backup restore trials must never run against the source instance,
// must verify manifest integrity before/after restore, and must verify sample objects and grants.
internal static class PostgreSqlBackupRestoreTrial
{
    internal static bool Verify(BackupRestoreTrialRequest request, BackupRestoreTrialEvidence evidence)
    {
        if (request.SourceInstanceId == Guid.Empty || request.TargetInstanceId == Guid.Empty ||
            request.SourceInstanceId == request.TargetInstanceId ||
            !DatabaseInstanceItem.ValidDigest(request.ExpectedManifestDigest) ||
            !evidence.TargetWasEmpty ||
            evidence.ActualManifestDigest != request.ExpectedManifestDigest ||
            request.RequiredObjects.Count == 0)
            return false;
        return request.RequiredObjects.All(evidence.RestoredObjects.Contains) &&
               request.RequiredGrants.All(evidence.RestoredGrants.Contains);
    }
}
