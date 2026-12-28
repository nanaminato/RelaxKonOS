using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.ProcessGuardian;
using static RelaxKonOS.Guardian.Agent.WorkloadJournal;

namespace RelaxKonOS.Guardian.Agent;

// Keep the actual child handle and both pipes in one process for the entire run.
// The Agent never opens a process by a PID read from disk.
internal sealed class WorkloadHost(Reservation ticket)
{
    private readonly ConcurrentQueue<GuardianLogEntryDto> _logs = new();
    private int _dirty;

    internal static async Task LaunchAsync(Reservation ticket, CancellationToken ct)
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException();
        var start = WorkloadSupervisor.CreateBaseStartInfo(path, AppContext.BaseDirectory);
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = start.RedirectStandardError = false;
        start.CreateNoWindow = true;
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(WorkloadHost).Assembly.Location);
        start.ArgumentList.Add("--workload-host");
        using var host = Process.Start(start) ?? throw new IOException();
        using var input = host.StandardInput;
        await JsonSerializer.SerializeAsync(input.BaseStream, ticket, cancellationToken: ct);
    }

    private static string LockPath(string root, string run) => Path.Combine(root, ".run-" + run);

    internal static bool HasRunFile(string root, string run)
    {
        try { File.GetAttributes(LockPath(root, run)); return true; }
        catch (FileNotFoundException) { return false; }
    }

    internal static bool IsHeld(string root, string run)
    {
        try
        {
            using var handle = File.Open(LockPath(root, run), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return true; }
    }

    internal static async Task RunAsync()
    {
        try
        {
            var ticket = await JsonSerializer.DeserializeAsync<Reservation>(Console.OpenStandardInput());
            if (ticket == null || !Guid.TryParseExact(ticket.Run, "N", out _)) return;
            var path = LockPath(ticket.Root, ticket.Run);
            using var db = Open(ticket.Root);
            using var handle = Claim(db, ticket, path);
            if (handle == null) return;
            await new WorkloadHost(ticket).SuperviseAsync(db, handle);
            handle.Dispose();
            File.Delete(path);
        }
        catch (Exception e) when (Failed(e) || e is InvalidOperationException)
        {
            // Never echo the ticket, arguments or private paths to inherited output.
            Environment.ExitCode = 1;
        }
    }

    // Never create the run file for a cancelled ticket. The controller
    // checks for this file under the same SQLite write lock before revoking.
    private static FileStream? Claim(SqliteConnection db, Reservation ticket, string path)
    {
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        if (!TryClaim(cmd, ticket)) return null;
        var handle = File.Open(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try { tx.Commit(); return handle; }
        catch { handle.Dispose(); throw; }
    }

    private async Task SuperviseAsync(SqliteConnection db, FileStream handle)
    {
        using var shutdown = new CancellationTokenSource();
        using var signal = OperatingSystem.IsLinux() ? PosixSignalRegistration.Create(
            PosixSignal.SIGTERM, context => { context.Cancel = true; shutdown.Cancel(); }) : null;
        using var cmd = db.CreateCommand();
        cmd.Parameters.AddWithValue("$run", ticket.Run);

        var definition = ticket.Definition;
        Process? child = null;
        try
        {
            LinuxUserWorkloadRecovery.BindGroup(ticket, handle);
            if (!shutdown.IsCancellationRequested && WorkloadSupervisor.ValidateStableRunAsIdentity(definition, out _) &&
                WorkloadSupervisor.CreateStartInfo(definition, out _) is { } start)
                child = Process.Start(start);
        }
        catch (Exception ex) when (Failed(ex) || ex is InvalidOperationException) { }
        if (child == null)
        {
            Publish(null, null, -1);
            return;
        }

        using (child)
        {
            try
            {
                var stdout = CaptureAsync(child.StandardOutput, "stdout");
                var stderr = CaptureAsync(child.StandardError, "stderr");
                var exited = child.WaitForExitAsync();
                string? observed = null;
                while (!child.HasExited)
                {
                    cmd.CommandText = "SELECT executor,stop FROM supervisor,runs WHERE run=$run";
                    string executor;
                    bool stop;
                    using (var row = cmd.ExecuteReader())
                    {
                        if (!row.Read()) throw new InvalidDataException();
                        executor = row.GetString(0);
                        stop = row.GetBoolean(1);
                    }
                    if (stop || shutdown.IsCancellationRequested)
                    {
                        if (OperatingSystem.IsWindows() && child.CloseMainWindow())
                            await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(definition.StopTimeoutSeconds)));
                        if (!child.HasExited) child.Kill(entireProcessTree: true);
                        break;
                    }
                    if (executor != observed || Volatile.Read(ref _dirty) != 0)
                    {
                        Publish(executor, child.Id, null);
                        observed = executor;
                    }
                    await Task.WhenAny(exited, Task.Delay(250));
                }
                await exited;
                await Task.WhenAny(Task.WhenAll(stdout, stderr), Task.Delay(1500));
                Publish(null, child.Id, child.ExitCode);
            }
            finally
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
            }
        }

        void Publish(string? executor, int? pid, int? exit)
        {
            var finished = exit != null;
            cmd.CommandText = """
                UPDATE runs SET state=$state,pid=$pid,observed=$observer,exit_code=$exit,proof=$proof,
                    logs=COALESCE($logs,logs) WHERE run=$run AND state IN ('starting','running')
                """;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$run", ticket.Run);
            cmd.Parameters.AddWithValue("$state", finished ? "finished" : "running");
            cmd.Parameters.AddWithValue("$pid", (object?)pid ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$observer", (object?)executor ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$exit", (object?)exit ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$proof", finished
                ? Proof(ticket.Key, $"finished:{exit}")
                : RunningProof(ticket.Key, executor!, pid!.Value, LaunchScope()));
            cmd.Parameters.AddWithValue("$logs", Interlocked.Exchange(ref _dirty, 0) != 0
                ? EncryptLogs(ticket.Key, _logs.ToArray()) : DBNull.Value);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidDataException();
        }
    }

    private async Task CaptureAsync(StreamReader reader, string stream)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                _logs.Enqueue(new(DateTimeOffset.UtcNow, stream, WorkloadSupervisor.SanitizeLogLine(line)));
                while (_logs.Count > 500) _logs.TryDequeue(out _);
                Volatile.Write(ref _dirty, 1);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }
}
