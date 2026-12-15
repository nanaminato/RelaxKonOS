package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.ui.Alignment
import app.relaxkonos.mobile.ui.theme.Spacing
import androidx.compose.foundation.layout.size
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.IconButton
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.scale
import androidx.compose.ui.input.key.*
import androidx.compose.ui.text.style.TextOverflow

@Composable
internal fun DirectoryToolbar(
    path: String,
    inlineHistory: Boolean,
    enabled: Boolean,
    onAddress: () -> Unit,
    onUp: (() -> Unit)?,
    onAncestor: (String) -> Unit,
    onRefresh: (() -> Unit)?,
    onBack: (() -> Unit)?,
    onForward: (() -> Unit)?,
    compactBack: Boolean = false,
    addressModifier: Modifier = Modifier,
) {
    Row(
        Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(if (inlineHistory) Spacing.sm else 0.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (inlineHistory) {
            DirectoryAction(DesktopIcons.back, R.string.files_back, enabled, onBack)
            DirectoryAction(DesktopIcons.back, R.string.files_forward, enabled, onForward, Modifier.scale(-1f, 1f))
        }
        val parents = remember(path) { parentPaths(path) }
        if (onUp == null || parents.size < 2) {
            DirectoryAction(DesktopIcons.parentDirectory, R.string.files_action_up, enabled, onUp)
        } else {
            ParentMenu(path, parents, enabled, onAncestor) { expand ->
                Box(
                    Modifier.size(48.dp).clip(CircleShape).combinedClickable(
                        enabled = enabled, role = Role.Button,
                        onLongClickLabel = stringResource(R.string.files_parent_folders),
                        onLongClick = expand, onClick = onUp,
                    ),
                    contentAlignment = Alignment.Center,
                ) {
                    DesktopIcon(DesktopIcons.parentDirectory, Modifier.alpha(if (enabled) 1f else 0.38f),
                        contentDescription = stringResource(R.string.files_action_up))
                }
            }
        }
        DirectoryButton(path, enabled, addressModifier.weight(1f), onAddress)
        if (compactBack && !inlineHistory) DirectoryAction(DesktopIcons.back, R.string.files_back, enabled, onBack)
        DirectoryAction(DesktopIcons.refresh, R.string.common_refresh, enabled, onRefresh)
    }
}

@Composable
private fun DirectoryAction(
    icon: Int,
    label: Int,
    enabled: Boolean,
    action: (() -> Unit)?,
    iconModifier: Modifier = Modifier,
) {
    val available = enabled && action != null
    IconButton(onClick = { action?.invoke() }, modifier = Modifier.size(48.dp), enabled = available) {
        DesktopIcon(icon, iconModifier.alpha(if (available) 1f else 0.38f), contentDescription = stringResource(label))
    }
}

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
        if (event.nativeKeyEvent.repeatCount == 0) action()
        true
    }

internal fun Modifier.dismissDirectoryOnEscape(dismiss: () -> Unit): Modifier =
    onPreviewKeyEvent { event ->
        if (event.type == KeyEventType.KeyDown && event.key == Key.Escape &&
            !event.isCtrlPressed && !event.isMetaPressed && !event.isAltPressed && !event.isShiftPressed
        ) {
            if (event.nativeKeyEvent.repeatCount == 0) dismiss()
            true
        } else false
    }

/** Build targets from the open directory, never from a partially edited address. */
private fun parentPaths(path: String): List<String> {
    val rootLength = when {
        path.startsWith('/') -> 1
        path.length >= 3 && path[1] == ':' && path[2] in "/\\" -> 3
        else -> 0
    }
    val separator = if (rootLength == 3) path[2] else '/'
    val current = path.trimEnd(separator)
    return if (rootLength == 0 || current.length <= rootLength) emptyList()
    else buildList {
        for (index in current.lastIndex downTo rootLength) {
            if (path[index] == separator && path[index - 1] != separator) add(path.take(index))
        }
        add(path.take(rootLength))
    }
}

@Composable
internal fun directoryParents(path: String, enabled: Boolean, navigate: (String) -> Unit): (@Composable () -> Unit)? {
    val parents = remember(path) { parentPaths(path) }
    if (parents.isEmpty()) return null
    return {
        ParentMenu(path, parents, enabled, navigate) { expand ->
            IconButton(enabled = enabled, onClick = expand) {
                DesktopIcon(DesktopIcons.parentDirectory, contentDescription = stringResource(R.string.files_parent_folders))
            }
        }
    }
}

@Composable
private fun ParentMenu(
    path: String,
    parents: List<String>,
    enabled: Boolean,
    navigate: (String) -> Unit,
    anchor: @Composable (() -> Unit) -> Unit,
) {
    val expanded = remember(path, enabled) { mutableStateOf(false) }
    Box {
        anchor { expanded.value = true }
        DropdownMenu(expanded = expanded.value, onDismissRequest = { expanded.value = false }) {
            parents.forEach { target ->
                DropdownMenuItem(
                    text = { Text(target, maxLines = 1, overflow = TextOverflow.StartEllipsis) },
                    onClick = {
                        expanded.value = false
                        if (enabled) navigate(target)
                    },
                )
            }
        }
    }
}
