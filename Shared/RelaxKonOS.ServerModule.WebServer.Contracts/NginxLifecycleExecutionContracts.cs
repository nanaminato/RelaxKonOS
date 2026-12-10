using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.ServerModule.WebServer.Contracts;

public interface INginxLifecycleExecutor
{
    Task<bool?> RunAsync(CancellationToken cancellationToken);
}

public interface INginxLifecyclePorts
{
    Guid OperationId { get; }
    Task ReportDispatchAsync(CancellationToken cancellationToken);
    Task<PrivilegedOperationResult> RunTrackedAsync();
    Task ReportConfirmedAsync();
}
