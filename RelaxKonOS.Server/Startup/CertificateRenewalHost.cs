using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.WebServer;

namespace RelaxKonOS.Server.Startup;

/// <summary>One scheduled pass while Core is offline. The same host lock covers module selection,
/// scan admission, CA requests, durable receipts and disposal. Never starts a management listener.</summary>
internal static class CertificateRenewalHost
{
    internal static Task<int> RunAsync() => OperatingSystem.IsLinux()
        ? RunPassAsync(Directory.GetCurrentDirectory(), dedicatedService: false, default)
        : Task.FromResult(64);

    internal static async Task<int> RunPassAsync(string root, bool dedicatedService, CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        ModuleManagementStore.OfflineOwnership? ownership;
        try { ownership = ModuleManagementStore.AcquireOfflineOwnership(root); }
        catch (InvalidDataException) { return 78; }
        using var exclusive = ownership;
        if (ownership is null)
        {
            Console.WriteLine("certificate.renewal_owner_busy");
            return 0;
        }
        // The Windows scheduler stays alive while Core owns the lock. Create a
        // fresh, listener-free application only for an admitted offline pass.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = root, Args = [], EnvironmentName = dedicatedService ? Environments.Production : null
        });
        var config = builder.Configuration;
        using var lifetime = (IDisposable)config;
        if (dedicatedService)
        {
            // No host transport secrets, process overrides or user-provided settings.
            config.Sources.Clear();
            config.AddJsonFile("appsettings.renewal.json", optional: false, reloadOnChange: false);
            if (!WindowsRenewalService.ValidConfiguration(root, config)) return 64;
        }
        else config.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
        var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
        if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System || !mode.Supports(ServerHostFeature.Certificates)
            || config["Storage:Provider"] != "sqlite") return 64;
        if (!ownership.AllowsExecution(config, ServerModules.CertificatesId))
        {
            Console.WriteLine("certificate.renewal_not_enabled");
            return 0;
        }

        var runs = new CertificateRenewalRunRepository(builder.Environment, offline: true);
        DateTimeOffset? next;
        try { next = await runs.NextScanAsync(stopping); }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentOutOfRangeException) { return 78; }
        if (next > DateTimeOffset.UtcNow)
        {
            Console.WriteLine("certificate.renewal_not_due");
            return 0;
        }
        // Leave interrupted orders, package reconciliation and pending TLS recovery to Core.
        if (!await CertificateOperationStore.CanRunOfflineAsync(builder.Environment, config))
            return 75;
        if (InstalledModuleCatalog.Load(root).Any(module => module.Id == ServerModules.CertificatesId))
            return 78;
        var modules = ServerModules.CreateManaged(new HashSet<string> { ServerModules.CertificatesId });
        if (modules.FindMissingExecutionPackage() is not null) return 78;
        var context = ServerModuleContext.Create(config, builder.Environment, "sqlite");
        var services = builder.Services;
        services.AddHostDataProtection().DisableAutomaticKeyGeneration();
        services.AddSingleton(config.GetSection("Certificate").Get<CertificateOptions>() ?? new());
        services.AddSingleton<KestrelCertificateRegistry>();
        services.AddSingleton<FileHttp01ChallengeStore>();
        services.AddSingleton<CertificateMetadataRepository>();
        services.AddSingleton<ICertificateStore, FileCertificateStore>();
        services.AddSingleton<CertificateDeploymentRepository>();
        services.AddSingleton<KestrelCertificateStartupService>();
        services.AddSingleton<IHostPrivilegeService, HostPrivilegeService>();
        services.AddSingleton<HostOperationJournal>();
        modules.ConfigureServices(builder, context);
        services.Replace(ServiceDescriptor.Singleton(runs));

        await using var app = builder.Build();
        var provider = app.Services;
        var store = provider.GetRequiredService<CertificateOperationStore>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        budget.CancelAfter(TimeSpan.FromMinutes(8));
        var token = budget.Token;
        try
        {
            await provider.GetRequiredService<KestrelCertificateStartupService>().StartAsync(token);
            await store.StartAsync(token);
            var worker = ActivatorUtilities.CreateInstance<CertificateRenewalWorker>(provider);
            using (worker) await worker.RunDueScanAsync(token);
            // Scan completion indicates admission. The executor still owns each renewal until
            // it has recorded its outcome and released its work lease.
            while (store.HasResponsibility) await Task.Delay(200, token);
            Console.WriteLine("certificate.renewal_scan_completed");
            return 0;
        }
        catch (InvalidDataException)
        {
            Console.WriteLine("certificate.renewal_unverified");
            return 75;
        }
        finally
        {
            await store.StopAsync(CancellationToken.None);
        }
    }
}
