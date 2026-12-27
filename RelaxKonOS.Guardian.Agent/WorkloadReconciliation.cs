using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.Guardian.Agent;

internal sealed partial class WorkloadJournal
{
    private const string Unit = "relaxkonos-guardian.service";
    private const string Group = "/system.slice/" + Unit;
    private const string Cgroups = "/sys/fs/cgroup";

    [DllImport("libc")]
    private static extern uint geteuid();

    // A PID is meaningful only within the original namespace. The system service
    // and its workload host attest their own group, never one supplied by a client.
    private static string SystemScope()
    {
        var pid = new FileInfo("/proc/self/ns/pid").LinkTarget;
        var group = new FileInfo("/proc/self/ns/cgroup").LinkTarget;
        if (string.IsNullOrEmpty(pid) || string.IsNullOrEmpty(group)) throw new InvalidDataException();
        return $"{pid}:{group}:{Group}";
    }

    internal static string LaunchScope()
    {
        if (OperatingSystem.IsWindows()) return WindowsWorkloadRecovery.LaunchScope.Value;
        if (LinuxUserWorkloadRecovery.Installed) return LinuxUserWorkloadRecovery.LaunchScope.Value;
        if (!OperatingSystem.IsLinux() || geteuid() != 0) return "";
        try
        {
            return File.ReadAllText("/proc/self/cgroup").TrimEnd() == "0::" + Group ? SystemScope() : "";
        }
        catch (Exception ex) when (Failed(ex)) { return ""; }
    }

    internal static byte[] RunningProof(byte[] key, string executor, int pid, string scope) =>
        Proof(key, FormattableString.Invariant($"running:{executor}:{pid}:{scope}"));

    private static GuardianAgentOptions InstalledOptions()
    {
        const string environment = "/etc/relaxkonos/guardian.env";
        const string unit = "/etc/systemd/system/" + Unit;
        var root = Directory.GetParent(AppContext.BaseDirectory.TrimEnd('/'))?.FullName
            ?? throw new InvalidDataException();
        if (Environment.ProcessPath != Path.Combine(root, "program", "RelaxKonOS.Guardian.Agent"))
            throw new InvalidDataException();
        var registration = File.ReadAllLines(Path.Combine(root, "registration.sha256"));
        var bytes = File.ReadAllBytes(environment);
        if (registration.Length != 2 ||
            registration[0] != Convert.ToHexStringLower(SHA256.HashData(bytes)) ||
            registration[1] != Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(unit))))
            throw new InvalidDataException();
        // Read precisely the installed values whose digest we just checked. Never
        // source a shell file or let caller-supplied environment override the target.
        var settings = System.Text.Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('=', 2)).Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
        if (settings.GetValueOrDefault("RELAXKONOS_GUARDIAN_DATA_DIR") != root ||
            settings.GetValueOrDefault("RELAXKONOS_GUARDIAN_SERVER_SERVICE") != "relaxkonos-server.service" ||
            !settings.TryGetValue("RELAXKONOS_GUARDIAN_SHARED_SECRET", out var secret) ||
            string.IsNullOrWhiteSpace(secret)) throw new InvalidDataException();
        return new("", secret, root, false, new());
    }

    internal static int ReconcileOffline(string[] args)
    {
        string? target = null;
        if (args is ["--retire-interrupted-workload", var run, "--verified-exit-and-effects"])
        {
            if (!Guid.TryParseExact(run, "N", out var id) || id == Guid.Empty) return 64;
            target = run;
        }
        else if (args is not ["--inspect-interrupted-workloads"]) return 64;
        if (OperatingSystem.IsWindows() ? !WindowsWorkloadRecovery.Elevated() :
            !OperatingSystem.IsLinux() || (geteuid() != 0 && !LinuxUserWorkloadRecovery.Installed)) return 77;
        try
        {
            var settings = OperatingSystem.IsWindows()
                ? WindowsWorkloadRecovery.Registration().Settings
                : geteuid() == 0 ? InstalledOptions() : LinuxUserWorkloadRecovery.Registration();
            using var ownership = File.Open(Path.Combine(settings.DataDirectory, ".owner.lock"),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var journal = new WorkloadJournal(settings, new(ownership));
            var result = journal.Reconcile(target);
            Console.WriteLine(JsonSerializer.Serialize(result, RelaxKonOsJsonOptions.Default));
            return 0;
        }
        catch (Exception ex) when (Failed(ex) || ex is InvalidOperationException)
        {
            Console.Error.WriteLine("guardian.workload_unverified");
            return 66;
        }
    }

    private static void RequireStoppedGroup()
    {
        var start = new ProcessStartInfo("/usr/bin/systemctl")
        {
            ArgumentList = { "show", Unit, "--property=LoadState,ActiveState", "--no-pager" },
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        start.Environment.Clear();
        using var status = Process.Start(start) ?? throw new IOException();
        if (!status.WaitForExit(5000))
        {
            status.Kill();
            throw new IOException();
        }
        var lines = status.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (status.ExitCode != 0 || lines.Length != 2 || !lines.Contains("LoadState=loaded") ||
            !(lines.Contains("ActiveState=inactive") || lines.Contains("ActiveState=failed")))
            throw new InvalidDataException();
        // Only accept a missing unit in a readable unified hierarchy, or a
        // kernel report of zero processes across the entire service subtree.
        _ = File.GetAttributes(Cgroups + "/cgroup.controllers");
        if (Directory.EnumerateDirectories(Cgroups + "/system.slice", Unit).Any() &&
            !File.ReadAllLines(Cgroups + Group + "/cgroup.events").Contains("populated 0"))
            throw new InvalidDataException();
    }

    private string StoppedScope()
    {
        if (OperatingSystem.IsWindows()) return WindowsWorkloadRecovery.StoppedScope(options);
        if (options.UserMode) return LinuxUserWorkloadRecovery.StoppedScope(options);
        RequireStoppedGroup();
        return SystemScope();
    }

    private void RequireAbsent(int pid)
    {
        if (options.UserMode)
        {
            LinuxUserWorkloadRecovery.RequireGone(pid);
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            WindowsWorkloadRecovery.RequireAbsent(pid);
            return;
        }
        try
        {
            _ = File.GetAttributes(FormattableString.Invariant($"/proc/{pid}"));
            throw new InvalidDataException();
        }
        catch (FileNotFoundException) { }
    }

    private sealed record InterruptedRun(string Workload, string Run, int LauncherPid, bool EnabledOnBoot);

    private List<InterruptedRun> Reconcile(string? target)
    {
        if (!HasControl) throw new InvalidDataException();
        var scope = StoppedScope();
        var boot = BootId().ToString("N");
        var definitions = JsonSerializer.Deserialize<ProcessDefinitionDto[]>(
            File.ReadAllBytes(Path.Combine(options.DataDirectory, "workloads.json")), RelaxKonOsJsonOptions.Default)
            ?? throw new InvalidDataException();
        if (definitions.Any(d => d is null || string.IsNullOrWhiteSpace(d.Id))) throw new InvalidDataException();
        var byId = definitions.ToDictionary(x => x.Id, StringComparer.Ordinal);
        using var db = Open(options.DataDirectory);
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT workload,run,boot,pid,observed,intent,proof,task,generation
            FROM runs JOIN supervisor ON singleton=1
            WHERE state='running' AND ($target IS NULL OR run=$target)
            """;
        cmd.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
        var results = new List<InterruptedRun>();
        string? supervisor = null;
        using var row = cmd.ExecuteReader();
        while (row.Read())
        {
            var workload = row.GetString(0);
            var run = row.GetString(1);
            if (!byId.TryGetValue(workload, out var definition) || !Guid.TryParseExact(run, "N", out _) ||
                row.GetString(2) != boot || row.GetInt64(3) is <= 1 or > int.MaxValue ||
                !Guid.TryParseExact(row.GetString(7), "N", out _) || row.GetInt64(8) <= 0)
                throw new InvalidDataException();
            supervisor = FormattableString.Invariant($"{row.GetString(7)}:{row.GetInt64(8)}");
            var key = Key(run, definition);
            var pid = row.GetInt32(3);
            if (!CryptographicOperations.FixedTimeEquals((byte[])row[5], Proof(key, "intent:" + boot)) ||
                !CryptographicOperations.FixedTimeEquals((byte[])row[6], RunningProof(key, row.GetString(4), pid, scope)) ||
                HolderActive(run)) throw new InvalidDataException();

            RequireAbsent(pid);
            if (options.UserMode) LinuxUserWorkloadRecovery.RequireEmptyGroup(run, key, boot, scope);
            results.Add(new(workload, run, pid, definition.EnabledOnBoot));
        }
        row.Close();
        if (target != null)
        {
            if (results.Count != 1 || results[0].Run != target || !HasControl) throw new InvalidDataException();
            if (scope != StoppedScope() || HolderActive(target)) throw new InvalidDataException();
            RequireAbsent(results[0].LauncherPid);
            var at = DateTimeOffset.UtcNow.ToString("O");
            var definition = byId[results[0].Workload];
            var receiptKey = Key(target, definition);
            if (options.UserMode) LinuxUserWorkloadRecovery.RequireEmptyGroup(target, receiptKey, boot, scope);
            cmd.Parameters.AddWithValue("$at", at);
            cmd.Parameters.AddWithValue("$receipt", Proof(receiptKey, $"retired:{boot}:{supervisor}:{at}"));
            cmd.CommandText = """
                INSERT INTO retirements(run,workload,boot,supervisor_task,generation,retired_at,proof)
                    SELECT run,workload,boot,task,generation,$at,$receipt
                    FROM runs JOIN supervisor ON singleton=1 WHERE run=$target AND state='running'
                """;
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException();
            cmd.CommandText = "DELETE FROM runs WHERE run=$target AND state='running'";
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException();
        }
        tx.Commit();
        return results;
    }
}
