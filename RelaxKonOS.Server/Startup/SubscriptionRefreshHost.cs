using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

internal sealed class SubscriptionRefreshWorker(IServiceProvider root,
    IServerModeResolver mode, IProxyWorkLeaseSource leases, IHostEnvironment environment) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) || !environment.IsProduction() || mode.Mode != ServerMode.System ||
            !mode.Supports(ServerHostFeature.PrivilegedOperations)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try
            {
                var grants = SubscriptionSchedule.Read();
                if (grants.Length == 0) continue;
                using var lease = await leases.AcquireAsync(ct);
                await SubscriptionSchedule.RunAsync(root, grants, false, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { Console.WriteLine("proxy.subscription_schedule_unavailable"); }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}

internal static class SubscriptionRefreshHost
{
    // One invocation owns the same module-management lock as Core until all scopes
    // have been disposed. Do not start Kestrel, lifecycle workers or a controller.
    internal static async Task<int> RunAsync(string[] args)
    {
        if (OperatingSystem.IsLinux()) return await RunPassAsync(args, null, default);
        if (!OperatingSystem.IsWindows() ||
            args is not ["subscription-reconcile-fetch" or "subscription-reconcile-draft", _, _]) return 64;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (!new System.Security.Principal.WindowsPrincipal(identity).IsInRole(
            System.Security.Principal.WindowsBuiltInRole.Administrator)) return 64;
        return await RunPassAsync(args, AppContext.BaseDirectory, default);
    }

    internal static async Task<int> RunPassAsync(string[] args, string? serviceRoot, CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        var subscription = Guid.Empty;
        var operation = Guid.Empty;
        if (args is not ["subscription-refresh-once"] &&
            (args is not ["subscription-reconcile-fetch" or "subscription-reconcile-draft", var taskId, var opId] ||
             !Guid.TryParseExact(taskId, "D", out subscription) || subscription == Guid.Empty ||
             !Guid.TryParseExact(opId, "D", out operation) || operation == Guid.Empty)) return 64;
        var reconcile = subscription != Guid.Empty;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = serviceRoot, Args = [], EnvironmentName = serviceRoot == null ? null : Environments.Production
        });
        var config = builder.Configuration;
        using var lifetime = (IDisposable)config;
        var root = builder.Environment.ContentRootPath;
        if (serviceRoot == null)
            config.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
        else
        {
            config.Sources.Clear();
            builder.Logging.ClearProviders();
            config.AddJsonFile("appsettings.subscription.json", optional: false, reloadOnChange: false);
            if (!WindowsSubscriptionService.ValidConfiguration(root, config)) return 64;
        }
        var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
        if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System ||
            !mode.Supports(ServerHostFeature.PrivilegedOperations) || config["Storage:Provider"] != "sqlite") return 64;
        try
        {
            var ids = SubscriptionSchedule.Read();
            if (reconcile && ids.Contains(subscription)) return 78;
            if (!reconcile && ids.Length == 0)
            {
                Console.WriteLine("proxy.subscription_schedule_not_configured");
                return 0;
            }
            using var ownership = ModuleManagementStore.AcquireOfflineOwnership(root);
            if (ownership == null)
            {
                Console.WriteLine("proxy.subscription_schedule_owner_busy");
                return reconcile ? 75 : 0;
            }
            if (!ownership.AllowsExecution(config, ServerModules.ProxyId) ||
                InstalledModuleCatalog.Load(root).Any(module => module.Id == ServerModules.ProxyId) ||
                ServerModules.CreateManaged(new HashSet<string> { ServerModules.ProxyId }).FindMissingExecutionPackage() != null)
                return 78;
            if (config["Storage:DatabasePath"] is not { } file || !Path.IsPathFullyQualified(file) ||
                !File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return 78;
            var db = new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWrite };
            if (reconcile)
            {
                // Neither command initializes host services, secret protection or the downloader.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                if (args[0] == "subscription-reconcile-draft")
                {
                    await using var connection = new SqliteConnection(db.ToString());
                    await connection.OpenAsync(timeout.Token);
                    if (!await SqliteProxySubscriptionRepository.ReconcileRevokedDraftAsync(
                            connection, new ProxyPlatformPaths(config), subscription, operation,
                            () => !SubscriptionSchedule.Read().Contains(subscription), timeout.Token))
                        return 75;
                    Console.WriteLine("proxy.subscription_schedule_draft_closed");
                    return 0;
                }
                await using var context = new RelaxKonOsDbContext(
                    new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(db.ToString()).Options);
                if (!await SubscriptionSchedule.ReconcileFetchAsync(context, subscription, operation, timeout.Token))
                    return 75;
                Console.WriteLine("proxy.subscription_schedule_fetch_closed");
                return 0;
            }
            var services = builder.Services;
            services.Configure<StorageOptions>(config.GetSection("Storage"));
            services.AddDbContext<RelaxKonOsDbContext>(options => options.UseSqlite(db.ToString()));
            services.AddHostDataProtection().DisableAutomaticKeyGeneration();
            services.AddSingleton<IProxySubscriptionRepository, SqliteProxySubscriptionRepository>();
            services.AddSingleton<IProxyProfileRepository, SqliteProxyProfileRepository>();
            services.AddSingleton<IProxyPlatformPaths, ProxyPlatformPaths>();
            services.AddSingleton<IProxySettingsReader, ProxySettingsReader>();
            services.AddSingleton<IProxyControllerSecretStore, DataProtectionProxyControllerSecretStore>();
            services.AddSingleton<IProxyDiagnosticLogStore, ProxyDiagnosticLogStore>();
            services.AddSingleton<MihomoOfficialRuntimeState>();
            services.AddSingleton<MihomoPublicationStore>();
            services.AddSingleton(config.GetSection("Proxy:Mihomo:Controller").Get<MihomoControllerOptions>() ?? new());
            services.AddHttpClient<IMihomoControllerClient, MihomoControllerClient>().RemoveAllLoggers();
            services.AddScoped<IMihomoConfigurationValidator, MihomoConfigurationValidator>();
            services.AddScoped<IProxyEngine, MihomoEngine>();
            services.AddScoped<IProxyEngineRegistry, ProxyEngineRegistry>();
            services.AddScoped<IProxyConfigurationTransactionService, ProxyConfigurationTransactionService>();
            services.AddScoped<ProxySubscriptionHttpClientFactory>();
            services.AddScoped(sp => new ProxySubscriptionDownloader(
                sp.GetRequiredService<ProxySubscriptionHttpClientFactory>(), sp.GetRequiredService<IProxySettingsReader>())
                { StrictDirectOnly = true });
            services.AddScoped<SubscriptionDraftExecutor>();
            await using var app = builder.Build();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            limit.CancelAfter(TimeSpan.FromMinutes(5));
            return await SubscriptionSchedule.RunAsync(app.Services, ids, true, limit.Token) ? 0 : 75;
        }
        catch (InvalidDataException) { return 78; }
        catch (Exception)
        {
            Console.WriteLine("proxy.subscription_schedule_unavailable");
            return 75;
        }
    }
}
