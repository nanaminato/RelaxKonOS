using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.EventAlerts;

// Immediate publication and startup replay must use the same key, resource and completion time.
// The notification carries no operation data. The committed domain ledger is the retry queue.
internal sealed class TerminalAlertSource<T>(Func<T, OperationalEventSignal?> describe)
{
    private readonly Channel<bool> _retry = Channel.CreateBounded<bool>(1);

    internal void Publish(T operation, IOperationalEventPublisher publisher, ILogger logger)
    {
        try
        {
            if (describe(operation) is { } signal) publisher.PublishAsync(signal).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            _retry.Writer.TryWrite(true);
            logger.LogWarning("Terminal alert publication failed for {OperationType}. The retained ledger will be rescanned.", typeof(T).Name);
        }
    }

    internal ValueTask<bool> WaitForRetryAsync(CancellationToken ct) => _retry.Reader.ReadAsync(ct);

    internal async Task ReplayAsync(IEnumerable<T> operations, IOperationalEventPublisher publisher, DateTimeOffset cutoff, CancellationToken ct)
    {
        foreach (var signal in operations.Select(describe).OfType<OperationalEventSignal>()
                     .Where(s => s.OccurredAt >= cutoff).OrderBy(s => s.OccurredAt))
        {
            ct.ThrowIfCancellationRequested();
            await publisher.PublishAsync(signal, ct);
        }
    }
}

internal static class TerminalOperationSignals
{
    private static string Problem(string? primary, string? secondary, string fallback) =>
        !string.IsNullOrWhiteSpace(primary) ? primary : !string.IsNullOrWhiteSpace(secondary) ? secondary : fallback;

    internal static OperationalEventSignal? Deployment(DeploymentOperationDto op) =>
        op.State is DeploymentOperationState.Failed or DeploymentOperationState.Succeeded &&
        op.CompletedAt is { } completed && completed != default
            ? new($"deployment-terminal:{op.OperationId:D}:{op.State}", EventAlertCatalog.DeploymentOperationFailed.Type,
                op.ApplicationId, op.OperationId, Problem(op.ProblemCode, op.RecoveryProblemCode,
                    op.State == DeploymentOperationState.Succeeded ? "deployment.recovered" : ApplicationDeploymentProblemCodes.Failed),
                op.OperationId, IsRecovery: op.State == DeploymentOperationState.Succeeded, OccurredAt: completed)
            : null;

    internal static OperationalEventSignal? Compose(DockerStackOperationDto op)
    {
        if (op.State is not (DockerStackOperationState.Failed or DockerStackOperationState.PartialFailed or DockerStackOperationState.Succeeded)
            || op.CompletedAt is not { } completed || completed == default) return null;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("docker-stack:" + op.ProjectName));
        return new($"docker-stack-terminal:{op.OperationId:D}:{op.State}", EventAlertCatalog.DockerOperationFailed.Type,
            new Guid(hash.AsSpan(0, 16)), op.OperationId, Problem(op.ProblemCode, op.RecoveryProblemCode,
                op.State == DockerStackOperationState.Succeeded ? "docker.recovered" : DockerStackProblem.ComposeFailed),
            op.OperationId, IsRecovery: op.State == DockerStackOperationState.Succeeded, OccurredAt: completed);
    }
}

internal abstract class TerminalOperationAlertCollector<T>(TerminalAlertSource<T> source, IOperationalEventPublisher publisher,
    EventAlertsOptions options, ILogger logger) : BackgroundService
{
    protected abstract IEnumerable<T> ReadOperations();

    internal Task CollectAsync(CancellationToken ct) =>
        source.ReplayAsync(ReadOperations(), publisher, DateTimeOffset.UtcNow.AddDays(-options.EventRetentionDays), ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CollectAsync(stoppingToken);
                await source.WaitForRetryAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                logger.LogWarning("Terminal alert replay for {OperationType} will retry in 30 seconds.", typeof(T).Name);
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
            }
        }
    }
}

internal sealed class DeploymentAlertCollector(ApplicationDeploymentOperationStore operations, IOperationalEventPublisher publisher,
    EventAlertsOptions options, ILogger<DeploymentAlertCollector> logger)
    : TerminalOperationAlertCollector<DeploymentOperationDto>(operations.Alerts, publisher, options, logger)
{
    protected override IEnumerable<DeploymentOperationDto> ReadOperations() => operations.Read().Select(x => x.Operation);
}

internal sealed class ComposeAlertCollector(DockerStackOperationStore operations, IOperationalEventPublisher publisher,
    EventAlertsOptions options, ILogger<ComposeAlertCollector> logger)
    : TerminalOperationAlertCollector<DockerStackOperationDto>(operations.Alerts, publisher, options, logger)
{
    protected override IEnumerable<DockerStackOperationDto> ReadOperations() =>
        operations.Supported ? operations.Read().Select(x => x.Operation) : [];
}
