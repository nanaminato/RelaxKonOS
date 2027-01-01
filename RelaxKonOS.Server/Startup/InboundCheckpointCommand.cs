using System.Text;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Secrets;

namespace RelaxKonOS.Server.Startup;

internal static class InboundCheckpointCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() ||
            args is not ["inbound-checkpoint", "export" or "verify" or "verify-latest"] ||
            args[1] == "verify" && !Console.IsInputRedirected ||
            args[1] == "export" && !Console.IsOutputRedirected) return 64;
        try
        {
            var host = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                ContentRootPath = AppContext.BaseDirectory
            });
            host.Logging.ClearProviders();
            host.Configuration.AddJsonFile("appsettings.host.json", optional: !OperatingSystem.IsWindows(), reloadOnChange: false);
            if (args[1] == "verify-latest")
                return await AllowStartupAsync(host.Configuration, host.Environment, requireSource: true) ? 0 : 66;
            if (!TryGetIdentity(host.Configuration, host.Environment, out var id)) return 66;
            host.Services.AddHostDataProtection().DisableAutomaticKeyGeneration();
            using var app = host.Build();
            var store = new ProxyServerStore(new ProxyPlatformPaths(host.Configuration),
                app.Services.GetRequiredService<IDataProtectionProvider>(), id);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return await ExecuteAsync(store, args[1], Console.OpenStandardInput(), Console.OpenStandardOutput(), timeout.Token);
        }
        catch (Exception) { return 66; }
    }

    // Only the recovery operator may supply this value, independently of
    // restored appsettings. An explicitly empty or malformed value must fail.
    internal static async Task<bool> AllowStartupAsync(IConfiguration configuration, IHostEnvironment environment,
        bool requireSource = false)
    {
        var expected = Environment.GetEnvironmentVariable("RELAXKONOS_INBOUND_RECOVERY_CHECKPOINT");
        var url = Environment.GetEnvironmentVariable("RELAXKONOS_INBOUND_RECOVERY_URL");
        var pin = Environment.GetEnvironmentVariable("RELAXKONOS_INBOUND_RECOVERY_TLS_SHA256");
        var ca = Environment.GetEnvironmentVariable("RELAXKONOS_INBOUND_RECOVERY_CA_DER");
        try
        {
            var supplied = url != null || pin != null || ca != null || expected != null;
            WindowsInboundRecovery.Source? policy = null;
            if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
            {
                if (supplied) return false;
                policy = WindowsInboundRecovery.Read();
                if (policy is null) return !requireSource;
                (_, expected, url, pin, ca) = policy;
            }
            else if (!supplied) return !requireSource;
            if (!TryGetIdentity(configuration, environment, out var id) ||
                policy != null && policy.Instance != id) return false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            if (requireSource || url != null || pin != null || ca != null)
            {
                if (expected != null || url == null || pin == null) return false;
                expected = await InboundCheckpointSource.ReadAsync(url, pin, ca, id, timeout.Token);
            }
            if (!InboundCheckpointSource.IsReference(expected)) return false;
            // Never let a recovery check initialize the normal host key ring.
            var services = new ServiceCollection().AddLogging();
            services.AddHostDataProtection().DisableAutomaticKeyGeneration();
            using var provider = services.BuildServiceProvider();
            var store = new ProxyServerStore(new ProxyPlatformPaths(configuration),
                provider.GetRequiredService<IDataProtectionProvider>(), id);
            var current = await store.RecoveryCheckpointAsync(timeout.Token);
            return expected == current &&
                (policy is null || OperatingSystem.IsWindows() && policy == WindowsInboundRecovery.Read()) &&
                !timeout.IsCancellationRequested;
        }
        catch (Exception) { return false; }
    }

    private static bool TryGetIdentity(IConfiguration configuration, IHostEnvironment environment, out Guid id)
    {
        return Guid.TryParseExact(configuration["Observability:InstanceId"], "D", out id) && id != Guid.Empty &&
            environment.IsProduction() &&
            string.Equals(configuration["Server:Mode"] ?? "system", "system", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<int> ExecuteAsync(ProxyServerStore store, string action, Stream input,
        Stream output, CancellationToken ct)
    {
        if (action is not ("verify" or "export")) return 64;
        try
        {
            var line = new byte[ProxyServerStore.CheckpointPrefix.Length + 64 + 2];
            if (action == "verify" &&
                await input.ReadAtLeastAsync(line, line.Length, throwOnEndOfStream: false, ct) != line.Length - 1)
                return 66;
            var value = Encoding.ASCII.GetBytes(await store.RecoveryCheckpointAsync(ct) + "\n");
            if (action == "export")
            {
                await output.WriteAsync(value, ct);
                return 0;
            }
            return value.AsSpan().SequenceEqual(line.AsSpan(0, line.Length - 1)) ? 0 : 66;
        }
        catch (Exception) { return 66; }
    }
}
