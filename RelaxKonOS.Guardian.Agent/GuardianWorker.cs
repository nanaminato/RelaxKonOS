using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RelaxKonOS.Guardian.Agent;

/// <summary>Runs the IPC endpoint and all supervision loops under the OS service lifetime.</summary>
internal sealed class GuardianWorker(
    GuardianAgentOptions options,
    GuardianEventJournal events,
    WorkloadSupervisor supervisor,
    ScriptTaskSupervisor scripts,
    GuardianPipeServer pipeServer,
    ProtectedServerMonitor protectedServerMonitor,
    ILogger<GuardianWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            try { await events.TakeOverAsync(stoppingToken); }
            catch (Exception ex) when (GuardianEventJournal.StorageFailure(ex))
            {
                logger.LogError("Guardian event journal could not be claimed. Event recording and delivery are disabled.");
            }
            await supervisor.RestoreEnabledWorkloadsAsync(stoppingToken);
            await scripts.RestoreAsync(stoppingToken);
            await Task.WhenAll(
                pipeServer.RunAsync(stoppingToken),
                OperatingSystem.IsWindows() && !options.UserMode && options.PipeName == "relaxkonos-guardian" &&
                    Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()
                    ? WindowsHeartbeatServer.RunAsync(supervisor, logger, stoppingToken) : Task.CompletedTask,
                supervisor.RunHealthChecksAsync(stoppingToken),
                options.UserMode ? Task.CompletedTask : protectedServerMonitor.RunAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal systemd/SCM shutdown.
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception, "RelaxKonOS Guardian Agent terminated unexpectedly.");
            throw;
        }
        finally
        {
            await supervisor.StopAllAsync();
            await scripts.StopAllAsync();
        }
    }
}
