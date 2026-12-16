package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.stateDescription
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.Button
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.material3.Text
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import androidx.compose.ui.input.key.*

/** Merge the count into the search field while keeping the numeric glyph decorative. */
@Composable
internal fun SearchMatchIndicator(matches: Int, status: String?) {
    Box(Modifier.clearAndSetSemantics { if (status != null) stateDescription = status }) {
        if (status == null || matches == 0) DesktopIcon(DesktopIcons.search, size = 20.dp)
        else Text(matches.toString(), style = MaterialTheme.typography.labelLarge,
            color = MaterialTheme.colorScheme.primary, maxLines = 1)
    }
}

@Composable
internal fun searchClearAction(onClear: (refocus: Boolean) -> Unit): () -> Unit {
    val input = LocalInputModeManager.current
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    return {
        val refocus = input.inputMode == InputMode.Keyboard
        if (!refocus) {
            keyboard?.hide()
            focus.clearFocus()
        }
        onClear(refocus)
    }
}

@Composable
internal fun ClearSearchButton(onClear: (refocus: Boolean) -> Unit) {
    Button(onClick = searchClearAction(onClear)) { Text(stringResource(R.string.catalog_clear_search)) }
}

private val UnicodeSpaces = Regex("""[\s\p{Z}]+""")

internal fun searchTerms(query: String) = query.split(UnicodeSpaces).filter(String::isNotEmpty)

// Use the same per-character case comparison as ignoreCase searches, without changing the draft.
internal fun String.searchCaseKey(): String = buildString(length) {
    this@searchCaseKey.forEach { append(it.uppercaseChar().lowercaseChar()) }
}

// Only for filters where every term is required and word order has no effect on ranking.
internal fun List<String>.filterScrollKey(): Set<String> = mapTo(mutableSetOf()) { it.searchCaseKey() }

internal fun Modifier.refreshShortcut(enabled: Boolean, refresh: () -> Unit): Modifier =
    onPreviewKeyEvent { event ->
        if (!enabled || event.key != Key.F5 || event.type != KeyEventType.KeyDown ||
            event.isCtrlPressed || event.isAltPressed || event.isMetaPressed || event.isShiftPressed ||
            event.nativeKeyEvent.repeatCount != 0
        ) return@onPreviewKeyEvent false
        refresh()
        true
    }

internal fun Modifier.searchShortcuts(
    query: String,
    focus: () -> Unit,
    clear: () -> Unit,
    onEmptyEscape: (() -> Unit)? = null,
): Modifier =
    onPreviewKeyEvent { event ->
        if (event.type != KeyEventType.KeyDown || event.isAltPressed || event.isMetaPressed || event.isShiftPressed)
            return@onPreviewKeyEvent false
        when {
            event.isCtrlPressed && event.key == Key.F -> {
                if (event.nativeKeyEvent.repeatCount == 0) focus()
                true
            }
            !event.isCtrlPressed && event.key == Key.Escape -> {
                if (query.isEmpty() && onEmptyEscape == null) return@onPreviewKeyEvent false
                // Holding Escape must not clear the query and then dismiss the field.
                if (event.nativeKeyEvent.repeatCount == 0) {
                    if (query.isNotEmpty()) clear() else onEmptyEscape?.invoke()
                }
                true
            }
            else -> false
        }
    }

internal fun searchClearIcon(query: String, enabled: Boolean = true, onClear: () -> Unit): (@Composable () -> Unit)? {
    if (query.isEmpty()) return null
    return {
        IconButton(onClick = onClear, enabled = enabled, modifier = Modifier.size(48.dp)) {
            Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.catalog_clear_search))
        }
    }
}

/** Enter moves on release so key repeats cannot activate the newly focused result. */
@Composable
internal fun Modifier.catalogNavigation(
    input: TextFieldValue,
    firstId: String?,
    lastId: String?,
    session: Any? = null,
    enabled: Boolean = true,
    onMove: (last: Boolean, submit: Boolean) -> Unit,
): Modifier {
    val focused = remember { mutableStateOf(false) }
    val pending = remember(session, enabled, input.text, input.composition, firstId, lastId) {
        mutableStateOf<Pair<Key, Boolean>?>(null)
    }
    return onFocusChanged {
        focused.value = it.isFocused
        if (!it.isFocused) pending.value = null
    }.onPreviewKeyEvent { event ->
        if (!enabled || !focused.value || input.composition != null) return@onPreviewKeyEvent false
        val modified = event.isAltPressed || event.isCtrlPressed || event.isMetaPressed
        if (event.key == Key.Enter || event.key == Key.NumPadEnter) {
            val request = pending.value
            if (event.type == KeyEventType.KeyUp && request?.first == event.key) {
                pending.value = null
                if (!modified) onMove(request.second, true)
                return@onPreviewKeyEvent true
            }
            if (event.type != KeyEventType.KeyDown || modified) return@onPreviewKeyEvent false
            if (event.nativeKeyEvent.repeatCount == 0) pending.value = event.key to event.isShiftPressed
            return@onPreviewKeyEvent true
        }
        if (event.type != KeyEventType.KeyDown || modified || event.isShiftPressed ||
            (event.key != Key.DirectionDown && event.key != Key.DirectionUp)
        ) return@onPreviewKeyEvent false
        if (event.nativeKeyEvent.repeatCount == 0) onMove(event.key == Key.DirectionUp, false)
        true
    }
}
