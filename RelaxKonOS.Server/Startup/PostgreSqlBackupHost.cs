using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.ServerModule.Database.Contracts;

namespace RelaxKonOS.Server.Startup;

/// <summary>Run only an already granted backup. Do not start HTTP, recover pending
/// installations or accept new maintenance policies while Core is offline.</summary>
internal static class PostgreSqlBackupHost
{
    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsLinux()) return 64;
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
        var root = builder.Environment.ContentRootPath;
        var config = builder.Configuration;
        var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
        if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System ||
            !mode.Supports(ServerHostFeature.PrivilegedOperations) || config["Storage:Provider"] != "sqlite") return 64;

        ModuleManagementStore.OfflineOwnership? ownership;
        try { ownership = ModuleManagementStore.AcquireOfflineOwnership(root); }
        catch (InvalidDataException) { return 78; }
        using var exclusive = ownership;
        if (ownership is null)
        {
            Console.WriteLine("database.backup_owner_busy");
            return 0;
        }
        if (!ownership.AllowsExecution(config, ServerModules.DatabaseId))
        {
            Console.WriteLine("database.backup_not_enabled");
            return 0;
        }
        if (InstalledModuleCatalog.Load(root).Any(module => module.Id == ServerModules.DatabaseId) ||
            ServerModules.CreateManaged(new HashSet<string> { ServerModules.DatabaseId }).FindMissingExecutionPackage() is not null)
            return 78;

        var helper = config.GetSection("PrivilegedHelper").Get<PrivilegedHelperOptions>();
        if (helper is null || !Path.IsPathFullyQualified(helper.SocketPath) ||
            config["Storage:DatabasePath"] is not { } dbPath || !Path.IsPathFullyQualified(dbPath) ||
            !File.Exists(dbPath) || (File.GetAttributes(dbPath) & FileAttributes.ReparsePoint) != 0) return 78;
        var connection = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite };
        builder.AddServerObservability(isDevelopment: false, includeEventAlerts: false);
        var services = builder.Services;
        services.AddDbContext<RelaxKonOsDbContext>(options => options.UseSqlite(connection.ToString()));
        services.AddHostDataProtection().DisableAutomaticKeyGeneration();
        services.AddSingleton(helper);
        services.AddSingleton<IPrivilegedOperationTransport, UnixSocketPrivilegedOperationTransport>();
        services.AddSingleton<PostgreSqlComponentAdapter>();
        services.AddSingleton<PostgreSqlCredentialStore>();
        services.AddSingleton<IInstallationService, PostgreSqlBackupAutomationInstallationService>();
        services.AddSingleton<InstallationOperationStore>();
        services.AddSingleton<InstallationCoordinator>();
        services.AddSingleton(sp => new PostgreSqlBackupScheduleHost(
            sp.GetRequiredService<IPrivilegedOperationTransport>(), sp.GetRequiredService<InstallationCoordinator>(),
            sp.GetRequiredService<IServiceScopeFactory>(), offline: true));

        await using var app = builder.Build();
        var provider = app.Services;
        var store = provider.GetRequiredService<InstallationOperationStore>();
        // StartAsync would otherwise run recovery for services outside this executor.
        if (store.Read().Any(e => InstallationOperationStore.Active(e.Operation))) return 75;
        var coordinator = provider.GetRequiredService<InstallationCoordinator>();
        var host = provider.GetRequiredService<PostgreSqlBackupScheduleHost>();
        await coordinator.StartAsync(default);
        InstallationOperationDto? accepted;
        try
        {
            using var scheduler = new PostgreSqlBackupScheduler(host, provider.GetRequiredService<ILogger<PostgreSqlBackupScheduler>>());
            accepted = await scheduler.TickAsync(default);
        }
        catch (PostgreSqlBackupHostUnavailableException)
        {
            Console.WriteLine("database.backup_unverified");
            return 75;
        }
        finally { await coordinator.StopAsync(default); }
        if (accepted == null)
        {
            Console.WriteLine("database.backup_not_due");
            return 0;
        }

        return await VerifyAcceptedAsync(host, provider.GetRequiredService<IServiceScopeFactory>(), accepted.OperationId);
    }

    internal static async Task<int> VerifyAcceptedAsync(PostgreSqlBackupScheduleHost host,
        IServiceScopeFactory scopes, Guid operationId)
    {
        bool verified;
        try
        {
            await host.ReadDueSlotAsync(default);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>();
            verified = await new PostgreSqlBackupClaimLedger(db).IsCompletedAsync(operationId, default);
        }
        catch (Exception error) when (error is PostgreSqlBackupHostUnavailableException or System.Data.Common.DbException)
        {
            verified = false;
        }
        Console.WriteLine(verified ? "database.backup_verified" : "database.backup_unverified");
        return verified ? 0 : 75;
    }
}
