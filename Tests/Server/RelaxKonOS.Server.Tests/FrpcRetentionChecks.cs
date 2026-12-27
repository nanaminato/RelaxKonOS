using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Tunnels;

internal static class FrpcRetentionChecks
{
    internal static async Task RunAsync(string root, string connection, Action<bool> checkCli)
    {
        var platform = Path.GetDirectoryName(root)!;
        var path = Path.Combine(root, "relaxkonos.db");
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Storage:DatabasePath"] = path;
        await using var app = builder.Build();
        var context = ServerModuleContext.Create(app.Configuration, app.Environment, "sqlite");
        IServerModuleDeactivationGuard guard = new TunnelsModule();
        var selection = new ComponentRemovalCommand(platform, "frp", true);
        using var db = new SqliteConnection(connection);
        db.Open();
        using var command = db.CreateCommand();
        void Run(string sql)
        {
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        async Task Check(bool settled)
        {
            var disabled = await guard.InspectDisabledStartupAsync(app.Services, context, default);
            var live = await guard.InspectOrphanedWorkAsync(app.Services, context, default);
            TestAssert.Assert((disabled.Count == 0) == settled && (live.Count == 0) == settled &&
                (settled || disabled is [{ ModuleId: TunnelsModule.ModuleId, RecoveryRequired: true }]) &&
                ManagedComponentCleanup.CanBegin(selection, null!) == settled &&
                ManagedComponentCleanup.CanBegin(selection with { InspectOnly = false }, null!) == settled &&
                ManagedComponentCleanup.CanBegin(selection with { Components = "nginx" }, null!) &&
                UninstallPlanCoordinator.ReviewPlatformPurge(root).CanExecute == settled,
                "FRPC module, component and platform checks disagreed.");
            checkCli(settled);
        }

        await Check(true);
        await using (var storage = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
            .UseSqlite(connection).Options))
            await new FrpcAccessStore(storage, TimeProvider.System).ProvisionAsync(default);
        Run("""
            INSERT INTO frpc_publications VALUES('op','principal','expired',0,'target','deleted','hash',1,'Pending');
            """);
        await Check(false);
        foreach (var state in new[] { "Verified", "Restored", "Rejected", "Ready" })
        {
            Run($"UPDATE frpc_publications SET State='{state}'");
            TestAssert.Assert(PurgeSafety.FrpcSettled(path, false), "Settled FRPC ledger blocked deactivation.");
        }
        await Check(true);
        Run("ALTER TABLE frpc_publications RENAME TO saved");
        await Check(false);
        Run("CREATE VIEW frpc_publications AS SELECT 'Verified' AS State");
        await Check(false);
        Run("DROP VIEW frpc_publications; CREATE TABLE Frpc_Publications(State TEXT)");
        await Check(false);
        Run("DROP TABLE Frpc_Publications; CREATE TABLE frpc_publications(State TEXT COLLATE NOCASE)");
        foreach (var value in new[] { "NULL", "'verified'", "'Unknown'", "x'5665726966696564'" })
        {
            Run($"DELETE FROM frpc_publications; INSERT INTO frpc_publications VALUES({value})");
            TestAssert.Assert(!PurgeSafety.FrpcSettled(path, false) && !PurgeSafety.InspectDatabase(root).Settled,
                "An unknown publication state authorized removal.");
        }
        Run("DROP TABLE frpc_publications; ALTER TABLE saved RENAME TO frpc_publications; DELETE FROM frpc_publications");
        Run("INSERT INTO tunnel_secrets VALUES('orphan','missing','token','private-sentinel',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)");
        var protectedPlan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!protectedPlan.CanExecute && protectedPlan.Blockers is [{ ResourceId: "tunnels.definitions" }]
            && !JsonSerializer.Serialize(protectedPlan).Contains("private-sentinel") &&
            ManagedComponentCleanup.CanBegin(selection, null!), "Unbound tunnel credential was lost, disclosed or blocked retention.");
        checkCli(false);
        Run("DELETE FROM tunnel_secrets WHERE ProtectedValue='private-sentinel'");
        foreach (var relative in new[] { "server/tunnels/frp", "server/tunnels/recovery", "server/runtimes/frp/frps",
            "privileged-runtimes/frp", "runtimes/frp" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(platform, relative)).FullName;
            var clean = UninstallPlanCoordinator.ReviewPlatformPurge(root);
            var marker = Path.Combine(directory, "private-sentinel");
            await File.WriteAllTextAsync(marker, "secret");
            var withFiles = UninstallPlanCoordinator.ReviewPlatformPurge(root);
            TestAssert.Assert(clean.CanExecute && !withFiles.CanExecute && withFiles.Blockers is [{ ResourceId: "tunnels.storage" }]
                && !JsonSerializer.Serialize(withFiles).Contains("private-sentinel"), "Unprotected FRPC directory.");
            checkCli(false);
            File.Delete(marker);
            Directory.Delete(directory);
            TestAssert.Assert(UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision != clean.PlanRevision,
                "A removed FRP directory retained the original review revision.");
        }
        await Check(true);
        Console.WriteLine("PASS FRPC receipts, module deactivation, component cleanup, credentials and directory retention.");
    }
}
