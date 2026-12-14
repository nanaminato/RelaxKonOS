package app.relaxkonos.mobile.ui.connect

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.CredentialStatus
import app.relaxkonos.mobile.security.model.SavedLogin
import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
internal fun LoginRecordMenu(
    login: SavedLogin,
    status: CredentialStatus,
    expanded: Boolean,
    enabled: Boolean = true,
    onOpen: () -> Unit,
    onDismiss: () -> Unit,
    onForget: () -> Unit,
    onDelete: () -> Unit,
) {
    Box {
        IconButton(enabled = enabled, onClick = onOpen) {
            DesktopIcon(
                DesktopIcons.overflow,
                contentDescription = listOf(stringResource(R.string.connections_actions_title),
                    login.serviceId, login.identifier).joinToString(" · "),
            )
        }
        DropdownMenu(expanded = expanded, onDismissRequest = onDismiss) {
            Text(
                "${login.serviceId}\n${login.identifier}",
                modifier = Modifier.padding(horizontal = Spacing.lg, vertical = Spacing.sm),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            DropdownMenuItem(
                text = { Text(stringResource(R.string.connections_forget_password)) },
                enabled = status != CredentialStatus.None,
                onClick = { onDismiss(); onForget() },
            )
            DropdownMenuItem(
                text = { ActionLabel(R.string.common_delete) },
                onClick = { onDismiss(); onDelete() },
            )
        }
    }
}
