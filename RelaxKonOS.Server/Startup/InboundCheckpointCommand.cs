using System.Text;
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
            args is not ["inbound-checkpoint", "export" or "verify"] ||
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
            if (!host.Environment.IsProduction() ||
                !string.Equals(host.Configuration["Server:Mode"] ?? "system", "system", StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(host.Configuration["Observability:InstanceId"], "D", out var id) || id == Guid.Empty)
                return 66;
            host.Services.AddHostDataProtection().DisableAutomaticKeyGeneration();
            using var app = host.Build();
            var store = new ProxyServerStore(new ProxyPlatformPaths(host.Configuration),
                app.Services.GetRequiredService<IDataProtectionProvider>(), id);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return await ExecuteAsync(store, args[1], Console.OpenStandardInput(), Console.OpenStandardOutput(), timeout.Token);
        }
        catch (Exception) { return 66; }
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
