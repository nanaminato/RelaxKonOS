package app.relaxkonos.mobile.ui.manage.guardian

import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.runtime.key
import androidx.compose.runtime.SideEffect
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import app.relaxkonos.mobile.ui.common.searchShortcuts
import app.relaxkonos.mobile.core.foldSearchWidth
import app.relaxkonos.mobile.ui.common.searchTerms
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.common.searchClearIcon
import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import app.relaxkonos.mobile.ui.common.PageActionRow
import app.relaxkonos.mobile.ui.common.CheckboxOption
import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.common.ExecutionStatusChip
import app.relaxkonos.mobile.ui.common.ActivityIndicator
import app.relaxkonos.mobile.ui.common.OperationMessageDialog
import app.relaxkonos.mobile.ui.common.StatusTone
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.runtime.DisposableEffect
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.selected
import androidx.compose.foundation.lazy.items
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.FilterChip
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.RemotePathField
import app.relaxkonos.mobile.ui.common.RemotePathKind
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.GuardianApproval
import app.relaxkonos.mobile.core.net.GuardianDefinition
import app.relaxkonos.mobile.core.net.GuardianWorkload
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.theme.Spacing
import java.util.UUID

private fun guardianProblemLabel(code: String?): Int = when (code) {
    "guardian.agent_permission_denied" -> R.string.guardian_agent_permission
    "guardian.run_as_identity_mismatch" -> R.string.guardian_identity_changed
    "guardian.run_as_launch_failed", "guardian.run_as_permission_denied", "guardian.run_as_platform_not_supported" -> R.string.guardian_launch_failed
    "guardian.definition_changed" -> R.string.guardian_definition_changed
    "guardian.validation_executable", "guardian.validation_working_directory", "guardian.validation_failed" -> R.string.guardian_configuration_invalid
    "guardian.agent_unavailable", "guardian.agent_timeout", "guardian.agent_not_configured" -> R.string.guardian_agent_failed
    else -> R.string.guardian_failed
}
@Composable
fun GuardianScreen(owner: SessionState.Active, onBack: () -> Unit, modifier: Modifier = Modifier) {
    val dependencies = app.relaxkonos.mobile.ui.common.appContainer()
    val model: GuardianViewModel = viewModel(factory = androidx.lifecycle.viewmodel.viewModelFactory {
        initializer { GuardianViewModel(dependencies.session, dependencies.guardian) }
    })
    GuardianContent(owner, onBack, model, modifier)
}

@Composable
internal fun GuardianContent(owner: SessionState.Active, onBack: () -> Unit, model: GuardianViewModel, modifier: Modifier = Modifier) {
    val state by model.state.collectAsStateWithLifecycle()
    var searching by remember(owner.sessionInstanceId) { mutableStateOf(false) }
    var input by remember(owner.sessionInstanceId) { mutableStateOf(TextFieldValue()) }
    var splitLayout by remember { mutableStateOf(false) }
    var browsingResults by remember(owner.sessionInstanceId) { mutableStateOf(false) }
    var requestSearchFocus by remember { mutableStateOf(false) }
    val terms = remember(input.text) { searchTerms(input.text.foldSearchWidth()) }
    val results = remember(state.workloads, terms) {
        if (terms.isEmpty()) state.workloads else state.workloads.filter { row ->
            val fields = listOfNotNull(row.id, row.name, row.processId?.toString(), row.runAs,
                row.executablePath, row.workingDirectory).map { it.foldSearchWidth() }
            terms.all { term -> fields.any { it.contains(term, ignoreCase = true) } }
        }
    }
    val allRows = key(owner.sessionInstanceId) { rememberLazyListState() }
    val listState = if (terms.isEmpty()) allRows else key(owner.sessionInstanceId, terms) { rememberLazyListState() }
    val field = remember { FocusRequester() }
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    fun closeSearch() {
        focus.clearFocus()
        input = TextFieldValue()
        searching = false
    }
    fun openSearch() {
        browsingResults = true
        if (searching) {
            input = input.copy(selection = TextRange(0, input.text.length), composition = null)
            field.requestFocus()
        } else {
            requestSearchFocus = true
            searching = true
        }
    }
    fun clearQuery() {
        browsingResults = true
        input = TextFieldValue()
        field.requestFocus()
    }
    val detailScroll = key(owner.sessionInstanceId, state.selectedId) { rememberScrollState() }
    val editing = model.editing
    val liveLogs by model.logObserver.state.collectAsStateWithLifecycle()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    var resumed by remember(lifecycle) { mutableStateOf(lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) }
    DisposableEffect(lifecycle, model) {
        val listener = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) model.actionReview?.let(model::dismissAction)
            resumed = lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
        }
        lifecycle.addObserver(listener)
        onDispose { lifecycle.removeObserver(listener); model.stopObserving() }
    }
    LaunchedEffect(owner, resumed, editing, state.selectedId) { model.observe(owner, resumed && editing == null) }
    val actionReview = model.actionReview?.takeIf { it.owner === owner }
    LaunchedEffect(owner) { model.load(owner) }
    actionReview?.let { review ->
        val target = review.target; val action = review.action
        val label = stringResource(when (action) { "start" -> R.string.guardian_start; "stop" -> R.string.guardian_stop; "restart" -> R.string.guardian_restart; else -> R.string.common_delete })
        val deleting = action == "delete"
        AlertDialog(onDismissRequest = { model.dismissAction(review) },
            title = { Text(if (deleting) stringResource(R.string.guardian_delete_title) else label) },
            text = {
                val message = when (action) {
                    "start" -> R.string.guardian_start_message
                    "stop" -> R.string.guardian_stop_message
                    "restart" -> R.string.guardian_restart_message
                    else -> R.string.guardian_delete_message
                }
                Text(stringResource(message, target.name, target.id), Modifier.verticalScroll(rememberScrollState()))
            },
            confirmButton = {
                TextButton(
                    enabled = !state.loading && !state.unknown && !state.stale,
                    colors = if (deleting) ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error)
                        else ButtonDefaults.textButtonColors(),
                    onClick = { model.confirmAction(review) },
                ) { Text(label) }
            }, dismissButton = { TextButton(onClick = { model.dismissAction(review) }) { Text(stringResource(R.string.common_cancel)) } })
    }
    fun back() {
        when {
            state.selectedId != null -> model.select(null)
            searching -> closeSearch()
            else -> onBack()
        }
    }
    BackHandler(enabled = editing == null && (state.selectedId != null || searching)) { back() }
    if (editing != null) {
        GuardianEditor(owner, editing, state, model::cancelEdit, model::readEditor, { definition, approval -> model.save(editing, definition, approval) }, modifier)
        return
    }
    val canSearch = (state.selectedId == null || splitLayout || (searching && browsingResults)) && (state.workloads.isNotEmpty() || searching)
    val shortcuts = if (canSearch) Modifier.searchShortcuts(input.text, ::openSearch, ::clearQuery,
        if (searching) ::closeSearch else null) else Modifier
    Column(modifier.then(shortcuts).fillMaxSize().padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        ScreenHeader(title = stringResource(R.string.guardian_title), onBack = ::back)
        if (state.loading && !state.polling) ActivityIndicator(stringResource(R.string.guardian_loading))
        state.status?.let { status -> ExecutionStatusChip(stringResource(if (status.running) R.string.guardian_running else R.string.guardian_unavailable), if (status.running) "running" else null, task = false) }
        if (state.stale) Text(stringResource(R.string.guardian_stale), color = MaterialTheme.colorScheme.error)
        OperationMessageDialog(if (state.unknown) stringResource(R.string.guardian_unknown) else if (state.error) stringResource(guardianProblemLabel(state.problemCode)) else null, tone = if (state.unknown) StatusTone.Warning else StatusTone.Danger)
        if (searching && canSearch) {
            OutlinedTextField(
                value = input,
                onValueChange = {
                    if (input.text != it.text) browsingResults = true
                    input = it
                },
                modifier = Modifier.fillMaxWidth().focusRequester(field), singleLine = true,
                label = { Text(stringResource(R.string.guardian_search_workloads)) },
                leadingIcon = {
                    IconButton(onClick = ::closeSearch) {
                        Icon(Icons.Default.Close, contentDescription = stringResource(R.string.taskmanager_close_filter))
                    }
                },
                trailingIcon = searchClearIcon(input.text, onClear = ::clearQuery),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search, autoCorrectEnabled = false),
                keyboardActions = KeyboardActions(onSearch = {
                    if (terms.isNotEmpty() && results.isEmpty()) openSearch() else keyboard?.hide()
                }),
            )
            LaunchedEffect(Unit) {
                if (requestSearchFocus) field.requestFocus()
                requestSearchFocus = false
            }
        } else PageActionRow(refresh = {
            OutlinedButton(onClick = { model.load(owner) }, enabled = !state.loading) { ActionLabel(R.string.common_refresh) }
        }, actions = {
            if (canSearch) IconButton(onClick = ::openSearch) {
                DesktopIcon(DesktopIcons.search, size = 22.dp, contentDescription = stringResource(R.string.common_search))
            }
            if (state.selectedId == null) key(owner.sessionInstanceId) {
                GuardianRestoreButton(model, owner, state)
            }
            Button(onClick = { model.beginEdit(GuardianDefinition(UUID.randomUUID().toString(), "", "", emptyList(), "", false, 15, 3, null, owner.userName, null), true) },
                enabled = owner.controller && state.status?.running == true && !state.loading && !state.unknown && !state.stale) { Text(stringResource(R.string.guardian_create)) }
        })
        if (state.workloads.isEmpty() && state.selectedId == null && !state.loading && !state.stale && !state.error && !state.unknown) {
            app.relaxkonos.mobile.ui.common.EmptyHint(stringResource(R.string.guardian_empty))
        }
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val split = maxWidth >= 840.dp && maxHeight >= 240.dp
            SideEffect { splitLayout = split }
            // Narrowing a search must not open the old selection or dismiss an action review.
            val excluded = state.selectedId != null && actionReview == null && searching &&
                ((!split && browsingResults) || (split && terms.isNotEmpty() && results.none { it.id == state.selectedId }))
            LaunchedEffect(excluded, state.selectedId) {
                if (excluded) model.select(null)
            }
            Row(Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                if (split || state.selectedId == null || excluded) {
                    LazyColumn(
                        modifier = if (split) Modifier.width(280.dp) else Modifier.fillMaxWidth(),
                        state = listState, verticalArrangement = Arrangement.spacedBy(Spacing.sm),
                    ) {
                        if (results.isEmpty() && state.workloads.isNotEmpty()) {
                            item { Text(stringResource(R.string.manage_search_empty)) }
                        }
                        items(results, key = { it.id }) { row ->
                            GuardianWorkloadRow(row, row.id == state.selectedId) { id ->
                                focus.clearFocus()
                                browsingResults = false
                                model.select(id)
                            }
                        }
                    }
                }
                if (state.selectedId != null && !excluded) {
                    Column(Modifier.weight(1f).verticalScroll(detailScroll)) {
                        GuardianDetails(owner, state, liveLogs, model) { model.requestAction(owner, it.first, it.second) }
                    }
                } else if (split && results.isNotEmpty()) {
                    app.relaxkonos.mobile.ui.common.EmptyHint(stringResource(R.string.guardian_select_workload))
                }
            }
        }
    }
}

@Composable
private fun GuardianWorkloadRow(workload: GuardianWorkload, current: Boolean, onSelect: (String) -> Unit) {
    OutlinedButton(
        onClick = { if (!current) onSelect(workload.id) },
        modifier = Modifier.fillMaxWidth().semantics { selected = current },
        colors = if (current) ButtonDefaults.outlinedButtonColors(
            containerColor = MaterialTheme.colorScheme.secondaryContainer,
            contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
        ) else ButtonDefaults.outlinedButtonColors(),
    ) {
        Column(Modifier.fillMaxWidth()) {
            Text(workload.name)
            ExecutionStatusChip(guardianStateLabel(workload.actualState), workload.actualState, task = false)
            Text(guardianStateSummary(workload), style = MaterialTheme.typography.bodySmall)
        }
    }
}

@Composable
private fun GuardianDetails(owner: SessionState.Active, state: GuardianUiState, liveLogs: GuardianLogState,
    model: GuardianViewModel, onAction: (Pair<GuardianWorkload, String>) -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        state.selectedId?.let { id ->
            val workload = state.workloads.firstOrNull { it.id == id }
            Text(workload?.name.orEmpty(), style = MaterialTheme.typography.titleLarge)
            workload?.let {
                Text(stringResource(R.string.guardian_detail, it.restartCount, it.healthFailureCount, it.processId?.toString() ?: "—"))
                ExecutionStatusChip(guardianStateLabel(it.actualState), it.actualState, task = false)
                Text(guardianStateSummary(it))
                it.lastExitCode?.let { code -> Text(stringResource(R.string.terminal_exit_code, code)) }
                if (it.lastProblemCode != null) Text(stringResource(guardianProblemLabel(it.lastProblemCode)))
                Text("${it.runAs ?: "—"} · ${it.executablePath.orEmpty()}")
            }
            if (workload != null) key(owner.sessionInstanceId, workload.id) {
                GuardianBackupButton(model, owner, state, workload)
            }
            if (workload != null) GuardianActions(
                canAct = owner.controller && !state.loading && !state.unknown && !state.stale,
                hasDefinition = state.definition != null,
                onEdit = { state.definition?.let { model.beginEdit(it, false) } },
                onAction = { onAction(workload to it) },
            )
            key(owner, id) {
                val subscription = liveLogs.takeIf { it.workloadId == id } ?: GuardianLogState()
                val snapshot = if (subscription.phase == GuardianLogPhase.Idle) {
                    val (lines, clipped) = boundedGuardianLogs(state.logs)
                    subscription.copy(logs = lines, truncated = clipped)
                } else subscription
                GuardianLogPanel(snapshot) {
                    model.logObserver.stop()
                    model.logObserver.observe(owner, id)
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun GuardianActions(canAct: Boolean, hasDefinition: Boolean, onEdit: () -> Unit, onAction: (String) -> Unit) {
    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
        verticalArrangement = Arrangement.spacedBy(Spacing.xs),
    ) {
        listOf("start" to R.string.guardian_start, "stop" to R.string.guardian_stop,
            "restart" to R.string.guardian_restart).forEach { (action, label) ->
            OutlinedButton(onClick = { onAction(action) }, enabled = canAct) { Text(stringResource(label)) }
        }
        OutlinedButton(onClick = onEdit, enabled = canAct && hasDefinition) { Text(stringResource(R.string.guardian_edit)) }
        OutlinedButton(
            onClick = { onAction("delete") }, enabled = canAct,
            colors = ButtonDefaults.outlinedButtonColors(contentColor = MaterialTheme.colorScheme.error),
        ) { ActionLabel(R.string.common_delete) }
    }
}

@Composable
internal fun GuardianLogPanel(snapshot: GuardianLogState, reconnect: () -> Unit) {
    var frozen by remember(snapshot.workloadId, snapshot.denied) { mutableStateOf<GuardianLogState?>(null) }
    var query by remember(snapshot.workloadId, snapshot.denied) { mutableStateOf("") }
    val keyboard = LocalSoftwareKeyboardController.current
    val shown = frozen ?: snapshot
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        Text(stringResource(when {
            snapshot.denied -> R.string.guardian_logs_denied
            snapshot.phase == GuardianLogPhase.Failed -> R.string.guardian_logs_failed
            snapshot.phase == GuardianLogPhase.Connecting -> R.string.guardian_logs_connecting
            frozen != null || snapshot.phase == GuardianLogPhase.Idle -> R.string.guardian_logs_paused
            else -> R.string.guardian_logs_live
        }))
        if (snapshot.phase == GuardianLogPhase.Failed) {
            OutlinedButton(onClick = reconnect) { Text(stringResource(R.string.guardian_logs)) }
        }
        if (frozen != null || snapshot.phase == GuardianLogPhase.Live) {
            TextButton(onClick = { frozen = if (frozen == null) snapshot else null }) {
                Text(stringResource(if (frozen == null) R.string.guardian_logs_pause else R.string.guardian_logs_resume))
            }
        }
        if (shown.logs.isNotEmpty() || query.isNotEmpty()) {
            OutlinedTextField(
                value = query, onValueChange = { query = it }, singleLine = true,
                label = { Text(stringResource(R.string.guardian_logs_filter)) },
                modifier = Modifier.fillMaxWidth(),
                trailingIcon = searchClearIcon(query) { query = "" },
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search, autoCorrectEnabled = false),
                keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
            )
        }
        if (shown.truncated) Text(stringResource(R.string.guardian_logs_truncated))
        val lines = remember(shown.logs, query) {
            val term = query.trim()
            shown.logs.map { "${it.timestamp} [${it.stream}] ${it.message}" }.filter { it.contains(term, ignoreCase = true) }
        }
        if (lines.isEmpty() && shown.logs.isNotEmpty()) Text(stringResource(R.string.manage_search_empty))
        SelectionContainer { Column { lines.forEach { Text(it, style = MaterialTheme.typography.bodySmall) } } }
    }
}

@Composable
internal fun guardianStateSummary(workload: GuardianWorkload): String {
    val health = stringResource(R.string.guardian_state_health, guardianStateLabel(workload.healthStatus))
    return if (workload.desiredState == workload.actualState) health
    else stringResource(R.string.guardian_state_summary, guardianStateLabel(workload.desiredState), health)
}

@Composable
private fun guardianStateLabel(value: String?): String = when (value) {
    "Running" -> stringResource(R.string.guardian_state_running)
    "Stopped" -> stringResource(R.string.guardian_state_stopped)
    "Starting" -> stringResource(R.string.guardian_state_starting)
    "Stopping" -> stringResource(R.string.guardian_state_stopping)
    "Failed" -> stringResource(R.string.guardian_state_failed)
    "CrashLoop" -> stringResource(R.string.guardian_state_crash_loop)
    "Backoff" -> stringResource(R.string.guardian_state_backoff)
    "Degraded" -> stringResource(R.string.guardian_state_degraded)
    "Healthy" -> stringResource(R.string.guardian_state_healthy)
    "Unhealthy" -> stringResource(R.string.guardian_state_unhealthy)
    "NotConfigured" -> stringResource(R.string.guardian_state_no_health)
    else -> stringResource(R.string.guardian_state_unknown, value ?: "—")
}

@Composable
private fun GuardianEditor(owner: SessionState.Active, draft: GuardianDraft, state: GuardianUiState,
    onCancel: () -> Unit, onRead: () -> Unit, onSave: (GuardianDefinition, GuardianApproval?) -> Unit, modifier: Modifier = Modifier) {
    var readConfirm by remember(draft) { mutableStateOf(false) }
    var discard by remember(draft) { mutableStateOf(false) }
    var approvalTarget by remember(draft) { mutableStateOf<GuardianDefinition?>(null) }
    var adminName by remember(draft) { mutableStateOf("") }
    var password by remember(draft) { mutableStateOf("") }
    DisposableEffect(owner, draft) { onDispose { password = "" } }
    fun close() { if (!state.loading) { if (draft.dirty(owner.serverPlatform)) discard = true else onCancel() } }
    BackHandler { close() }
    if (discard) AlertDialog(onDismissRequest = { discard = false }, title = { Text(stringResource(R.string.guardian_discard)) },
        confirmButton = { TextButton(onClick = { discard = false; onCancel() }) { Text(stringResource(R.string.guardian_discard_action)) } },
        dismissButton = { TextButton(onClick = { discard = false }) { Text(stringResource(R.string.common_cancel)) } })
    if (readConfirm) AlertDialog(onDismissRequest = { readConfirm = false }, title = { Text(stringResource(R.string.guardian_read_current)) },
        text = { Text(stringResource(R.string.guardian_read_replaces_draft)) },
        confirmButton = { TextButton(onClick = { readConfirm = false; onRead() }) { Text(stringResource(R.string.guardian_read_current)) } },
        dismissButton = { TextButton(onClick = { readConfirm = false }) { Text(stringResource(R.string.common_cancel)) } })
    approvalTarget?.let { definition -> AlertDialog(onDismissRequest = { approvalTarget = null; password = "" },
        title = { Text(stringResource(R.string.guardian_approval_notice)) }, text = { Column {
            Text("${definition.name} · ${definition.runAs}")
            OutlinedTextField(adminName, { adminName = it }, singleLine = true, label = { Text(stringResource(R.string.guardian_admin_name)) })
            OutlinedTextField(password, { password = it }, singleLine = true, visualTransformation = PasswordVisualTransformation(), label = { Text(stringResource(R.string.guardian_admin_password)) })
        } }, confirmButton = { TextButton(enabled = adminName.isNotBlank() && password.isNotEmpty() && !state.loading && !state.unknown && !state.stale, onClick = {
            val approval = GuardianApproval(adminName.trim(), password.toCharArray()); password = ""; approvalTarget = null; onSave(definition, approval)
        }) { ActionLabel(R.string.common_save) } }, dismissButton = { TextButton(onClick = { approvalTarget = null; password = "" }) { Text(stringResource(R.string.common_cancel)) } }) }
    Column(modifier.fillMaxSize().windowInsetsPadding(WindowInsets.ime).padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        ScreenHeader(title = stringResource(R.string.guardian_editor), onBack = { close() })
        Column(Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            OperationMessageDialog(if (state.loading) null else if (state.unknown) stringResource(R.string.guardian_unknown) else if (state.error) stringResource(guardianProblemLabel(state.problemCode)) else null, tone = if (state.unknown) StatusTone.Warning else StatusTone.Danger)
            if (state.unknown || state.error) OutlinedButton(onClick = { if (draft.dirty(owner.serverPlatform)) readConfirm = true else onRead() }, enabled = !state.loading) { Text(stringResource(R.string.guardian_read_current)) }
            OutlinedTextField(draft.name, { draft.name = it }, label = { Text(stringResource(R.string.guardian_name)) }, modifier = Modifier.fillMaxWidth(), enabled = !state.loading)
            RemotePathField(draft.executable, { draft.executable = it }, R.string.guardian_executable, RemotePathKind.File, modifier = Modifier.fillMaxWidth(), enabled = !state.loading)
            Text(stringResource(R.string.guardian_arguments))
            draft.arguments.forEachIndexed { index, value ->
                Row(Modifier.fillMaxWidth()) {
                    OutlinedTextField(value, { draft.arguments[index] = it }, modifier = Modifier.weight(1f), enabled = !state.loading, maxLines = 4,
                        label = { Text(stringResource(R.string.guardian_argument_number, index + 1)) })
                    val removeLabel = stringResource(R.string.guardian_remove_argument, index + 1)
                    IconButton(onClick = { draft.arguments.removeAt(index) }, enabled = !state.loading, modifier = Modifier.size(48.dp)) {
                        Icon(Icons.Default.Close, contentDescription = removeLabel, modifier = Modifier.size(24.dp))
                    }
                }
            }
            OutlinedButton(onClick = { draft.arguments.add("") }, enabled = !state.loading && draft.arguments.size < 128) { Text(stringResource(R.string.guardian_add_argument)) }
            RemotePathField(draft.directory, { draft.directory = it }, R.string.guardian_directory, RemotePathKind.Directory, modifier = Modifier.fillMaxWidth(), enabled = !state.loading)
            OutlinedTextField(draft.runAs, { draft.runAs = it }, label = { Text(stringResource(R.string.guardian_run_as)) }, modifier = Modifier.fillMaxWidth(), enabled = !state.loading)
            draft.initial.runAsIdentity?.let { Text(stringResource(R.string.guardian_stable_identity, it), style = MaterialTheme.typography.bodySmall) }
            CheckboxOption(draft.enabled, stringResource(R.string.guardian_boot), !state.loading) { draft.enabled = it }
            GuardianLimits(draft, !state.loading)
        }
        Button(onClick = {
            val definition = draft.definition(owner.serverPlatform)
            if (guardianApprovalRequired(owner, draft.runAs)) approvalTarget = definition else onSave(definition, null)
        }, enabled = !state.loading && !state.unknown && !state.stale && draft.valid(owner.serverPlatform), modifier = Modifier.fillMaxWidth()) { ActionLabel(R.string.common_save) }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun GuardianLimits(draft: GuardianDraft, enabled: Boolean) {
    @Composable
    fun NumberField(label: Int, value: String, range: IntRange, change: (String) -> Unit) {
        val invalid = value.toIntOrNull() !in range
        OutlinedTextField(
            value, change, Modifier.fillMaxWidth(), enabled = enabled, singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
            label = { Text(stringResource(label)) }, isError = invalid,
            supportingText = if (invalid) { { Text(stringResource(R.string.guardian_number_range, range.first, range.last)) } } else null,
        )
    }
    NumberField(R.string.guardian_stop_timeout, draft.stopTimeout, GuardianDraft.StopSeconds) { draft.stopTimeout = it }
    NumberField(R.string.guardian_restart_attempts, draft.attempts, GuardianDraft.RestartCount) { draft.attempts = it }
    Text(stringResource(R.string.guardian_health_type))
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        listOf("" to R.string.guardian_health_none, "process" to R.string.guardian_health_process,
            "http" to R.string.guardian_health_http, "tcp" to R.string.guardian_health_tcp).forEach { (type, label) ->
            FilterChip(selected = type.equals(draft.healthType, true), enabled = enabled,
                onClick = { draft.selectHealthType(type) }, label = { Text(stringResource(label)) })
        }
    }
    if (draft.healthType.isEmpty()) return
    if (!draft.healthType.equals("process", true)) {
        val invalid = !draft.validTarget()
        OutlinedTextField(
            draft.healthTarget, { draft.healthTarget = it }, Modifier.fillMaxWidth(), enabled = enabled, singleLine = true,
            label = { Text(stringResource(R.string.guardian_health_target)) }, isError = invalid,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, autoCorrectEnabled = false),
            supportingText = if (invalid) { {
                Text(stringResource(if (draft.healthType.equals("tcp", true)) R.string.guardian_tcp_hint else R.string.guardian_http_hint))
            } } else null,
        )
    }
    NumberField(R.string.guardian_health_interval, draft.interval, GuardianDraft.IntervalSeconds) { draft.interval = it }
    NumberField(R.string.guardian_health_timeout, draft.timeout, GuardianDraft.TimeoutSeconds) { draft.timeout = it }
    NumberField(R.string.guardian_health_threshold, draft.threshold, GuardianDraft.FailureCount) { draft.threshold = it }
}
