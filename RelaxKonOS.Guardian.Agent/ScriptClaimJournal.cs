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
            id TEXT NOT NULL, executor TEXT NOT NULL, previous TEXT, generation INTEGER NOT NULL,
            binding BLOB NOT NULL CHECK(length(binding)=32))
        """;

    internal const string ClaimsSchema = """
        CREATE TABLE claims (id TEXT PRIMARY KEY, signature BLOB NOT NULL CHECK(length(signature)=32),
            executor TEXT NOT NULL, state TEXT NOT NULL CHECK(state IN ('claimed','settled','interrupted','retired')),
            boot TEXT NOT NULL CHECK(length(boot)=32), boot_proof BLOB NOT NULL CHECK(length(boot_proof)=32),
            closure BLOB CHECK(closure IS NULL OR length(closure)=32))
        """;

    // Program has already taken .owner.lock. Do not open the IPC endpoint until
    // recovery of the bounded results and the queue generation have both completed.
    internal async Task TakeOverAsync(IReadOnlyCollection<string> retained, CancellationToken ct)
    {
        var create = !File.Exists(_path) && retained.Count == 0;
        using var seal = new ScriptClosureKey(options.DataDirectory, create);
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
                INSERT INTO queue VALUES(1,$id,$executor,NULL,1,$binding);
                """;
            var created = Guid.NewGuid();
            command.Parameters.AddWithValue("$id", created.ToString("D"));
            command.Parameters.AddWithValue("$binding", seal.Binding(created));
            command.Parameters.AddWithValue("$executor", _executor);
            command.ExecuteNonQuery();
            command.Parameters.Clear();
        }
        WorkloadJournal.RequireSchema(command, "queue", QueueSchema);
        WorkloadJournal.RequireSchema(command, "claims", ClaimsSchema);
        var (queue, previous) = ReadQueue(command, seal);
        _queue = queue;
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
                WorkloadJournal.ExecutorIdentity(), "authenticated script submission", DateTimeOffset.UtcNow, null, null, null,
                false, TaskHandoffDisposition.Continue);
            var receipt = await new ContinuousTaskHandoffCoordinator(host).HandoffAsync(descriptor,
                new(_queue, previous, _executor, TaskHandoffDisposition.HandedOff), ct);
            if (receipt is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff }
                || receipt.ActiveExecutorId != _executor) throw new InvalidDataException();
        }
        VerifyClaims(command, seal, _queue, options.SharedSecret, ct);
        seal.CheckIdentity();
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

    internal static (Guid Id, string Executor) ReadQueue(SqliteCommand command, ScriptClosureKey seal)
    {
        command.CommandText = "SELECT id,executor,binding FROM queue WHERE singleton=1 AND generation>0";
        using var row = command.ExecuteReader();
        if (!row.Read() || row[0] is not string text || !Guid.TryParseExact(text, "D", out var id) ||
            id == Guid.Empty || text != id.ToString("D") || row[1] is not string { Length: > 0 } executor ||
            row[2] is not byte[] binding || !CryptographicOperations.FixedTimeEquals(binding, seal.Binding(id)))
            throw new InvalidDataException();
        return (id, executor);
    }

    // Only takeover may retire an interruption. Uninstall is strictly read-only.
    internal static void VerifyClaims(SqliteCommand command, ScriptClosureKey seal, Guid queue,
        string? takeoverSecret, CancellationToken ct)
    {
        command.Parameters.Clear();
        command.CommandText = "SELECT id,signature,executor,boot,boot_proof,state,closure FROM claims NOT INDEXED";
        var current = WorkloadJournal.BootId().ToString("N");
        var retire = new List<(string Id, byte[] Proof)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (reader[0] is not string id || !Guid.TryParseExact(id, "D", out var task) || task == Guid.Empty ||
                    id != task.ToString("D") || reader[1] is not byte[] { Length: 32 } signature ||
                    reader[2] is not string { Length: > 0 } executor || reader[3] is not string boot ||
                    !Guid.TryParseExact(boot, "N", out var bootId) || bootId == Guid.Empty || boot != bootId.ToString("N") ||
                    reader[4] is not byte[] { Length: 32 } admission || reader[5] is not string state)
                    throw new InvalidDataException();
                if (state is "settled" or "retired")
                {
                    if (state == "retired" && boot == current || reader[6] is not byte[] closure ||
                        !CryptographicOperations.FixedTimeEquals(closure,
                            seal.Proof(queue, id, signature, executor, boot, admission, state)))
                        throw new InvalidDataException();
                    continue;
                }
                if (takeoverSecret is null || state != "interrupted" || !reader.IsDBNull(6) ||
                    !CryptographicOperations.FixedTimeEquals(admission,
                        BootProof(takeoverSecret, queue, id, signature, executor, boot)))
                    throw new InvalidDataException();
                if (boot != current)
                    retire.Add((id, seal.Proof(queue, id, signature, executor, boot, admission, "retired")));
            }
        }
        foreach (var item in retire)
        {
            ct.ThrowIfCancellationRequested();
            command.CommandText = "UPDATE claims SET state='retired',closure=$proof WHERE id=$id AND state='interrupted' AND closure IS NULL";
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$id", item.Id);
            command.Parameters.AddWithValue("$proof", item.Proof);
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
        }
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
        using var seal = new ScriptClosureKey(options.DataDirectory, false);
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM queue WHERE id=$queue AND executor=$executor AND binding=$binding";
        command.Parameters.AddWithValue("$binding", seal.Binding(_queue));
        command.Parameters.AddWithValue("$queue", _queue.ToString("D"));
        command.Parameters.AddWithValue("$executor", _executor);
        if (command.ExecuteScalar() == null) throw new InvalidDataException();
        command.CommandText = "SELECT signature FROM claims WHERE id=$id";
        command.Parameters.AddWithValue("$id", task.Id);
        if (command.ExecuteScalar() is byte[] previous)
            return CryptographicOperations.FixedTimeEquals(signature, previous) ? Admission.Replay : Admission.Conflict;
        var boot = WorkloadJournal.BootId().ToString("N");
        command.CommandText = "INSERT INTO claims VALUES($id,$signature,$executor,'claimed',$boot,$proof,NULL)";
        command.Parameters.AddWithValue("$boot", boot);
        command.Parameters.AddWithValue("$proof", BootProof(options.SharedSecret, _queue, task.Id, signature, _executor, boot));
        command.Parameters.AddWithValue("$signature", signature);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
        tx.Commit();
        return Admission.New;
    }

    internal void Finish(string id, bool exitVerified)
    {
        using var seal = new ScriptClosureKey(options.DataDirectory, false);
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        if (ReadQueue(command, seal) != (_queue, _executor)) throw new InvalidDataException();
        command.CommandText = """
            SELECT signature,boot,boot_proof FROM claims
            WHERE id=$id AND executor=$executor AND state='claimed' AND closure IS NULL
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$executor", _executor);
        using (var row = command.ExecuteReader())
        {
            if (!row.Read() || row[0] is not byte[] { Length: 32 } signature ||
                row[1] is not string boot || boot != WorkloadJournal.BootId().ToString("N") ||
                row[2] is not byte[] admission || !CryptographicOperations.FixedTimeEquals(admission,
                    BootProof(options.SharedSecret, _queue, id, signature, _executor, boot)))
                throw new InvalidDataException();
            command.Parameters.AddWithValue("$closure", exitVerified
                ? seal.Proof(_queue, id, signature, _executor, boot, admission, "settled") : DBNull.Value);
        }
        command.CommandText = "UPDATE claims SET state=$state,closure=$closure WHERE id=$id AND executor=$executor AND state='claimed'";
        command.Parameters.AddWithValue("$state", exitVerified ? "settled" : "interrupted");
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
        seal.CheckIdentity();
        tx.Commit();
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
