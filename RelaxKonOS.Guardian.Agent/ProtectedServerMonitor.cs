using System.Diagnostics;
using System.Runtime.Versioning;
using System.ServiceProcess;
using Microsoft.Extensions.Logging;

namespace RelaxKonOS.Guardian.Agent;

/// <summary>
/// Monitors only the installer-declared RelaxKonOS Server service. User-managed workloads
/// never receive the elevated ability to restart a native service.
/// </summary>
internal sealed class ProtectedServerMonitor(GuardianAgentOptions options, ILogger<ProtectedServerMonitor> logger)
{
    private readonly ProtectedServerMonitorOptions _options = options.ProtectedServerMonitor;
    private readonly GuardianEventJournal _journal = new(options.DataDirectory);
    private bool? _reportedHealthy;

    private void Report(bool healthy)
    {
        if (_reportedHealthy == healthy) return;
        try
        {
            _journal.ObserveProtectedServer(healthy);
            _reportedHealthy = healthy;
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            _reportedHealthy = null;
            logger.LogWarning("Could not persist the protected Server transition.");
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (!_options.IsEnabled)
        {
            logger.LogInformation("Protected RelaxKonOS Server monitoring is not configured.");
            return;
        }

        // Installer health endpoints are restricted to loopback by GuardianAgentOptions. Permit
        // a self-signed bootstrap certificate here so the watchdog remains useful before a
        // client trust store has imported it; this handler is never used for remote traffic.
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        if (_options.HealthUrl!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var failures = 0;
        var awaitingHealth = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(_options.IntervalSeconds), cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            // A Windows maintenance operation must be able to revoke monitoring and wait out
            // an in-flight SCM restart. Hold the same handle through the entire iteration.
            using var binding = OperatingSystem.IsWindows() ? OpenWindowsBinding(options) : null;
            try
            {
                if (OperatingSystem.IsWindows() ? binding == null : Detached())
                {
                    failures = 0;
                    awaitingHealth = false;
                    _reportedHealthy = null;
                    continue;
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));
                using var response = await client.GetAsync(_options.HealthUrl!, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.IsSuccessStatusCode)
                {
                    Report(true);
                    awaitingHealth = false;
                    failures = 0;
                    continue;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "RelaxKonOS Server health probe failed.");
            }

            failures++;
            if (failures < _options.FailureThreshold) continue;
            failures = 0;
            // A service manager accepting a restart does not prove readiness.
            if (awaitingHealth) Report(false);
            var restarted = await RestartProtectedServiceAsync(cancellationToken);
            if (cancellationToken.IsCancellationRequested) break;
            awaitingHealth = true;
            if (!restarted) Report(false);
            if (restarted)
                logger.LogWarning("Restarted protected RelaxKonOS Server service {ServiceName} after failed health probes.", _options.ServiceName);
            else
                logger.LogError("Could not restart protected RelaxKonOS Server service {ServiceName}.", _options.ServiceName);
        }
    }

    internal static FileStream? OpenWindowsBinding(GuardianAgentOptions agent)
    {
        var file = Path.Combine(agent.DataDirectory, "server-monitor.enabled");
        FileStream? opened = null;
        try
        {
            if ((File.GetAttributes(agent.DataDirectory) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
            var monitor = agent.ProtectedServerMonitor;
            var expected = System.Text.Encoding.UTF8.GetBytes($"{monitor.ServiceName}\n{monitor.HealthUrl}\n");
            opened = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (opened.Length != expected.Length) return null;
            var actual = new byte[expected.Length];
            opened.ReadExactly(actual);
            if (!actual.AsSpan().SequenceEqual(expected)) return null;
            var binding = opened;
            opened = null;
            return binding;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Missing, inaccessible and partially published bindings all suspend only the watchdog.
            return null;
        }
        finally { opened?.Dispose(); }
    }

    // The root installer marks the Agent detached before intentionally stopping Core.
    // Watchdog actions stay suspended across reboot until authenticated reattachment.
    private static bool Detached() => OperatingSystem.IsLinux() && File.Exists("/etc/relaxkonos/guardian.detached");

    private async Task<bool> RestartProtectedServiceAsync(CancellationToken cancellationToken)
    {
        if (Detached()) return false;
        return OperatingSystem.IsWindows()
            ? await RestartWindowsServiceAsync(cancellationToken)
            : await RestartSystemdServiceAsync(cancellationToken);
    }

    [SupportedOSPlatform("windows")]
    private async Task<bool> RestartWindowsServiceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var service = new ServiceController(_options.ServiceName!);
            service.Refresh();
            if (service.Status is not ServiceControllerStatus.Stopped and not ServiceControllerStatus.StopPending)
            {
                service.Stop();
                await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)), cancellationToken);
            }
            service.Refresh();
            if (service.Status != ServiceControllerStatus.Running)
            {
                service.Start();
                await Task.Run(() => service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30)), cancellationToken);
            }
            return true;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Windows service restart failed for {ServiceName}.", _options.ServiceName);
            return false;
        }
    }

    private async Task<bool> RestartSystemdServiceAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo("systemctl")
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            process.StartInfo.ArgumentList.Add("restart");
            process.StartInfo.ArgumentList.Add("--no-ask-password");
            process.StartInfo.ArgumentList.Add("--");
            process.StartInfo.ArgumentList.Add(_options.ServiceName!);
            if (!process.Start()) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "systemd service restart failed for {ServiceName}.", _options.ServiceName);
            return false;
        }
    }
}
