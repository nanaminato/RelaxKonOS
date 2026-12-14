package app.relaxkonos.mobile.ui.manage

import androidx.compose.foundation.focusable
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.input.key.*
import androidx.compose.ui.platform.LocalInputModeManager

@Composable
internal fun rememberTaskDetailFocus(session: Any?): TaskDetailFocus {
    val input = LocalInputModeManager.current
    return remember(session, input) { TaskDetailFocus(input) }
}

internal class TaskDetailFocus(private val input: InputModeManager) {
    private var focused: String? = null
    private var origin: String? = null
    private var returning by mutableStateOf<String?>(null)

    fun open(key: String): Boolean {
        returning = null
        origin = key.takeIf { focused == it && input.inputMode == InputMode.Keyboard }
        return origin != null
    }

    fun close(key: String?) {
        returning = origin?.takeIf { it == key && input.inputMode == InputMode.Keyboard }
        origin = null
    }

    @Composable
    fun row(key: String): Modifier {
        val modifier = if (returning == key) {
            val request = remember { FocusRequester() }
            LaunchedEffect(request) {
                request.requestFocus()
                returning = null
            }
            Modifier.focusRequester(request)
        } else Modifier
        return modifier.onFocusChanged {
            if (it.isFocused) focused = key else if (focused == key) focused = null
        }
    }

    @Composable
    fun detail(key: String, active: Boolean): Modifier {
        val request = remember { FocusRequester() }
        LaunchedEffect(key, active) {
            if (active && origin == key && input.inputMode == InputMode.Keyboard) request.requestFocus()
        }
        return Modifier.focusRequester(request).focusable()
    }
}

internal fun Modifier.closeTaskDetailOnEscape(close: () -> Unit) = onPreviewKeyEvent { event ->
    if (event.key != Key.Escape || event.type != KeyEventType.KeyDown || event.isCtrlPressed ||
        event.isShiftPressed || event.isAltPressed || event.isMetaPressed) return@onPreviewKeyEvent false
    if (event.nativeKeyEvent.repeatCount == 0) close()
    true
}
