package app.relaxkonos.mobile.ui.common

import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.*

internal fun Modifier.searchShortcuts(query: String, focus: () -> Unit, clear: () -> Unit): Modifier =
    onPreviewKeyEvent { event ->
        if (event.type != KeyEventType.KeyDown || event.isAltPressed || event.isMetaPressed || event.isShiftPressed)
            return@onPreviewKeyEvent false
        when {
            event.isCtrlPressed && event.key == Key.F -> {
                focus()
                true
            }
            !event.isCtrlPressed && event.key == Key.Escape && query.isNotEmpty() -> {
                clear()
                true
            }
            else -> false
        }
    }
