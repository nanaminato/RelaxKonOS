package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.theme.Spacing

data class TransferProgress(val fileName: String, val bytes: Long = 0, val total: Long? = null) {
    val fraction: Float? get() = total?.takeIf { it > 0 }?.let {
        // The last few bytes of a large transfer can round to 1f before they arrive.
        if (bytes >= it) 1f else (bytes.toDouble() / it).toFloat().coerceIn(0f, Math.nextDown(1f))
    }
}

@Composable
fun TransferProgressDialog(title: String, transfer: TransferProgress, onCancel: () -> Unit) {
    AlertDialog(
        onDismissRequest = {},
        title = { Text(title) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(transfer.fileName)
                TransferProgressContent(transfer)
            }
        },
        confirmButton = { TextButton(onClick = onCancel) { Text(stringResource(R.string.common_cancel)) } },
    )
}

@Composable
fun TransferProgressContent(transfer: TransferProgress) {
    val fraction = transfer.fraction
    if (fraction == null) {
        WaitingBar(modifier = Modifier.fillMaxWidth())
        Text(formatSize(transfer.bytes).orEmpty())
        return
    }
    LinearProgressIndicator(progress = { fraction }, modifier = Modifier.fillMaxWidth())
    val total = requireNotNull(transfer.total)
    val percent = if (transfer.bytes >= total) 100 else
        (transfer.bytes.toDouble() * 100 / total).toInt().coerceIn(0, 99)
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        Text("$percent%")
        Text(stringResource(R.string.files_upload_progress,
            formatSize(transfer.bytes).orEmpty(), formatSize(total).orEmpty()))
    }
}
