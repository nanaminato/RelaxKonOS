package app.relaxkonos.mobile.ui.servercenter

import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.common.ActivityIndicator
import app.relaxkonos.mobile.ui.common.ExecutionStatusChip
import app.relaxkonos.mobile.ui.common.OperationMessageDialog
import android.Manifest
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.Alignment
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.servercenter.*
import app.relaxkonos.mobile.ui.theme.Spacing
import app.relaxkonos.mobile.data.ExternalServiceAddresses
import app.relaxkonos.mobile.ui.common.ServiceAccess
import app.relaxkonos.mobile.ui.common.DraftCloseGuard

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SshForwardsScreen(hostId: String, modifier: Modifier = Modifier) {
    val container = (LocalContext.current.applicationContext as RelaxKonApplication).container
    val manager = container.sshForwards
    val state by manager.state.collectAsStateWithLifecycle()
    var editor by remember(hostId) { mutableStateOf<Pair<String?, SshLocalForwardRequest>?>(null) }
    var editorProblem by remember(hostId) { mutableStateOf<String?>(null) }
    var submitting by remember(hostId) { mutableStateOf(false) }
    val editorLease = remember(hostId) { mutableStateOf<Any?>(null) }
    DisposableEffect(hostId) { onDispose { editorLease.value = null } }
    fun openEditor(value: Pair<String?, SshLocalForwardRequest>) {
        editor = value
        editorLease.value = Any()
        editorProblem = null
    }
    var denied by remember { mutableStateOf(false) }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { denied = !it }
    Column(modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        Text(stringResource(R.string.ssh_forward_title), style = MaterialTheme.typography.titleLarge)
        Text(stringResource(R.string.ssh_forward_note))
        if (denied) Text(stringResource(R.string.ssh_forward_permission_note))
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) TextButton(onClick = { permission.launch(Manifest.permission.POST_NOTIFICATIONS) }) { Text(stringResource(R.string.ssh_forward_notification_enable)) }
        Button(enabled = !state.busy && !state.cleanupUncertain, onClick = { openEditor(null to SshLocalForwardRequest(8080)) }) { Text(stringResource(R.string.ssh_forward_add)) }
        if (state.busy) ActivityIndicator(stringResource(R.string.ssh_forward_busy))
        OperationMessageDialog(state.problem?.takeUnless { state.busy || editor != null }?.let { stringResource(forwardProblemMessage(it)) })
        val items = state.items.filter { it.hostId == hostId }
        if (items.isEmpty()) Text(stringResource(R.string.ssh_forward_empty))
        items.forEach { row ->
            HorizontalDivider()
            Text(stringResource(R.string.ssh_forward_mapping, row.localPort, row.request.remotePort), style = MaterialTheme.typography.titleMedium)
            ExecutionStatusChip(stringResource(when (row.status) {
                SshForwardStatus.Running -> R.string.ssh_forward_running
                SshForwardStatus.Stopped -> R.string.ssh_forward_stopped
                SshForwardStatus.Disconnected -> R.string.ssh_forward_disconnected
                SshForwardStatus.CleanupPending -> R.string.ssh_forward_cleanup_pending
            }), row.status.name, task = false)
            Text(row.request.localUrl(row.localPort), style = MaterialTheme.typography.bodySmall)
            ExternalServiceAddresses.forward(row)?.let { address -> ServiceAccess(listOf(address), ready = !state.busy) {
                container.serverCenter.sshFilesHostId == hostId && manager.state.value.items.firstOrNull { it.id == row.id } == row
            } }
            row.testedAtMillis?.let { time -> Text(stringResource(R.string.ssh_forward_test_result,
                stringResource(if (row.reachable == true) R.string.ssh_forward_reachable else R.string.ssh_forward_unreachable),
                java.text.DateFormat.getDateTimeInstance().format(java.util.Date(time)))) }
            FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                OutlinedButton(enabled = !state.busy && !state.cleanupUncertain, onClick = { openEditor(row.id to row.request) }) { Text(stringResource(R.string.ssh_forward_edit)) }
                if (row.status == SshForwardStatus.Running) {
                    OutlinedButton(enabled = !state.busy, onClick = { manager.test(row.id) }) { Text(stringResource(R.string.ssh_forward_test)) }
                    OutlinedButton(enabled = !state.busy, onClick = { manager.stop(row.id) }) { Text(stringResource(R.string.ssh_forward_stop)) }
                } else OutlinedButton(enabled = !state.busy && !state.cleanupUncertain, onClick = { manager.start(hostId, row.request, row.id) }) { Text(stringResource(R.string.ssh_forward_start)) }
                TextButton(enabled = !state.busy && !state.cleanupUncertain, onClick = { manager.remove(row.id) }) { ActionLabel(R.string.common_delete) }
            }
        }
        if (items.any { it.status == SshForwardStatus.Running } || state.busy || state.cleanupUncertain) TextButton(onClick = manager::stopAll) { Text(stringResource(R.string.ssh_forward_stop_all)) }
    }
    editor?.let { (id, initial) ->
        val shownLease = editorLease.value
        key(shownLease) {
        SshForwardEditor(initial, id != null, { !manager.state.value.busy && !submitting }, onDismiss = {
            if (editorLease.value === shownLease) {
                editor = null; editorLease.value = null; editorProblem = null
            }
        }, onSubmit = submit@{ request ->
            val lease = editorLease.value
            if (lease == null || lease !== shownLease || editor == null || submitting || manager.state.value.busy) return@submit
            submitting = true
            editorProblem = null
            manager.start(hostId, request, id) { success ->
                if (editorLease.value === lease) {
                    submitting = false
                    if (success) { editor = null; editorLease.value = null }
                    else editorProblem = manager.state.value.problem ?: "connect"
                }
            }
        }, problem = editorProblem, canStart = { !manager.state.value.cleanupUncertain }, onRetryCleanup = cleanup@{
            if (shownLease == null || editorLease.value !== shownLease || editor == null || !manager.state.value.cleanupUncertain) return@cleanup
            manager.stopAll()
            if (!manager.state.value.cleanupUncertain) editorProblem = null
        })
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SshForwardEditor(initial: SshLocalForwardRequest, editing: Boolean, ready: () -> Boolean, onDismiss: () -> Unit,
    onSubmit: (SshLocalForwardRequest) -> Unit, problem: String? = null, canStart: () -> Boolean = { true }, onRetryCleanup: (() -> Unit)? = null) {
    val currentReady by rememberUpdatedState(ready)
    val currentCanStart by rememberUpdatedState(canStart)
    val lifecycleOwner = LocalLifecycleOwner.current
    var attached by remember { mutableStateOf(false) }
    DisposableEffect(lifecycleOwner) {
        attached = true
        onDispose { attached = false }
    }
    fun canInteract() = attached && lifecycleOwner.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) && currentReady()
    var remote by remember(initial) { mutableStateOf(initial.remotePort.toString()) }
    var local by remember(initial) { mutableStateOf(initial.preferredLocalPort?.toString().orEmpty()) }
    var scheme by remember(initial) { mutableStateOf(initial.scheme) }
    var path by remember(initial) { mutableStateOf(initial.pathAndQuery) }
    val scroll = rememberScrollState()
    val focus = androidx.compose.ui.platform.LocalFocusManager.current
    LaunchedEffect(problem, ready()) { if (problem != null && ready()) scroll.animateScrollTo(0) }
    fun currentRequest() = remote.toIntOrNull()?.let { port ->
        val localPort = if (local.isBlank()) null else local.toIntOrNull() ?: return@let null
        SshLocalForwardRequest(port, localPort, scheme, path).takeIf { it.valid() }
    }
    val request = currentRequest()
    val dirty = remote != initial.remotePort.toString() || local != initial.preferredLocalPort?.toString().orEmpty() ||
        scheme != initial.scheme || path != initial.pathAndQuery
    val remoteValid = remote.toIntOrNull()?.let { it in 1..65535 } == true
    val localValid = local.isBlank() || local.toIntOrNull()?.let { it in 1024..65535 } == true
    DraftCloseGuard(enabled = ready(), dirty = dirty, onClose = { if (canInteract()) onDismiss() },
        draftKey = initial, target = if (editing) stringResource(R.string.ssh_forward_edit) + " · " + initial.remotePort
            else stringResource(R.string.ssh_forward_add)) { requestClose ->
    val close = { if (canInteract()) requestClose() }
    androidx.activity.compose.BackHandler { close() }
    AlertDialog(modifier = Modifier.imePadding(), onDismissRequest = close, title = { Text(stringResource(if (editing) R.string.ssh_forward_edit else R.string.ssh_forward_add)) }, text = {
        Column(Modifier.heightIn(max = 460.dp).verticalScroll(scroll), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            problem?.let { Text(stringResource(forwardProblemMessage(it)), color = MaterialTheme.colorScheme.error) }
            if (problem == "cleanup" && onRetryCleanup != null) OutlinedButton(enabled = ready(), onClick = { if (canInteract() && !currentCanStart()) onRetryCleanup() }) {
                Text(stringResource(R.string.ssh_forward_stop_all))
            }
            if (editing) Text(stringResource(R.string.ssh_forward_edit_note))
            OutlinedTextField(value = remote, onValueChange = { if (canInteract() && it.length <= 5) remote = it }, enabled = ready(), isError = !remoteValid, singleLine = true, modifier = Modifier.fillMaxWidth(), label = { Text(stringResource(R.string.ssh_forward_remote_port)) })
            OutlinedTextField(value = local, onValueChange = { if (canInteract() && it.length <= 5) local = it }, enabled = ready(), isError = !localValid, singleLine = true, modifier = Modifier.fillMaxWidth(), label = { Text(stringResource(R.string.ssh_forward_local_port)) })
            FlowRow { listOf("http", "https").forEach { value -> FilterChip(selected = scheme == value, enabled = ready(), onClick = { if (canInteract()) scheme = value }, label = { Text(value.uppercase()) }) } }
            OutlinedTextField(value = path, onValueChange = { if (canInteract() && it.length <= 2048) path = it }, enabled = ready(), modifier = Modifier.fillMaxWidth(), label = { Text(stringResource(R.string.ssh_forward_path)) })
            if (request == null) Text(stringResource(R.string.ssh_forward_invalid), color = MaterialTheme.colorScheme.error)
        }
    }, confirmButton = { TextButton(enabled = ready() && canStart() && request != null, onClick = { if (canInteract() && currentCanStart()) { focus.clearFocus(); currentRequest()?.let(onSubmit) } }) { Text(stringResource(R.string.ssh_forward_start)) } },
        dismissButton = { TextButton(enabled = ready(), onClick = close) { Text(stringResource(R.string.common_cancel)) } })
    }
}

private fun forwardProblemMessage(problem: String): Int = when (problem) {
    "invalid" -> R.string.ssh_forward_invalid
    "credential" -> R.string.ssh_forward_credential
    "trust" -> R.string.ssh_forward_trust
    "limit" -> R.string.ssh_forward_limit
    "test" -> R.string.ssh_forward_test_failed
    "service" -> R.string.ssh_forward_service_failed
    "cleanup" -> R.string.ssh_forward_cleanup_failed
    else -> R.string.ssh_forward_connect_failed
}

/** Remains actionable after leaving SSH; stopping local resources needs no credential. */
@Composable
internal fun ForwardCleanupNotice(onRetry: () -> Unit, modifier: Modifier = Modifier) {
    var details by remember { mutableStateOf(false) }
    Surface(modifier.fillMaxWidth(), color = MaterialTheme.colorScheme.errorContainer,
        contentColor = MaterialTheme.colorScheme.onErrorContainer, shape = MaterialTheme.shapes.medium) {
        Row(Modifier.padding(Spacing.sm), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            TextButton(onClick = { details = true }, modifier = Modifier.weight(1f)) {
                Text(stringResource(R.string.ssh_forward_title) + " · " + stringResource(R.string.ssh_forward_cleanup_pending),
                    color = MaterialTheme.colorScheme.onErrorContainer)
            }
            OutlinedButton(onClick = onRetry) { Text(stringResource(R.string.ssh_forward_stop_all)) }
        }
    }
    if (details) AlertDialog(onDismissRequest = { details = false },
        title = { Text(stringResource(R.string.ssh_forward_cleanup_pending)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState())) { Text(stringResource(R.string.ssh_forward_cleanup_failed)) } },
        confirmButton = { TextButton(onClick = onRetry) { Text(stringResource(R.string.ssh_forward_stop_all)) } },
        dismissButton = { TextButton(onClick = { details = false }) { Text(stringResource(R.string.common_close)) } })
}
