package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.*
import androidx.compose.ui.text.style.TextOverflow

/** Keep the current directory visible while exposing the full path to accessibility services. */
@Composable
internal fun DirectoryButton(path: String, enabled: Boolean, modifier: Modifier = Modifier, onClick: () -> Unit) {
    TextButton(
        onClick = onClick,
        enabled = enabled,
        modifier = modifier,
        shape = MaterialTheme.shapes.medium,
        colors = ButtonDefaults.textButtonColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
    ) {
        Text(
            path,
            modifier = Modifier.fillMaxWidth(),
            style = MaterialTheme.typography.titleSmall,
            maxLines = 1,
            overflow = TextOverflow.StartEllipsis,
        )
    }
}

internal fun Modifier.directoryShortcut(
    enabled: Boolean,
    up: (() -> Unit)?,
    back: (() -> Unit)? = null,
    forward: (() -> Unit)? = null,
    open: () -> Unit,
): Modifier =
    if (!enabled) this else onPreviewKeyEvent { event ->
        if (event.type != KeyEventType.KeyDown || event.isShiftPressed || event.isMetaPressed)
            return@onPreviewKeyEvent false
        val action = when {
            event.isCtrlPressed && !event.isAltPressed && event.key == Key.L -> open
            event.isAltPressed && !event.isCtrlPressed -> when (event.key) {
                Key.D -> open
                Key.DirectionUp -> up
                Key.DirectionLeft -> back
                Key.DirectionRight -> forward
                else -> null
            }
            else -> null
        } ?: return@onPreviewKeyEvent false
        action()
        true
    }

internal fun Modifier.dismissDirectoryOnEscape(dismiss: () -> Unit): Modifier =
    onPreviewKeyEvent { event ->
        if (event.type == KeyEventType.KeyDown && event.key == Key.Escape &&
            !event.isCtrlPressed && !event.isMetaPressed && !event.isAltPressed && !event.isShiftPressed
        ) {
            dismiss()
            true
        } else false
    }
