package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.Modifier
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R

/** All close entry points share the same busy gate and explicit discard decision. */
@Composable
internal fun DraftCloseGuard(enabled: Boolean, dirty: Boolean, onClose: () -> Unit,
    draftKey: Any, target: String, reload: Boolean = false,
    content: @Composable (requestClose: () -> Unit) -> Unit) {
    var confirming by remember(draftKey, dirty, reload) { mutableStateOf(false) }
    content { if (enabled) { if (dirty) confirming = true else onClose() } }
    if (confirming) AlertDialog(onDismissRequest = { confirming = false },
        title = { Text(stringResource(R.string.ui_discard_draft_title)) },
        text = {
            Text(stringResource(if (reload) R.string.ui_discard_draft_reload else R.string.ui_discard_draft_target,
                target), modifier = Modifier.verticalScroll(rememberScrollState()))
        },
        confirmButton = { TextButton(enabled = enabled, onClick = { confirming = false; onClose() }) { Text(stringResource(R.string.editor_discard_changes)) } },
        dismissButton = { TextButton(onClick = { confirming = false }) { Text(stringResource(R.string.common_cancel)) } })
}
