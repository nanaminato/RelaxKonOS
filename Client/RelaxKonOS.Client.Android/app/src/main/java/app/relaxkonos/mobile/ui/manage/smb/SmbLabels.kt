package app.relaxkonos.mobile.ui.manage.smb

import androidx.compose.runtime.Composable
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.manage.operations.installationProblemLabel
import app.relaxkonos.mobile.core.net.*

internal fun smbOriginLabels(share: SmbShare) = buildList {
    when (share.providerId) {
        "windows.netshare" -> add(R.string.smb_source_windows)
        "samba.disk" -> add(R.string.smb_source_samba)
    }
    add(when (share.ownership) {
        "recorded" -> R.string.smb_recorded
        "noRecord" -> R.string.smb_external
        "dedicatedFile" -> R.string.smb_dedicated
        "pending" -> R.string.smb_ownership_pending
        else -> R.string.smb_ownership_unknown
    })
    if (share.drifted) add(R.string.smb_source_drift)
    if (!share.permissionsReadable) add(R.string.smb_acl_unverified)
}

@Composable internal fun smbOriginLabel(share: SmbShare): String {
    val parts = mutableListOf<String>()
    for (label in smbOriginLabels(share)) parts.add(stringResource(label))
    return parts.joinToString(" · ")
}

@Composable internal fun smbStateLabel(state: SmbRuntimeState) = stringResource(when (state) {
    SmbRuntimeState.Unsupported -> R.string.smb_unsupported; SmbRuntimeState.NotInstalled -> R.string.smb_not_installed
    SmbRuntimeState.Stopped -> R.string.smb_stopped; SmbRuntimeState.Running -> R.string.smb_running
    SmbRuntimeState.Failed -> R.string.smb_failed; SmbRuntimeState.Unavailable -> R.string.smb_unverified
})
@Composable internal fun smbActionLabel(kind: SmbChangeKind) = stringResource(when (kind) {
    SmbChangeKind.Start -> R.string.smb_start; SmbChangeKind.Stop -> R.string.smb_stop; SmbChangeKind.Restart -> R.string.smb_restart
    SmbChangeKind.CreateShare -> R.string.smb_create; SmbChangeKind.Permissions -> R.string.smb_permissions
    SmbChangeKind.EnableUser -> R.string.smb_user_enable; SmbChangeKind.DisableUser -> R.string.smb_user_disable; SmbChangeKind.Password -> R.string.smb_password
    SmbChangeKind.RemoveDefinition -> R.string.smb_remove_definition
    SmbChangeKind.PatchShare, SmbChangeKind.PatchOwnedShare -> R.string.smb_patch_title
})
@Composable internal fun smbAccessLabel(access: SmbAccess) = stringResource(if (access == SmbAccess.Read) R.string.smb_access_read else R.string.smb_access_write)
@Composable internal fun smbProblem(code: String) = if (code.startsWith("installation.")) installationProblemLabel(code) else stringResource(when (code) {
    "file-services.smb.installation_refresh_failed" -> R.string.smb_installation_refresh_failed
    "file-services.smb.refresh_failed" -> R.string.smb_refresh_failed
    "file-services.smb.recovery_storage_failed" -> R.string.smb_recovery_storage_failed
    "file-services.platform_unsupported", "file-services.smb.windows_server_required" -> R.string.smb_unsupported
    "file-services.smb.not_installed" -> R.string.smb_not_installed
    "file-services.smb.audit_unavailable" -> R.string.smb_audit_unavailable
    "file-services.smb.audit_incomplete" -> R.string.smb_audit_incomplete
    "file-services.smb.facts_changed", "file-services.smb.share_conflict", "file-services.smb.reconciliation_required", "file-services.smb.configuration_unmanaged" -> R.string.smb_conflict
    "file-services.smb.configuration_invalid" -> R.string.smb_invalid
    "file-services.smb.credential_update_failed", "file-services.smb.system_account_not_found" -> R.string.smb_credential_failed
    "file-services.smb.elevation_required", "elevation-required", "file-services.smb.helper_unavailable" -> R.string.smb_authorization
    "file-services.smb.port_in_use", "file-services.smb.port_unavailable" -> R.string.smb_port_failed
    "file-services.smb.restart_required" -> R.string.smb_restart_required
    "file-services.smb.windows_security_configuration_required" -> R.string.smb_security_failed
    else -> R.string.smb_unverified
})
