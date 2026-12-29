package app.relaxkonos.mobile.ui.manage.docker

import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import app.relaxkonos.mobile.ui.common.rememberUsageOpenDocument

import app.relaxkonos.mobile.ui.common.*
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.KeyboardArrowUp
import androidx.compose.material3.Icon
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInParent
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.viewmodel.initializer
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.key
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DockerLogs
import app.relaxkonos.mobile.core.net.DockerStack
import app.relaxkonos.mobile.core.net.DockerStackOperation
import app.relaxkonos.mobile.core.net.DockerStackOperationKind
import app.relaxkonos.mobile.core.net.DockerStackOperationState
import app.relaxkonos.mobile.core.net.DockerStackPreview
import app.relaxkonos.mobile.core.net.DockerStackService
import app.relaxkonos.mobile.core.net.DockerInventory
import app.relaxkonos.mobile.core.net.DockerStatus
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.common.EmptyHint
import app.relaxkonos.mobile.ui.common.ActionFeedback
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionCard
import app.relaxkonos.mobile.ui.common.text
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.launch

/** The state word shown next to an operation, and the tone that goes with it. */
@Composable
private fun operationState(result: DockerStackOperationState): String = stringResource(
    when (result) {
        DockerStackOperationState.QUEUED -> R.string.docker_stack_state_queued
        DockerStackOperationState.RUNNING -> R.string.docker_stack_state_running
        DockerStackOperationState.SUCCEEDED -> R.string.docker_stack_state_succeeded
        DockerStackOperationState.PARTIAL_FAILED -> R.string.docker_stack_state_partial
        DockerStackOperationState.FAILED -> R.string.docker_stack_state_failed
        DockerStackOperationState.CANCELLED -> R.string.docker_stack_state_cancelled
        DockerStackOperationState.INTERRUPTED -> R.string.docker_stack_state_interrupted
        DockerStackOperationState.UNKNOWN -> R.string.docker_stack_state_unknown
    },
)

@Composable
private fun operationKind(kind: DockerStackOperationKind): String = stringResource(
    when (kind) {
        DockerStackOperationKind.DEPLOY -> R.string.docker_deploy
        DockerStackOperationKind.START -> R.string.docker_start
        DockerStackOperationKind.STOP -> R.string.docker_stop
        DockerStackOperationKind.RESTART -> R.string.docker_restart
        DockerStackOperationKind.DISCARD -> R.string.docker_discard_source
        DockerStackOperationKind.DELETE -> R.string.common_delete
        DockerStackOperationKind.UNKNOWN -> R.string.docker_stack_state_unknown
    },
)

@Composable
fun DockerScreen(onBack: (() -> Unit)?, active: Boolean, modifier: Modifier = Modifier, initialStackName: String? = null, section: String = "overview") {
    val container = appContainer()
    val viewModel: DockerViewModel = androidx.lifecycle.viewmodel.compose.viewModel(factory =
        androidx.lifecycle.viewmodel.viewModelFactory {
            initializer { DockerViewModel(container.session, container.docker) }
        })
    DockerContent(viewModel, onBack, active, modifier, initialStackName, section)
}

@Composable
internal fun DockerContent(viewModel: DockerViewModel, onBack: (() -> Unit)?, active: Boolean,
    modifier: Modifier = Modifier, initialStackName: String? = null, section: String = "overview") {
    val state = viewModel.state
    DisposableEffect(viewModel, active, section) {
        if (!active || section != "compose") { viewModel.dismissAction(); viewModel.dismissUninstall() }
        onDispose { viewModel.dismissAction(); viewModel.dismissUninstall() }
    }
    if (active && section == "compose") ComposeUninstallDialogs(viewModel)
    val trackingLifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(viewModel, trackingLifecycle, active) {
        viewModel.setTrackingActive(active && trackingLifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED))
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) viewModel.setTrackingActive(active)
            if (event == Lifecycle.Event.ON_PAUSE) viewModel.setTrackingActive(false)
        }
        trackingLifecycle.addObserver(observer)
        onDispose { trackingLifecycle.removeObserver(observer); viewModel.setTrackingActive(false) }
    }
    val available = state.owner?.capabilities?.contains(ServerCapabilities.DOCKER) == true
    val notInstalled = (state.status as? ApiResult.Success)?.value?.problemCode == "docker.not_installed"
    val sourceEnabled = active && section == "overview" && available && !notInstalled &&
        state.owner?.controller == true && !state.loading && !state.busy
    var source by remember(state.owner, sourceEnabled) { mutableStateOf<DockerInventory.Project?>(null) }
    source?.takeIf { row -> sourceEnabled &&
        (state.inventory as? ApiResult.Success)?.value?.projects?.any { it === row } == true }?.let { row ->
        key(row.sourceTarget) {
            ComposeSourceDialog(row, { viewModel.reviewSource(row, it) }, { source = null })
        }
    }
    var composer by remember(state.owner) { mutableStateOf(false) }
    var composeDraft by remember(state.owner) { mutableStateOf(DEFAULT_COMPOSE) }
    val documentContext = androidx.compose.ui.platform.LocalContext.current.applicationContext
    var importOwner by remember { mutableStateOf<app.relaxkonos.mobile.core.auth.SessionState.Active?>(null) }
    DisposableEffect(viewModel, state.owner, active) {
        if (!active) { importOwner = null; viewModel.cancelImport() }
        onDispose { importOwner = null; viewModel.cancelImport() }
    }
    LaunchedEffect(initialStackName, state.stacks) {
        val stack = (state.stacks as? ApiResult.Success)?.value?.firstOrNull { it.name == initialStackName }
        if (stack != null && state.selectedStack?.name != stack.name) viewModel.selectStack(stack)
    }
    val picker = rememberLauncherForActivityResult(rememberUsageOpenDocument("DockerScreen.compose-import")) { uri ->
        val owner = importOwner
        importOwner = null
        if (uri != null && owner != null && active) viewModel.importCompose(owner, { documentContext.contentResolver.openInputStream(uri) }) { yaml ->
            viewModel.clearPreview(); composeDraft = yaml; composer = true
        }
    }
    Column(modifier.fillMaxSize().padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        ScreenHeader(
            title = stringResource(R.string.docker_title), onBack = onBack,
            trailing = { Row { if (!notInstalled && section == "compose") { TextButton(onClick = { viewModel.cancelImport(); importOwner = state.owner; picker.launch(arrayOf("text/yaml", "application/x-yaml", "text/plain")) }, enabled = available && !state.busy && !composer && importOwner == null) { Text(stringResource(R.string.docker_import)) }
                TextButton(onClick = { viewModel.cancelImport(); importOwner = null; viewModel.clearPreview(); composer = true }, enabled = available && !state.busy) { Text(stringResource(R.string.docker_new_stack)) } }
                TextButton(onClick = viewModel::refresh, enabled = available && !state.loading) { ActionLabel(R.string.common_refresh) } } },
        )
        if (!available) { EmptyHint(stringResource(R.string.error_capability_missing)); return@Column }
        if (!composer) state.message?.let { message ->
            val retry = when (message.resId) {
                R.string.docker_uninstall_closed, R.string.docker_uninstall_uncertain, R.string.docker_uninstall_failed -> null
                else -> viewModel::refresh
            }
            ActionFeedback(message, retry, viewModel::dismissMessage)
        }
        RefreshProgressIndicator(visible = state.loading || state.busy)
        if (!composer) ComposeRequestRecovery(state, viewModel)
        if (notInstalled) {
            EmptyHint(stringResource(R.string.runtime_install_hint, "Docker"))
        } else {
        DockerStatusCard(state.status)
        LazyColumn(verticalArrangement = Arrangement.spacedBy(Spacing.md), modifier = Modifier.weight(1f)) {
            if (section == "overview") dockerInventory(state.inventory, if (sourceEnabled) ({ source = it }) else null)
            if (section == "compose") item {
                DockerStacks(state, viewModel,
                    onDelete = { viewModel.reviewAction(it, "delete") },
                    onCancel = viewModel::cancelOperation)
            }
        }
        }
    }
    if (composer) key(state.owner) { DockerComposer(
        initialYaml = composeDraft, preview = state.preview, busy = state.busy,
        message = state.message, onDismissMessage = viewModel::dismissMessage,
        submissionAllowed = viewModel.canSubmit,
        needsVerification = state.pendingUnreadable || state.pendingRequests.isNotEmpty(),
        recoveryContent = { ComposeRequestRecovery(state, viewModel) },
        onPreview = viewModel::preview, onClearPreview = viewModel::clearPreview,
        onDismiss = { viewModel.cancelImport(); composer = false },
        onDeploy = { name, yaml -> viewModel.deploy(name, yaml) { viewModel.cancelImport(); composer = false } }) }
    state.actionReview?.let { review ->
        val label = operationKind(DockerStackOperationKind.fromWire(review.action))
        val prompt = when (review.action) {
            "discard" -> stringResource(R.string.docker_confirm_discard_source, review.projectName)
            "delete" -> stringResource(R.string.docker_confirm_remove_stack, review.projectName)
            "restart" -> stringResource(R.string.docker_confirm_restart_stack, review.projectName)
            "stop" -> stringResource(R.string.docker_confirm_stop_stack, review.projectName)
            else -> stringResource(R.string.docker_confirm_start_stack, review.projectName)
        }
        val impact = stringResource(R.string.docker_project_impact, review.containers, review.networks, review.volumes, review.revision.take(12))
        DockerActionConfirmation("$prompt\n\n$impact", label, active,
            onConfirm = { viewModel.confirmAction(review) }, onDismiss = viewModel::dismissAction)
    }
}

@Composable
internal fun DockerActionConfirmation(message: String, action: String, active: Boolean, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val dismiss by rememberUpdatedState(onDismiss)
    DisposableEffect(lifecycle, active) {
        val observer = LifecycleEventObserver { _, event -> if (event == Lifecycle.Event.ON_PAUSE) dismiss() }
        lifecycle.addObserver(observer)
        if (!active) dismiss()
        onDispose { lifecycle.removeObserver(observer) }
    }
    if (active) AlertDialog(onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.docker_project_review)) }, text = { Text(message) },
        confirmButton = { Button(onClick = onConfirm) { Text(action) } },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.common_cancel)) } })
}

@Composable
private fun ComposeRequestRecovery(state: DockerScreenState, model: DockerViewModel) {
    state.recoveredOperation?.let { operation ->
        SectionCard(stringResource(R.string.docker_stack_recovery_title)) {
            Text(operation.projectName + " · " + operationKind(operation.kind))
            Text(operationState(operation.state))
            Text(operation.operationId, style = MaterialTheme.typography.bodySmall)
        }
    }
    if (state.pendingUnreadable) Text(stringResource(R.string.docker_stack_pending_unreadable), color = MaterialTheme.colorScheme.error)
    state.pendingRequests.forEach { record ->
        SectionCard(stringResource(R.string.docker_stack_recovery_title)) {
            Text(record.project + " · " + operationKind(DockerStackOperationKind.fromWire(record.action)))
            Text(stringResource(R.string.docker_stack_result_unknown))
            TextButton(onClick = { model.recover(record) }, enabled = !state.busy) {
                Text(stringResource(R.string.docker_stack_verify_request))
            }
        }
    }
}

private const val DEFAULT_COMPOSE = "services:\n  app:\n    image: nginx:alpine\n"

@Composable private fun DockerStatusCard(status: ApiResult<DockerStatus>?) = SectionCard(stringResource(R.string.docker_runtime)) {
    when (status) { is ApiResult.Success -> ExecutionStatusChip(if (status.value.available) stringResource(R.string.docker_ready, status.value.serverVersion) else stringResource(R.string.docker_unavailable), if (status.value.available) "running" else null, task = false)
        null -> ActivityIndicator(stringResource(R.string.common_loading)); else -> Text(stringResource(R.string.docker_unavailable), color = MaterialTheme.colorScheme.error) }
}

@Composable private fun DockerStacks(state: DockerScreenState, viewModel: DockerViewModel, onDelete: (DockerStack) -> Unit, onCancel: (String) -> Unit) = SectionCard(stringResource(R.string.docker_stacks)) {
    var discardName by remember(state.owner) { mutableStateOf("") }
    OutlinedTextField(discardName, { viewModel.dismissUninstall(); discardName = it }, label = { Text(stringResource(R.string.docker_uninstall_name)) },
        enabled = !state.busy, singleLine = true, modifier = Modifier.fillMaxWidth())
    Text(stringResource(R.string.docker_uninstall_projects), style = MaterialTheme.typography.bodySmall)
    TextButton(onClick = { viewModel.reviewUninstall(discardName) },
        enabled = viewModel.canAuthorizeSource && viewModel.uninstallProjects(discardName).isNotEmpty()) {
        Text(stringResource(R.string.docker_uninstall_source))
    }
    TextButton(onClick = { viewModel.reviewDiscard(discardName) },
        enabled = viewModel.canSubmit && discardName.matches(Regex("[a-z0-9][a-z0-9_-]{0,62}"))) {
        Text(stringResource(R.string.docker_discard_source), color = MaterialTheme.colorScheme.error)
    }
    when (val stacks = state.stacks) { is ApiResult.Success -> if (stacks.value.isEmpty()) Text(stringResource(R.string.docker_empty_stacks)) else stacks.value.forEach { stack ->
        ListRow(stack.name, subtitle = stack.status, leading = { DesktopIcon(R.drawable.ic_app_docker, size = 22.dp) }, onClick = { viewModel.selectStack(stack) },
            trailing = { Row { TextButton(onClick = { viewModel.reviewAction(stack, "restart") }, enabled = viewModel.canSubmit) { Text(stringResource(R.string.docker_restart)) }; TextButton(onClick = { onDelete(stack) }, enabled = viewModel.canSubmit) { ActionLabel(R.string.common_delete) } } })
        if (state.selectedStack?.name == stack.name) {
            val services = state.services
            val operations = state.operations
            val failed = when {
                services == null || operations == null -> null
                services !is ApiResult.Success && operations !is ApiResult.Success -> R.string.docker_stack_details_failed
                services !is ApiResult.Success -> R.string.docker_stack_services_failed
                operations !is ApiResult.Success -> R.string.docker_stack_operations_failed
                else -> null
            }
            if (failed != null) {
                Text(stringResource(failed), color = MaterialTheme.colorScheme.error)
                TextButton(enabled = !state.busy && !state.loading, onClick = { viewModel.selectStack(stack) }) {
                    Text(stringResource(R.string.common_retry))
                }
            }
            if (services == null && operations == null) {
                ActivityIndicator(stringResource(R.string.common_loading))
            } else {
                if (services is ApiResult.Success) StackServices(services.value, state.logs, viewModel::loadLogs)
                if (operations is ApiResult.Success) StackOperations(operations.value, state.diagnostics, viewModel, stack, onCancel)
            }
        }
    }; null -> ActivityIndicator(stringResource(R.string.common_loading)); else -> Text(stringResource(R.string.docker_list_failed)) }
}

@Composable private fun StackServices(services: List<DockerStackService>, logs: Pair<String, DockerLogs>?, onLogs: (String) -> Unit) {
    if (services.isEmpty()) Text(stringResource(R.string.docker_stack_no_services), style = MaterialTheme.typography.bodySmall)
    else services.forEach { service ->
        ListRow(service.service, subtitle = "${service.state} · ${service.container}",
            trailing = { TextButton(onClick = { onLogs(service.container) }) { Text(stringResource(R.string.docker_service_logs)) } })
        logs?.takeIf { it.first == service.container }?.let { (_, value) ->
            Text(value.lines.joinToString("\n"), style = MaterialTheme.typography.bodySmall,
                modifier = Modifier.fillMaxWidth().padding(start = Spacing.md))
            if (value.truncated) Text(stringResource(R.string.docker_logs_truncated), style = MaterialTheme.typography.bodySmall)
        }
    }
}

/**
 * The durable operation history of one project. A failed or partly failed operation keeps its problem
 * code visible and offers the two follow-ups that actually exist: deploy again (Compose's own update
 * path) or stop the project. Nothing here claims a rollback.
 */
@Composable private fun StackOperations(
    operations: List<DockerStackOperation>, diagnostics: StackDiagnostics?,
    viewModel: DockerViewModel, stack: DockerStack, onCancel: (String) -> Unit,
) = Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
    Text(stringResource(R.string.docker_stack_operations), style = MaterialTheme.typography.labelLarge)
    var expandedId by remember(stack.name, operations.map { it.operationId }) { mutableStateOf<String?>(null) }
    val locale = LocalConfiguration.current.locales[0]
    val zone = ZoneId.systemDefault()
    val formatter = remember(locale, zone) {
        DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT, FormatStyle.MEDIUM).withLocale(locale).withZone(zone)
    }
    if (operations.isEmpty()) Text(stringResource(R.string.docker_stack_no_operations), style = MaterialTheme.typography.bodySmall)
    else operations.forEach { operation ->
        val record = diagnostics?.takeIf {
            it.projectName == stack.name && it.operationId == operation.operationId
        }
        val output = record?.output?.takeIf { it.lines.isNotEmpty() || it.truncated }
        val expanded = expandedId == operation.operationId
        val timestamp = remember(operation.createdAt, formatter) {
            runCatching { formatter.format(Instant.parse(operation.createdAt)) }.getOrNull()
        }
        val shortId = operation.operationId.take(8)
        ListRow(
            "${operationKind(operation.kind)} · ${operationState(operation.state)}",
            subtitle = listOfNotNull(timestamp, shortId, output?.let { stringResource(R.string.docker_service_logs) })
                .joinToString(" · "),
            selected = expanded,
            onClick = { expandedId = if (expanded) null else operation.operationId },
            // While running, the stage says where it is. Once it needs attention, the recovery code
            // says what the server could not do — which is what decides between retrying and
            // stopping the project.
            supporting = listOfNotNull(operation.problemCode, if (operation.state.active) operation.stage else operation.recoveryProblemCode)
                .joinToString(" · ").ifBlank { null },
            trailing = {
                Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                    if (operation.state.active && operation.cancellable) TextButton(onClick = { onCancel(operation.operationId) }) { Text(stringResource(R.string.docker_cancel)) }
                    if (operation.state.needsAttention) {
                        TextButton(onClick = { viewModel.reviewAction(stack, "stop") }) { Text(stringResource(R.string.docker_stop)) }
                    }
                    Icon(
                        if (expanded) Icons.Filled.KeyboardArrowUp else Icons.Filled.KeyboardArrowDown,
                        contentDescription = stringResource(R.string.docker_stack_operation_id),
                    )
                }
            },
        )
        if (expanded) {
            SelectionContainer {
                Text(operation.operationId, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.fillMaxWidth())
            }
            if (record != null && record.output == null) {
                Text(stringResource(R.string.docker_stack_diagnostics_unavailable), style = MaterialTheme.typography.bodySmall)
            }
            if (output != null) {
                if (output.lines.isNotEmpty()) Text(
                    output.lines.joinToString("\n"),
                    style = MaterialTheme.typography.bodySmall,
                    modifier = Modifier.fillMaxWidth().padding(start = Spacing.md),
                )
                if (output.truncated) Text(stringResource(R.string.docker_logs_truncated), style = MaterialTheme.typography.bodySmall)
            }
        }
        // The observed services are the outcome of the operation, not a prediction of it.
        operation.services.forEach { observed ->
            Text("· ${observed.service} · ${observed.state}", style = MaterialTheme.typography.bodySmall,
                modifier = Modifier.fillMaxWidth().padding(start = Spacing.md))
        }
    }
}


@Composable internal fun DockerComposer(
    initialYaml: String, preview: DockerStackPreview?, busy: Boolean,
    onPreview: (String, String) -> Unit, onClearPreview: () -> Unit,
    onDismiss: () -> Unit, onDeploy: (String, String) -> Unit,
    message: UiMessage? = null, onDismissMessage: () -> Unit = {},
    submissionAllowed: Boolean = true, needsVerification: Boolean = false, recoveryContent: @Composable () -> Unit = {},
) {
    var name by remember { mutableStateOf("") }; var yaml by remember(initialYaml) { mutableStateOf(initialYaml) }
    var confirmLeave by remember { mutableStateOf<Any?>(null) }
    val latestBusy by rememberUpdatedState(busy)
    val latestDismiss by rememberUpdatedState(onDismiss)
    LaunchedEffect(busy, initialYaml, needsVerification) { confirmLeave = null }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) confirmLeave = null
        }
        lifecycle.addObserver(observer)
        onDispose { confirmLeave = null; lifecycle.removeObserver(observer) }
    }
    val leave = {
        if (!latestBusy && confirmLeave == null && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) {
            if (name.isNotEmpty() || yaml != initialYaml) confirmLeave = Any() else latestDismiss()
        }
    }
    Dialog(onDismissRequest = leave, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize().safeDrawingPadding().imePadding(), color = MaterialTheme.colorScheme.surface) {
            Column(Modifier.fillMaxSize()) {
                ScreenHeader(stringResource(R.string.docker_new_stack), onBack = if (!busy) leave else null,
                    modifier = Modifier.padding(horizontal = Spacing.lg, vertical = Spacing.md))
                val scroll = rememberScrollState()
                val focus = LocalFocusManager.current
                val yamlFocus = remember { FocusRequester() }
                val scope = rememberCoroutineScope()
                val summary = message?.takeIf { it.resId == R.string.docker_stack_preview_ready }
                val notice = message?.takeUnless { it == summary }
                LaunchedEffect(notice, needsVerification) {
                    if (notice != null || needsVerification) scroll.scrollTo(0)
                }
                Column(Modifier.weight(1f).verticalScroll(scroll).padding(horizontal = Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                    notice?.let { ActionFeedback(it, onRetry = null, onDismiss = onDismissMessage) }
                    recoveryContent()
                    Text(stringResource(R.string.docker_compose_note), style = MaterialTheme.typography.bodySmall)
                    OutlinedTextField(name, { name = it; onClearPreview() }, enabled = !busy, label = { Text(stringResource(R.string.docker_stack_name)) }, singleLine = true, modifier = Modifier.fillMaxWidth())
                    OutlinedTextField(yaml, { yaml = it; onClearPreview() }, enabled = !busy, label = { Text(stringResource(R.string.docker_compose_yaml)) }, minLines = 8, maxLines = 16, modifier = Modifier.fillMaxWidth().focusRequester(yamlFocus))
                    // What the server parsed, shown before anything is applied. It is not a prediction: the preview
                    // is the Composer's own answer, and the deployment sends back the version it returned.
                    preview?.let { value ->
                        var previewTop by remember(value) { mutableStateOf<Int?>(null) }
                        LaunchedEffect(value, previewTop) {
                            if (notice == null && !needsVerification) previewTop?.let { scroll.scrollTo(it) }
                        }
                        Row(Modifier.fillMaxWidth().onGloballyPositioned { previewTop = it.positionInParent().y.toInt() },
                            verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                            Text(stringResource(R.string.docker_stack_preview_version, value.definitionVersion.take(12)),
                                modifier = Modifier.weight(1f), style = MaterialTheme.typography.bodySmall)
                            TextButton(enabled = !busy, onClick = { yamlFocus.requestFocus() }) {
                                Text(stringResource(R.string.common_edit))
                            }
                        }
                        summary?.let { ActionFeedback(it, onRetry = null, onDismiss = onDismissMessage) }
                        value.services.forEach { service -> Text("· ${service.service} · ${service.image}", style = MaterialTheme.typography.bodySmall) }
                        if (value.volumes.isNotEmpty()) Text(stringResource(R.string.docker_stack_preview_volumes, value.volumes.joinToString(", ")), style = MaterialTheme.typography.bodySmall)
                        if (value.networks.isNotEmpty()) Text(stringResource(R.string.docker_stack_preview_networks, value.networks.joinToString(", ")), style = MaterialTheme.typography.bodySmall)
                    }
                }
                HorizontalDivider()
                FlowRow(Modifier.fillMaxWidth().padding(Spacing.lg), horizontalArrangement = Arrangement.End, verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                    TextButton(onClick = leave, enabled = !busy) { Text(stringResource(R.string.common_cancel)) }
                    TextButton(onClick = { focus.clearFocus(); onPreview(name, yaml) }, enabled = !busy && name.isNotBlank() && yaml.isNotBlank()) { Text(stringResource(R.string.docker_preview)) }
                    if (needsVerification) {
                        Button(enabled = !busy, onClick = {
                            focus.clearFocus()
                            scope.launch { scroll.scrollTo(0) }
                        }) { Text(stringResource(R.string.docker_stack_show_pending)) }
                    } else {
                        Button(onClick = { focus.clearFocus(); onDeploy(name, yaml) },
                            enabled = !busy && submissionAllowed && preview != null && name.isNotBlank() && yaml.isNotBlank()) {
                            Text(stringResource(R.string.docker_deploy))
                        }
                    }
                }
            }
        }
    }
    confirmLeave?.let { decision -> key(decision) {
        fun resolve(discard: Boolean) {
            if (confirmLeave !== decision || latestBusy || !lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) return
            confirmLeave = null
            if (discard) latestDismiss()
        }
        AlertDialog(
            onDismissRequest = { resolve(false) },
            title = { Text(stringResource(R.string.ui_discard_draft_title)) },
            text = { Text(stringResource(if (needsVerification) R.string.ui_discard_draft_pending else R.string.ui_discard_draft_message)) },
            confirmButton = { TextButton(onClick = { resolve(true) }) { Text(stringResource(R.string.editor_discard_changes)) } },
            dismissButton = { TextButton(onClick = { resolve(false) }) { Text(stringResource(R.string.common_cancel)) } },
        )
    } }
}
