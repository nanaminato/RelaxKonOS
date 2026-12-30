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
internal fun CertificateUninstallDialogs(model: CertificatesViewModel, owner: app.relaxkonos.mobile.core.auth.SessionState.Active?) {
    if (!model.isUninstallOwner(owner)) return
    model.uninstallReview?.let { review ->
        AlertDialog(
            onDismissRequest = model::dismissUninstall,
            title = { Text(stringResource(R.string.certificates_uninstall_source)) },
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
                TextButton(onClick = { model.confirmUninstall(review) }) { Text(stringResource(R.string.certificates_uninstall_issue)) }
            },
            dismissButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.common_cancel)) } }
        )
    }
    model.uninstallGrant?.let { grant ->
        var reveal by remember(grant) { mutableStateOf(false) }
        val expires = grant.expiry.atZone(ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern("HH:mm:ss"))
        AlertDialog(
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            onDismissRequest = model::dismissUninstall,
            title = { Text(grant.review.certificate.primaryDomain) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(grant.review.plan)
                    Text(stringResource(R.string.certificates_uninstall_instructions, expires))
                    Text("Linux    --certificate-authorizations\nWindows    -CertificateAuthorizations", fontFamily = FontFamily.Monospace)
                    TextButton(onClick = { reveal = !reveal }) {
                        Text(stringResource(if (reveal) R.string.certificates_uninstall_hide else R.string.certificates_uninstall_reveal))
                    }
                    if (reveal) Text(grant.id, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.certificates_uninstall_revoke)) } }
        )
    }
}
