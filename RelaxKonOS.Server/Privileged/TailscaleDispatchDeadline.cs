using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Privileged;

internal static class TailscaleDispatchDeadline
{
    // Start just before the request header. Progress frames never reset this budget.
    internal static CancellationTokenSource? Start(PrivilegedOperationKind operation, CancellationToken caller,
        PrivilegedHelperOptions options)
    {
        switch (operation)
        {
            case PrivilegedOperationKind.TailscaleInstallerQuery:
            case PrivilegedOperationKind.TailscaleObserveNode:
            case PrivilegedOperationKind.TailscaleControlRead:
            case PrivilegedOperationKind.TailscaleControlReceipt:
            case PrivilegedOperationKind.TailscaleRecoveryRead:
            case PrivilegedOperationKind.TailscaleRecoveryReceipt:
            case PrivilegedOperationKind.TailscaleLoginObserve:
            case PrivilegedOperationKind.TailscaleLoginReceipt:
            case PrivilegedOperationKind.TailscaleLoginChallenge:
            case PrivilegedOperationKind.TailscaleLoginRecoveryRead:
            case PrivilegedOperationKind.TailscaleLoginRecoveryReceipt:
                var read = CancellationTokenSource.CreateLinkedTokenSource(caller);
                read.CancelAfter(TimeSpan.FromSeconds(50));
                return read;
            case PrivilegedOperationKind.TailscaleLoginBegin:
                // Admission and native login each have their own 45 second budget.
                return Commit(100);
            case PrivilegedOperationKind.TailscaleControlExecute:
            case PrivilegedOperationKind.TailscaleRecoveryClose:
            case PrivilegedOperationKind.TailscaleLoginClose:
                return Commit(50);
            case PrivilegedOperationKind.TailscaleInstallerExecute:
            case PrivilegedOperationKind.TailscaleInstallerRecover:
                return Commit(Math.Clamp(options.PackageOperationTimeoutSeconds, 60, 7200));
            default:
                return null;
        }

        CancellationTokenSource Commit(int seconds)
        {
            caller.ThrowIfCancellationRequested();
            return new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        }
    }
}
