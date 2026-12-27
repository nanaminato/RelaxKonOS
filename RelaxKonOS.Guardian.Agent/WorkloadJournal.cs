using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Protocol.Stateless;

namespace RelaxKonOS.Guardian.Agent;

// The controller holds .owner.lock. A launch may cross the pending -> starting
// boundary only once, in a write transaction shared with controller takeover.
internal sealed partial class WorkloadJournal(GuardianAgentOptions options, GuardianControllerLease lease)
{
    internal sealed record Reservation(string Boot, string Root, string Run, string Controller, ProcessDefinitionDto Definition, byte[] Key);
    internal sealed record Snapshot(string Run, string State, int? Pid, int? Exit, bool Stop, int Restarts,
        GuardianLogEntryDto[]? Logs);

    private readonly string _controller = "guardian-workloads:" + Guid.NewGuid().ToString("N");
    private Guid _task;
    // A process start time or wall-clock estimate cannot distinguish a reboot
    // from clock corrections. Require a kernel-issued boot identifier instead.
    [StructLayout(LayoutKind.Sequential)]
    private struct BootEnvironment
    {
        public Guid Identifier;
        public uint FirmwareType;
        public ulong BootFlags;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQuerySystemInformation(int informationClass, out BootEnvironment environment,
        int size, out int written);

    private static Guid BootId()
    {
        if (OperatingSystem.IsLinux() &&
            Guid.TryParseExact(File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(), "D", out var boot) &&
            boot != Guid.Empty) return boot;
        if (OperatingSystem.IsWindows())
        {
            const int systemBootEnvironmentInformation = 90;
            var size = Marshal.SizeOf<BootEnvironment>();
            try
            {
                if (NtQuerySystemInformation(systemBootEnvironmentInformation, out var result, size, out var written) == 0 &&
                    written == size && result.Identifier != Guid.Empty) return result.Identifier;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                throw new InvalidDataException("Guardian boot identity unavailable.", ex);
            }
        }
        throw new InvalidDataException("Guardian boot identity unavailable.");
    }

    private bool HolderActive(string run) => WorkloadHost.IsHeld(options.DataDirectory, run);

    private bool HasControl => lease.Owns(options.DataDirectory);
    internal static bool Failed(Exception e) => GuardianEventJournal.StorageFailure(e) ||
        e is CryptographicException or System.ComponentModel.Win32Exception;

    internal static SqliteConnection Open(string root, bool create = false)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "workload-runs.db"), Pooling = false, DefaultTimeout = 2,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA synchronous=FULL";
            command.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private byte[] Key(string run, ProcessDefinitionDto definition) => HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(options.SharedSecret), JsonSerializer.SerializeToUtf8Bytes(
            new { Domain = "guardian.workload", run, definition }));

    internal static byte[] Proof(byte[] key, string purpose) =>
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(purpose));

    internal async Task TakeOverAsync(IReadOnlyDictionary<string, ProcessDefinitionDto> definitions, CancellationToken ct)
    {
        var create = !File.Exists(Path.Combine(options.DataDirectory, "workload-runs.db"));
        if (!HasControl || create && (definitions.Values.Any(x => x.EnabledOnBoot) ||
            Directory.EnumerateFiles(options.DataDirectory, ".run-*").Any())) throw new InvalidDataException();
        using var db = Open(options.DataDirectory, create);
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        if (create)
        {
            command.CommandText = """
                CREATE TABLE supervisor(singleton INTEGER PRIMARY KEY CHECK(singleton=1), task TEXT NOT NULL,
                    executor TEXT NOT NULL, previous TEXT, generation INTEGER NOT NULL CHECK(generation>0));
                CREATE TABLE runs(workload TEXT PRIMARY KEY, run TEXT NOT NULL UNIQUE, intent BLOB NOT NULL,
                    state TEXT NOT NULL CHECK(state IN ('pending','starting','running','finished')),
                    pid INTEGER, exit_code INTEGER, stop INTEGER NOT NULL DEFAULT 0,
                    restarts INTEGER NOT NULL, observed TEXT, proof BLOB, logs BLOB, boot TEXT NOT NULL);
                CREATE TABLE retirements(run TEXT PRIMARY KEY, workload TEXT NOT NULL, boot TEXT NOT NULL,
                    supervisor_task TEXT NOT NULL, generation INTEGER NOT NULL, retired_at TEXT NOT NULL,
                    proof BLOB NOT NULL);
                INSERT INTO supervisor VALUES(1,$task,$controller,NULL,1);
                """;
            command.Parameters.AddWithValue("$task", Guid.NewGuid().ToString("N"));
            command.Parameters.AddWithValue("$controller", _controller);
            command.ExecuteNonQuery();
            command.Parameters.Clear();
        }
        command.CommandText = "SELECT task,executor,generation FROM supervisor WHERE singleton=1";
        string previous;
        long generation;
        using (var row = command.ExecuteReader())
        {
            if (!row.Read() || !Guid.TryParseExact(row.GetString(0), "N", out _task) || _task == Guid.Empty)
                throw new InvalidDataException();
            previous = row.GetString(1);
            generation = row.GetInt64(2);
        }
        if (!create)
        {
            var transfer = new Transfer(this, command, previous, generation, definitions);
            var task = new ContinuousTaskDescriptor(_task, ContinuousTaskDomain.GuardianWorkload, previous,
                Environment.UserName, "Guardian workload controller", DateTimeOffset.UtcNow, null, null, null,
                false, TaskHandoffDisposition.Continue);
            var receipt = await new ContinuousTaskHandoffCoordinator(transfer).HandoffAsync(task,
                new(_task, previous, _controller, TaskHandoffDisposition.HandedOff), ct);
            if (receipt is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff }
                || receipt.ActiveExecutorId != _controller) throw new InvalidDataException();
        }
        ct.ThrowIfCancellationRequested();
        tx.Commit();
    }

    private sealed class Transfer(WorkloadJournal journal, SqliteCommand cmd, string from, long generation,
        IReadOnlyDictionary<string, ProcessDefinitionDto> definitions) : ITaskHandoffHost
    {
        public Task<bool> FreezeExecutorAsync(Guid id, string executor, CancellationToken ct)
        {
            cmd.Parameters.AddWithValue("$task", id.ToString("N"));
            cmd.Parameters.AddWithValue("$old", from);
            cmd.Parameters.AddWithValue("$new", journal._controller);
            cmd.Parameters.AddWithValue("$generation", generation);
            cmd.CommandText = "SELECT 1 FROM supervisor WHERE task=$task AND executor=$old AND generation=$generation";
            return Task.FromResult(executor == from && generation > 0 && generation < long.MaxValue &&
                cmd.ExecuteScalar() != null);
        }

        public Task<bool> VerifyLastBatchCompletedAsync(Guid id, string executor, CancellationToken ct)
        {
            // A pending worker has not obtained launch authority. Revoke its ticket
            // atomically. Starting and running tickets are never issued a second time.
            cmd.CommandText = "DELETE FROM runs WHERE state='pending'";
            cmd.ExecuteNonQuery();
            var boot = BootId();
            cmd.CommandText = "SELECT workload,run,intent,boot FROM runs";
            var expired = new List<string>();
            using var row = cmd.ExecuteReader();
            while (row.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (!definitions.TryGetValue(row.GetString(0), out var definition) ||
                    !Guid.TryParseExact(row.GetString(1), "N", out _) ||
                    !CryptographicOperations.FixedTimeEquals((byte[])row[2],
                        Proof(journal.Key(row.GetString(1), definition), "intent:" + row.GetString(3)))) return Task.FromResult(false);
                if (!Guid.TryParseExact(row.GetString(3), "N", out var prior) || prior == Guid.Empty)
                    return Task.FromResult(false);
                if (boot == prior) continue;
                var run = row.GetString(1);
                if (journal.HolderActive(run)) return Task.FromResult(false);
                expired.Add(run);
            }
            row.Close();
            // Only a verified change of OS boot can retire an unacknowledged launch.
            foreach (var run in expired)
            {
                cmd.CommandText = "DELETE FROM runs WHERE run=$expired";
                cmd.Parameters.AddWithValue("$expired", run);
                if (cmd.ExecuteNonQuery() != 1) return Task.FromResult(false);
                cmd.Parameters.RemoveAt("$expired");
            }
            return Task.FromResult(true);
        }

        public Task<bool> VerifyTargetReadyAsync(Guid id, string executor, CancellationToken ct) =>
            Task.FromResult(executor == journal._controller && GuardianHandoffBoundary.CanClaimExclusiveControl(
                new(id.ToString("N"), GuardianOwnershipKind.IndependentAgent, from, true), executor,
                previousStopped: journal.HasControl));

        public Task<bool> ActivateExecutorAsync(Guid id, string executor, CancellationToken ct)
        {
            cmd.CommandText = """
                UPDATE supervisor SET previous=executor,executor=$new,generation=generation+1
                WHERE singleton=1 AND task=$task AND executor=$old AND generation=$generation
                """;
            return Task.FromResult(cmd.ExecuteNonQuery() == 1);
        }

        public Task<bool> VerifyNextTriggerAsync(Guid id, string executor, CancellationToken ct)
        {
            cmd.CommandText = """
                SELECT 1 FROM supervisor WHERE singleton=1 AND task=$task AND previous=$old
                AND executor=$new AND generation=$generation+1
                """;
            return Task.FromResult(cmd.ExecuteScalar() != null);
        }

        public Task<bool> ResumeExecutorAsync(Guid id, string executor, CancellationToken ct) => Task.FromResult(false);
    }

    private T Owned<T>(Func<SqliteCommand,T> action)
    {
        using var db = Open(options.DataDirectory);
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT 1 FROM supervisor WHERE task=$task AND executor=$controller";
        command.Parameters.AddWithValue("$task", _task.ToString("N"));
        command.Parameters.AddWithValue("$controller", _controller);
        if (!HasControl || _task == Guid.Empty || command.ExecuteScalar() == null) throw new InvalidDataException();
        command.Parameters.Clear();
        var result = action(command);
        tx.Commit();
        return result;
    }

    internal Reservation Reserve(ProcessDefinitionDto definition, int restarts) => Owned(cmd =>
    {
        var run = Guid.NewGuid().ToString("N");
        var key = Key(run, definition);
        cmd.CommandText = """
            INSERT INTO runs(workload,run,intent,state,restarts,boot) VALUES($id,$run,$intent,'pending',$restarts,$boot)
            """;
        cmd.Parameters.AddWithValue("$id", definition.Id);
        cmd.Parameters.AddWithValue("$run", run);
        var boot = BootId().ToString("N");
        cmd.Parameters.AddWithValue("$boot", boot);
        cmd.Parameters.AddWithValue("$intent", Proof(key, "intent:" + boot));
        cmd.Parameters.AddWithValue("$restarts", restarts);
        cmd.ExecuteNonQuery();
        return new Reservation(boot, options.DataDirectory, run, _controller, definition, key);
    });


    internal Snapshot? Read(ProcessDefinitionDto definition, bool includeLogs = false) => Owned<Snapshot?>(cmd =>
    {
        cmd.CommandText = """
            SELECT run,state,pid,exit_code,stop,restarts,observed,intent,proof,CASE WHEN $logs THEN logs END,boot
            FROM runs WHERE workload=$id
            """;
        cmd.Parameters.AddWithValue("$id", definition.Id);
        cmd.Parameters.AddWithValue("$logs", includeLogs);
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return null;
        var run = row.GetString(0);
        var key = Key(run, definition);
        if (!Guid.TryParseExact(run, "N", out _) ||
            !CryptographicOperations.FixedTimeEquals((byte[])row[7], Proof(key, "intent:" + row.GetString(10))))
            throw new InvalidDataException();
        var state = row.GetString(1);
        int? pid = row.IsDBNull(2) ? null : row.GetInt32(2);
        int? exit = row.IsDBNull(3) ? null : row.GetInt32(3);
        if (state == "running" && (pid is not > 0 || row.GetString(6) != _controller ||
            !CryptographicOperations.FixedTimeEquals((byte[])row[8], RunningProof(key, _controller, pid.Value, LaunchScope())) ||
            !HolderActive(run)))
            state = "unverified";
        if (state == "finished" && (exit == null ||
            !CryptographicOperations.FixedTimeEquals((byte[])row[8], Proof(key, $"finished:{exit}"))))
            throw new InvalidDataException();
        return new(run, state, pid, exit, row.GetBoolean(4), row.GetInt32(5),
            row.IsDBNull(9) ? null : DecryptLogs(key, (byte[])row[9]));
    });

    internal bool RequestStop(string run) => Owned(cmd =>
    {
        cmd.Parameters.AddWithValue("$run", run);
        cmd.CommandText = "DELETE FROM runs WHERE run=$run AND state='pending'";
        if (cmd.ExecuteNonQuery() == 1) return true;
        cmd.CommandText = "UPDATE runs SET stop=1 WHERE run=$run AND state IN ('starting','running')";
        cmd.ExecuteNonQuery();
        return false;
    });

    internal void Release(string run) => Owned(cmd =>
    {
        cmd.Parameters.AddWithValue("$run", run);
        cmd.CommandText = "DELETE FROM runs WHERE run=$run AND state='finished'";
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException();
        return true;
    });

    internal static byte[] EncryptLogs(byte[] key, GuardianLogEntryDto[] entries)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entries);
        var buffer = new byte[28 + bytes.Length];
        RandomNumberGenerator.Fill(buffer.AsSpan(0, 12));
        using var cipher = new AesGcm(Proof(key, "logs"), 16);
        cipher.Encrypt(buffer.AsSpan(0, 12), bytes, buffer.AsSpan(28), buffer.AsSpan(12, 16));
        return buffer;
    }

    private static GuardianLogEntryDto[] DecryptLogs(byte[] key, byte[] buffer)
    {
        if (buffer.Length < 28) throw new InvalidDataException();
        var bytes = new byte[buffer.Length - 28];
        using var cipher = new AesGcm(Proof(key, "logs"), 16);
        cipher.Decrypt(buffer.AsSpan(0, 12), buffer.AsSpan(28), buffer.AsSpan(12, 16), bytes);
        return JsonSerializer.Deserialize<GuardianLogEntryDto[]>(bytes) ?? throw new InvalidDataException();
    }
}
