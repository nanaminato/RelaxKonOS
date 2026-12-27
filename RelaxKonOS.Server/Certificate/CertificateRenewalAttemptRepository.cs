using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Certificate;

internal sealed record RenewalAttemptPolicy(int MaximumAttempts, int BaseDelayMinutes)
{
    internal void Validate()
    {
        if (MaximumAttempts is < 1 or > 12 || BaseDelayMinutes is < 1 or > 60)
            throw new InvalidDataException("Invalid renewal attempt policy.");
    }
}

internal sealed record CertificateRenewalRetrySchedule(int ConsecutiveFailures, DateTimeOffset? RetryAfter, bool Exhausted);

/// <summary>Persists automatic-renewal outcomes so exponential backoff survives process restarts.
/// The CA adapter may fail without exposing a Retry-After header; in that case this repository
/// supplies bounded exponential backoff plus jitter rather than immediately creating another order.</summary>
internal sealed class CertificateRenewalAttemptRepository
{
    private readonly string _connectionString;
    private readonly bool _enabled;
    internal RenewalAttemptPolicy Policy { get; }
    private readonly SemaphoreSlim _memoryGate = new(1, 1);
    private readonly List<Attempt> _memoryAttempts = [];
    // A wake-up is only a hint. The committed attempts remain the source on restart.
    private readonly System.Threading.Channels.Channel<bool> _changes =
        System.Threading.Channels.Channel.CreateBounded<bool>(1);
    internal ValueTask<bool> WaitForChangeAsync(CancellationToken ct) => _changes.Reader.ReadAsync(ct);

    public CertificateRenewalAttemptRepository(IHostEnvironment environment, IConfiguration configuration, CertificateOptions options)
    {
        var storage = configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
        _connectionString = $"Data Source={Path.Combine(environment.ContentRootPath, storage.DatabasePath)}";
        _enabled = string.Equals(storage.Provider, "sqlite", StringComparison.OrdinalIgnoreCase);
        Policy = new(Math.Clamp(options.RenewalRetryMaxAttempts, 1, 12), Math.Clamp(options.RenewalRetryBaseDelayMinutes, 1, 60));
    }

    public async Task<CertificateRenewalRetrySchedule> GetScheduleAsync(Guid certificateId, CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            await _memoryGate.WaitAsync(cancellationToken);
            try { return Calculate(_memoryAttempts.Where(item => item.CertificateId == certificateId).OrderByDescending(item => item.CompletedAt)); }
            finally { _memoryGate.Release(); }
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT completed_at, problem_code, retry_after, operation_id, reached_retry_limit FROM certificate_renewal_attempts WHERE certificate_id=$id ORDER BY completed_at DESC, rowid DESC;";
        command.Parameters.AddWithValue("$id", certificateId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var attempts = new List<Attempt>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var completedAt = reader.IsDBNull(0) ? DateTimeOffset.MinValue : DateTimeOffset.Parse(reader.GetString(0));
            var problem = reader.IsDBNull(1) ? null : reader.GetString(1);
            DateTimeOffset? retryAfter = reader.IsDBNull(2) ? null : DateTimeOffset.Parse(reader.GetString(2));
            attempts.Add(new Attempt(certificateId, completedAt, problem, retryAfter, reader.GetGuid(3), reader.GetBoolean(4)));
        }
        return Calculate(attempts);
    }

    public Task RecordAsync(CertificateOperationDto operation, CancellationToken cancellationToken) =>
        RecordAsync(operation, Policy, cancellationToken);

    internal async Task RecordAsync(CertificateOperationDto operation, RenewalAttemptPolicy policy, CancellationToken cancellationToken)
    {
        if (operation.Kind != "renew" || operation.CertificateId is not { } certificateId || operation.State is not (CertificateOperationState.Succeeded or CertificateOperationState.Failed))
            return;

        policy.Validate();
        var now = operation.CompletedAt ?? DateTimeOffset.UtcNow;
        var prior = await GetScheduleAsync(certificateId, cancellationToken);
        var problem = operation.State == CertificateOperationState.Failed ? operation.ProblemCode : null;
        DateTimeOffset? retryAfter = problem is null ? null : NextRetryAfter(now, prior.ConsecutiveFailures, policy.BaseDelayMinutes);
        var reachedLimit = problem is not null && prior.ConsecutiveFailures + 1 == policy.MaximumAttempts;
        var attempt = new Attempt(certificateId, now, problem, retryAfter, operation.OperationId, reachedLimit);
        if (!_enabled)
        {
            await _memoryGate.WaitAsync(cancellationToken);
            try
            {
                if (_memoryAttempts.Find(a => a.OperationId == operation.OperationId) is { } saved)
                {
                    if (saved.CertificateId != certificateId || saved.CompletedAt != now || saved.ProblemCode != problem)
                        throw new InvalidDataException("Renewal attempt identity mismatch.");
                    return;
                }
                _memoryAttempts.Add(attempt);
                _changes.Writer.TryWrite(true);
            }
            finally { _memoryGate.Release(); }
            return;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO certificate_renewal_attempts(attempt_id,certificate_id,operation_id,started_at,completed_at,problem_code,retry_after,reached_retry_limit)
            VALUES($id,$certificate,$operation,$started,$completed,$problem,$retryAfter,$limit)
            ON CONFLICT(attempt_id) DO NOTHING;
            """;
        // One terminal attempt per operation. The file checkpoint may survive a committed INSERT.
        command.Parameters.AddWithValue("$id", operation.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$certificate", certificateId.ToString("D"));
        command.Parameters.AddWithValue("$operation", operation.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$started", (operation.StartedAt ?? now).ToString("O"));
        command.Parameters.AddWithValue("$completed", now.ToString("O"));
        command.Parameters.AddWithValue("$problem", (object?)problem ?? DBNull.Value);
        command.Parameters.AddWithValue("$retryAfter", retryAfter?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$limit", reachedLimit);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            command.CommandText = """
                SELECT COUNT(*) FROM certificate_renewal_attempts WHERE attempt_id=$id AND certificate_id=$certificate
                    AND operation_id=$operation AND started_at=$started AND completed_at=$completed AND problem_code IS $problem;
                """;
            if (await command.ExecuteScalarAsync(cancellationToken) is not 1L)
                throw new InvalidDataException("Renewal attempt identity mismatch.");
        }
        _changes.Writer.TryWrite(true);
    }

    internal sealed record Outcome(long Sequence, Guid CertificateId, Guid OperationId, DateTimeOffset CompletedAt, bool Failed, bool ReachedLimit);

    // Only an in-process cursor uses rowid. Replay from the start after reopening,
    // with durable event identities derived from the original operation IDs.
    internal async Task<IReadOnlyList<Outcome>> ReadOutcomesAsync(long after, CancellationToken ct)
    {
        const int pageSize = 128;
        if (!_enabled)
        {
            await _memoryGate.WaitAsync(ct);
            try
            {
                return _memoryAttempts.Skip(checked((int)after)).Take(pageSize).Select((a, offset) =>
                    new Outcome(after + offset + 1, a.CertificateId, a.OperationId, a.CompletedAt,
                        !string.IsNullOrEmpty(a.ProblemCode), a.ReachedLimit)).ToArray();
            }
            finally { _memoryGate.Release(); }
        }

        var options = new SqliteConnectionStringBuilder(_connectionString) { Mode = SqliteOpenMode.ReadOnly };
        await using var db = new SqliteConnection(options.ToString());
        await db.OpenAsync(ct);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT rowid,certificate_id,operation_id,completed_at,coalesce(problem_code,'')<>'',reached_retry_limit
            FROM certificate_renewal_attempts WHERE rowid > $after ORDER BY rowid LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$after", after);
        command.Parameters.AddWithValue("$limit", pageSize);
        await using var rows = await command.ExecuteReaderAsync(ct);
        var page = new List<Outcome>();
        while (await rows.ReadAsync(ct))
        {
            var certificate = rows.GetGuid(1);
            var operation = rows.GetGuid(2);
            if (certificate == Guid.Empty || operation == Guid.Empty) throw new InvalidDataException();
            page.Add(new(rows.GetInt64(0), certificate, operation, rows.GetDateTimeOffset(3), rows.GetBoolean(4), rows.GetBoolean(5)));
        }
        return page;
    }

    private CertificateRenewalRetrySchedule Calculate(IEnumerable<Attempt> newestFirst)
    {
        var failures = 0;
        DateTimeOffset? retryAfter = null;
        foreach (var attempt in newestFirst)
        {
            if (string.IsNullOrEmpty(attempt.ProblemCode)) break;
            failures++;
            retryAfter ??= attempt.RetryAfter;
        }
        return new CertificateRenewalRetrySchedule(failures, retryAfter, failures >= Policy.MaximumAttempts);
    }

    private static DateTimeOffset NextRetryAfter(DateTimeOffset now, int priorFailures, int minutes)
    {
        var exponent = Math.Min(priorFailures, 10);
        var delay = TimeSpan.FromMinutes(minutes * (1L << exponent));
        var jitter = TimeSpan.FromSeconds(Random.Shared.NextDouble() * Math.Min(delay.TotalSeconds * 0.2, 60));
        return now.Add(delay + jitter);
    }

    private sealed record Attempt(Guid CertificateId, DateTimeOffset CompletedAt, string? ProblemCode, DateTimeOffset? RetryAfter, Guid OperationId, bool ReachedLimit);
}
