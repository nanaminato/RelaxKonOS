package app.relaxkonos.mobile.ui.terminal

import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.isShiftPressed
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue

@Composable
internal fun TerminalCommandField(
    sessionId: String?,
    input: String,
    edit: (String) -> Unit,
    sendLine: () -> Unit,
    label: String,
    enabled: Boolean,
    compact: Boolean,
    modifier: Modifier,
) {
    // Keep selection and IME composition local. The session owns the draft.
    var local by remember(sessionId) { mutableStateOf(TextFieldValue(input, TextRange(input.length))) }
    val value = if (local.text == input) local else TextFieldValue(input, TextRange(input.length))
    if (local.text != input) SideEffect { local = value }

    fun update(next: TextFieldValue) {
        local = next
        if (next.text != input) edit(next.text)
    }
    OutlinedTextField(
        value = value,
        onValueChange = ::update,
        modifier = modifier.onPreviewKeyEvent { event ->
            if (event.key != Key.Enter && event.key != Key.NumPadEnter) return@onPreviewKeyEvent false
            if (enabled && event.type == KeyEventType.KeyDown && event.nativeKeyEvent.repeatCount == 0) {
                if (event.isShiftPressed) {
                    val start = value.selection.min
                    update(TextFieldValue(input.replaceRange(start, value.selection.max, "\n"), TextRange(start + 1)))
                } else sendLine()
            }
            true
        },
        label = { Text(label) },
        enabled = enabled,
        maxLines = if (compact) 1 else 3,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
        keyboardActions = KeyboardActions(onSend = { sendLine() }),
    )
}
