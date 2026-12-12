package app.relaxkonos.mobile.ui.more

import androidx.annotation.DrawableRes
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.common.appContainer
import app.relaxkonos.mobile.ui.common.ConfirmDangerousDialog
import app.relaxkonos.mobile.ui.common.IconBadge
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionGroup
import app.relaxkonos.mobile.ui.common.SectionLabel
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.nav.Routes
import app.relaxkonos.mobile.ui.theme.Spacing

/**
 * More.
 *
 * Expanded layouts keep this list next to the selected settings page.
 *
 * Switch login and sign-out are separate actions below the settings. Sign-out retains its destructive
 * styling and confirmation; switching explicitly returns to the ordinary login picker.
 */
@Composable
fun MoreScreen(
    scroll: ScrollState,
    onOpenRoute: (String) -> Unit,
    onSignOut: () -> Unit,
    onSwitchLogin: () -> Unit,
    selectedRoute: String? = null,
    modifier: Modifier = Modifier,
) {
    var confirmSignOut by remember { mutableStateOf(false) }

    Column(
        modifier = modifier.fillMaxSize().verticalScroll(scroll).padding(Spacing.lg),
        verticalArrangement = Arrangement.spacedBy(Spacing.lg),
    ) {
        ScreenHeader(title = stringResource(R.string.nav_more),
            subtitle = appContainer().activeSession?.let { "${it.userName} · ${it.workspaceName}" })

        SettingsGroups(
            selectedRoute = selectedRoute,
            showProxy = ServerCapabilities.DOCKER in appContainer().capabilities,
            onOpenRoute = onOpenRoute,
        )

        OutlinedButton(onClick = onSwitchLogin, modifier = Modifier.fillMaxWidth()) {
            DesktopIcon(icon = DesktopIcons.connections, size = 18.dp)
            Spacer(Modifier.width(Spacing.sm))
            Text(stringResource(R.string.more_switch_login))
        }

        OutlinedButton(
            onClick = { confirmSignOut = true },
            modifier = Modifier.fillMaxWidth(),
            colors = ButtonDefaults.outlinedButtonColors(contentColor = MaterialTheme.colorScheme.error),
            border = BorderStroke(1.dp, MaterialTheme.colorScheme.error.copy(alpha = 0.5f)),
        ) {
            DesktopIcon(icon = DesktopIcons.signOut, size = 18.dp)
            Spacer(Modifier.width(Spacing.sm))
            Text(stringResource(R.string.more_sign_out))
        }
    }

    if (confirmSignOut) {
        ConfirmDangerousDialog(
            title = stringResource(R.string.more_sign_out),
            message = stringResource(R.string.more_sign_out_message),
            confirmLabel = stringResource(R.string.more_sign_out),
            onConfirm = {
                confirmSignOut = false
                onSignOut()
            },
            onDismiss = { confirmSignOut = false },
        )
    }
}

@Composable
internal fun SettingsGroups(
    selectedRoute: String?,
    showProxy: Boolean,
    onOpenRoute: (String) -> Unit,
) {
    val selected = if (selectedRoute == Routes.MORE_SERVER_HTTPS) Routes.MORE_HOST_SETTINGS else selectedRoute

    val currentRow = remember { BringIntoViewRequester() }
    LaunchedEffect(selected, showProxy) {
        if (selected != null && selected != Routes.MORE) currentRow.bringIntoView()
    }

    @Composable
    fun SettingsEntry(route: String, @DrawableRes icon: Int, title: Int, subtitle: Int? = null) {
        ListRow(
            title = stringResource(title),
            modifier = if (selected == route) Modifier.bringIntoViewRequester(currentRow) else Modifier,
            subtitle = subtitle?.let { stringResource(it) },
            leading = { IconBadge(icon = icon) },
            trailing = { DesktopIcon(icon = DesktopIcons.disclosure, size = 20.dp) },
            selected = selected == route,
            onClick = { onOpenRoute(route) },
        )
    }

    Column {
        SectionLabel(stringResource(R.string.more_group_personal))
        SectionGroup {
            SettingsEntry(Routes.MORE_ACCOUNT_SECURITY, DesktopIcons.credentials, R.string.more_account_security, R.string.more_account_security_subtitle)
            SettingsEntry(Routes.MORE_CONNECTIONS, DesktopIcons.connections, R.string.more_connections, R.string.more_connections_subtitle)
            SettingsEntry(Routes.MORE_APPEARANCE, DesktopIcons.appearance, R.string.more_appearance)
        }
    }
    Column {
        SectionLabel(stringResource(R.string.more_group_server))
        SectionGroup {
            SettingsEntry(Routes.MORE_SERVER_INFORMATION, DesktopIcons.host, R.string.more_server_information)
            SettingsEntry(Routes.MORE_HOST_SETTINGS, DesktopIcons.hostSettings, R.string.host_settings_title, R.string.host_settings_subtitle)
            if (showProxy) SettingsEntry(Routes.MORE_NETWORK, DesktopIcons.outboundProxy, R.string.proxy_title, R.string.proxy_subtitle)
            SettingsEntry(Routes.MORE_DIAGNOSTICS, DesktopIcons.diagnostics, R.string.more_diagnostics, R.string.more_diagnostics_subtitle)
        }
    }
    Column {
        SectionLabel(stringResource(R.string.more_group_support))
        SectionGroup {
            SettingsEntry(Routes.MORE_APPLICATIONS, DesktopIcons.applications, R.string.mobile_apps_title, R.string.mobile_apps_subtitle)
            SettingsEntry(Routes.MORE_HELP, DesktopIcons.help, R.string.help_title)
            SettingsEntry(Routes.MORE_ABOUT, DesktopIcons.about, R.string.more_about, R.string.more_about_subtitle)
        }
    }
}
