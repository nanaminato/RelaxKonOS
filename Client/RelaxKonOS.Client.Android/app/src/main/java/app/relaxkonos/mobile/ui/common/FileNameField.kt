package app.relaxkonos.mobile.ui.common

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.*
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import app.relaxkonos.mobile.R
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue

@Composable
internal fun FileNameActionLabel(busy: Boolean, @androidx.annotation.StringRes renameLabel: Int?) {
    val label = when {
        !busy -> renameLabel ?: R.string.common_create
        renameLabel == null -> R.string.files_creating
        else -> R.string.files_renaming
    }
    Text(stringResource(label), Modifier.semantics { liveRegion = LiveRegionMode.Polite })
}

/** The caller owns the draft. Selection and IME composition belong to this editor instance. */
@Composable
internal fun FileNameField(
    value: String,
    onValue: (String) -> Unit,
    original: String,
    file: Boolean,
    enabled: Boolean,
    error: Int?,
    onDone: () -> Unit,
) {
    var editing by remember {
        val dot = original.lastIndexOf('.')
        val end = if (file && dot > 0 && dot < original.lastIndex) dot else original.length
        val selection = if (value == original) TextRange(0, end) else TextRange(value.length)
        mutableStateOf(TextFieldValue(value, selection))
    }
    val focus = remember { FocusRequester() }
    val problem = error?.takeIf { value.isNotEmpty() }
    OutlinedTextField(
        modifier = Modifier.focusRequester(focus).onPreviewKeyEvent { event ->
            if (event.key != Key.Enter && event.key != Key.NumPadEnter) return@onPreviewKeyEvent false
            if (editing.composition != null) return@onPreviewKeyEvent false
            if (enabled && event.type == KeyEventType.KeyDown && event.nativeKeyEvent.repeatCount == 0 &&
                !event.isShiftPressed && !event.isCtrlPressed && !event.isAltPressed && !event.isMetaPressed
            ) onDone()
            true
        },
        value = editing.copy(text = value),
        enabled = enabled,
        onValueChange = {
            editing = it
            if (it.text != value) onValue(it.text)
        },
        singleLine = true,
        label = { Text(stringResource(R.string.files_label_name)) },
        isError = problem != null,
        supportingText = if (problem != null) { { Text(stringResource(problem)) } } else null,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done, autoCorrectEnabled = false),
        keyboardActions = KeyboardActions(onDone = { if (enabled) onDone() }),
        shape = MaterialTheme.shapes.medium,
    )
    LaunchedEffect(enabled) { if (enabled) focus.requestFocus() }
}
