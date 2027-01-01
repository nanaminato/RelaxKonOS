using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.Guardian.Agent;

// A result can age out of scripts.json. Its admission must outlive that bounded projection.
// No arguments, environment values, executable paths or output are stored in this ledger.
internal sealed class ScriptClaimJournal(GuardianAgentOptions options)
{
    internal enum Admission { New, Replay, Conflict }
    private readonly string _executor = "guardian:" + Guid.NewGuid().ToString("N");
    private readonly string _path = Path.Combine(options.DataDirectory, "script-claims.db");
    private Guid _queue;

    private SqliteConnection Open(bool create = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _path, Pooling = false, DefaultTimeout = 2,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL;";
            command.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal const string QueueSchema = """
        CREATE TABLE queue (singleton INTEGER PRIMARY KEY CHECK(singleton=1),
            id TEXT NOT NULL, executor TEXT NOT NULL, previous TEXT, generation INTEGER NOT NULL)
        """;

    internal const string ClaimsSchema = """
        CREATE TABLE claims (id TEXT PRIMARY KEY, signature BLOB NOT NULL CHECK(length(signature)=32),
            executor TEXT NOT NULL, state TEXT NOT NULL CHECK(state IN ('claimed','settled','interrupted','retired')),
            boot TEXT NOT NULL CHECK(length(boot)=32), boot_proof BLOB NOT NULL CHECK(length(boot_proof)=32))
        """;

    // Program has already taken .owner.lock. Do not open the IPC endpoint until
    // recovery of the bounded results and the queue generation have both completed.
    internal async Task TakeOverAsync(IReadOnlyCollection<string> retained, CancellationToken ct)
    {
        var create = !File.Exists(_path) && retained.Count == 0;
        using var db = Open(create);
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        if (create)
        {
            command.CommandText = $"""
                {QueueSchema};
                {ClaimsSchema};
                CREATE INDEX unclosed ON claims(state) WHERE state='claimed';
                INSERT INTO queue VALUES(1,$id,$executor,NULL,1);
                """;
            command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            command.Parameters.AddWithValue("$executor", _executor);
            command.ExecuteNonQuery();
            command.Parameters.Clear();
        }
        WorkloadJournal.RequireSchema(command, "queue", QueueSchema);
        WorkloadJournal.RequireSchema(command, "claims", ClaimsSchema);
        command.CommandText = "SELECT id,executor FROM queue WHERE singleton=1";
        string previous;
        using (var row = command.ExecuteReader())
        {
            if (!row.Read() || !Guid.TryParseExact(row.GetString(0), "D", out _queue) || _queue == Guid.Empty)
                throw new InvalidDataException();
            previous = row.GetString(1);
        }
        command.CommandText = "SELECT 1 FROM claims WHERE id=$task";
        var key = command.Parameters.Add("$task", SqliteType.Text);
        foreach (var id in retained)
        {
            key.Value = id;
            if (command.ExecuteScalar() is null) throw new InvalidDataException();
        }
        command.Parameters.Clear();
        if (!create)
        {
            var host = new QueueTransfer(command, _queue, previous, _executor);
            var descriptor = new ContinuousTaskDescriptor(_queue, ContinuousTaskDomain.GuardianScript, previous,
                Environment.UserName, "authenticated script submission", DateTimeOffset.UtcNow, null, null, null,
                false, TaskHandoffDisposition.Continue);
            var receipt = await new ContinuousTaskHandoffCoordinator(host).HandoffAsync(descriptor,
                new(_queue, previous, _executor, TaskHandoffDisposition.HandedOff), ct);
            if (receipt is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff }
                || receipt.ActiveExecutorId != _executor) throw new InvalidDataException();
        }
        RetirePreviousBoot(command, ct);
        ct.ThrowIfCancellationRequested();
        tx.Commit();
    }

    // A controller change cannot prove that the script and its descendants
    // exited. Bind the kernel boot at admission, before the first possible launch.
    internal static byte[] BootProof(string secret, Guid queue, string id, byte[] signature, string executor, string boot) =>
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "guardian.script.boot.v1", queue, id, signature, executor, boot
        }));

    private void RetirePreviousBoot(SqliteCommand command, CancellationToken ct)
    {
        command.Parameters.Clear();
        command.CommandText = "SELECT id, signature, executor, boot, boot_proof FROM claims NOT INDEXED WHERE state='interrupted'";
        var current = WorkloadJournal.BootId().ToString("N");
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (reader[0] is not string id || !Guid.TryParseExact(id, "D", out var task) || task == Guid.Empty ||
                    id != task.ToString("D") || reader[1] is not byte[] { Length: 32 } signature ||
                    reader[2] is not string { Length: > 0 } executor || reader[3] is not string boot ||
                    !Guid.TryParseExact(boot, "N", out var bootId) || bootId == Guid.Empty || boot != bootId.ToString("N") ||
                    reader[4] is not byte[] proof || !CryptographicOperations.FixedTimeEquals(proof,
                        BootProof(options.SharedSecret, _queue, id, signature, executor, boot)))
                    throw new InvalidDataException();
            }
        }
        command.CommandText = "UPDATE claims SET state='retired' WHERE state='interrupted' AND boot<>$current";
        command.Parameters.AddWithValue("$current", current);
        command.ExecuteNonQuery();
    }

    internal Admission Claim(ScriptTaskDefinitionDto task)
    {
        var canonical = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "guardian.script.v1", task.Id, task.OwnerIdentity, task.ExecutablePath, task.Arguments,
            task.WorkingDirectory, Environment = task.Environment.OrderBy(e => e.Key, StringComparer.Ordinal),
            task.TimeoutSeconds, task.RunAs, task.RunAsIdentity
        });
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.SharedSecret), canonical);
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM queue WHERE id=$queue AND executor=$executor";
        command.Parameters.AddWithValue("$queue", _queue.ToString("D"));
        command.Parameters.AddWithValue("$executor", _executor);
        if (command.ExecuteScalar() == null) throw new InvalidDataException();
        command.CommandText = "SELECT signature FROM claims WHERE id=$id";
        command.Parameters.AddWithValue("$id", task.Id);
        if (command.ExecuteScalar() is byte[] previous)
            return CryptographicOperations.FixedTimeEquals(signature, previous) ? Admission.Replay : Admission.Conflict;
        var boot = WorkloadJournal.BootId().ToString("N");
        command.CommandText = "INSERT INTO claims VALUES($id,$signature,$executor,'claimed',$boot,$proof)";
        command.Parameters.AddWithValue("$boot", boot);
        command.Parameters.AddWithValue("$proof", BootProof(options.SharedSecret, _queue, task.Id, signature, _executor, boot));
        command.Parameters.AddWithValue("$signature", signature);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
        tx.Commit();
        return Admission.New;
    }

    internal void Finish(string id, bool exitVerified)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE claims SET state=$state WHERE id=$id AND executor=$executor AND state='claimed'";
        command.Parameters.AddWithValue("$state", exitVerified ? "settled" : "interrupted");
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$executor", _executor);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
    }

    private sealed class QueueTransfer(SqliteCommand command, Guid queue, string from, string to) : ITaskHandoffHost
    {
        private bool Owns(string executor)
        {
            command.CommandText = "SELECT executor FROM queue WHERE singleton=1 AND id=$queue";
            return command.ExecuteScalar() is string owner && owner == executor;
        }

        public Task<bool> FreezeExecutorAsync(Guid id, string executor, CancellationToken ct)
        {
            command.Parameters.AddWithValue("$queue", queue.ToString("D"));
            command.Parameters.AddWithValue("$from", from);
            command.Parameters.AddWithValue("$to", to);
            return Task.FromResult(id == queue && executor == from && Owns(from));
        }

        public Task<bool> VerifyLastBatchCompletedAsync(Guid id, string executor, CancellationToken ct)
        {
            // The old process lost its lease. Nothing here proves its children exited.
            // Close uncertain admissions as interrupted and never schedule them again.
            command.CommandText = "UPDATE claims SET state='interrupted' WHERE executor=$from AND state='claimed'";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT 1 FROM claims WHERE state='claimed' LIMIT 1";
            return Task.FromResult(id == queue && executor == from && command.ExecuteScalar() == null);
        }

        public Task<bool> VerifyTargetReadyAsync(Guid id, string executor, CancellationToken ct) =>
            Task.FromResult(id == queue && executor == to && !ct.IsCancellationRequested && Owns(from));

        public Task<bool> ActivateExecutorAsync(Guid id, string executor, CancellationToken ct)
        {
            command.CommandText = """
                UPDATE queue SET executor=$to,previous=$from,generation=generation+1
                WHERE singleton=1 AND id=$queue AND executor=$from
                """;
            return Task.FromResult(id == queue && executor == to && command.ExecuteNonQuery() == 1);
        }

        public Task<bool> VerifyNextTriggerAsync(Guid id, string executor, CancellationToken ct) =>
            Task.FromResult(id == queue && executor == to && Owns(to));

        // The previous process has exited. Roll back the transaction and leave admission closed.
        public Task<bool> ResumeExecutorAsync(Guid id, string executor, CancellationToken ct) => Task.FromResult(false);
    }
}
