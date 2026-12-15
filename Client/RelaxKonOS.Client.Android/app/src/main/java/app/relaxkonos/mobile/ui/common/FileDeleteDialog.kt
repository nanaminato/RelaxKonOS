package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
internal fun <T> FileDeleteDialog(
    title: String,
    warning: String,
    entries: List<T>,
    path: (T) -> String,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
    canConfirm: Boolean = true,
    busy: Boolean = false,
) {
    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text(title) },
        text = {
            BoxWithConstraints {
                // In compact windows allow a multiline warning to scroll with the targets.
                val compact = maxHeight < 200.dp * androidx.compose.ui.platform.LocalDensity.current.fontScale
                Column(verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                    if (!compact) Text(warning)
                    LazyColumn(Modifier.fillMaxWidth().weight(1f, fill = false)) {
                        if (compact) item { Text(warning) }
                        items(entries) { entry ->
                            Text(path(entry), Modifier.fillMaxWidth().padding(vertical = Spacing.sm))
                        }
                    }
                }
            }
        },
        confirmButton = {
            Button(
                onClick = onConfirm,
                enabled = !busy && canConfirm && entries.isNotEmpty(),
                colors = ButtonDefaults.buttonColors(
                    containerColor = MaterialTheme.colorScheme.error,
                    contentColor = MaterialTheme.colorScheme.onError,
                ),
            ) { Text(stringResource(R.string.common_delete)) }
        },
        dismissButton = {
            TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.common_cancel)) }
        },
    )
}
