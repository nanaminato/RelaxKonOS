using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Guardian.Agent;

// Read-only deployment check. Never take over the controller lease or
// repair incomplete records to make an installation removable.
internal sealed partial class WorkloadJournal
{
    internal static int CheckUninstall(string[] args)
    {
        if (args is not ["--check-uninstall", "keep" or "remove", var root] ||
            !Path.IsPathFullyQualified(root)) return 64;
        try
        {
            VerifyUninstall(root, args[1] == "keep", Registration);
            Console.WriteLine("guardian-uninstall-ok");
            return 0;
        }
        catch (Exception ex) when (Failed(ex) || ex is InvalidOperationException or NotSupportedException)
        {
            Console.Error.WriteLine("guardian.uninstall_unverified");
            return 66;
        }

        static (GuardianAgentOptions, string) Registration()
        {
            if (OperatingSystem.IsWindows()) return WindowsWorkloadRecovery.Registration();
            if (LinuxUserWorkloadRecovery.Installed)
                return (LinuxUserWorkloadRecovery.Registration(), LinuxUserWorkloadRecovery.LaunchScope.Value);
            if (OperatingSystem.IsLinux() && geteuid() == 0) return (InstalledOptions(), SystemScope());
            throw new InvalidDataException();
        }
    }

    internal static void VerifyUninstall(string root, bool keep, Func<(GuardianAgentOptions, string)> registration)
    {
        if (Path.GetFullPath(root) != root) throw new InvalidDataException();
        for (var part = root; part != null; part = Path.GetDirectoryName(part))
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();

        var workload = Path.Combine(root, "workload-runs.db");
        var scripts = Path.Combine(root, "script-claims.db");
        var runStamp = JournalIdentity(workload);
        var scriptStamp = JournalIdentity(scripts);
        VerifySidecars(root);
        using var runs = InspectJournal(workload);
        using var claims = InspectJournal(scripts);
        using var readRuns = runs.BeginTransaction(deferred: true);
        using var readClaims = claims.BeginTransaction(deferred: true);
        using var command = runs.CreateCommand();
        command.Transaction = readRuns;
        using var queue = claims.CreateCommand();
        queue.Transaction = readClaims;
        RequireSchema(command, "supervisor", SupervisorSchema);
        RequireSchema(command, "runs", RunsSchema);
        RequireSchema(queue, "queue", ScriptClaimJournal.QueueSchema);
        RequireSchema(queue, "claims", ScriptClaimJournal.ClaimsSchema);

        // A job can have been admitted before scripts.json was persisted.
        queue.CommandText = """
            SELECT (SELECT count(*) FROM queue WHERE singleton=1 AND generation>0 AND length(executor)>0)=1
              AND NOT EXISTS (SELECT 1 FROM claims NOT INDEXED
                              WHERE state IS NULL OR state NOT IN ('settled','retired')
                                 OR (state='retired' AND (boot=$boot OR boot IS NULL)))
            """;
        queue.Parameters.AddWithValue("$boot", BootId().ToString("N"));
        if (queue.ExecuteScalar() is not 1L) throw new InvalidDataException();
        command.CommandText = "SELECT executor FROM supervisor WHERE singleton=1 AND generation>0";
        if (command.ExecuteScalar() is not string { Length: > 0 } executor) throw new InvalidDataException();
        command.CommandText = """
            SELECT workload,run,boot,pid,observed,intent,proof,state,stop,exit_code FROM runs NOT INDEXED
            """;
        using var rows = command.ExecuteReader();
        var active = new HashSet<string>(StringComparer.Ordinal);
        if (rows.Read())
        {
            if (!keep) throw new InvalidDataException();
            VerifyRetainedRuns(root, executor, registration(), rows, active);
        }
        // Unlocked remnants can survive a previous boot or explicit retirement.
        foreach (var file in Directory.EnumerateFileSystemEntries(root, ".run-*"))
        {
            var name = Path.GetFileName(file);
            if (!Guid.TryParseExact(name[5..], "N", out _) ||
                (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                !active.Contains(name) && WorkloadHost.IsHeld(root, name[5..])) throw new InvalidDataException();
        }
        VerifySidecars(root);
        if (JournalIdentity(workload) != runStamp || JournalIdentity(scripts) != scriptStamp)
            throw new InvalidDataException();
    }

    private static void VerifyRetainedRuns(string root, string executor, (GuardianAgentOptions, string) registration,
        SqliteDataReader rows, HashSet<string> active)
    {
        var (settings, scope) = registration;
        if (settings.DataDirectory != root || string.IsNullOrWhiteSpace(scope)) throw new InvalidDataException();
        var path = Path.Combine(root, "workloads.json");
        var stamp = JournalIdentity(path);
        if (new FileInfo(path).Length > 16777216) throw new InvalidDataException();
        var definitions = JsonSerializer.Deserialize<ProcessDefinitionDto[]>(File.ReadAllBytes(path),
            RelaxKonOsJsonOptions.Default) ?? throw new InvalidDataException();
        if (definitions.Any(d => d == null || string.IsNullOrWhiteSpace(d.Id))) throw new InvalidDataException();
        var byId = definitions.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var boot = BootId().ToString("N");
        do
        {
            if (!byId.TryGetValue(rows.GetString(0), out var definition) ||
                rows[1] is not string run || !Guid.TryParseExact(run, "N", out var id) || id == Guid.Empty ||
                rows[2] is not string recorded || recorded != boot || rows[3] is not long pid ||
                pid is <= 1 or > int.MaxValue || rows[4] is not string observed || observed != executor ||
                rows[5] is not byte[] intent || rows[6] is not byte[] proof || rows.GetString(7) != "running" ||
                rows[8] is not 0L || !rows.IsDBNull(9)) throw new InvalidDataException();
            var key = RunKey(settings.SharedSecret, run, definition);
            if (!CryptographicOperations.FixedTimeEquals(intent, Proof(key, "intent:" + boot)) ||
                !CryptographicOperations.FixedTimeEquals(proof, RunningProof(key, executor, (int)pid, scope)) ||
                !WorkloadHost.IsHeld(root, run)) throw new InvalidDataException();
            active.Add(".run-" + run);
        } while (rows.Read());
        if (JournalIdentity(path) != stamp) throw new InvalidDataException();
    }

    private static void VerifySidecars(string root)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            var name = Path.GetFileName(entry);
            if (OperatingSystem.IsWindows()) name = name.ToLowerInvariant();
            if (name is "workload-runs.db-wal" or "workload-runs.db-shm" or
                "script-claims.db-wal" or "script-claims.db-shm") throw new InvalidDataException();
            if (name is "workload-runs.db-journal" or "script-claims.db-journal") JournalIdentity(entry);
        }
    }

    private static SqliteConnection InspectJournal(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 2
        }.ToString());
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA journal_mode;";
            if (command.ExecuteScalar() is not "delete") throw new InvalidDataException();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal static void RequireSchema(SqliteCommand command, string name, string schema)
    {
        command.CommandText = "SELECT sql FROM main.sqlite_schema WHERE type='table' AND name=$name";
        command.Parameters.AddWithValue("$name", name);
        if (command.ExecuteScalar() is not string definition ||
            definition.ReplaceLineEndings() != schema.ReplaceLineEndings()) throw new InvalidDataException();
        command.Parameters.Clear();
    }
}
