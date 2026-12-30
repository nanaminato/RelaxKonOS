using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal static class PrivilegedOperationReplayPolicy
{
    // These verbs share a durable operation identity. The protected domain ledger owns replay safety.
    internal static bool UsesDurableReceipt(PrivilegedOperationKind operation) => operation is
        PrivilegedOperationKind.MySqlQuery or PrivilegedOperationKind.MySqlExecute or PrivilegedOperationKind.PostgreSqlMigrationPlan or PrivilegedOperationKind.PostgreSqlBackupScheduleQuery or PrivilegedOperationKind.PostgreSqlMaintenancePlan or PrivilegedOperationKind.PostgreSqlQuery or PrivilegedOperationKind.PostgreSqlInstallPlan or PrivilegedOperationKind.PostgreSqlExecute or PrivilegedOperationKind.PostgreSqlRecover or
        PrivilegedOperationKind.ComponentPackageQuery or PrivilegedOperationKind.ComponentPackageInstall
        or PrivilegedOperationKind.ComponentPackageChange or PrivilegedOperationKind.ComponentPackageRecover or
        PrivilegedOperationKind.TailscaleInstallerQuery or PrivilegedOperationKind.TailscaleInstallerExecute or PrivilegedOperationKind.TailscaleInstallerRecover or
        PrivilegedOperationKind.TailscaleControlExecute or PrivilegedOperationKind.TailscaleControlReceipt
        or PrivilegedOperationKind.TailscaleRecoveryRead or PrivilegedOperationKind.TailscaleRecoveryClose
        or PrivilegedOperationKind.TailscaleRecoveryReceipt or PrivilegedOperationKind.TailscaleLoginBegin
        or PrivilegedOperationKind.TailscaleLoginReceipt or PrivilegedOperationKind.TailscaleLoginChallenge
        or PrivilegedOperationKind.TailscaleLoginRecoveryRead or PrivilegedOperationKind.TailscaleLoginClose
        or PrivilegedOperationKind.TailscaleLoginRecoveryReceipt
        // Receipt observations reuse the publication ID before and after the mutation.
        // The task reconciler reads the original install receipt under its operation ID.
        // Execute and recovery commands still consume their own IPC replay slots.
        or PrivilegedOperationKind.SingBoxRuntimeQuery
        or PrivilegedOperationKind.MihomoRuntimeQuery or PrivilegedOperationKind.ProxyServerPublicationReceipt
        or PrivilegedOperationKind.MihomoProbeWitnessRegister or PrivilegedOperationKind.MihomoProbeWitnessRead
        or PrivilegedOperationKind.MihomoProbeHostStart or PrivilegedOperationKind.MihomoProbeHostComplete
        or PrivilegedOperationKind.MihomoProbeHostConfirmUndispatched
        or PrivilegedOperationKind.MihomoRuntimeTunStop
        or PrivilegedOperationKind.MihomoRuntimeTunStart or PrivilegedOperationKind.MihomoRuntimeTunRestart
        or PrivilegedOperationKind.ProxyServerRecoverPublication
        or PrivilegedOperationKind.NginxTrackedReload or PrivilegedOperationKind.NginxTrackedLifecycle
        or PrivilegedOperationKind.NginxPublishSite or PrivilegedOperationKind.NginxSiteReceipt
        or PrivilegedOperationKind.NginxReloadReceipt
        or PrivilegedOperationKind.NginxRetireReloadReceipt or PrivilegedOperationKind.NginxSealPublicationReload
        or PrivilegedOperationKind.LinuxSystemProxyApplyTracked or PrivilegedOperationKind.LinuxSystemProxyReceipt
        // FRPC preview and receipt lookup are read-only. Only the apply call consumes
        // the socket replay slot. A retried apply must also pass the native journal.
        or PrivilegedOperationKind.FrpcPreviewService or PrivilegedOperationKind.FrpcPublicationStatus
        or PrivilegedOperationKind.SquidPublishListener or PrivilegedOperationKind.SquidListenerReceipt
        or PrivilegedOperationKind.SquidConfigurationReceipt
        or PrivilegedOperationKind.SquidTrackedLifecycle or PrivilegedOperationKind.SquidLifecycleReceipt
        or PrivilegedOperationKind.SquidAccountMutate or PrivilegedOperationKind.SquidAccountReceipt;
}
