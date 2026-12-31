using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule.Terminal;

switch (args)
{
    case ["database-observation-seal", ..]:
        Environment.ExitCode = args.Length == 1 && Console.IsInputRedirected && Console.IsOutputRedirected
            ? DatabaseProfiles.Seal(Console.OpenStandardInput(), Console.Out) : 64;
        return;
    case ["coordinate-user-uninstall" or "coordinate-system-uninstall" or "resume-system-uninstall" or "resume-user-uninstall", ..]:
        var systemUninstall = args[0] is "coordinate-system-uninstall" or "resume-system-uninstall";
        ServerInstallMode? uninstallMode = OperatingSystem.IsWindows()
            ? systemUninstall ? ServerInstallMode.WindowsSystem : ServerInstallMode.WindowsUser
            : OperatingSystem.IsLinux() ? systemUninstall ? ServerInstallMode.LinuxSystem : ServerInstallMode.LinuxUser : null;
        Environment.ExitCode = uninstallMode.HasValue && Console.IsInputRedirected && Console.IsOutputRedirected
            ? await PlatformUninstallDriver.RunAsync(args[1..], Console.In, Console.Out, uninstallMode.Value,
                resumePlan: args[0].StartsWith("resume-", StringComparison.Ordinal)) : 64;
        return;
    case ["postgresql-cluster" or "mysql-cluster", ..]:
        Environment.ExitCode = DatabaseClusterCommand.Run(args); return;
    case ["postgresql-transfer", ..]:
        Environment.ExitCode = PostgreSqlTransferCommand.Run(args); return;
    case ["business-transfer", ..]:
        Environment.ExitCode = BusinessTransferCommand.Run(args); return;
    case ["check-business-uninstall", var businessDirectory, var selection, "retain" or "delete"]:
        var records = new RelaxKonOS.Server.Stateless.OfflineBusinessRemoval(businessDirectory, selection, args[3] == "delete");
        var allowed = records.Inspect(false) != null && (args[3] == "retain" || records.ReviewPurge() != null);
        Console.WriteLine(allowed ? "business-check-ok" : "business-check-blocked");
        Environment.ExitCode = allowed ? 0 : 66;
        return;
    case ["check-data-purge", var directory]:
        var purge = RelaxKonOS.Server.Stateless.UninstallPlanCoordinator.CheckPlatformPurge(directory);
        Console.WriteLine(purge.Message);
        Environment.ExitCode = purge.ExitCode;
        return;
    case ["tailscale-recovery-console", var peer]:
        Environment.ExitCode = await RelaxKonOS.Server.Tailscale.TailscaleRecoveryConsole.RunAsync(peer); return;
    case ["subscription-refresh-worker"]:
        Environment.ExitCode = await WindowsSubscriptionService.RunAsync(); return;
    case ["subscription-refresh-worker", ..]:
        Environment.ExitCode = 64; return;
    case ["subscription-refresh-once", ..]:
    case ["subscription-reconcile-fetch", ..]:
    case ["subscription-reconcile-draft", ..]:
        Environment.ExitCode = await SubscriptionRefreshHost.RunAsync(args); return;
    case ["postgresql-backup-once"]:
        Environment.ExitCode = await PostgreSqlBackupHost.RunAsync(); return;
    case ["acme-account-key", ..]:
    case ["certificate-transfer", ..]:
    case ["certificate-key", ..]:
        Environment.ExitCode = await CertificateKeyCommand.RunAsync(args); return;
    case ["certificate-renewal-once"]:
        Environment.ExitCode = await CertificateRenewalHost.RunAsync(); return;
    case ["certificate-renewal-worker"]:
        Environment.ExitCode = await WindowsRenewalService.RunAsync(); return;
    case ["certificate-renewal-once" or "certificate-renewal-worker", ..]:
        Environment.ExitCode = 64; return;
    case ["guardian-watch-worker"]:
        Environment.ExitCode = await GuardianWatchHost.RunAsync(); return;
    case ["guardian-watch-worker", ..]:
        Environment.ExitCode = 64; return;
    case ["tunnel-watch-worker"]:
        Environment.ExitCode = await TunnelWatchHost.RunAsync(); return;
    case ["tunnel-watch-worker", ..]:
        Environment.ExitCode = 64; return;
    case ["docker-watch-worker"]:
        Environment.ExitCode = await DockerWatchHost.RunAsync(); return;
    case ["docker-watch-worker", ..]:
        Environment.ExitCode = 64; return;
    case ["inbound-checkpoint", ..]:
        Environment.ExitCode = await InboundCheckpointCommand.RunAsync(args); return;
    case ["proxy-expiry-worker"]:
        Environment.ExitCode = await ProxyExpiryHost.RunAsync(); return;
    case ["terminal-worker"]:
        Environment.ExitCode = await LinuxTerminalWorker.RunLocalAsync(RelaxKonOS.PrivilegedHelper.TerminalUserEnvironment.Linux); return;
    case ["mihomo-version-worker"]:
        Environment.ExitCode = await RelaxKonOS.Server.Proxy.Mihomo.MihomoVersionWorker.RunAsync(); return;
}

switch (args.FirstOrDefault())
{
    case "auth":
        Environment.ExitCode = await AuthMaintenanceCommand.RunAsync(args); return;
    case "modules":
        Environment.ExitCode = await ModuleMaintenanceCommand.RunAsync(args); return;
    case "guardian-health":
        Environment.ExitCode = await RelaxKonOS.Server.ProcessGuardian.GuardianHealthCommand.RunAsync(args); return;
}

if (!ComponentRemovalCommand.TryParse(args, out var removal))
{
    Environment.ExitCode = 64;
    return;
}

// `dotnet run` normally treats the project directory as ContentRoot, which would put every
// ContentRoot-relative runtime artifact under the checkout's data directory. Keep development
// data beside the compiled executable instead, while installed hosts retain their configured
// content root and storage locations.
var environmentName = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
    ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
    ?? Environments.Production;
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    EnvironmentName = environmentName,
    ContentRootPath = environmentName.Equals(Environments.Development, StringComparison.OrdinalIgnoreCase)
        ? AppContext.BaseDirectory
        : null,
});
var isDevelopment = environmentName.Equals(Environments.Development, StringComparison.OrdinalIgnoreCase);
// The installer writes this optional host configuration before the mode boundary is evaluated.
// It must not be possible for a later configuration provider to change an already-validated mode.
builder.Configuration.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
var personalMaintenance = OperatingSystem.IsWindows() &&
    string.Equals(builder.Configuration["Server:Mode"]?.Trim(), "user", StringComparison.OrdinalIgnoreCase);
if (removal is { InspectOnly: true })
{
    if (ModuleManagementStore.CanCleanComponents(builder.Configuration, builder.Environment.ContentRootPath) &&
        ManagedComponentCleanup.CanBegin(removal, new ProxyPlatformPaths(builder.Configuration), personalMaintenance))
        Console.WriteLine(!personalMaintenance && removal.Components.Split(',').Contains("smb", StringComparer.Ordinal)
            ? "component-check-ok smb-ledgers-empty" : "component-check-ok");
    else Environment.ExitCode = 66;
    return;
}
if (removal is null && builder.Configuration["maintenance"] is not null)
{
    Environment.ExitCode = 64;
    return;
}
if (removal is null && !await InboundCheckpointCommand.AllowStartupAsync(builder.Configuration, builder.Environment))
{
    Environment.ExitCode = 66;
    return;
}
using var moduleManagement = removal is null
    ? ModuleManagementStore.StartHost(builder.Configuration, builder.Environment.ContentRootPath)
    : ModuleManagementStore.OpenForComponentCleanup(builder.Configuration, builder.Environment.ContentRootPath);
if (moduleManagement is null ||
    removal != null && !ManagedComponentCleanup.CanBegin(removal, new ProxyPlatformPaths(builder.Configuration), personalMaintenance))
{
    Environment.ExitCode = 66;
    return;
}
var installedModules = InstalledModuleCatalog.Load(builder.Environment.ContentRootPath);
if (moduleManagement.RecoveryMode)
{
    await using var recoveryHost = await ModuleRecoveryHost.BuildAsync(builder, moduleManagement);
    await recoveryHost.RunAsync();
    return;
}
var startupStage = "selection";
var startupVerified = false;
try
{
    var serverModules = moduleManagement.Writable
        ? RelaxKonOS.Server.Startup.ServerModules.CreateManaged(moduleManagement.DesiredIds, installedModules)
        : RelaxKonOS.Server.Startup.ServerModules.Create(builder.Configuration, installedModules);
    builder.Services.AddSingleton(moduleManagement);
    builder.Services.AddSingleton<ModuleManagementExecutor>();
    builder.Services.AddHostedService(services => services.GetRequiredService<ModuleManagementExecutor>());
    builder.Services.AddSingleton(serverModules);
    builder.Services.AddHostedService<ModuleHealthMonitor>();
    builder.Services.AddHostedService<ModuleCatalogRefreshMonitor>();
    builder.Services.AddSingleton<CoreModulePrivilegeBroker>();
    builder.Services.AddHostedService(services => services.GetRequiredService<CoreModulePrivilegeBroker>());
    builder.Services.AddSingleton<ModuleHostSupervisor>();
    builder.Services.AddHostedService(services => services.GetRequiredService<ModuleHostSupervisor>());

    var eventAlertsOptions = builder.AddServerObservability(isDevelopment);
    // Deployment mode is an explicit security contract. In particular, Development must not turn a
    // system installation into User Mode or enable its in-process PAM path.
    // The ordinary-user execution backend is the same kind of decision, so it is resolved and
    // validated once, next to the mode, and passed along rather than re-read per call site.
    var userExecutionBackend = RelaxKonOS.Server.UserExecution.UserExecutionBackendResolver.Resolve(builder.Configuration, builder.Environment);
    var serverModeResolver = new ServerModeResolver(builder.Configuration, userExecutionBackend);
    builder.Services.AddSingleton<IServerModeResolver>(serverModeResolver);
    using var kestrelCertificates = builder.ConfigureHostListeners(serverModeResolver);

    // Persisted host secrets must survive upgrades that change the content root.
    builder.Services.AddHostDataProtection();
    builder.AddProxyRuntimeServices();
    var forwardedHeaders = builder.AddServerAuthentication();
    builder.AddDeploymentServices();
    var (linuxPamTransport, privilegedHelperOptions) = builder.AddHostIdentity(serverModeResolver, userExecutionBackend);
    builder.AddHostServices(kestrelCertificates);
    // 持久化仓储：按 Storage:Provider 选择 sqlite（EF Core + SQLite，默认）或 memory（内存，开发回退）。
    // User / Workspace（身份与会话归属）/ Device 持久化；Workspace 配置由注册表持久化。
    // 详见 docs/RelaxKonOS.Storage.md。
    builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
    var storageOpts = builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
    var storageProvider = StorageOptions.ResolveProvider(storageOpts.Provider);

    using var identityHostLock = storageProvider == "sqlite"
        ? StorageStartup.AcquireIdentityHostLock(Path.Combine(builder.Environment.ContentRootPath, storageOpts.DatabasePath)) : null;
    builder.AddServerStorage(storageOpts, storageProvider);
    builder.AddWorkspaceServices();
    // Modules register after the storage provider is resolved: a module whose persistence exists for
    // one provider only must be able to say so without duplicating the "default is sqlite" rule.
    var serverModuleContext = ServerModuleContext.Create(builder.Configuration, builder.Environment, storageProvider);
    // The module inventory route reads the same snapshot the gate uses, so both answer with one source.
    builder.Services.AddSingleton(serverModuleContext);
    startupStage = "configuration";
    serverModules.ConfigureServices(builder, serverModuleContext, moduleManagement.EffectivePolicies);

    if (removal is not null && !personalMaintenance && removal.Components.Split(',').Contains("smb", StringComparer.Ordinal))
    {
        if (OperatingSystem.IsLinux())
            builder.Services.AddTransient<ISmbCleanupInspection>(_ => new LinuxSmbCleanupInspection(removal.DataRoot));
        if (OperatingSystem.IsWindows())
            builder.Services.AddTransient<ISmbCleanupInspection>(_ => new WindowsSmbCleanupInspection(removal.DataRoot));
    }

    startupStage = "build";
    var app = builder.Build();
    if (removal is not null)
    {
        await app.RunMaintenanceAsync(builder, serverModeResolver, removal);
        return;
    }
    app.Logger.LogInformation("Authentication configuration loaded. ServerMode={ServerMode} LinuxPamTransport={LinuxPamTransport} PrivilegedHelperPathConfigured={PrivilegedHelperPathConfigured} UserExecutionBackend={UserExecutionBackend}",
        serverModeResolver.Mode, linuxPamTransport, !string.IsNullOrWhiteSpace(builder.Configuration["PrivilegedHelper:HelperPath"]), userExecutionBackend);
    IdentityServiceRegistration.ReportUserExecutionBackend(app.Logger, userExecutionBackend, serverModeResolver.Mode, privilegedHelperOptions);
    IdentityServiceRegistration.ReportPrivilegedTransport(app.Logger, serverModeResolver, privilegedHelperOptions);
    app.Logger.LogInformation("Server modules enabled: {ServerModules}", serverModules.Describe());
    // A disabled module must not leave durable work unresolved. This runs before the request pipeline and
    // before any hosted service starts, so the operator sees the reason instead of a half-working server
    // that never reconciles an interrupted operation.
    startupStage = "deactivation";
    await serverModules.ValidateDeactivationAsync(app.Services, serverModuleContext, app.Lifetime.ApplicationStopping);
    // The sweep only decides when an idle module may be released; nothing is loaded here.
    if (app.Services.GetService<ModuleResidencyCoordinator>() is { } moduleResidency)
    {
        app.Logger.LogInformation("Server module residency: {ModuleResidency}", moduleResidency.DescribeSettings());
        moduleResidency.Start(app.Lifetime.ApplicationStopping);
    }
    if (eventAlertsOptions.Enabled)
        app.Services.GetRequiredService<RelaxKonOS.Server.Hubs.EventAlertNotificationHub>().Attach();

    app.UseServerRequestObservation(forwardedHeaders);
    startupStage = "storage";
    await app.InitializeServerStorageAsync(storageProvider);
    startupStage = "mapping";
    app.MapServerApplication(eventAlertsOptions, serverModuleContext);
    // Only acknowledge a pending set after startup validation, storage initialization and mapping.
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        moduleManagement.VerifyStartup(serverModules.EnabledIds);
        try
        {
            ModulePackageOperationStore.VerifyStartup(app.Environment.ContentRootPath,
                InstalledModuleStore.Read(app.Environment.ContentRootPath), moduleManagement.ProcessGeneration, DateTimeOffset.UtcNow);
        }
        catch (Exception exception)
        {
            // A package-operation receipt is durable evidence, not a reason to present a healthy host
            // as failed. Leave the pending intent for the next startup and keep the failure observable.
            app.Logger.LogWarning(exception, "Module package operation verification was unavailable.");
        }
        ModulePackageStartupGuard.Complete(app.Environment.ContentRootPath);
        startupVerified = true;
    });
    startupStage = "host";
    using var personalStop = OperatingSystem.IsWindows() &&
        serverModeResolver.Mode == RelaxKonOS.Protocol.Common.ServerMode.User
        ? new WindowsPersonalStop(app.Lifetime) : null;
    app.Run();
}
catch
{
    if (removal is null && !startupVerified)
    {
        try { moduleManagement.RecordStartupFailure(startupStage); }
        catch { Console.Error.WriteLine("module-startup-failure-record-unavailable"); }
    }
    throw;
}
