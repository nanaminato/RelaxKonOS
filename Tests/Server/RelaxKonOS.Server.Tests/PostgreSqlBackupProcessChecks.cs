using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class PostgreSqlBackupProcessChecks
{
    private sealed record Attempt(Guid Instance, Guid Schedule, DateTimeOffset Due, Guid Operation, bool Offline);
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    private static RelaxKonOsDbContext Open(string root, bool create = false) => new(
        new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "claims.db"), Pooling = false,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString()).Options);

    internal static async Task WorkerAsync()
    {
        var root = Environment.CurrentDirectory;
        if (!Path.GetFileName(root).StartsWith("rk-pg-claims-", StringComparison.Ordinal)) throw new InvalidOperationException();
        await using var db = Open(root);
        await db.Database.OpenConnectionAsync();
        Console.WriteLine("ready");
        var item = JsonSerializer.Deserialize<Attempt>(await Console.In.ReadLineAsync().WaitAsync(Budget) ?? throw new EndOfStreamException())!;
        var schedule = new PostgreSqlBackupSchedule(item.Schedule, true, 1, 2, false, "16", item.Due);
        var accepted = PostgreSqlBackupHandoff.Reserve(db, item.Instance, schedule, item.Operation,
            item.Offline, TimeProvider.System, default);
        Console.WriteLine(accepted ? "accepted" : "blocked");
    }

    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("rk-pg-claims-");
        try
        {
            await using var db = Open(root.FullName, create: true);
            var ledger = new PostgreSqlBackupClaimLedger(db);
            await ledger.ProvisionAsync(default);
            var core = new Attempt(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(-3), Guid.NewGuid(), false);
            var offline = core with { Operation = Guid.NewGuid(), Offline = true };
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var count = 0;
            async Task<bool> Run(Attempt item)
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    WorkingDirectory = root.FullName, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                };
                if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                    start.ArgumentList.Add(typeof(PostgreSqlBackupProcessChecks).Assembly.Location);
                start.ArgumentList.Add("--postgresql-claim-worker");
                using var worker = Process.Start(start) ?? throw new InvalidOperationException();
                try
                {
                    if (await worker.StandardOutput.ReadLineAsync().WaitAsync(Budget) != "ready")
                        throw new Exception("Backup worker failed to open the shared ledger.");
                    if (Interlocked.Increment(ref count) == 2) ready.SetResult();
                    await ready.Task.WaitAsync(Budget);
                    await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(item));
                    var result = await worker.StandardOutput.ReadToEndAsync().WaitAsync(Budget);
                    await worker.WaitForExitAsync().WaitAsync(Budget);
                    if (worker.ExitCode != 0) throw new Exception("Backup worker failed.");
                    return result.Trim().Split('\n')[^1] switch
                    {
                        "accepted" => true, "blocked" => false, _ => throw new Exception("Missing backup worker receipt.")
                    };
                }
                finally { await DockerProcessRecoveryChecks.StopWorkerAsync(worker); }
            }

            var race = await Task.WhenAll(Run(core), Run(offline));
            if (race[0] == race[1]) throw new Exception("Expected exactly one backup owner.");
            var winner = race[0] ? core : offline;
            var next = (race[0] ? offline : core) with { Schedule = Guid.NewGuid(), Due = core.Due.AddHours(1) };
            var original = await ledger.InspectSlotAsync(core.Schedule, core.Instance, core.Due, default);
            if (original?.OperationId != winner.Operation || original.ExactDue != core.Due || await Run(next))
                throw new Exception("Exited owner lost its unresolved slot.");
            Console.WriteLine("PASS two independent PostgreSQL claim workers, one winner, pending blocks takeover after exit.");
            if (!await ledger.CompleteAsync(original, BackupClaimState.Failed, null, default))
                throw new Exception("Could not settle the test claim.");
            await db.Database.ExecuteSqlRawAsync("UPDATE db_backup_executors SET DueAtUtcTicks=DueAtUtcTicks+10000000");
            if (await Run(next)) throw new Exception("New process overwrote drifted owner.");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE db_backup_executors SET DueAtUtcTicks={core.Due.UtcTicks}");
            if (!await Run(next) || await Run(next) ||
                await ledger.InspectSlotAsync(next.Schedule, next.Instance, next.Due, default) is not { } final ||
                final.OperationId != next.Operation || final.ExactDue != next.Due ||
                final.ExecutorId != (next.Offline ? "postgresql.offline" : "postgresql.core"))
                throw new Exception("Verified handoff was not exclusive.");
            Console.WriteLine("PASS PostgreSQL cross-process owner drift blocked, restored evidence allowed one transfer and no replay.");
        }
        finally { root.Delete(true); }
    }
}
