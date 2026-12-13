package app.relaxkonos.mobile.ui.common

import android.text.format.DateFormat
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontFamily
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.servercenter.ServerHostTrustRules
import app.relaxkonos.mobile.servercenter.SshHostKeyReview
import java.util.Date

@Composable
internal fun HostKeyDialog(
    review: SshHostKeyReview,
    firstTrustLabel: String,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
    busy: Boolean = false,
    canConfirm: Boolean = true,
) {
    val observed = review.observation
    val changed = review.replacesPinnedKey
    val host = if (':' in observed.host) "[${observed.host}]" else observed.host
    ConfirmDangerousDialog(
        title = stringResource(if (changed) R.string.server_center_host_key_replace_title else R.string.server_center_host_key_confirm_title),
        message = stringResource(if (changed) R.string.server_center_host_key_replace_message else R.string.server_center_host_key_review),
        confirmLabel = if (changed) stringResource(R.string.server_center_host_key_replace_confirm) else firstTrustLabel,
        onConfirm = onConfirm,
        onDismiss = onDismiss,
        busy = busy,
        confirmEnabled = canConfirm,
    ) {
        Text("$host:${observed.port} · ${observed.algorithm}", style = MaterialTheme.typography.titleSmall)
        Fingerprint(stringResource(R.string.server_center_observed_key), observed.groupedFingerprint)
        review.previous?.let { previous ->
            val date = DateFormat.getDateFormat(LocalContext.current).format(Date(previous.confirmedAtEpochMillis))
            Fingerprint(stringResource(R.string.server_center_saved_key, date),
                ServerHostTrustRules.groupedFingerprint(previous.fingerprint))
        }
    }
}

@Composable
private fun Fingerprint(label: String, value: String) {
    Column {
        Text(label, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
        SelectionContainer {
            Text(value, style = MaterialTheme.typography.bodyMedium, fontFamily = FontFamily.Monospace)
        }
    }
}
