package app.relaxkonos.mobile.ui.manage.certificates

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
import java.time.ZoneId
import java.time.format.DateTimeFormatter

@Composable
internal fun CertificateUninstallPicker(rows: List<app.relaxkonos.mobile.core.net.ManagedCertificate>,
    cancel: () -> Unit, review: (List<String>) -> Unit) {
    var selected by remember(rows) { mutableStateOf(emptyList<String>()) }
    AlertDialog(
        onDismissRequest = cancel,
        properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
        title = { Text(stringResource(R.string.certificates_uninstall_pick)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                rows.forEach { row ->
                    val index = selected.indexOf(row.id)
                    val prefix = if (index >= 0) "${index + 1}. " else ""
                    app.relaxkonos.mobile.ui.common.CheckboxOption(index >= 0,
                        "$prefix${row.primaryDomain}\n${row.fingerprintSha256}\n${row.id}",
                        index >= 0 || selected.size < 16) { checked ->
                        selected = if (checked) selected + row.id else selected - row.id
                    }
                }
            }
        },
        confirmButton = { TextButton(enabled = selected.isNotEmpty(), onClick = { review(selected) }) {
            Text(stringResource(R.string.certificates_uninstall_review))
        } },
        dismissButton = { TextButton(onClick = cancel) { Text(stringResource(R.string.common_cancel)) } },
    )
}

@Composable
internal fun CertificateUninstallDialogs(model: CertificatesViewModel, owner: app.relaxkonos.mobile.core.auth.SessionState.Active?) {
    if (!model.isUninstallOwner(owner)) return
    model.uninstallReview?.let { review -> key(review.plan) {
        AlertDialog(
            onDismissRequest = model::dismissUninstall,
            title = {
                Text(stringResource(R.string.certificates_uninstall_source) +
                    if (model.uninstallTotal > 1) "  ${model.uninstallStep}/${model.uninstallTotal}" else "")
            },
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            text = {
                val certificate = review.certificate
                val material = requireNotNull(certificate.deletionReview)
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(certificate.primaryDomain)
                    Text(stringResource(R.string.certificates_uninstall_confirm, material.versionCount))
                    if (material.registered) Text(stringResource(if (material.isDefault)
                        R.string.certificates_delete_default else R.string.certificates_delete_registered))
                    Text("SHA-256  "+certificate.fingerprintSha256, fontFamily = FontFamily.Monospace)
                    Text(review.plan)
                }
            },
            confirmButton = {
                TextButton(onClick = { model.confirmUninstall(review) }) { Text(stringResource(
                    if (model.uninstallStep == model.uninstallTotal) R.string.certificates_uninstall_issue
                    else R.string.certificates_uninstall_next)) }
            },
            dismissButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.common_cancel)) } }
        )
    } }
    model.uninstallGrants.takeIf { it.isNotEmpty() }?.let { grants ->
        var reveal by remember(grants) { mutableStateOf(false) }
        val expires = grants.minOf { it.expiry }.atZone(ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern("HH:mm:ss"))
        AlertDialog(
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            onDismissRequest = model::dismissUninstall,
            title = { Text(if (grants.size == 1) grants.single().review.certificate.primaryDomain
                else stringResource(R.string.certificates_uninstall_batch)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    grants.forEachIndexed { index, grant ->
                        if (grants.size > 1) Text("${index + 1}. ${grant.review.certificate.primaryDomain}")
                        Text(grant.review.plan)
                    }
                    Text(stringResource(R.string.certificates_uninstall_instructions, expires))
                    Text("Linux    --certificate-authorizations\nWindows    -CertificateAuthorizations", fontFamily = FontFamily.Monospace)
                    TextButton(onClick = { reveal = !reveal }) {
                        Text(stringResource(if (reveal) R.string.certificates_uninstall_hide else R.string.certificates_uninstall_reveal))
                    }
                    if (reveal) Text(grants.joinToString(",") { it.id }, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.certificates_uninstall_revoke)) } }
        )
    }
}
