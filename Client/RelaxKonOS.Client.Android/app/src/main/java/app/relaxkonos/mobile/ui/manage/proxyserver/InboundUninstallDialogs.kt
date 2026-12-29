package app.relaxkonos.mobile.ui.manage.proxyserver

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.SecureFlagPolicy
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.InboundDraftTarget
import app.relaxkonos.mobile.core.net.InboundLedgerTarget
import app.relaxkonos.mobile.core.net.InboundRecordTarget
import app.relaxkonos.mobile.core.net.ProxyServerPrincipal
import app.relaxkonos.mobile.core.net.ProxyServerSubscription
import app.relaxkonos.mobile.core.net.ProxyServerCredential
import java.time.ZoneId
import java.time.format.DateTimeFormatter

@Composable
internal fun InboundUninstallDialogs(model: ProxyServerViewModel, owner: app.relaxkonos.mobile.core.auth.SessionState.Active?) {
    if (!model.isUninstallOwner(owner)) return
    model.retirementReview?.let { review ->
        AlertDialog(
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            onDismissRequest = model::dismissUninstall,
            title = { Text(stringResource(R.string.proxy_server_retire)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(stringResource(R.string.proxy_server_retire_confirm, review.revision, review.count))
                    Text(review.plan, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = { model.confirmRetirement(review) }) {
                Text(stringResource(R.string.proxy_server_retire))
            } },
            dismissButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.common_cancel)) } }
        )
    }
    model.uninstallReview?.let { review ->
        val target = review.target
        AlertDialog(
            onDismissRequest = model::dismissUninstall,
            title = { Text(stringResource(when (target) {
                is InboundLedgerTarget -> R.string.proxy_server_uninstall_retirement
                is InboundDraftTarget -> R.string.proxy_server_uninstall_draft
                is ProxyServerSubscription -> R.string.proxy_server_uninstall_subscription
                is ProxyServerPrincipal -> R.string.proxy_server_uninstall_principal
                is ProxyServerCredential -> R.string.proxy_server_uninstall_source
            })) },
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    if (target is InboundRecordTarget && target !is InboundDraftTarget) {
                        Text(target.label)
                        Text(target.id, fontFamily = FontFamily.Monospace)
                    }
                    Text(when (target) {
                        is InboundLedgerTarget -> stringResource(R.string.proxy_server_uninstall_retirement_confirm,
                            target.revision, requireNotNull(review.retainedReceipts))
                        is InboundDraftTarget -> stringResource(R.string.proxy_server_uninstall_draft_confirm,
                            target.label, target.id, target.revision, target.draft.certificateId ?: "—")
                        is ProxyServerSubscription -> stringResource(R.string.proxy_server_uninstall_subscription_confirm, target.credentialId)
                        is ProxyServerPrincipal -> stringResource(R.string.proxy_server_uninstall_principal_confirm, target.userId ?: "—")
                        is ProxyServerCredential -> stringResource(R.string.proxy_server_uninstall_confirm)
                    })
                    if (review.removesKey) Text(stringResource(R.string.proxy_server_uninstall_draft_key))
                    Text(stringResource(R.string.proxy_server_uninstall_replaces))
                    Text(review.plan)
                }
            },
            confirmButton = {
                TextButton(onClick = { model.confirmUninstall(review) }) { Text(stringResource(R.string.proxy_server_uninstall_issue)) }
            },
            dismissButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.common_cancel)) } }
        )
    }
    model.uninstallGrant?.let { grant ->
        val record = grant.review.target as? InboundRecordTarget
        var reveal by remember(grant) { mutableStateOf(false) }
        val expires = grant.expiry.atZone(ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern("HH:mm:ss"))
        AlertDialog(
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            onDismissRequest = model::dismissUninstall,
            title = { Text(record?.label ?: stringResource(R.string.proxy_server_uninstall_retirement)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    if (record != null) Text(record.id, fontFamily = FontFamily.Monospace)
                    Text(grant.review.plan)
                    Text(stringResource(R.string.proxy_server_uninstall_instructions, expires))
                    Text("Linux    --inbound-authorization\nWindows    -InboundAuthorization", fontFamily = FontFamily.Monospace)
                    TextButton(onClick = { reveal = !reveal }) {
                        Text(stringResource(if (reveal) R.string.proxy_server_uninstall_hide else R.string.proxy_server_uninstall_reveal))
                    }
                    if (reveal) Text(grant.id, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.proxy_server_uninstall_revoke)) } }
        )
    }
}
