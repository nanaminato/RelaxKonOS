package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.Modifier
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import app.relaxkonos.mobile.R

/** All close entry points share the same busy gate and explicit discard decision. */
@Composable
internal fun DraftCloseGuard(enabled: Boolean, dirty: Boolean, onClose: () -> Unit,
    draftKey: Any, target: String, reload: Boolean = false,
    content: @Composable (requestClose: () -> Unit) -> Unit) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val latestClose by rememberUpdatedState(onClose)
    var epoch by remember { mutableIntStateOf(0) }
    var decision by remember { mutableStateOf<Any?>(null) }
    DisposableEffect(lifecycle, draftKey, dirty, enabled, reload) {
        fun revoke() {
            decision = null
            epoch++
        }
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) revoke()
        }
        lifecycle.addObserver(observer)
        onDispose {
            lifecycle.removeObserver(observer)
            revoke()
        }
    }

    val openedIn = epoch
    fun current() = enabled && epoch == openedIn && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
    content {
        if (current() && decision == null) {
            if (dirty) decision = Any() else latestClose()
        }
    }
    val prompt = decision ?: return
    key(prompt) {
        fun resolve(discard: Boolean) {
            if (!current() || decision !== prompt) return
            decision = null
            if (discard) latestClose()
        }
        AlertDialog(
            onDismissRequest = { resolve(false) },
            title = { Text(stringResource(R.string.ui_discard_draft_title)) },
            text = {
                val message = if (reload) R.string.ui_discard_draft_reload else R.string.ui_discard_draft_target
                Text(stringResource(message, target), modifier = Modifier.verticalScroll(rememberScrollState()))
            },
            confirmButton = {
                TextButton(enabled = enabled, onClick = { resolve(true) }) { Text(stringResource(R.string.editor_discard_changes)) }
            },
            dismissButton = {
                TextButton(onClick = { resolve(false) }) { Text(stringResource(R.string.common_cancel)) }
            }
        )
    }
}
