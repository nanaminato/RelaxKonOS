package app.relaxkonos.mobile.ui.connect

import androidx.compose.material3.OutlinedTextField
import androidx.compose.runtime.key
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.input.ImeAction
import app.relaxkonos.mobile.ui.common.ClearSearchButton
import app.relaxkonos.mobile.ui.common.searchTerms
import app.relaxkonos.mobile.ui.common.foldCatalogWidth
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.layout.positionInParent
import kotlinx.coroutines.launch
import app.relaxkonos.mobile.ui.common.searchClearIcon
import app.relaxkonos.mobile.ui.common.searchShortcuts
import app.relaxkonos.mobile.ui.common.ActionLabel
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.SwipeToDismissBox
import androidx.compose.material3.SwipeToDismissBoxValue
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberSwipeToDismissBoxState
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.rememberUpdatedState
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.CredentialStatus
import app.relaxkonos.mobile.core.net.HostOperatingSystemKind
import app.relaxkonos.mobile.security.model.SavedLogin
import app.relaxkonos.mobile.ui.common.ConfirmDangerousDialog
import app.relaxkonos.mobile.ui.common.EmptyState
import app.relaxkonos.mobile.ui.common.IconBadge
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.formatTimestamp
import app.relaxkonos.mobile.ui.icons.ServerPlatformBadge
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.icons.hostPlatformMark
import app.relaxkonos.mobile.ui.theme.Radius
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.CancellationException

/**
 * The saved-login picker shown from the sign-in screen.
 *
 * Each row offers two actions that never stand in for each other
 * (`LoginCredentials.Design.md` §6.3): **forget the password** drops the credential
 * and keeps the login, **delete login** drops both. Both address exactly one row — nothing here acts on
 * a server address alone, because one server can hold several accounts and their records are independent.
 *
 * Whether a password is saved is asked of the vault rather than read from the profile list, so the list
 * cannot claim a credential the user already removed (§4.2).
 *
 * The rows are scrollable: the number of saved logins is the user's business, and a dialog that clips
 * its own content would hide the very action the list exists for.
 *
 * Each row carries its host's operating system mark once the server has answered what it runs on
 * (§6.3). That answer is fetched when the list is opened (`HostOperatingSystemLookup`), so a row whose
 * answer arrives late simply re-renders with its mark instead of holding up the dialog.
 */
@Composable
fun ConnectionListScreen(
    logins: List<SavedLogin>,
    ownerDeviceServiceIds: List<String>,
    credentialStatus: (SavedLogin) -> CredentialStatus,
    onSelected: (SavedLogin) -> Unit,
    onOwnerDeviceSelected: (String) -> Unit,
    onForgetPassword: (SavedLogin) -> Unit,
    onDeleteLogin: (SavedLogin) -> Unit,
    onDismiss: () -> Unit,
    onDeleteOwnerDevice: (String) -> Unit,
) {
    val currentOwnerDeviceServiceIds by rememberUpdatedState(ownerDeviceServiceIds)
    val currentLogins by rememberUpdatedState(logins)
    val currentCredentialStatus by rememberUpdatedState(credentialStatus)
    val currentForget by rememberUpdatedState(onForgetPassword)
    val currentDeleteOwnerDevice by rememberUpdatedState(onDeleteOwnerDevice)
    var ownerDeleteTarget by remember { mutableStateOf<String?>(null) }
    var ownerMutationFailed by remember { mutableStateOf(false) }
    val currentDelete by rememberUpdatedState(onDeleteLogin)
    val lifecycleOwner = LocalLifecycleOwner.current
    var attached by remember { mutableStateOf(false) }
    var closed by remember { mutableStateOf(false) }
    var confirmationToken by remember { mutableStateOf<Any?>(null) }
    var forgetTarget by remember { mutableStateOf<SavedLogin?>(null) }
    var deleteTarget by remember { mutableStateOf<SavedLogin?>(null) }
    var actionTarget by remember { mutableStateOf<SavedLogin?>(null) }
    var mutationFailed by remember(forgetTarget, deleteTarget) { mutableStateOf(false) }

    fun dismissActions() {
        confirmationToken = null
        ownerDeleteTarget = null
        ownerMutationFailed = false
        actionTarget = null
        forgetTarget = null
        deleteTarget = null
        mutationFailed = false
    }
    DisposableEffect(lifecycleOwner) {
        attached = true
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) dismissActions()
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose {
            attached = false
            confirmationToken = null
            lifecycleOwner.lifecycle.removeObserver(observer)
        }
    }
    fun canAct() = attached && !closed && lifecycleOwner.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
    fun currentRecord(target: SavedLogin?) = target?.let { selected ->
        currentLogins.firstOrNull { it.serviceId == selected.serviceId && it.identifier == selected.identifier }
    }
    fun leave(action: () -> Unit) {
        if (!canAct()) return
        closed = true
        dismissActions()
        action()
    }
    fun openConfirmation(login: SavedLogin, forgetting: Boolean) {
        if (!canAct()) return
        val current = currentRecord(login) ?: return
        dismissActions()
        confirmationToken = Any()
        if (forgetting) forgetTarget = current else deleteTarget = current
    }
    fun confirm(token: Any?, login: SavedLogin, forgetting: Boolean) {
        if (token == null || confirmationToken !== token) return
        if (!canAct()) { confirmationToken = null; return }
        val current = currentRecord(login)
        if (current == null) { dismissActions(); return }
        if (forgetting && currentCredentialStatus(current) == CredentialStatus.None) {
            confirmationToken = null
            return
        }
        confirmationToken = null
        mutationFailed = false
        try {
            if (forgetting) currentForget(current) else currentDelete(current)
            dismissActions()
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            mutationFailed = true
            confirmationToken = Any()
        }
    }

    LaunchedEffect(ownerDeviceServiceIds) {
        if (ownerDeleteTarget != null && ownerDeleteTarget !in currentOwnerDeviceServiceIds) dismissActions()
    }

    LaunchedEffect(logins) {
        if (currentRecord(actionTarget) == null) actionTarget = null
        if (forgetTarget != null && currentRecord(forgetTarget) == null) dismissActions()
        if (deleteTarget != null && currentRecord(deleteTarget) == null) dismissActions()
    }

    AlertDialog(
        onDismissRequest = { leave(onDismiss) },
        title = { Text(stringResource(R.string.connections_title)) },
        text = {
            ConnectionDirectory(logins, ownerDeviceServiceIds) { devices, accounts ->
                devices.forEach { serviceId ->
                    OwnerDeviceEntry(serviceId = serviceId,
                        onSelect = { if (serviceId in currentOwnerDeviceServiceIds) leave { onOwnerDeviceSelected(serviceId) } },
                        onRemove = {
                            if (canAct() && serviceId in currentOwnerDeviceServiceIds) {
                                dismissActions()
                                confirmationToken = Any()
                                ownerDeleteTarget = serviceId
                            }
                        })
                }
                accounts.forEach { login ->
                    key(login.serviceId, login.identifier) {
                        SwipeableSavedLoginEntry(
                            login = login,
                            statusLabel = credentialStatusLabel(credentialStatus(login)),
                            onSelect = { currentRecord(login)?.let { current -> leave { onSelected(current) } } },
                            onManage = { if (canAct()) { dismissActions(); actionTarget = currentRecord(login) } },
                        )
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = { leave(onDismiss) }) { Text(stringResource(R.string.common_close)) } },
    )

    ownerDeleteTarget?.takeIf { it in currentOwnerDeviceServiceIds }?.let { serviceId ->
        val token = confirmationToken
        ConfirmDangerousDialog(
            title = stringResource(R.string.connections_remove_device),
            message = stringResource(R.string.connections_remove_device_message, serviceId),
            confirmLabel = stringResource(R.string.connections_remove_device),
            extraContent = {
                if (ownerMutationFailed) Text(stringResource(R.string.connections_mutation_failed), color = MaterialTheme.colorScheme.error)
            },
            onConfirm = {
                if (token != null && confirmationToken === token && canAct() && serviceId in currentOwnerDeviceServiceIds) {
                    confirmationToken = null
                    try {
                        currentDeleteOwnerDevice(serviceId)
                        dismissActions()
                    } catch (cancelled: CancellationException) {
                        throw cancelled
                    } catch (_: Exception) {
                        ownerMutationFailed = true
                        confirmationToken = Any()
                    }
                }
            },
            onDismiss = { if (confirmationToken === token && canAct()) dismissActions() },
        )
    }

    currentRecord(actionTarget)?.let { login ->
        AlertDialog(
            onDismissRequest = { actionTarget = null },
            title = { Text(stringResource(R.string.connections_actions_title)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    Text(login.displayName ?: login.serviceId)
                    Text(login.identifier, style = MaterialTheme.typography.bodyMedium)
                    OutlinedButton(
                        enabled = credentialStatus(login) != CredentialStatus.None,
                        onClick = { openConfirmation(login, true) },
                        modifier = Modifier.fillMaxWidth(),
                    ) { Text(stringResource(R.string.connections_forget_password)) }
                    Button(
                        onClick = { openConfirmation(login, false) },
                        modifier = Modifier.fillMaxWidth(),
                        colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error),
                    ) { ActionLabel(R.string.common_delete) }
                }
            },
            confirmButton = { TextButton(onClick = { actionTarget = null }) { Text(stringResource(R.string.common_close)) } },
        )
    }

    currentRecord(forgetTarget)?.let { login ->
        val token = confirmationToken
        ConfirmDangerousDialog(
            title = stringResource(R.string.connections_forget_title),
            message = stringResource(R.string.connections_forget_message, login.serviceId, login.identifier),
            confirmLabel = stringResource(R.string.connections_forget_password),
            confirmEnabled = credentialStatus(login) != CredentialStatus.None,
            extraContent = {
                if (mutationFailed) Text(stringResource(R.string.connections_mutation_failed), color = MaterialTheme.colorScheme.error)
            },
            onConfirm = { confirm(token, login, true) },
            onDismiss = ::dismissActions,
        )
    }

    currentRecord(deleteTarget)?.let { login ->
        val token = confirmationToken
        ConfirmDangerousDialog(
            title = stringResource(R.string.connections_delete_title),
            message = stringResource(R.string.connections_delete_message, login.serviceId, login.identifier),
            confirmLabel = stringResource(R.string.common_delete),
            extraContent = {
                if (mutationFailed) Text(stringResource(R.string.connections_mutation_failed), color = MaterialTheme.colorScheme.error)
            },
            onConfirm = { confirm(token, login, false) },
            onDismiss = ::dismissActions,
        )
    }
}

@Composable
internal fun ConnectionDirectory(
    logins: List<SavedLogin>,
    ownerDeviceServiceIds: List<String>,
    active: Boolean = true,
    header: (@Composable () -> Unit)? = null,
    footer: (@Composable () -> Unit)? = null,
    content: @Composable (List<String>, List<SavedLogin>) -> Unit,
) {
    var query by remember { mutableStateOf(TextFieldValue()) }
    val field = remember { FocusRequester() }
    val terms = remember(query.text) { searchTerms(query.text.foldCatalogWidth()) }
    fun matches(vararg fields: String?) = terms.all { term ->
        fields.any { it?.foldCatalogWidth()?.contains(term, ignoreCase = true) == true }
    }
    val devices = ownerDeviceServiceIds.filter { matches(it) }
    val accounts = logins.filter { matches(it.displayName, it.serviceId, it.identifier) }
    val searchable = logins.size + ownerDeviceServiceIds.size >= 5 || query.text.isNotEmpty()
    if (footer == null && logins.isEmpty() && ownerDeviceServiceIds.isEmpty()) {
        EmptyState(text = stringResource(R.string.connections_empty))
    } else {
        val keyboard = LocalSoftwareKeyboardController.current
        val focus = LocalFocusManager.current
        BackHandler(enabled = active && query.text.isNotEmpty()) {
            keyboard?.hide()
            focus.clearFocus()
            query = TextFieldValue()
        }
        val directory = rememberScrollState()
        val scroll = if (terms.isEmpty()) directory else key(terms) { rememberScrollState() }
        BoxWithConstraints {
            val short = maxHeight < 180.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
            val scope = rememberCoroutineScope()
            var resultsTop by remember { mutableIntStateOf(0) }
            fun clearQuery() {
                query = TextFieldValue()
                field.requestFocus()
                if (short) scope.launch { directory.scrollTo(0) }
            }
            val shortcuts = if (searchable) Modifier.searchShortcuts(query.text, focus = {
                field.requestFocus()
                query = query.copy(selection = TextRange(0, query.text.length), composition = null)
                if (short) scope.launch { scroll.scrollTo(0) }
            }, clear = ::clearQuery) else Modifier
            Column(
                modifier = if (short) shortcuts.verticalScroll(scroll) else shortcuts,
                verticalArrangement = Arrangement.spacedBy(Spacing.sm),
            ) {
                header?.invoke()
                if (searchable) OutlinedTextField(
                    value = query, onValueChange = { query = it }, singleLine = true,
                    modifier = Modifier.fillMaxWidth().focusRequester(field),
                    label = { Text(stringResource(R.string.connections_search)) },
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = {
                        keyboard?.hide()
                        if (terms.isNotEmpty()) scope.launch { scroll.scrollTo(if (short) resultsTop else 0) }
                    }),
                    trailingIcon = searchClearIcon(query.text, onClear = ::clearQuery),
                )
                Column(
                    modifier = if (short) Modifier.onPlaced { resultsTop = it.positionInParent().y.toInt() }
                        else Modifier.weight(1f, fill = false).verticalScroll(scroll),
                    verticalArrangement = Arrangement.spacedBy(Spacing.sm),
                ) {
                    if (terms.isNotEmpty() && devices.isEmpty() && accounts.isEmpty()) {
                        EmptyState(text = stringResource(R.string.connections_no_matches), action = if (short) {
                            { ClearSearchButton { refocus ->
                                if (refocus) clearQuery() else query = TextFieldValue()
                            } }
                        } else null)
                    } else {
                        content(devices, accounts)
                        if (footer == null) PlatformTrademarkLegend()
                        if (terms.isEmpty()) footer?.invoke()
                    }
                }
            }
        }
    }
}

@Composable
private fun OwnerDeviceEntry(serviceId: String, onSelect: () -> Unit, onRemove: () -> Unit) {
    ListRow(
        title = stringResource(R.string.connections_windows_device),
        subtitle = serviceId,
        supporting = stringResource(R.string.connections_windows_device_support),
        trailing = {
            TextButton(onClick = onRemove) { Text(stringResource(R.string.connections_remove_device)) }
        },
        leading = { ServerPlatformBadge(serviceId) },
        onClick = onSelect,
    )
}

/** Small legend makes the operating-system marks unambiguous without claiming a server version we do not know. */
@Composable
private fun PlatformTrademarkLegend() {
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm), verticalAlignment = Alignment.CenterVertically) {
            // Driven by the same mapping the rows use, so the legend cannot end up advertising a mark
            // that no row can ever show (or miss one that a row can).
            HostOperatingSystemKind.entries
                .filter { it != HostOperatingSystemKind.Unknown }
                .forEach { IconBadge(icon = hostPlatformMark(it)) }
        }
        Text(
            stringResource(R.string.connections_platform_trademarks),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

/** A left swipe exposes the destructive management path without competing with the connect tap. */
@OptIn(ExperimentalMaterial3Api::class)
@Suppress("DEPRECATION") // The current Material state API needs this callback to keep the row open.
@Composable
private fun SwipeableSavedLoginEntry(
    login: SavedLogin,
    statusLabel: String,
    onSelect: () -> Unit,
    onManage: () -> Unit,
) {
    val dismissState = rememberSwipeToDismissBoxState(
        confirmValueChange = { target ->
            if (target == SwipeToDismissBoxValue.EndToStart) onManage()
            false
        },
    )
    SwipeToDismissBox(
        state = dismissState,
        enableDismissFromStartToEnd = false,
        backgroundContent = {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(MaterialTheme.colorScheme.errorContainer, RoundedCornerShape(Radius.md))
                    .padding(horizontal = Spacing.md, vertical = Spacing.sm),
                horizontalArrangement = Arrangement.End,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    stringResource(R.string.connections_forget_password),
                    color = MaterialTheme.colorScheme.onErrorContainer,
                    style = MaterialTheme.typography.labelMedium,
                )
                Spacer(Modifier.width(Spacing.md))
                Text(
                    stringResource(R.string.common_delete),
                    color = MaterialTheme.colorScheme.onErrorContainer,
                    style = MaterialTheme.typography.labelMedium,
                )
            }
        },
    ) {
        Surface(shape = RoundedCornerShape(Radius.md), color = MaterialTheme.colorScheme.surface) {
            ListRow(
                title = login.displayName ?: login.serviceId,
                subtitle = login.displayName?.let { login.directServerUrl },
                supporting = listOf(
                    stringResource(
                        if (login.serviceIdKind == app.relaxkonos.mobile.servercenter.ServerServiceIdKind.SshTunnelProfile) R.string.login_tunnel_toggle
                        else if (login.directServerUrl == null) R.string.connections_managed_server
                        else R.string.connections_direct_server,
                    ),
                    login.identifier,
                    statusLabel,
                    formatTimestamp(login.lastUsedEpochMillis),
                ).joinToString(" · "),
                // The host's own operating system once the server has said what it is, the generic
                // connection mark while it has not: a row never guesses a platform from an address
                // (`LoginCredentials.Design.md` §6.3).
                leading = {
                    ServerPlatformBadge(login.serviceId)
                },
                trailing = {
                    IconButton(onClick = onManage) {
                        DesktopIcon(
                            icon = DesktopIcons.overflow,
                            contentDescription = stringResource(R.string.connections_actions_title),
                        )
                    }
                },
                onClick = onSelect,
            )
        }
    }
}

/** Localised state of the saved password for one login. */
@Composable
internal fun credentialStatusLabel(status: CredentialStatus): String = stringResource(
    when (status) {
        CredentialStatus.None -> R.string.connections_no_password
        CredentialStatus.SavedByFingerprint -> R.string.connections_saved_password
        CredentialStatus.SavedByScreenLock -> R.string.connections_saved_password_screen_lock
        CredentialStatus.SavedInDebugBuild -> R.string.connections_saved_password_debug
        CredentialStatus.Unavailable -> R.string.connections_password_unavailable
        CredentialStatus.Invalidated -> R.string.connections_password_invalidated
    },
)
