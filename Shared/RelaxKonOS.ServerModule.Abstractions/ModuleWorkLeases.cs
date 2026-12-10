namespace RelaxKonOS.ServerModule.Abstractions;

public interface IModuleWorkLeaseSource
{
    IModuleWorkLease Acquire();
}
public interface IModuleWorkLease : IDisposable
{
    CancellationToken Stopping { get; }
    void RequireRecovery();
}
