using Microsoft.AspNetCore.DataProtection;

namespace RelaxKonOS.Server.Firewall;

// One explicit local recovery attempt after the management listener is up.
// Failure leaves the protected operation pending and does not prevent startup.
internal sealed class FirewallRestorationCheck(Guid id, IHostApplicationLifetime lifetime, FirewallReferenceLedger ledger,
    IDataProtectionProvider protection, TimeProvider clock, IConditionalFirewallHost<VerifiedFirewallChange> host,
    ILogger<FirewallRestorationCheck> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = lifetime.ApplicationStarted.Register(() => ready.TrySetResult());
            await ready.Task.WaitAsync(stoppingToken);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            budget.CancelAfter(TimeSpan.FromSeconds(55));
            var journal = new FirewallOperationJournal<VerifiedFirewallChange>(ledger, protection, clock);
            if (await journal.RecheckRestoredAsync(id, host, budget.Token))
                logger.LogInformation("Confirmed independent firewall restoration for {OperationId}", id);
            else
                logger.LogWarning("No matching firewall restoration confirmed for {OperationId}", id);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning("Firewall restoration check failed for {OperationId} ({Reason})", id, error.GetType().Name);
        }
    }
}
