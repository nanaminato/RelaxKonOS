package app.relaxkonos.mobile.ui.manage.docker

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
internal fun ComposeUninstallDialogs(model: DockerViewModel) {
    model.uninstallReview?.let { review ->
        AlertDialog(
            onDismissRequest = model::dismissUninstall,
            title = { Text(stringResource(R.string.docker_uninstall_source)) },
            text = { Text(stringResource(R.string.docker_uninstall_confirm, review.project, review.revision.take(12),
                review.plan), Modifier.verticalScroll(rememberScrollState())) },
            confirmButton = {
                TextButton(onClick = { model.confirmUninstall(review) }) { Text(stringResource(R.string.docker_uninstall_issue)) }
            },
            dismissButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.common_cancel)) } }
        )
    }
    model.uninstallGrants?.let { grants ->
        var reveal by remember(grants) { mutableStateOf(false) }
        val expires = grants.minOf { minOf(it.expiry, it.review.localDeadline) }.atZone(ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern("HH:mm:ss"))
        AlertDialog(
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            onDismissRequest = model::dismissUninstall,
            title = { Text(stringResource(R.string.docker_uninstall_source)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    grants.forEachIndexed { index, grant ->
                        Text("${index + 1}.  ${grant.review.project}")
                        Text(grant.review.plan)
                    }
                    Text(stringResource(R.string.docker_uninstall_instructions, expires))
                    Text("Linux    --compose-authorizations\nWindows    -ComposeAuthorizations", fontFamily = FontFamily.Monospace)
                    TextButton(onClick = { reveal = !reveal }) {
                        Text(stringResource(if (reveal) R.string.docker_uninstall_hide else R.string.docker_uninstall_reveal))
                    }
                    if (reveal) Text(grants.joinToString(",") { it.id }, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = model::dismissUninstall) { Text(stringResource(R.string.docker_uninstall_revoke)) } }
        )
    }
}
