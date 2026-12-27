package app.relaxkonos.mobile.ui.manage.squid

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.manage.components.ComponentDependencyAction
import app.relaxkonos.mobile.ui.nav.Routes
import app.relaxkonos.mobile.ui.theme.Spacing

@OptIn(ExperimentalLayoutApi::class)
@Composable fun SquidScreen(onBack: () -> Unit, modifier: Modifier = Modifier, onOpenComponents: () -> Unit = {}) {
    val container = appContainer()
    val model: SquidViewModel = viewModel(factory = viewModelFactory { initializer { SquidViewModel(container.session, container.squid) } })
    val owner = container.activeSession
    val state = model.state
    val visible = state.owner === owner
    val snapshot = state.snapshot.takeIf { visible }
    val draft = if (visible) state.draft else SquidDraft()
    val pending = state.pending.takeIf { visible }
    val ready = visible && !state.busy && pending == null && state.listenerPending == null
    val manage = ready && owner?.privilegedOperations == true && owner.controller
    val available = manage && snapshot?.status?.installed == true && snapshot.status.supported
    val normal = available && snapshot?.status?.recoveryRequired == false
    val accountManage = normal && state.accountsKnown
    var editor by remember(owner) { mutableStateOf<String?>(null) }
    var section by rememberSaveable(owner) { mutableStateOf("overview") }
    var selected by remember(owner) { mutableStateOf<SquidAccount?>(null) }
    var leave by remember(owner) { mutableStateOf<(() -> Unit)?>(null) }
    val dirty = visible && state.draft != state.initial
    val navigate: (() -> Unit) -> Unit = { action -> if (dirty || state.busy || pending != null) leave = action else action() }
    LaunchedEffect(owner, state.owner) { if (owner != null && visible) model.refresh() }
    DisposableEffect(owner) { onDispose { model.stop() } }
    BackHandler(dirty || state.busy || pending != null) { navigate(onBack) }
    WorkspaceColumn(stringResource(R.string.squid_title), { navigate(onBack) },
        listOf(WorkspaceDestination("overview", R.string.workspace_overview), WorkspaceDestination("access", R.string.squid_access), WorkspaceDestination("configuration", R.string.squid_preview), WorkspaceDestination("records", R.string.workspace_records)),
        section, { section = it }, modifier, stateKey = owner, titleActions = { ComponentDependencyAction(Routes.MANAGE_SQUID, onOpenComponents) }) {
        if (owner?.capabilities?.contains(ServerCapabilities.GATEWAY_PROXY) != true) {
            Text(stringResource(R.string.error_capability_missing)); return@WorkspaceColumn
        }
        PageActionRow(refresh = { TextButton(enabled = visible && !state.busy, onClick = model::refresh) { Text(stringResource(R.string.squid_refresh)) } },
            actions = {  })
        RefreshProgressIndicator(visible && state.busy)
        state.problem?.takeIf { visible }?.let { SquidProblem(it) }
        if (!owner.controller) Text(stringResource(R.string.squid_read_only))
        WorkspaceSection(section == "overview") {
            if (visible) {
                if (owner.controller && owner.privilegedOperations) {
                    SquidPortReview(state, model::port) { model.listener(state,it) }
                }
                val native = state.native
                if (native != null && native.service in setOf("running", "stopped")) {
                    ManagementCard {
                        Text(stringResource(R.string.squid_native_listeners,
                            native.listeners.joinToString(", ") { it?.toString() ?: "?" }.ifEmpty { "—" }))
                        if (native.outcome == "partial") Text(stringResource(R.string.squid_native_partial))
                    }
                } else if (!state.busy && native?.service != "absent") {
                    Text(stringResource(R.string.squid_native_unavailable))
                }
            }
            snapshot?.let { facts ->
                val status = facts.status
                ManagementCard {
                    when {
                        !status.supported -> Text(stringResource(R.string.squid_unsupported))
                        !status.installed -> Text(stringResource(R.string.squid_install_required))
                        status.recoveryRequired -> Text(stringResource(R.string.squid_recovery_required), color = MaterialTheme.colorScheme.error)
                        else -> {
                            Text(stringResource(if (status.running) R.string.squid_running else R.string.squid_stopped))
                            Text(stringResource(if (status.enabled) R.string.squid_enabled else R.string.squid_disabled))
                        }
                    }
                    if (status.supported && status.installed) {
                        if (manage) SquidServiceActions(owner.sessionInstanceId, facts) { action ->
                            model.lifecycle(owner, facts, action)
                        }
                        Text(stringResource(R.string.squid_revisions, facts.desiredRevision, facts.publishedRevision?.toString() ?: "—"))
                        Text(stringResource(if (facts.matchesPublishedConfiguration) R.string.squid_matching else R.string.squid_unconfirmed))
                    }
                    if (status.supported && !status.packageManagementSupported) Text(stringResource(R.string.squid_package_unsupported))
                    facts.lastProblemCode?.let { SquidProblem(it) }
                }
            }
            if (snapshot == null && !state.busy && state.problem == null) Text(stringResource(R.string.squid_unavailable))
            if (visible) SquidListenerSummary(state)
            Button(enabled = manage, onClick = { editor = "configuration" }) { Text(stringResource(R.string.squid_edit_configuration)) }

        }
        WorkspaceSection(section == "access") {
            Button(enabled = manage, onClick = { editor = "access" }) { Text(stringResource(R.string.squid_edit_access)) }
            Button(enabled = accountManage, onClick = { selected = null; editor = "account" }) { Text(stringResource(R.string.squid_account_create)) }
            Text(stringResource(R.string.squid_auth_hint))
            if (draft.accessMode != SquidAccessMode.IpWhitelist && state.accounts.none { it.enabled }) Text(stringResource(R.string.squid_no_accounts), color = MaterialTheme.colorScheme.error)
            state.accounts.takeIf { visible }?.forEach { account ->
                OutlinedButton(onClick = { selected = account; editor = "account" }, enabled = accountManage) {
                    Text(account.username + " · " + stringResource(if (account.enabled) R.string.squid_account_enabled else R.string.squid_account_disabled))
                }
            }

        }
        WorkspaceSection(section == "configuration") {
            Text(stringResource(R.string.squid_runtime_note))
            state.validation?.takeIf { visible }?.let { SquidValidationFeedback(it) }
            SelectionContainer { Text(state.preview.takeIf { visible } ?: "") }
        }
        WorkspaceSection(section == "records") {
            pending?.let {
                Text(stringResource(R.string.squid_pending))
                SelectionContainer { Text(it.operationId ?: it.key) }
                Button(enabled = visible && !state.busy, onClick = model::resume) { Text(stringResource(R.string.squid_resume)) }
            }
            state.operation?.takeIf { visible }?.let { operation ->
                Text(stringResource(R.string.squid_operation))
                SelectionContainer { Text(operation.operationId) }
                Text(stringResource(when (operation.state) {
                    ProxyOperationState.Queued -> R.string.squid_operation_queued; ProxyOperationState.Running -> R.string.squid_operation_running
                    ProxyOperationState.Succeeded -> R.string.squid_operation_succeeded; ProxyOperationState.Failed -> R.string.squid_operation_failed
                    ProxyOperationState.Cancelled -> R.string.squid_operation_cancelled; ProxyOperationState.Interrupted -> R.string.squid_operation_interrupted
                }))
                if (operation.problemCode.isNotEmpty()) SquidProblem(operation.problemCode)
            }
        }
        if (pending != null && section != "records") TextButton(onClick = { section = "records" }) { Text(stringResource(R.string.squid_resume)) }
    }
    editor?.let { activeEditor -> WorkspaceEditorDialog(
        stringResource(when (activeEditor) {
            "configuration" -> R.string.squid_edit_configuration
            "access" -> R.string.squid_edit_access
            else -> if (selected == null) R.string.squid_account_create else R.string.squid_access
        }),
        visible && state.busy, { editor = null }) {
        if (activeEditor != "account") Text(stringResource(R.string.proxy_editor_draft_hint))
        state.problem?.takeIf { visible }?.let { SquidProblem(it) }
        when (activeEditor) {
            "configuration" -> {
                fun update(value: SquidDraft) = model.edit(value)
                SquidField(R.string.squid_bind_address, draft.address, manage) { update(draft.copy(address = it)) }
                SquidField(R.string.squid_port, draft.port, manage, error = R.string.squid_listen_range.takeIf { draft.listenPort == null }) { update(draft.copy(port = it)) }
                SquidToggle(R.string.squid_remote_clients, draft.remote, manage) { update(draft.copy(remote = it)) }
                Text(stringResource(R.string.squid_list_hint))
                SquidField(R.string.squid_networks, draft.networks, manage, multiline = true) { update(draft.copy(networks = it)) }
                SquidField(R.string.squid_allowed_domains, draft.allowed, manage, multiline = true) { update(draft.copy(allowed = it)) }
                SquidField(R.string.squid_denied_domains, draft.denied, manage, multiline = true) { update(draft.copy(denied = it)) }
                SquidField(R.string.squid_upstream_host, draft.parent, manage) { update(draft.copy(parent = it)) }
                if (draft.parent.isNotBlank()) SquidField(R.string.squid_upstream_port, draft.parentPort, manage,
                    error = R.string.squid_upstream_range.takeIf { draft.upstreamPort == null }) { update(draft.copy(parentPort = it)) }
                SquidToggle(R.string.squid_adopt, draft.adopt, normal) { update(draft.copy(adopt = it)) }
                SquidDraftActions(
                    state, manage, available, model::loadSaved, model::preview, model::validate,
                )
                state.validation?.takeIf { visible }?.let { SquidValidationFeedback(it) }
                SelectionContainer { Text(state.preview.takeIf { visible } ?: "") }
            }
            "access" -> {
                SquidAccessMode.entries.forEach { mode ->
                    Row(Modifier.fillMaxWidth()) {
                        RadioButton(selected = draft.accessMode == mode, onClick = { model.edit(draft.copy(accessMode = mode)) }, enabled = manage)
                        Text(stringResource(when (mode) {
                            SquidAccessMode.IpWhitelist -> R.string.squid_mode_ip
                            SquidAccessMode.Password -> R.string.squid_mode_password
                            SquidAccessMode.PasswordAndIpWhitelist -> R.string.squid_mode_both
                        }), Modifier.weight(1f).padding(top = 12.dp))
                    }
                }

                Text(stringResource(R.string.squid_auth_hint))
            }
            "account" -> if (visible) SquidAccountEditor(state, selected, accountManage) { request ->
                model.account(state, request)
                editor = null
            }
        }
    } }
    if (leave != null) AlertDialog(onDismissRequest = { leave = null }, text = { Text(stringResource(R.string.squid_close_message)) },
        confirmButton = { TextButton(onClick = { val action = leave; leave = null; action?.invoke() }) { Text(stringResource(R.string.squid_confirm)) } },
        dismissButton = { TextButton(onClick = { leave = null }) { Text(stringResource(R.string.squid_cancel)) } })
}
@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SquidAccountEditor(state: SquidState, selected: SquidAccount?, enabled: Boolean, submit: (SquidAccountMutation) -> Unit) {
    var username by remember(state.owner, selected) { mutableStateOf(selected?.username.orEmpty()) }
    var password by remember(state.owner, selected) { mutableStateOf("") }
    var deleting by remember(state, selected, enabled) { mutableStateOf(false) }
    val nameError = when {
        !Regex("[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}").matches(username) -> R.string.squid_name_format
        selected == null && state.accounts.any { it.username == username } -> R.string.squid_name_taken
        else -> null
    }
    val validPassword = password.length in 8..128 && password.none { Character.isISOControl(it) }
    if (selected == null) {
        SquidField(R.string.squid_account_name, username, enabled, error = nameError.takeIf { username.isNotEmpty() }) { username = it }
    } else {
        Text(selected.username, style = MaterialTheme.typography.titleMedium)
        if (selected !in state.accounts) return
    }
    OutlinedTextField(value = password, onValueChange = { password = it },
        label = { Text(stringResource(R.string.squid_account_password)) },
        visualTransformation = androidx.compose.ui.text.input.PasswordVisualTransformation(),
        isError = password.isNotEmpty() && !validPassword,
        supportingText = { Text(stringResource(R.string.squid_password_format)) },
        enabled = enabled, singleLine = true, modifier = Modifier.fillMaxWidth())
    Button(enabled = enabled && nameError == null && validPassword, onClick = {
        val action = if (selected == null) SquidAccountAction.Create else SquidAccountAction.SetPassword
        val request = SquidAccountMutation(action, username, password)
        password = ""
        submit(request)
    }) { Text(stringResource(if (selected == null) R.string.squid_account_create else R.string.squid_account_reset)) }
    if (selected == null) return
    if (state.protects(selected)) {
        Text(stringResource(R.string.squid_last_account))
        return
    }
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        OutlinedButton(enabled = enabled, onClick = {
            submit(SquidAccountMutation(SquidAccountAction.SetEnabled, username, enabled = !selected.enabled))
        }) { Text(stringResource(if (selected.enabled) R.string.squid_account_disable else R.string.squid_account_enable)) }
        OutlinedButton(enabled = enabled, onClick = { deleting = true }) { Text(stringResource(R.string.squid_account_delete)) }
    }
    if (deleting) ConfirmDangerousDialog(
        title = stringResource(R.string.squid_account_delete),
        message = stringResource(R.string.squid_delete_message, username),
        confirmLabel = stringResource(R.string.squid_account_delete),
        onDismiss = { deleting = false },
        onConfirm = {
            if (deleting) {
                deleting = false
                submit(SquidAccountMutation(SquidAccountAction.Delete, username))
            }
        },
    )
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SquidDraftActions(
    state: SquidState, manage: Boolean, available: Boolean,
    onLoad: () -> Unit, onPreview: () -> Unit, onValidate: () -> Unit,
) {
    val draft = state.draft
    val canLoad = manage && state.snapshot != null
    var confirmLoad by remember(state, canLoad) { mutableStateOf(false) }
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        OutlinedButton(enabled = canLoad, onClick = {
            if (draft != state.initial) confirmLoad = true else onLoad()
        }) { Text(stringResource(R.string.squid_load)) }
        OutlinedButton(enabled = manage && draft.validPorts, onClick = onPreview) { Text(stringResource(R.string.squid_preview)) }
        OutlinedButton(enabled = available && draft.validPorts, onClick = onValidate) { Text(stringResource(R.string.squid_validate)) }
    }
    if (confirmLoad) {
        ConfirmDangerousDialog(
            title = stringResource(R.string.squid_load),
            message = stringResource(R.string.squid_replace_draft),
            confirmLabel = stringResource(R.string.squid_replace),
            onDismiss = { confirmLoad = false },
            onConfirm = {
                if (confirmLoad) {
                    confirmLoad = false
                    onLoad()
                }
            },
        )
    }
}

@Composable private fun SquidField(label: Int, value: String, enabled: Boolean, multiline: Boolean = false, error: Int? = null, change: (String) -> Unit) {
    OutlinedTextField(value, change, label = { Text(stringResource(label)) }, enabled = enabled, singleLine = !multiline,
        isError = error != null, supportingText = if (error != null) { { Text(stringResource(error)) } } else null,
        minLines = if (multiline) 3 else 1, modifier = Modifier.fillMaxWidth())
}
@Composable private fun SquidToggle(label: Int, value: Boolean, enabled: Boolean, change: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth()) { Checkbox(value, change, enabled = enabled); Text(stringResource(label), Modifier.weight(1f).padding(top = 12.dp)) }
}
@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SquidServiceActions(login: String, snapshot: SquidSnapshot, submit: (SquidAction) -> Unit) {
    var confirming by remember(login, snapshot) { mutableStateOf<SquidAction?>(null) }
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        snapshot.status.serviceActions().forEach { action ->
            OutlinedButton(onClick = {
                if (action == SquidAction.Stop || action == SquidAction.Restart) confirming = action
                else submit(action)
            }) { Text(stringResource(action.label())) }
        }
    }
    confirming?.let { action ->
        val stop = action == SquidAction.Stop
        ConfirmDangerousDialog(
            title = stringResource(if (stop) R.string.squid_stop_title else R.string.squid_restart_title),
            message = stringResource(if (stop) R.string.squid_stop_message else R.string.squid_restart_message),
            confirmLabel = stringResource(action.label()),
            onConfirm = {
                if (confirming == action) {
                    confirming = null
                    submit(action)
                }
            },
            onDismiss = { confirming = null },
        )
    }
}

private fun SquidAction.label(): Int = when (this) {
    SquidAction.Start -> R.string.squid_start; SquidAction.Stop -> R.string.squid_stop; SquidAction.Restart -> R.string.squid_restart
    SquidAction.Install -> R.string.squid_install; SquidAction.Uninstall -> R.string.squid_uninstall
    SquidAction.Reload -> R.string.squid_reload; SquidAction.Enable -> R.string.squid_enable; SquidAction.Disable -> R.string.squid_disable
}

@Composable
internal fun SquidListenerSummary(state: SquidState) {
    val draft = state.draft
    val source = when {
        draft != state.initial -> R.string.squid_draft_listener
        state.snapshot?.configuration != null -> R.string.squid_saved_listener
        else -> return
    }
    val address = draft.address.trim().ifBlank { "—" }
    val host = if (':' in address && !address.startsWith("[")) "[$address]" else address
    Text(stringResource(source, host, draft.port.ifBlank { "—" }))
}

@Composable
internal fun SquidValidationFeedback(validation: SquidValidation) {
    if (validation.valid) Text(stringResource(R.string.squid_validation_ok))
    else SquidProblem(validation.problemCode?.takeIf { it.isNotBlank() } ?: "squid.invalid")
    if (validation.diagnostics.isNotBlank()) SelectionContainer { Text(validation.diagnostics) }
}

@Composable
internal fun SquidProblem(code: String) {
    if (code.isBlank()) return
    val message = squidProblem(code)
    SelectionContainer { Text(message, color = MaterialTheme.colorScheme.error) }
}

@Composable private fun squidProblem(code: String): String = when (code) {
    "squid.listener.address_unavailable" -> stringResource(R.string.squid_address_unavailable)
    "squid.listener.port_in_use" -> stringResource(R.string.squid_port_in_use)
    "squid.process.failed" -> stringResource(R.string.squid_process_failed)
    "squid.configuration.adoption_required" -> stringResource(R.string.squid_adoption_required)
    "squid.invalid_port" -> stringResource(R.string.squid_invalid_port)
    "squid.invalid", "squid.configuration.invalid", "squid.configuration.parse_failed" -> stringResource(R.string.squid_invalid)
    "squid.recovery.required" -> stringResource(R.string.squid_recovery_required)
    "squid.runtime.unavailable" -> stringResource(R.string.squid_install_required)
    "squid.pending", "squid.publication.unconfirmed" -> stringResource(R.string.squid_pending)
    "squid.unavailable", "squid.helper.unavailable" -> stringResource(R.string.squid_unavailable)
    else -> stringResource(R.string.squid_problem_code, code)
}

@Composable
internal fun SquidPortReview(state: SquidState, edit: (String) -> Unit, action: (ListenerAction) -> Unit) {
    val target = state.native?.target
    val enabled = !state.busy && state.pending == null
    if (state.listenerPending != null) {
        ManagementCard {
            Text(stringResource(R.string.squid_listener_unknown))
            SelectionContainer { Text(state.listenerPending) }
            OutlinedButton(enabled = enabled, onClick = { action(ListenerAction.Lookup) }) {
                Text(stringResource(R.string.squid_listener_lookup))
            }
        }
        return
    }
    state.receipt?.let { receipt ->
        Text(stringResource(when (receipt.outcome) {
            "configurationOnly" -> R.string.squid_listener_saved
            "verified" -> R.string.squid_listener_verified
            "compensated" -> R.string.squid_listener_restored
            "reconciledCandidate" -> R.string.squid_listener_reconciled_candidate
            "reconciledOriginal" -> R.string.squid_listener_reconciled_original
            "reconcile" -> R.string.squid_listener_unknown
            else -> R.string.squid_listener_refused
        }))
    }
    if (target == null) return
    val desired = state.portText.toIntOrNull()
    val valid = desired != null && desired in 1024..65535 && desired != target.port && desired.toString() == state.portText
    ManagementCard {
        Text(stringResource(R.string.squid_listener_title,target.port))
        OutlinedTextField(value = state.portText, onValueChange = edit, enabled = enabled, singleLine = true,
            isError = state.portText.isNotEmpty() && !valid, label = { Text(stringResource(R.string.squid_port)) })
        OutlinedButton(enabled = enabled && valid, onClick = { action(ListenerAction.Preview) }) {
            Text(stringResource(R.string.squid_preview))
        }
        state.review?.let { review ->
            Text("${target.port} → ${review.desired}")
            Text(stringResource(if (target.running) R.string.squid_listener_reload else R.string.squid_listener_stopped))
            if (state.report == null) {
                OutlinedButton(enabled = enabled && review.valid, onClick = { action(ListenerAction.Validate) }) {
                    Text(stringResource(R.string.squid_validate))
                }
            } else if (state.report.outcome == "accepted") {
                Button(enabled = enabled && review.valid, onClick = { action(ListenerAction.Publish) }) {
                    Text(stringResource(R.string.squid_listener_publish))
                }
            } else Text(stringResource(R.string.squid_listener_refused))
        }
    }
}
