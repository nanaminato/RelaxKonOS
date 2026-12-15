package app.relaxkonos.mobile.ui.connect

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.widthIn
import app.relaxkonos.mobile.servercenter.SshHostKeyReview
import androidx.compose.foundation.shape.RoundedCornerShape
import app.relaxkonos.mobile.ui.common.HostKeyDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.getValue
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.runtime.rememberCoroutineScope
import kotlinx.coroutines.launch
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.runtime.setValue
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.viewmodel.compose.viewModel
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.CredentialStatus
import app.relaxkonos.mobile.core.auth.LoginDecision
import app.relaxkonos.mobile.security.VaultUnlockMode
import app.relaxkonos.mobile.ui.common.ActionFeedback
import app.relaxkonos.mobile.ui.common.PasswordTextField
import app.relaxkonos.mobile.ui.common.text
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Radius
import app.relaxkonos.mobile.ui.theme.Spacing

/** Recent-server sign-in; transport settings and manual credential replacement are explicit secondary actions. */
@Composable
fun LoginScreen(
    modifier: Modifier = Modifier,
    onOpenServerCenter: () -> Unit = {},
    onOpenOwnerDevicePairing: () -> Unit = {},
    viewModel: LoginViewModel = viewModel(),
) {
    var showHelp by androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf(false) }
    if (showHelp) androidx.compose.ui.window.Dialog(onDismissRequest = { showHelp = false },
        properties = androidx.compose.ui.window.DialogProperties(usePlatformDefaultWidth = false)) {
        androidx.compose.material3.Surface(Modifier.fillMaxSize().safeDrawingPadding()) {
            app.relaxkonos.mobile.ui.more.HelpScreen(onBack = { showHelp = false }, onOpenRoute = null,
                onOpenServerCenter = { showHelp = false; onOpenServerCenter() })
        }
    }
    val activity = androidx.activity.compose.LocalActivity.current as? FragmentActivity ?: return
    viewModel.tunnel.review?.let { rejected ->
        val container = (activity.application as app.relaxkonos.mobile.RelaxKonApplication).container
        val previous = container.sshHostKeyTrust.find(rejected.observation.host, rejected.observation.port, rejected.observation.algorithm)
        HostKeyDialog(
            review = SshHostKeyReview(rejected.observation, previous),
            firstTrustLabel = stringResource(R.string.login_tunnel_trust),
            onConfirm = { viewModel.tunnel.answerHostKey(true) },
            onDismiss = { viewModel.tunnel.answerHostKey(false) },
        )
    }
    // The certificate consent prompt is rendered once at the application's overlay level
    // (ServerCertificatePrompt): the flow that needs it may be the owner-device pairing screen, which
    // is an alternative to this one rather than part of the same composition.

    val portFocus = remember { FocusRequester() }
    val serverFocus = remember { FocusRequester() }
    val identifierFocus = remember { FocusRequester() }
    val passwordFocus = remember { FocusRequester() }
    val connectAction = remember { BringIntoViewRequester() }
    val scope = rememberCoroutineScope()

    // A click that cannot proceed moves the caret to the field it is waiting for, instead of only
    // showing a sentence about it.
    LaunchedEffect(viewModel.focusRequest) {
        val target = when (viewModel.focusRequest) {
            LoginField.Server -> serverFocus
            LoginField.TunnelPort -> portFocus
            LoginField.Identifier -> identifierFocus
            LoginField.Password -> passwordFocus
            null -> null
        }
        if (target != null) {
            runCatching { target.requestFocus() }
            viewModel.consumeFocusRequest()
        }
    }

    val unlockMode = viewModel.vaultUnlockMode
    val detailsOpen = viewModel.connectionDetailsOpen
    val savedUsable = viewModel.credentialStatus in setOf(CredentialStatus.SavedByFingerprint,
        CredentialStatus.SavedByScreenLock, CredentialStatus.SavedInDebugBuild)
    val showPassword = detailsOpen || !savedUsable || viewModel.useManualPassword || viewModel.passwordText.isNotEmpty()
    val actionLabel = when {
        viewModel.isLoggingIn -> R.string.login_action_connecting
        viewModel.decision == LoginDecision.UnlockSavedCredential -> R.string.login_action_sign_in
        else -> R.string.login_action_connect
    }

    LoginPageLayout(modifier) {
        Column(
            modifier = Modifier.widthIn(max = 520.dp).fillMaxWidth(),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            LoginBrand()
            Spacer(Modifier.height(Spacing.md))
            Card(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(Radius.xl),
                colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
                elevation = CardDefaults.cardElevation(defaultElevation = 0.dp),
                border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.55f)),
            ) {
                Column(Modifier.padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                    Text(stringResource(if (viewModel.logins.isEmpty()) R.string.login_title else R.string.desktop_welcome), style = MaterialTheme.typography.headlineSmall)
                    if (viewModel.logins.isEmpty()) Text(
                        stringResource(R.string.login_subtitle),
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        style = MaterialTheme.typography.bodyMedium,
                    )

                    viewModel.message?.let { banner ->
                        ActionFeedback(
                            message = banner,
                            onRetry = null,
                            onDismiss = { viewModel.dismissMessage() },
                        )
                    }

                    if (!detailsOpen) {
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(Spacing.md)) {
                            DesktopIcon(DesktopIcons.host, size = 36.dp)
                            Column(Modifier.weight(1f)) {
                                Text(viewModel.savedLoginName, style = MaterialTheme.typography.titleMedium)
                                Text(viewModel.identifier, style = MaterialTheme.typography.bodyMedium,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                        }
                        if (!showPassword) credentialStatusLine(viewModel.credentialStatus)?.invoke()
                        if (viewModel.tunnel.enabled) Text(stringResource(R.string.login_tunnel_toggle), style = MaterialTheme.typography.bodySmall)
                    }
                    if (detailsOpen) {
                        OutlinedTextField(
                            value = viewModel.serverUrl,
                            onValueChange = { viewModel.changeServer(it) },
                            modifier = Modifier.fillMaxWidth().focusRequester(serverFocus).onFocusChanged {
                                if (!it.isFocused) viewModel.discoverServerEndpoint()
                            },
                            label = { Text(stringResource(R.string.login_server_address)) },
                            keyboardOptions = KeyboardOptions(
                                keyboardType = KeyboardType.Uri,
                                autoCorrectEnabled = false,
                                imeAction = ImeAction.Next,
                            ),
                            keyboardActions = KeyboardActions(onNext = {
                                if (!viewModel.isLoggingIn) identifierFocus.requestFocus()
                            }),
                            supportingText = { serverFieldSupport(viewModel.managedHostName, viewModel.endpointDiscoveryState) },
                            singleLine = true,
                            // A managed login has no address to edit: its transport address is the tunnel's,
                            // which only exists once the SSH tunnel is open. Editing the field is how the form
                            // returns to a direct server, so it is disabled only while a host is named.
                            enabled = !viewModel.isLoggingIn && viewModel.managedHostName == null,
                            shape = MaterialTheme.shapes.medium,
                        )
                        LoginTunnelOptions(viewModel, activity, portFocus)
                        OutlinedTextField(
                            value = viewModel.identifier,
                            onValueChange = { viewModel.changeIdentifier(it) },
                            modifier = Modifier.fillMaxWidth().focusRequester(identifierFocus),
                            label = { Text(stringResource(R.string.login_identifier)) },
                            keyboardOptions = KeyboardOptions(
                                imeAction = if (showPassword && !viewModel.managedLoginSelected) ImeAction.Next else ImeAction.Done,
                            ),
                            keyboardActions = KeyboardActions(onNext = {
                                if (showPassword && !viewModel.managedLoginSelected) passwordFocus.requestFocus()
                            }),
                            singleLine = true,
                            // Address discovery does not consume the account. Keep IME focus while it runs.
                            enabled = !viewModel.isLoggingIn,
                            shape = MaterialTheme.shapes.medium,
                        )
                    }
                    if (showPassword && !viewModel.managedLoginSelected) {
                        PasswordTextField(
                            value = viewModel.passwordText,
                            onValueChange = { viewModel.changePassword(it) },
                            label = stringResource(R.string.login_password),
                            modifier = Modifier.focusRequester(passwordFocus),
                            onDone = { scope.launch { connectAction.bringIntoView() } },
                            enabled = !viewModel.isLoggingIn,
                            supportingText = credentialStatusLine(viewModel.credentialStatus),
                        )

                        LoginCheckboxRow(
                            checked = viewModel.rememberCredential,
                            enabled = !viewModel.isLoggingIn && (unlockMode != null || viewModel.debugFallbackAvailable),
                            onCheckedChange = { viewModel.rememberCredential = it },
                            label = stringResource(
                                    if (viewModel.debugFallbackAvailable) {
                                        R.string.login_remember_hint_debug
                                    } else {
                                        R.string.login_remember_hint
                                    },
                            )
                        )
                        when {
                            viewModel.debugFallbackAvailable -> Text(
                                stringResource(R.string.login_no_lock_screen_debug),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.error,
                            )

                            unlockMode == null -> Text(
                                stringResource(R.string.login_no_fingerprint),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )

                            unlockMode == VaultUnlockMode.DeviceUnlockWindow -> Text(
                                stringResource(R.string.vault_device_window_notice),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }

                    }
                    if (viewModel.ownerDeviceSignInAvailable) {
                        TextButton(onClick = { viewModel.signInWithOwnerDevice(activity) }, enabled = !viewModel.isLoggingIn && viewModel.endpointDiscoveryState != EndpointDiscoveryState.Checking) {
                            Text(stringResource(R.string.owner_device_sign_in))
                        }
                    }
                    if (!showPassword && !viewModel.managedLoginSelected) {
                        TextButton(onClick = { viewModel.useManualPassword = true }, enabled = !viewModel.isLoggingIn) {
                            Text(stringResource(R.string.desktop_use_password))
                        }
                    }
                    Button(
                        onClick = { if (viewModel.managedLoginSelected) onOpenServerCenter() else viewModel.submit(activity) },
                        enabled = !viewModel.isLoggingIn && viewModel.endpointDiscoveryState != EndpointDiscoveryState.Checking,
                        modifier = Modifier.fillMaxWidth().bringIntoViewRequester(connectAction),
                    ) { Text(stringResource(if (viewModel.managedLoginSelected) R.string.server_center_open else actionLabel)) }
                    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.End) {
                        TextButton(onClick = { viewModel.openConnections() }, enabled = !viewModel.isLoggingIn && viewModel.endpointDiscoveryState != EndpointDiscoveryState.Checking) {
                            Text(stringResource(R.string.desktop_switch_server))
                        }
                        TextButton(onClick = { viewModel.connectionDetailsOpen = !detailsOpen }, enabled = !viewModel.isLoggingIn && viewModel.endpointDiscoveryState != EndpointDiscoveryState.Checking) {
                            Text(stringResource(if (detailsOpen) R.string.desktop_hide_settings else R.string.desktop_connection_settings))
                        }
                    }
                }
            }
            // Setup and help remain reachable after the primary sign-in form.
            Column(
                modifier = Modifier.align(Alignment.End),
                horizontalAlignment = Alignment.End,
            ) {
                TextButton(onClick = { showHelp = true }) { Text(stringResource(R.string.help_title)) }
                TextButton(onClick = onOpenOwnerDevicePairing, enabled = !viewModel.isLoggingIn) {
                    Text(stringResource(R.string.owner_device_add))
                }
                TextButton(onClick = onOpenServerCenter, enabled = !viewModel.isLoggingIn) {
                    Text(stringResource(R.string.server_center_open))
                }
            }

            Spacer(Modifier.height(Spacing.md))

        }
    }

    if (viewModel.connectionsOpen) {
        ConnectionListScreen(
            logins = viewModel.logins,
            ownerDeviceServiceIds = viewModel.pairedOwnerDeviceServiceIds,
            // The row asks the same question the form does, through the same function, so a login
            // cannot be listed as having no password while the field above says one is saved.
            credentialStatus = { login -> viewModel.savedCredentialStatus(login.serviceId, login.identifier) },
            onSelected = { viewModel.connectSavedLogin(activity, it) },
            onOwnerDeviceSelected = { viewModel.connectOwnerDevice(activity, it) },
            onForgetPassword = { viewModel.forgetPassword(it) },
            onDeleteLogin = { viewModel.deleteLogin(it) },
            onDeleteOwnerDevice = { viewModel.deleteOwnerDevice(it) },
            onDismiss = { viewModel.closeConnections() },
        )
    }
}

/**
 * The wordmark above the form.
 *
 * It is the desktop client's own mark, drawn at the size the gradient plate used to occupy, which is
 * how the two ends of the app (signed out, signed in) read as one product. The artwork brings its own
 * colour and shape, so the plate it used to sit on is gone.
 */
@Composable
private fun LoginBrand() {
    Column(
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(Spacing.md),
    ) {
        DesktopIcon(icon = DesktopIcons.brand, size = 56.dp)
        Text(stringResource(R.string.app_name), style = MaterialTheme.typography.headlineSmall)
    }
}

/** The saved-password line beside the field, or nothing when none is stored. */
@Composable
private fun credentialStatusLine(status: CredentialStatus): (@Composable () -> Unit)? {
    val label = when (status) {
        CredentialStatus.None -> return null
        CredentialStatus.SavedByFingerprint -> stringResource(R.string.login_saved_password_fingerprint)
        CredentialStatus.SavedByScreenLock -> stringResource(R.string.login_saved_password_screen_lock)
        CredentialStatus.SavedInDebugBuild -> stringResource(R.string.login_saved_password_debug)
        CredentialStatus.Unavailable -> stringResource(R.string.login_saved_password_unavailable)
        CredentialStatus.Invalidated -> stringResource(R.string.login_saved_password_invalidated)
    }
    val color: Color = when (status) {
        CredentialStatus.Unavailable, CredentialStatus.Invalidated -> MaterialTheme.colorScheme.error
        else -> MaterialTheme.colorScheme.onSurfaceVariant
    }
    return {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Spacing.xs + 2.dp)) {
            DesktopIcon(icon = DesktopIcons.credentials, size = 16.dp)
            Text(label, style = MaterialTheme.typography.bodySmall, color = color)
        }
    }
}

/**
 * The line under the address field.
 *
 * A managed login has no address to report, so the field names its host instead; everything else keeps
 * the endpoint-probe feedback, which is only ever an early hint and never a precondition for the request.
 */
@Composable
private fun serverFieldSupport(managedHostName: String?, state: EndpointDiscoveryState) {
    if (managedHostName != null) {
        Text(
            stringResource(R.string.login_managed_host_field, managedHostName),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        return
    }
    endpointDiscoveryStatus(state)
}

@Composable
private fun endpointDiscoveryStatus(state: EndpointDiscoveryState) {
    val label = when (state) {
        EndpointDiscoveryState.Idle -> return
        EndpointDiscoveryState.Checking -> R.string.login_server_checking
        EndpointDiscoveryState.Found -> R.string.login_server_found
        EndpointDiscoveryState.InvalidAddress -> R.string.login_server_invalid
        EndpointDiscoveryState.Unavailable -> R.string.login_server_unavailable
    }
    val color = when (state) {
        EndpointDiscoveryState.InvalidAddress, EndpointDiscoveryState.Unavailable -> MaterialTheme.colorScheme.error
        else -> MaterialTheme.colorScheme.onSurfaceVariant
    }
    Text(stringResource(label), style = MaterialTheme.typography.bodySmall, color = color)
}
