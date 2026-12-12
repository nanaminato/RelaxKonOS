package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import androidx.annotation.StringRes
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.KeyboardArrowUp
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.ui.text.style.TextOverflow
import app.relaxkonos.mobile.ui.theme.Radius
import app.relaxkonos.mobile.ui.theme.Spacing

/**
 * Progress for a long transfer.
 *
 * It is a card pinned to the bottom of the content area rather than a modal sheet, because
 * `Shell.Design.md` §3.4 requires long operations to stay collapsible and to never
 * block navigation. [onCollapsedChange] hides the detail line; the transfer itself is unaffected.
 *
 * The surface is raised above the page rather than outlined like [SectionCard]: this one genuinely
 * floats over a list the user can keep scrolling, so it has to separate from a busy background.
 *
 * [footnote] carries a second line under the bar — the byte counter for a transfer, or the reason one
 * stopped. [actions] is for the case where the transfer is no longer running and the only useful
 * controls are the ones that decide its fate, such as "continue" and "discard"; a running transfer
 * offers [onCancel] and nothing else, because there is nothing else to decide yet.
 */
@Composable
fun ProgressSheet(
    title: String,
    detail: String?,
    progress: Float?,
    collapsed: Boolean,
    onCollapsedChange: (Boolean) -> Unit,
    onCancel: (() -> Unit)?,
    modifier: Modifier = Modifier,
    footnote: String? = null,
    @StringRes cancelLabel: Int = R.string.common_cancel,
    actions: (@Composable () -> Unit)? = null,
) {
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(Radius.lg),
        color = MaterialTheme.colorScheme.surfaceContainerHigh,
        shadowElevation = 6.dp,
    ) {
        Column(Modifier.padding(horizontal = Spacing.md, vertical = Spacing.sm),
            verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(title, style = MaterialTheme.typography.titleSmall, modifier = Modifier.weight(1f))
                if (onCancel != null) {
                    TextButton(onClick = onCancel) { Text(stringResource(cancelLabel)) }
                }
                IconButton(onClick = { onCollapsedChange(!collapsed) }) {
                    Icon(
                        if (collapsed) Icons.Default.KeyboardArrowUp else Icons.Default.KeyboardArrowDown,
                        contentDescription = stringResource(if (collapsed) R.string.common_expand else R.string.common_collapse),
                    )
                }
            }
            if (!collapsed && detail != null) {
                Text(detail, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
            // Stopped transfers offer recovery actions. Don't animate or invent a zero reading.
            if (progress != null) {
                LinearProgressIndicator(progress = { progress }, modifier = Modifier.fillMaxWidth())
            } else if (actions == null) {
                LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
            }
            if (!collapsed && footnote != null) {
                Text(footnote, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            if (!collapsed && actions != null) {
                FlowRow(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(Spacing.sm, Alignment.End),
                    verticalArrangement = Arrangement.spacedBy(Spacing.xs),
                ) {
                    actions()
                }
            }
        }
    }
}
