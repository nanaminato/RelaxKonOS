package app.relaxkonos.mobile.ui.common

import androidx.annotation.DrawableRes
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.ui.semantics.disabled
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.toggleableState
import androidx.compose.ui.state.ToggleableState
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.compositeOver
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.theme.Layout
import app.relaxkonos.mobile.ui.theme.Radius
import app.relaxkonos.mobile.ui.theme.Spacing

/**
 * A square container for a leading glyph.
 *
 * Icons dropped bare next to a title read as decoration; giving them a container makes a list scan as
 * a set of distinct entries.
 *
 * The container is a neutral surface step rather than a tinted accent, and the glyph is never tinted:
 * the artwork comes from the desktop set and carries its own colours (see `ui/icons/DesktopIcons.kt`).
 * A blue container under a yellow folder is what a tinted badge would produce here.
 */
@Composable
fun IconBadge(
    @DrawableRes icon: Int,
    modifier: Modifier = Modifier,
    contentDescription: String? = null,
) {
    Box(
        modifier = modifier
            .size(Layout.iconBadge)
            .background(MaterialTheme.colorScheme.surfaceContainerHigh, RoundedCornerShape(Radius.md)),
        contentAlignment = Alignment.Center,
    ) {
        DesktopIcon(icon = icon, size = 22.dp, contentDescription = contentDescription)
    }
}

/**
 * One entry in a list.
 *
 * The three text slots are deliberately distinct rather than one concatenated string: [subtitle] is
 * identity ("what is this"), [supporting] is detail ("size, date, account"). Joining them with
 * separators — which the previous implementation did — makes a long path push the facts that matter off
 * the line.
 *
 * [onClick] is what makes the row interactive; passing `null` leaves a static row, which is what a
 * read-only settings summary wants.
 */
@Composable
fun ListRow(
    title: String,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    supporting: String? = null,
    leading: (@Composable () -> Unit)? = null,
    trailing: (@Composable () -> Unit)? = null,
    onClick: (() -> Unit)? = null,
    selected: Boolean = false,
    checkable: Boolean = false,
    titleMaxLines: Int = 2,
    subtitleMaxLines: Int = 2,
    onSubtitleLayout: ((androidx.compose.ui.text.TextLayoutResult) -> Unit)? = null,
) {
    val shape = RoundedCornerShape(Radius.md)
    val colors = MaterialTheme.colorScheme
    // Resolve against the theme surface so nested cards do not change label contrast.
    val selection = colors.primaryContainer.copy(alpha = 0.30f).compositeOver(colors.surface)
    Row(
        modifier = modifier
            .fillMaxWidth()
            .background(
                color = if (selected) selection else Color.Transparent,
                shape = shape,
            )
            .let {
                if (onClick == null && checkable) it.semantics(mergeDescendants = true) {
                    role = Role.Checkbox
                    toggleableState = ToggleableState(selected)
                    disabled()
                } else if (onClick == null) it.semantics { this.selected = selected }
                else {
                    val focused = remember { mutableStateOf(false) }
                    val action = it.clip(shape)
                        .then(if (focused.value) Modifier.border(2.dp, colors.primary, shape) else Modifier)
                        .onFocusChanged { state -> focused.value = state.isFocused }
                    if (checkable) action.toggleable(value = selected, role = Role.Checkbox) { onClick() }
                    else action.selectable(selected = selected, role = Role.Button, onClick = onClick)
                }
            }
            .drawBehind {
                if (selected) {
                    val width = 3.dp.toPx()
                    val height = minOf(size.height, 24.dp.toPx())
                    val left = if (layoutDirection == LayoutDirection.Ltr) 0f else size.width - width
                    drawRoundRect(colors.primary, Offset(left, (size.height - height) / 2),
                        Size(width, height), CornerRadius(width / 2))
                }
            }
            .heightIn(min = 56.dp)
            .padding(horizontal = Spacing.sm, vertical = Spacing.sm + 2.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Spacing.md),
    ) {
        leading?.invoke()
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                title,
                style = MaterialTheme.typography.bodyLarge,
                maxLines = titleMaxLines,
                overflow = TextOverflow.Ellipsis,
            )
            if (subtitle != null) {
                Text(
                    subtitle,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = subtitleMaxLines,
                    onTextLayout = onSubtitleLayout,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            if (supporting != null) {
                Text(
                    supporting,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        trailing?.invoke()
    }
}
