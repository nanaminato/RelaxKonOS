using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>SQLite append-only event ledger plus its transactional alert projection.</summary>
public sealed class EventAlertStore
{
    private readonly string _connectionString;
    private readonly EventAlertsOptions _options;
    private readonly IObservabilitySanitizer _sanitizer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;
    private readonly DateTimeOffset _openedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset _baseline;

    public EventAlertStore(IHostEnvironment environment, EventAlertsOptions options, IObservabilitySanitizer sanitizer)
        : this(environment, options, sanitizer, standby: false) { }

    internal EventAlertStore(IHostEnvironment environment, EventAlertsOptions options, IObservabilitySanitizer sanitizer,
        bool standby, Startup.WatchLease? watch = null)
    {
        _watch = watch;
        _options = options;
        _sanitizer = sanitizer;
        var path = Path.Combine(environment.ContentRootPath, options.DatabasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate };
        // BEGIN IMMEDIATE waits synchronously for a writer. A cancelled two-second ownership
        // lease cannot interrupt that wait. Leave time to unwind and retry on the next sample.
        if (standby) connection.DefaultTimeout = 1;
        _connectionString = connection.ToString();
    }

    private readonly Startup.WatchLease? _watch;
    internal void VerifyWatchLease() => _watch?.Verify();

    internal int MaximumEvidenceLength => _options.MaximumEvidenceLength;
    public event Func<AlertChangedDto, Task>? AlertChanged;
    internal sealed record AppendRequest(string SourceEventKey, EventAlertCatalog.Definition Definition, Guid ResourceId,
        Guid CorrelationId, string ProblemCode, Guid? OperationId, EventAlertSeverity Severity, string? Evidence,
        bool IsRecovery, DateTimeOffset OccurredAt);

    // Configuration alone does not prove a local service has ever run. Persist
    // the first successful heartbeat, then change state only with the alert.
    private static async Task<bool> ChangeAvailabilityAsync(SqliteConnection db, SqliteTransaction transaction, string source,
        AppendRequest request, CancellationToken ct)
    {
        await using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$id", request.ResourceId.ToString("N"));
        command.Parameters.AddWithValue("$time", Time(request.OccurredAt));
        if (request.IsRecovery)
        {
            command.CommandText = """
                INSERT OR IGNORE INTO event_source_checkpoints(source_name,source_instance_id,sequence,updated_at)
                VALUES($source,$id,0,$time);
                """;
            await command.ExecuteNonQueryAsync(ct);
        }
        // Even sequence numbers mean available, odd numbers mean unavailable.
        command.CommandText = """
            UPDATE event_source_checkpoints SET sequence=sequence+1,updated_at=$time
            WHERE source_name=$source AND source_instance_id=$id
              AND sequence % 2 = $expected AND updated_at <= $time;
            """;
        command.Parameters.AddWithValue("$expected", request.IsRecovery ? 1 : 0);
        if (await command.ExecuteNonQueryAsync(ct) == 1) return true;
        // An observer caches an accepted sample. Reject a backdated edge for every
        // source so the same state can be reported again when the clock catches up.
        command.CommandText = """
            SELECT 1 FROM event_source_checkpoints
            WHERE source_name=$source AND source_instance_id=$id AND updated_at > $time;
            """;
        if (await command.ExecuteScalarAsync(ct) != null)
            throw new InvalidDataException("Availability observation predates its checkpoint.");
        return false;
    }

    private Task CommitObservationAsync(SqliteTransaction transaction, CancellationToken ct)
    {
        VerifyWatchLease();
        ct.ThrowIfCancellationRequested();
        return transaction.CommitAsync(ct);
    }

    internal async Task AppendAsync(AppendRequest request, CancellationToken ct, GuardianEventCursor? guardian = null,
        Func<CancellationToken, Task<bool>>? confirmObservation = null)
    {
        AlertChangedDto? changed = null;
        await _gate.WaitAsync(ct);
        try
        {
            VerifyWatchLease();
            await using var connection = await OpenAsync(ct);
            var heartbeat = request.Definition == EventAlertCatalog.GuardianAgentUnavailable ? "guardian-heartbeat"
                : request.Definition == EventAlertCatalog.TunnelDisconnected ? "tunnel"
                : request.Definition == EventAlertCatalog.DockerEngineUnavailable ? "docker-heartbeat"
                : request.Definition == EventAlertCatalog.DockerApiTimeout ? "docker-api"
                : request.Definition == EventAlertCatalog.DockerInventoryTimeout ? "docker-inventory"
                : request.Definition == EventAlertCatalog.DockerPingTimeout ? "docker-ping"
                : request.Definition == EventAlertCatalog.DockerVersionTimeout ? "docker-version"
                : request.Definition == EventAlertCatalog.DockerNetworkInspectTimeout ? "docker-network-inspect"
                : request.Definition == EventAlertCatalog.DockerContainerListTimeout ||
                  request.Definition == EventAlertCatalog.DockerImageListTimeout ||
                  request.Definition == EventAlertCatalog.DockerNetworkListTimeout ||
                  request.Definition == EventAlertCatalog.DockerVolumeListTimeout ||
                  request.Definition == EventAlertCatalog.DockerContainerInspectTimeout ||
                  request.Definition == EventAlertCatalog.DockerContainerStatsTimeout ||
                  request.Definition == EventAlertCatalog.DockerContainerLogsTimeout ||
                  request.Definition == EventAlertCatalog.DockerImageInspectTimeout ||
                  request.Definition == EventAlertCatalog.DockerTargetNetworkInspectTimeout ||
                  request.Definition == EventAlertCatalog.DockerVolumeInspectTimeout ? request.Definition.ResourceType : null;
            // Use the shared checkpoint, not the last local report. Another executor
            // can commit the opposite edge between two identical local samples.
            if (heartbeat != null)
            {
                await using var current = connection.CreateCommand();
                current.CommandText = """
                    SELECT 1 FROM event_source_checkpoints
                    WHERE source_name=$source AND source_instance_id=$id
                      AND sequence % 2 = $state AND updated_at <= $time;
                    """;
                current.Parameters.AddWithValue("$source", heartbeat);
                current.Parameters.AddWithValue("$id", request.ResourceId.ToString("N"));
                current.Parameters.AddWithValue("$state", request.IsRecovery ? 0 : 1);
                current.Parameters.AddWithValue("$time", Time(request.OccurredAt));
                if (await current.ExecuteScalarAsync(ct) != null) return;
            }
            await using var transaction = connection.BeginTransaction();
            if (heartbeat != null && !await ChangeAvailabilityAsync(connection, transaction, heartbeat, request, ct))
            {
                // The first healthy sample can establish a baseline without creating an event.
                if (confirmObservation != null && !await confirmObservation(ct)) return;
                await CommitObservationAsync(transaction, ct);
                return;
            }
            if (guardian != null)
            {
                // Advance atomically with the event and projection. After a restart the
                // Agent can resend a committed row whose acknowledgement was lost.
                await using var checkpoint = connection.CreateCommand();
                checkpoint.Transaction = transaction;
                checkpoint.CommandText = """
                    INSERT INTO event_source_checkpoints(source_name,source_instance_id,sequence,updated_at)
                    VALUES('guardian',$id,$sequence,$at)
                    ON CONFLICT(source_name,source_instance_id) DO UPDATE
                    SET sequence=excluded.sequence,updated_at=excluded.updated_at
                    WHERE event_source_checkpoints.sequence=excluded.sequence-1;
                    """;
                checkpoint.Parameters.AddWithValue("$id", guardian.Source.ToString("N"));
                checkpoint.Parameters.AddWithValue("$sequence", guardian.Sequence);
                checkpoint.Parameters.AddWithValue("$at", Time(DateTimeOffset.UtcNow));
                if (await checkpoint.ExecuteNonQueryAsync(ct) == 0)
                {
                    checkpoint.CommandText = "SELECT sequence FROM event_source_checkpoints WHERE source_name='guardian' AND source_instance_id=$id;";
                    if (await checkpoint.ExecuteScalarAsync(ct) is not long saved || saved < guardian.Sequence)
                        throw new InvalidDataException("Missing Guardian event sequence.");
                    return;
                }
            }
            if (await ExistsAsync(connection, transaction, "SELECT 1 FROM operational_events WHERE source_event_key=$key", "$key", request.SourceEventKey, ct))
            { await CommitObservationAsync(transaction, ct); return; }

            changed = await ProjectAsync(connection, transaction, request, ct);
            // Waiting for the writer and staging the projection may outlive the observation.
            // Returning here disposes the uncommitted transaction and skips notification.
            if (confirmObservation != null && !await confirmObservation(ct)) return;
            await CommitObservationAsync(transaction, ct);
        }
        finally { _gate.Release(); }
        if (changed is not null && AlertChanged is { } notify) await notify(changed);
    }

    internal async Task RecordDockerAsync(Guid id, DockerServiceSample sample, TimeSpan minimumGap, CancellationToken ct)
    {
        const string source = "docker-heartbeat";
        var definition = EventAlertCatalog.DockerEngineUnavailable;
        AppendRequest Event(bool running) => new($"docker-heartbeat:{Guid.NewGuid():N}", definition, id,
            Guid.NewGuid(), running ? "docker.engine_recovered" : definition.Type, null, definition.DefaultSeverity,
            null, running, DateTimeOffset.UtcNow);

        AlertChangedDto? changed = null;
        await _gate.WaitAsync(ct);
        try
        {
            VerifyWatchLease();
            await using var connection = await OpenAsync(ct);
            await using var transaction = connection.BeginTransaction();
            await AdvanceDockerServiceAsync(connection, transaction, id, sample, ct);
            AppendRequest? missed = null;
            var running = sample.State == DockerServiceState.Running;
            if (running && await AdvanceDockerActivationAsync(connection, transaction, id, sample, minimumGap, ct))
            {
                // The activation and both edges commit together. A previously recorded
                // stop leaves the checkpoint odd, so only recovery will be appended.
                var outage = Event(false);
                if (await ChangeAvailabilityAsync(connection, transaction, source, outage, ct))
                {
                    await ProjectAsync(connection, transaction, outage, ct);
                    missed = outage;
                }
            }
            var current = Event(running);
            var transitioned = await ChangeAvailabilityAsync(connection, transaction, source, current, ct);
            if (missed != null && (!transitioned || current.OccurredAt <= missed.OccurredAt))
                throw new InvalidDataException("Inconsistent Docker observation time.");
            if (transitioned)
                changed = await ProjectAsync(connection, transaction, current, ct);
            await CommitObservationAsync(transaction, ct);
        }
        finally { _gate.Release(); }
        // Clients see only the committed final state, never a transient open notification.
        if (changed is not null && AlertChanged is { } notify) await notify(changed);
    }

    // The last healthy activation alone cannot order a stop against a delayed
    // recovery. Compare systemd transitions only within one boot/unit scope.
    // Freeze and resume legitimately share all four timestamps.
    private static async Task AdvanceDockerServiceAsync(SqliteConnection db, SqliteTransaction tx, Guid id,
        DockerServiceSample sample, CancellationToken ct)
    {
        var inactive = sample.State == DockerServiceState.Inactive;
        var stamp = Math.Max(Math.Max(sample.ActiveEnter, sample.ActiveExit),
            Math.Max(sample.InactiveEnter, sample.InactiveExit));
        if (!inactive && stamp != sample.ActiveEnter)
            throw new InvalidDataException("Inconsistent Docker service activation.");

        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            INSERT INTO docker_service_watermarks(instance_id,scope,stamp,inactive)
            VALUES($id,$scope,$stamp,$inactive)
            ON CONFLICT(instance_id) DO UPDATE SET scope=excluded.scope,stamp=excluded.stamp,inactive=excluded.inactive
            WHERE scope<>excluded.scope OR stamp<excluded.stamp
                OR (stamp=excluded.stamp AND inactive=excluded.inactive);
            """;
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        command.Parameters.AddWithValue("$scope", sample.Scope);
        command.Parameters.AddWithValue("$stamp", stamp);
        command.Parameters.AddWithValue("$inactive", inactive);
        if (await command.ExecuteNonQueryAsync(ct) != 1)
            throw new InvalidDataException("Stale Docker service observation.");
    }

    private static async Task<bool> AdvanceDockerActivationAsync(SqliteConnection db, SqliteTransaction tx, Guid id,
        DockerServiceSample sample, TimeSpan minimumGap, CancellationToken ct)
    {
        var key = id.ToString("N");
        await using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT scope,active_enter FROM docker_activations WHERE instance_id=$id;";
        command.Parameters.AddWithValue("$id", key);
        var gap = false;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct) && reader.GetString(0) == sample.Scope)
            {
                var previous = reader.GetInt64(1);
                if (previous > sample.ActiveEnter) throw new InvalidDataException("Stale Docker activation.");
                if (previous == sample.ActiveEnter) return false;
                gap = previous > 0 && previous < sample.ActiveExit &&
                    sample.ActiveExit <= sample.InactiveEnter && sample.InactiveExit <= sample.ActiveEnter &&
                    sample.InactiveExit - sample.InactiveEnter >= minimumGap.Ticks / TimeSpan.TicksPerMicrosecond;
            }
        }
        await ExecuteAsync(db, tx, """
            INSERT INTO docker_activations(instance_id,scope,active_enter) VALUES($id,$scope,$active)
            ON CONFLICT(instance_id) DO UPDATE SET scope=excluded.scope, active_enter=excluded.active_enter;
            """, ct, ("$id", key), ("$scope", sample.Scope), ("$active", sample.ActiveEnter));
        return gap;
    }

    private async Task<AlertChangedDto?> ProjectAsync(SqliteConnection connection, SqliteTransaction transaction,
        AppendRequest request, CancellationToken ct)
    {
        AlertChangedDto? changed = null;
        var eventId = Guid.NewGuid();
        var dedupeKey = request.Definition.Type + ":" + request.Definition.ResourceType + ":" + request.ResourceId.ToString("D");
        var resourceReference = _sanitizer.ToReference(request.ResourceId.ToString("D"));
        await ExecuteAsync(connection, transaction, """
            INSERT INTO operational_events(event_id,source_event_key,occurred_at,type,severity,source,problem_code,correlation_id,operation_id,resource_type,resource_reference,dedupe_key,evidence,target_kind,target_resource_id,is_recovery)
            VALUES($eventId,$sourceKey,$occurredAt,$type,$severity,$source,$problem,$correlation,$operation,$resourceType,$resourceReference,$dedupe,$evidence,$targetKind,$targetResource,$recovery);
            """, ct, ("$eventId", eventId), ("$sourceKey", request.SourceEventKey), ("$occurredAt", Time(request.OccurredAt)),
            ("$type", request.Definition.Type), ("$severity", (int)request.Severity), ("$source", (int)request.Definition.Source),
            ("$problem", request.ProblemCode), ("$correlation", request.CorrelationId), ("$operation", request.OperationId),
            ("$resourceType", request.Definition.ResourceType), ("$resourceReference", resourceReference), ("$dedupe", dedupeKey),
            ("$evidence", request.Evidence), ("$targetKind", (int)request.Definition.TargetKind), ("$targetResource", request.ResourceId), ("$recovery", request.IsRecovery ? 1 : 0));

        var alert = await ReadAlertByKeyAsync(connection, transaction, dedupeKey, ct);
        // Preserve delayed evidence on the timeline, but never reopen or resolve a
        // newer incident (or notify for events from before this store existed).
        if (!EventAlertBoundary.CanProject(request.OccurredAt, _baseline, alert?.LastOccurredAt))
        {
            return null;
        }
        // A success can arrive before replay finds the earlier failure. It leaves no
        // alert row when there was nothing to resolve, so check the timeline as well.
        if (!request.IsRecovery && (request.Definition == EventAlertCatalog.DeploymentOperationFailed ||
            request.Definition == EventAlertCatalog.DockerOperationFailed))
        {
            await using var later = connection.CreateCommand();
            later.Transaction = transaction;
            later.CommandText = """
                SELECT 1 FROM operational_events
                WHERE dedupe_key=$key AND occurred_at>$at AND is_recovery=1 LIMIT 1;
                """;
            Bind(later, ("$key", dedupeKey), ("$at", Time(request.OccurredAt)));
            if (await later.ExecuteScalarAsync(ct) != null) return null;
        }
        if (request.IsRecovery)
        {
            if (alert is not null && alert.Status is OperationalAlertStatus.Open or OperationalAlertStatus.Acknowledged or OperationalAlertStatus.Suppressed)
            {
                changed = await UpdateAlertAsync(connection, transaction, alert with { Status = OperationalAlertStatus.Resolved, LastEventId = eventId,
                    LastOccurredAt = request.OccurredAt, ProblemCode = request.ProblemCode, ResolutionReason = "source-recovered",
                    Version = alert.Version + 1 }, ct);
                // A verified recovery supersedes any temporary suppression. Leaving its row
                // behind is misleading and can make later state transitions depend on stale data.
                await ExecuteAsync(connection, transaction, "DELETE FROM alert_suppressions WHERE alert_id=$alert;", ct, ("$alert", alert.AlertId));
            }
        }
        else if (alert is null)
        {
            var fresh = new AlertRow(Guid.NewGuid(), dedupeKey, request.Definition.Type, request.Severity, OperationalAlertStatus.Open,
                request.OccurredAt, request.OccurredAt, 1, eventId, request.ProblemCode, null, null, null,
                request.Definition.TargetKind, request.ResourceId, 1);
            await InsertAlertAsync(connection, transaction, fresh, ct);
            changed = ToChanged(fresh);
        }
        else
        {
            var status = alert.Status == OperationalAlertStatus.Resolved ? OperationalAlertStatus.Open : alert.Status;
            // The current certificate can have a later expiry than the one that triggered the previous alarm.
            var severity = request.Definition == EventAlertCatalog.CertificateExpiringSoon
                ? request.Severity : Max(alert.Severity, request.Severity);
            var updated = alert with { Severity = severity, Status = status, LastOccurredAt = request.OccurredAt,
                OccurrenceCount = checked(alert.OccurrenceCount + 1), LastEventId = eventId, ProblemCode = request.ProblemCode,
                ResolutionReason = null, Version = alert.Version + 1 };
            changed = await UpdateAlertAsync(connection, transaction, updated, ct);
        }
        return changed;
    }

    public async Task<EventAlertPageDto<OperationalEventDto>> ListEventsAsync(int pageSize, string? cursor, string? type,
        EventAlertSeverity? severity, OperationalEventSource? source, CancellationToken ct)
    {
        pageSize = Math.Clamp(pageSize, 1, _options.MaximumPageSize);
        var marker = DecodeCursor(cursor);
        await using var connection = await OpenAsync(ct);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var summary = await ReadSummaryAsync(connection, transaction, ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM operational_events WHERE ($type IS NULL OR type=$type) AND ($severity IS NULL OR severity=$severity) AND ($source IS NULL OR source=$source) AND ($at IS NULL OR occurred_at < $at OR (occurred_at=$at AND event_id < $id)) ORDER BY occurred_at DESC,event_id DESC LIMIT $limit;";
        Bind(command, ("$type", type), ("$severity", severity is null ? null : (int)severity.Value), ("$source", source is null ? null : (int)source.Value),
            ("$at", marker?.At), ("$id", marker is null ? null : Guid.Parse(marker.Value.Id)), ("$limit", pageSize + 1));
        var items = new List<OperationalEventDto>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) items.Add(ReadEvent(reader));
        await transaction.CommitAsync(ct);
        return Page(summary, items, pageSize, item => (item.OccurredAt.UtcDateTime.ToString("O"), item.EventId.ToString("D")));
    }

    internal sealed record ExpiryState(EventAlertSeverity Severity, DateTimeOffset Since, bool Open);
    internal async Task<Dictionary<Guid, ExpiryState>> ExpiryStatesAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM operational_alerts WHERE type=$type;";
        Bind(command, ("$type", EventAlertCatalog.CertificateExpiringSoon.Type));
        await using var reader = await command.ExecuteReaderAsync(ct);
        var states = new Dictionary<Guid, ExpiryState>();
        while (await reader.ReadAsync(ct))
        {
            var row = ReadAlert(reader);
            states.Add(row.TargetResourceId, new(row.Severity, row.LastOccurredAt, row.Status != OperationalAlertStatus.Resolved));
        }
        return states;
    }

    public async Task<EventAlertPageDto<OperationalAlertDto>> ListAlertsAsync(int pageSize, string? cursor, OperationalAlertStatus? status, EventAlertSeverity? severity, CancellationToken ct)
    {
        pageSize = Math.Clamp(pageSize, 1, _options.MaximumPageSize);
        var marker = DecodeCursor(cursor);
        await using var connection = await OpenAsync(ct);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var summary = await ReadSummaryAsync(connection, transaction, ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Cursor ordering must exactly match the order clause. Status/severity preference is
        // a presentation concern for the client; putting it before the cursor tuple would
        // make a state transition skip or duplicate rows between pages.
        command.CommandText = "SELECT * FROM operational_alerts WHERE ($status IS NULL OR status=$status) AND ($severity IS NULL OR severity=$severity) AND ($at IS NULL OR last_occurred_at < $at OR (last_occurred_at=$at AND alert_id < $id)) ORDER BY last_occurred_at DESC,alert_id DESC LIMIT $limit;";
        Bind(command, ("$status", status is null ? null : (int)status.Value), ("$severity", severity is null ? null : (int)severity.Value),
            ("$at", marker?.At), ("$id", marker is null ? null : Guid.Parse(marker.Value.Id)), ("$limit", pageSize + 1));
        var items = new List<OperationalAlertDto>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) items.Add(ToDto(ReadAlert(reader)));
        await transaction.CommitAsync(ct);
        return Page(summary, items, pageSize, item => (item.LastOccurredAt.UtcDateTime.ToString("O"), item.AlertId.ToString("D")));
    }

    internal async Task<OperationalAlertDto?> GetAlertAsync(Guid alertId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        return await ReadAlertAsync(connection, null, alertId, ct) is { } row ? ToDto(row) : null;
    }

    public async Task<OperationalAlertDetailDto?> GetDetailAsync(Guid alertId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = connection.BeginTransaction(deferred: true);
        var alert = await ReadAlertAsync(connection, transaction, alertId, ct);
        if (alert is null) return null;
        var events = await ReadEventsForAlertAsync(connection, transaction, alert.DedupeKey, ct);
        var actions = await ReadActionsAsync(connection, transaction, alertId, ct);
        await transaction.CommitAsync(ct);
        return new OperationalAlertDetailDto(ToDto(alert), events, actions);
    }

    private static async Task<EventAlertSummaryDto> ReadSummaryAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT SUM(status=0),SUM(status=1),SUM(status=0 AND severity=2),MAX(CASE WHEN status=0 THEN severity ELSE NULL END),MAX(last_occurred_at) FROM operational_alerts;";
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new EventAlertSummaryDto(ToInt(reader, 0), ToInt(reader, 1), ToInt(reader, 2), reader.IsDBNull(3) ? null : (EventAlertSeverity?)reader.GetInt32(3),
            reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4), null, System.Globalization.DateTimeStyles.RoundtripKind));
    }

    internal sealed record WriteScope(string Actor, long ExpectedVersion, Func<Task<bool>> IsCurrent);

    internal async Task<OperationalAlertDto?> AcknowledgeAsync(Guid alertId, WriteScope scope, string? note, CancellationToken ct) =>
        await MutateAsync(alertId, scope, "acknowledged", note, row => row.Status == OperationalAlertStatus.Open
            ? row with { Status = OperationalAlertStatus.Acknowledged, AcknowledgedAt = DateTimeOffset.UtcNow, AcknowledgedByReference = _sanitizer.ToReference(scope.Actor) } : null, ct);

    internal async Task<OperationalAlertDto?> ResolveAsync(Guid alertId, WriteScope scope, string reason, CancellationToken ct) =>
        await MutateAsync(alertId, scope, "resolved", reason, row => row.Status is OperationalAlertStatus.Open or OperationalAlertStatus.Acknowledged
            ? row with { Status = OperationalAlertStatus.Resolved, ResolutionReason = reason } : null, ct);

    internal async Task<OperationalAlertDto?> SuppressAsync(Guid alertId, WriteScope scope, string reason, DateTimeOffset expiresAt, CancellationToken ct) =>
        await MutateAsync(alertId, scope, "suppressed", reason, row => row.Status is OperationalAlertStatus.Open or OperationalAlertStatus.Acknowledged
            ? row with { Status = OperationalAlertStatus.Suppressed, ResolutionReason = reason } : null, ct, expiresAt);

    internal async Task<OperationalAlertDto?> RemoveSuppressionAsync(Guid alertId, WriteScope scope, CancellationToken ct) =>
        await MutateAsync(alertId, scope, "suppression-removed", null, row => row.Status == OperationalAlertStatus.Suppressed
            ? row with { Status = OperationalAlertStatus.Open, ResolutionReason = null } : null, ct);

    internal const int ExpiryBatchSize = 128;

    internal async Task<int> ExpireSuppressionsAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var due = new List<Guid>();
        var changes = new List<AlertChangedDto>();
        await _gate.WaitAsync(ct);
        try
        {
            await using var connection = await OpenAsync(ct);
            await using var transaction = connection.BeginTransaction();
            // A single cutoff and a single SQLite writer cover both consuming the suppression
            // and reopening its still-active projection, even across overlapping Core instances.
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM alert_suppressions WHERE alert_id IN (
                        SELECT alert_id FROM alert_suppressions WHERE expires_at <= $cutoff
                        ORDER BY expires_at, alert_id LIMIT $limit
                    ) RETURNING alert_id;
                    """;
                Bind(command, [("$cutoff", Time(cutoff)), ("$limit", ExpiryBatchSize)]);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) due.Add(reader.GetGuid(0));
            }
            foreach (var id in due)
            {
                ct.ThrowIfCancellationRequested();
                if (await ReadAlertAsync(connection, transaction, id, ct) is not { Status: OperationalAlertStatus.Suppressed } row)
                    continue;
                changes.Add(await UpdateAlertAsync(connection, transaction, row with
                {
                    Status = OperationalAlertStatus.Open,
                    ResolutionReason = null,
                    Version = checked(row.Version + 1)
                }, ct));
            }
            await transaction.CommitAsync(ct);
        }
        finally { _gate.Release(); }

        // A viewer may immediately read the committed version or take an action.
        if (AlertChanged is { } notify)
        {
            var listeners = notify.GetInvocationList().Cast<Func<AlertChangedDto, Task>>().ToArray();
            await Task.WhenAll(listeners.Select(async listener =>
            {
                foreach (var change in changes) await listener(change);
            }));
        }
        return due.Count;
    }

    public async Task RunRetentionAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var connection = await OpenAsync(ct);
            await using var transaction = connection.BeginTransaction();
            await ExecuteAsync(connection, transaction, "DELETE FROM operational_events WHERE occurred_at < $cutoff;", ct, ("$cutoff", Time(DateTimeOffset.UtcNow.AddDays(-_options.EventRetentionDays))));
            await ExecuteAsync(connection, transaction, "DELETE FROM alert_actions WHERE alert_id IN (SELECT alert_id FROM operational_alerts WHERE status=2 AND last_occurred_at < $cutoff);", ct, ("$cutoff", Time(DateTimeOffset.UtcNow.AddDays(-_options.ResolvedAlertRetentionDays))));
            await ExecuteAsync(connection, transaction, "DELETE FROM operational_alerts WHERE status=2 AND last_occurred_at < $cutoff;", ct, ("$cutoff", Time(DateTimeOffset.UtcNow.AddDays(-_options.ResolvedAlertRetentionDays))));
            await transaction.CommitAsync(ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<OperationalAlertDto?> MutateAsync(Guid alertId, WriteScope scope, string action, string? note, Func<AlertRow, AlertRow?> mutate, CancellationToken ct, DateTimeOffset? suppressionExpiry = null)
    {
        AlertChangedDto? changed = null; OperationalAlertDto? result = null;
        await _gate.WaitAsync(ct);
        try
        {
            await using var connection = await OpenAsync(ct); await using var transaction = connection.BeginTransaction();
            if (!await scope.IsCurrent()) throw new UnauthorizedAccessException();
            var row = await ReadAlertAsync(connection, transaction, alertId, ct);
            if (row is null) { await transaction.CommitAsync(ct); return null; }
            if (row.Version != scope.ExpectedVersion) throw new InvalidOperationException(EventAlertProblemCodes.VersionConflict);
            var next = mutate(row);
            if (next is null) throw new InvalidOperationException(EventAlertProblemCodes.InvalidTransition);
            next = next with { Version = row.Version + 1 };
            changed = await UpdateAlertAsync(connection, transaction, next, ct);
            await ExecuteAsync(connection, transaction, "INSERT INTO alert_actions(action_id,alert_id,kind,actor_reference,note,created_at) VALUES($id,$alert,$kind,$actor,$note,$at);", ct,
                ("$id", Guid.NewGuid()), ("$alert", alertId), ("$kind", action), ("$actor", _sanitizer.ToReference(scope.Actor)), ("$note", note), ("$at", Time(DateTimeOffset.UtcNow)));
            if (suppressionExpiry is not null)
                await ExecuteAsync(connection, transaction, "INSERT INTO alert_suppressions(alert_id,reason,actor_reference,expires_at,created_at) VALUES($alert,$reason,$actor,$expiry,$at) ON CONFLICT(alert_id) DO UPDATE SET reason=excluded.reason,actor_reference=excluded.actor_reference,expires_at=excluded.expires_at,created_at=excluded.created_at;", ct,
                    ("$alert", alertId), ("$reason", note), ("$actor", _sanitizer.ToReference(scope.Actor)), ("$expiry", Time(suppressionExpiry.Value)), ("$at", Time(DateTimeOffset.UtcNow)));
            else if (action == "suppression-removed") await ExecuteAsync(connection, transaction, "DELETE FROM alert_suppressions WHERE alert_id=$alert;", ct, ("$alert", alertId));
            // A handoff during the writes must roll back the projection, action and suppression together.
            if (!await scope.IsCurrent()) throw new UnauthorizedAccessException();
            await transaction.CommitAsync(ct); result = ToDto(next);
        }
        finally { _gate.Release(); }
        if (changed is not null && AlertChanged is { } notify) await notify(changed);
        return result;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct);
            if (!_schemaReady)
            {
                await _schemaGate.WaitAsync(ct);
                try
                {
                    if (!_schemaReady)
                    {
                        await using var pragma = connection.CreateCommand();
                        pragma.CommandText = "PRAGMA journal_mode=WAL;";
                        await pragma.ExecuteScalarAsync(ct);
                        await EnsureSchemaAsync(connection, ct);
                        _baseline = await LoadBaselineAsync(connection, ct);
                        _schemaReady = true;
                    }
                }
                finally { _schemaGate.Release(); }
            }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
    private async Task<DateTimeOffset> LoadBaselineAsync(SqliteConnection connection, CancellationToken ct)
    {
        // Persist once, even when no events have arrived. A process restart must
        // allow replay of signals produced by an independent worker during downtime.
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO event_source_checkpoints(source_name,source_instance_id,sequence,updated_at)
            VALUES ('alert-projection','baseline',0,COALESCE((SELECT MIN(occurred_at) FROM operational_events),$start))
            ON CONFLICT(source_name, source_instance_id) DO NOTHING;
            SELECT updated_at FROM event_source_checkpoints WHERE source_name='alert-projection' AND source_instance_id='baseline';
            """;
        command.Parameters.AddWithValue("$start", Time(_openedAt));
        var value = await command.ExecuteScalarAsync(ct);
        if (value is not string text || !DateTimeOffset.TryParseExact(text, "O", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var start) || start.Offset != TimeSpan.Zero)
            throw new InvalidDataException("Invalid event projection baseline.");
        return start;
    }

    private static async Task EnsureSchemaAsync(SqliteConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand(); command.CommandText = """
            CREATE TABLE IF NOT EXISTS operational_events(event_id TEXT PRIMARY KEY,source_event_key TEXT NOT NULL UNIQUE,occurred_at TEXT NOT NULL,type TEXT NOT NULL,severity INTEGER NOT NULL,source INTEGER NOT NULL,problem_code TEXT NOT NULL,correlation_id TEXT NOT NULL,operation_id TEXT NULL,resource_type TEXT NOT NULL,resource_reference TEXT NOT NULL,dedupe_key TEXT NOT NULL,evidence TEXT NULL,target_kind INTEGER NOT NULL,target_resource_id TEXT NOT NULL,is_recovery INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_operational_events_cursor ON operational_events(occurred_at DESC,event_id DESC);
            CREATE INDEX IF NOT EXISTS ix_operational_events_dedupe ON operational_events(dedupe_key,occurred_at DESC);
            CREATE TABLE IF NOT EXISTS operational_alerts(alert_id TEXT PRIMARY KEY,dedupe_key TEXT NOT NULL UNIQUE,type TEXT NOT NULL,severity INTEGER NOT NULL,status INTEGER NOT NULL,first_occurred_at TEXT NOT NULL,last_occurred_at TEXT NOT NULL,occurrence_count INTEGER NOT NULL,last_event_id TEXT NOT NULL,problem_code TEXT NOT NULL,acknowledged_at TEXT NULL,acknowledged_by_reference TEXT NULL,resolution_reason TEXT NULL,target_kind INTEGER NOT NULL,target_resource_id TEXT NOT NULL,version INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_operational_alerts_cursor ON operational_alerts(last_occurred_at DESC,alert_id DESC);
            CREATE TABLE IF NOT EXISTS alert_actions(action_id TEXT PRIMARY KEY,alert_id TEXT NOT NULL,kind TEXT NOT NULL,actor_reference TEXT NULL,note TEXT NULL,created_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS alert_suppressions(alert_id TEXT PRIMARY KEY,reason TEXT NOT NULL,actor_reference TEXT NOT NULL,expires_at TEXT NOT NULL,created_at TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_alert_suppression_expiry ON alert_suppressions(expires_at,alert_id);
            CREATE TABLE IF NOT EXISTS docker_service_watermarks(instance_id TEXT PRIMARY KEY,scope TEXT NOT NULL,stamp INTEGER NOT NULL,inactive INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS docker_activations(instance_id TEXT PRIMARY KEY,scope TEXT NOT NULL,active_enter INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS event_source_checkpoints(source_name TEXT NOT NULL,source_instance_id TEXT NOT NULL,sequence INTEGER NOT NULL,updated_at TEXT NOT NULL,PRIMARY KEY(source_name,source_instance_id));
            """; await command.ExecuteNonQueryAsync(ct);
    }
    private static async Task<bool> ExistsAsync(SqliteConnection c, SqliteTransaction t, string sql, string name, object value, CancellationToken ct) { await using var cmd = c.CreateCommand(); cmd.Transaction=t; cmd.CommandText=sql; cmd.Parameters.AddWithValue(name,value); return await cmd.ExecuteScalarAsync(ct) is not null; }
    private static async Task ExecuteAsync(SqliteConnection c, SqliteTransaction? t, string sql, CancellationToken ct, params (string, object?)[] values) { await using var cmd=c.CreateCommand(); cmd.Transaction=t; cmd.CommandText=sql; Bind(cmd,values); await cmd.ExecuteNonQueryAsync(ct); }
    private static void Bind(SqliteCommand cmd, params (string, object?)[] values) { foreach(var (name,value) in values) cmd.Parameters.AddWithValue(name,value ?? DBNull.Value); }
    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("O");
    private static EventAlertSeverity Max(EventAlertSeverity a, EventAlertSeverity b) => (EventAlertSeverity)Math.Max((int)a,(int)b);
    private static int ToInt(SqliteDataReader r,int ordinal) => r.IsDBNull(ordinal)?0:Convert.ToInt32(r.GetValue(ordinal));
    private static AlertChangedDto ToChanged(AlertRow row) => new(row.AlertId,row.Version,row.Status,row.Severity,row.OccurrenceCount);
    private static OperationalAlertDto ToDto(AlertRow r) => new(r.Version,r.AlertId,r.Type,r.Severity,r.Status,r.FirstOccurredAt,r.LastOccurredAt,r.OccurrenceCount,r.LastEventId,r.ProblemCode,r.AcknowledgedAt,r.AcknowledgedByReference,r.ResolutionReason,new RemediationTargetDto(r.TargetKind,r.TargetResourceId));
    private static OperationalEventDto ReadEvent(SqliteDataReader r) => new(Guid.Parse(r.GetString(0)),DateTimeOffset.Parse(r.GetString(2),null,System.Globalization.DateTimeStyles.RoundtripKind),r.GetString(3),(EventAlertSeverity)r.GetInt32(4),(OperationalEventSource)r.GetInt32(5),r.GetInt32(15) != 0 ? OperationalEventOutcome.Recovered : OperationalEventOutcome.Failed,r.GetString(6),Guid.Parse(r.GetString(7)),r.IsDBNull(8)?null:Guid.Parse(r.GetString(8)),r.GetString(9),r.GetString(10),r.IsDBNull(12)?null:r.GetString(12),new RemediationTargetDto((RemediationTargetKind)r.GetInt32(13),Guid.Parse(r.GetString(14)),r.IsDBNull(8)?null:Guid.Parse(r.GetString(8))));
    private static AlertRow ReadAlert(SqliteDataReader r) => new(Guid.Parse(r.GetString(0)),r.GetString(1),r.GetString(2),(EventAlertSeverity)r.GetInt32(3),(OperationalAlertStatus)r.GetInt32(4),DateTimeOffset.Parse(r.GetString(5),null,System.Globalization.DateTimeStyles.RoundtripKind),DateTimeOffset.Parse(r.GetString(6),null,System.Globalization.DateTimeStyles.RoundtripKind),r.GetInt32(7),Guid.Parse(r.GetString(8)),r.GetString(9),r.IsDBNull(10)?null:DateTimeOffset.Parse(r.GetString(10),null,System.Globalization.DateTimeStyles.RoundtripKind),r.IsDBNull(11)?null:r.GetString(11),r.IsDBNull(12)?null:r.GetString(12),(RemediationTargetKind)r.GetInt32(13),Guid.Parse(r.GetString(14)),r.GetInt64(15));
    private static async Task<AlertRow?> ReadAlertByKeyAsync(SqliteConnection c,SqliteTransaction t,string key,CancellationToken ct) { await using var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText="SELECT * FROM operational_alerts WHERE dedupe_key=$key;";cmd.Parameters.AddWithValue("$key",key);await using var r=await cmd.ExecuteReaderAsync(ct);return await r.ReadAsync(ct)?ReadAlert(r):null; }
    private static async Task<AlertRow?> ReadAlertAsync(SqliteConnection c,SqliteTransaction? t,Guid id,CancellationToken ct) { await using var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText="SELECT * FROM operational_alerts WHERE alert_id=$id;";cmd.Parameters.AddWithValue("$id",id);await using var r=await cmd.ExecuteReaderAsync(ct);return await r.ReadAsync(ct)?ReadAlert(r):null; }
    private static async Task InsertAlertAsync(SqliteConnection c,SqliteTransaction t,AlertRow r,CancellationToken ct) => await ExecuteAsync(c,t,"INSERT INTO operational_alerts(alert_id,dedupe_key,type,severity,status,first_occurred_at,last_occurred_at,occurrence_count,last_event_id,problem_code,acknowledged_at,acknowledged_by_reference,resolution_reason,target_kind,target_resource_id,version) VALUES($id,$key,$type,$severity,$status,$first,$last,$count,$event,$problem,$ackAt,$ackBy,$reason,$targetKind,$targetId,$version);",ct,("$id",r.AlertId),("$key",r.DedupeKey),("$type",r.Type),("$severity",(int)r.Severity),("$status",(int)r.Status),("$first",Time(r.FirstOccurredAt)),("$last",Time(r.LastOccurredAt)),("$count",r.OccurrenceCount),("$event",r.LastEventId),("$problem",r.ProblemCode),("$ackAt",r.AcknowledgedAt is null?null:Time(r.AcknowledgedAt.Value)),("$ackBy",r.AcknowledgedByReference),("$reason",r.ResolutionReason),("$targetKind",(int)r.TargetKind),("$targetId",r.TargetResourceId),("$version",r.Version));
    private static async Task<AlertChangedDto> UpdateAlertAsync(SqliteConnection c,SqliteTransaction t,AlertRow r,CancellationToken ct) { await ExecuteAsync(c,t,"UPDATE operational_alerts SET severity=$severity,status=$status,last_occurred_at=$last,occurrence_count=$count,last_event_id=$event,problem_code=$problem,acknowledged_at=$ackAt,acknowledged_by_reference=$ackBy,resolution_reason=$reason,version=$version WHERE alert_id=$id;",ct,("$id",r.AlertId),("$severity",(int)r.Severity),("$status",(int)r.Status),("$last",Time(r.LastOccurredAt)),("$count",r.OccurrenceCount),("$event",r.LastEventId),("$problem",r.ProblemCode),("$ackAt",r.AcknowledgedAt is null?null:Time(r.AcknowledgedAt.Value)),("$ackBy",r.AcknowledgedByReference),("$reason",r.ResolutionReason),("$version",r.Version)); return ToChanged(r); }
    private static async Task<IReadOnlyList<OperationalEventDto>> ReadEventsForAlertAsync(SqliteConnection c,SqliteTransaction t,string key,CancellationToken ct) { await using var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText="SELECT * FROM operational_events WHERE dedupe_key=$key ORDER BY occurred_at DESC,event_id DESC LIMIT 100;";cmd.Parameters.AddWithValue("$key",key);await using var r=await cmd.ExecuteReaderAsync(ct);var list=new List<OperationalEventDto>();while(await r.ReadAsync(ct))list.Add(ReadEvent(r));return list; }
    private static async Task<IReadOnlyList<AlertActionDto>> ReadActionsAsync(SqliteConnection c,SqliteTransaction t,Guid id,CancellationToken ct) { await using var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText="SELECT action_id,kind,actor_reference,note,created_at FROM alert_actions WHERE alert_id=$id ORDER BY created_at DESC LIMIT 100;";cmd.Parameters.AddWithValue("$id",id);await using var r=await cmd.ExecuteReaderAsync(ct);var list=new List<AlertActionDto>();while(await r.ReadAsync(ct))list.Add(new AlertActionDto(Guid.Parse(r.GetString(0)),r.GetString(1),r.IsDBNull(2)?null:r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),DateTimeOffset.Parse(r.GetString(4),null,System.Globalization.DateTimeStyles.RoundtripKind)));return list; }
    private static EventAlertPageDto<T> Page<T>(EventAlertSummaryDto summary, List<T> all, int size,
        Func<T, (string, string)> marker)
    {
        var items = all.Take(size).ToArray();
        if (all.Count <= size) return new(summary, items, null);
        var (at, id) = marker(items[^1]);
        return new(summary, items, Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(at + "|" + id)));
    }
    private static (string At,string Id)? DecodeCursor(string? cursor) { if(string.IsNullOrWhiteSpace(cursor))return null;try {var value=System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor));var p=value.Split('|');if(p.Length!=2||!DateTimeOffset.TryParse(p[0],out _)||!Guid.TryParse(p[1],out _))throw new FormatException();return(p[0],p[1]);}catch{throw new ArgumentException(EventAlertProblemCodes.InvalidCursor);}}
    private sealed record AlertRow(Guid AlertId,string DedupeKey,string Type,EventAlertSeverity Severity,OperationalAlertStatus Status,DateTimeOffset FirstOccurredAt,DateTimeOffset LastOccurredAt,int OccurrenceCount,Guid LastEventId,string ProblemCode,DateTimeOffset? AcknowledgedAt,string? AcknowledgedByReference,string? ResolutionReason,RemediationTargetKind TargetKind,Guid TargetResourceId,long Version);
}
