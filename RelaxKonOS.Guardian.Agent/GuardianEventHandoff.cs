using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.Guardian.Agent;

// One Agent owns both the protected Server watch and workload transitions.
// The Agent holds .owner.lock and a SQLite write transaction throughout takeover.
internal sealed class GuardianEventHandoff(SqliteCommand command, Guid source, string target, CancellationToken token)
    : ITaskHandoffHost
{
    private sealed record Owner(string Executor, string? Previous, long Generation);
    private Owner? _old;

    private Owner Current()
    {
        command.CommandText = "SELECT executor,previous,generation FROM observer WHERE singleton=1 AND source=$source";
        using var row = command.ExecuteReader();
        if (!row.Read() || row.GetInt64(2) < 1) throw new InvalidDataException();
        return new(row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1), row.GetInt64(2));
    }

    internal async Task ClaimAsync()
    {
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$source", source.ToString("N"));
        command.Parameters.AddWithValue("$target", target);
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='observer'";
        if (command.ExecuteScalar() is null)
        {
            // The initial claim can also bind a previously recorded outbox.
            VerifyPending();
            command.CommandText = """
                CREATE TABLE observer(singleton INTEGER PRIMARY KEY CHECK(singleton=1), source TEXT NOT NULL,
                    executor TEXT NOT NULL, previous TEXT, generation INTEGER NOT NULL CHECK(generation>0));
                INSERT INTO observer VALUES(1,$source,$target,NULL,1);
                """;
            command.ExecuteNonQuery();
            if (Current() != new Owner(target, null, 1)) throw new InvalidDataException();
            return;
        }
        _old = Current();
        var task = new ContinuousTaskDescriptor(source, ContinuousTaskDomain.EventAlertWatch, _old.Executor,
            WorkloadJournal.ExecutorIdentity(), "Guardian health transitions", DateTimeOffset.UtcNow, null, null, null,
            false, TaskHandoffDisposition.Continue);
        var receipt = await new ContinuousTaskHandoffCoordinator(this).HandoffAsync(task,
            new(source, _old.Executor, target, TaskHandoffDisposition.HandedOff), token);
        if (receipt is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff }
            || receipt.ActiveExecutorId != target) throw new InvalidDataException();
    }

    private void VerifyPending()
    {
        // A delivered row is still pending until Core explicitly acknowledges it.
        // A short first page cannot establish continuity of the remaining backlog.
        command.CommandText = "SELECT acknowledged,delivered,latest FROM source WHERE id=1 AND instance=$source";
        long acknowledged, delivered, latest;
        using (var row = command.ExecuteReader())
        {
            if (!row.Read()) throw new InvalidDataException();
            acknowledged = row.GetInt64(0);
            delivered = row.GetInt64(1);
            latest = row.GetInt64(2);
        }
        if (acknowledged < 0 || acknowledged > delivered || delivered > latest || latest == long.MaxValue)
            throw new InvalidDataException();
        command.CommandText = "SELECT workload FROM failed";
        var failed = new HashSet<string>(StringComparer.Ordinal);
        using (var rows = command.ExecuteReader())
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var key = rows.GetString(0);
                GuardianEventJournal.Resource(key);
                failed.Add(key);
            }
        // Walk backwards from the persisted health state. Every retained transition
        // must agree with the next state for its resource, even across pages.
        command.CommandText = "SELECT seq,workload,occurred_ticks,recovered FROM outbound ORDER BY seq DESC";
        var expected = latest;
        using var pending = command.ExecuteReader();
        while (pending.Read())
        {
            token.ThrowIfCancellationRequested();
            var key = pending.GetString(1);
            GuardianEventJournal.Resource(key);
            var ticks = pending.GetInt64(2);
            if (expected <= acknowledged || pending.GetInt64(0) != expected-- ||
                ticks <= 0 || ticks > DateTimeOffset.MaxValue.UtcTicks ||
                !(pending.GetInt64(3) switch { 0 => failed.Remove(key), 1 => failed.Add(key), _ => false }))
                throw new InvalidDataException();
        }
        if (expected != acknowledged) throw new InvalidDataException();
    }

    public Task<bool> FreezeExecutorAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(id == source && executor == _old!.Executor && Current() == _old);

    public Task<bool> VerifyLastBatchCompletedAsync(Guid id, string executor, CancellationToken ct)
    {
        VerifyPending();
        return Task.FromResult(id == source && executor == _old!.Executor);
    }

    public Task<bool> VerifyTargetReadyAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(id == source && executor == target && Current() == _old && _old!.Generation < long.MaxValue);

    public Task<bool> ActivateExecutorAsync(Guid id, string executor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        command.CommandText = """
            UPDATE observer SET previous=executor,executor=$target,generation=generation+1
            WHERE singleton=1 AND source=$source AND executor=$old AND generation=$generation
            """;
        command.Parameters.AddWithValue("$old", _old!.Executor);
        command.Parameters.AddWithValue("$generation", _old.Generation);
        return Task.FromResult(id == source && executor == target && command.ExecuteNonQuery() == 1);
    }

    public Task<bool> VerifyNextTriggerAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(id == source && executor == target &&
            Current() == new Owner(target, _old!.Executor, _old.Generation + 1));

    // Failed transfers roll back before the listener opens. The old process is gone.
    public Task<bool> ResumeExecutorAsync(Guid id, string executor, CancellationToken ct) => Task.FromResult(false);
}
