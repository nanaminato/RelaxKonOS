package app.relaxkonos.mobile.ui.files

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.clickable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.ui.Alignment
import androidx.compose.ui.semantics.Role
import app.relaxkonos.mobile.ui.common.WaitingBar
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.AppContainer
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** In-memory challenges only. Leaving this dialog does not persist codes, links or tokens. */
@Composable
fun CloudAuthorizationDialog(container: AppContainer, onDismiss: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val identity by container.session.state.collectAsState()
    var browsing by remember(identity) { mutableStateOf<CloudConnection?>(null) }
    browsing?.let { selected ->
        CloudBrowserDialog(container, selected) { browsing = null }
    }
    var providers by remember(identity) { mutableStateOf(emptyList<CloudAuthorizationProvider>()) }
    var connections by remember(identity) { mutableStateOf(emptyList<CloudConnection>()) }
    var challenge by remember(identity) { mutableStateOf<CloudAuthorizationSession?>(null) }
    var name by remember(identity) { mutableStateOf("") }
    var writes by remember(identity) { mutableStateOf(false) }
    var busy by remember(identity) { mutableStateOf(false) }
    var failed by remember(identity) { mutableStateOf(false) }
    var loading by remember(identity) { mutableStateOf(true) }
    var loadFailed by remember(identity) { mutableStateOf(false) }
    var reload by remember(identity) { mutableIntStateOf(0) }
    val api = container.gateway
    val auth = container.session
    val lifetime = remember(identity) { CloudAuthorizationLifetime(identity) }
    DisposableEffect(lifetime) { onDispose { lifetime.close() } }
    suspend fun <T> request(call: suspend (String, String) -> ApiResult<T>): ApiResult<T> =
        auth.authenticated { url, token ->
            if (lifetime.live(auth.state.value)) call(url, token) else ApiResult.Transport(null)
        }
    suspend fun refresh() {
        val result = request(api::cloudConnections)
        if (!lifetime.live(auth.state.value)) return
        when (result) {
            is ApiResult.Success -> connections = result.value
            else -> loadFailed = true
        }
    }
    LaunchedEffect(identity, reload) {
        loading = true
        loadFailed = false
        val result = request(api::cloudProviders)
        if (!lifetime.live(auth.state.value)) return@LaunchedEffect
        when (result) {
            is ApiResult.Success -> providers = result.value
            else -> { providers = emptyList(); loadFailed = true }
        }
        refresh()
        loading = false
    }
    LaunchedEffect(identity, challenge?.id, challenge?.status) {
        if (challenge?.status == "completed") refresh()
    }
    AlertDialog(onDismissRequest = { if (!busy && challenge?.pending != true) { lifetime.close(); onDismiss() } },
        title = { Text(stringResource(R.string.cloud_authorization)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                val current = challenge
                if (busy || loading) WaitingBar(Modifier.fillMaxWidth())
                if (failed) Text(stringResource(R.string.cloud_auth_failed), color = MaterialTheme.colorScheme.error)
                if (current == null || !current.pending) {
                    if (current != null) {
                        CloudAuthorizationResult(current.status)
                        if (current.status != "completed") {
                            TextButton(onClick = { challenge = null; failed = false }) {
                                Text(stringResource(R.string.cloud_edit_connection))
                            }
                        }
                    }
                    if (loadFailed) {
                        Text(stringResource(R.string.cloud_load_failed), color = MaterialTheme.colorScheme.error)
                        TextButton(enabled = !loading && !busy, onClick = { reload++ }) {
                            Text(stringResource(R.string.common_retry))
                        }
                    }
                    CloudConnectionChoices(connections, !busy && !loading) { browsing = it }
                    if (current == null && !loading) {
                        val provider = providers.firstOrNull { it.protocol == "baidu-netdisk" }
                        if (provider != null || !loadFailed) {
                            CloudConnectionEditor(provider?.configured == true, busy, name, writes,
                                onName = { name = it }, onWrites = { writes = it }) {
                                if (busy || provider == null) return@CloudConnectionEditor
                                busy = true
                                failed = false
                                scope.launch {
                                    val result = request { u, t -> api.cloudStart(u, t, provider.protocol, name.trim(), writes) }
                                    if (!lifetime.live(auth.state.value)) return@launch
                                    when (result) {
                                        is ApiResult.Success -> {
                                            lifetime.bind(result.value.id)
                                            challenge = result.value
                                        }
                                        else -> failed = true
                                    }
                                    busy = false
                                }
                            }
                        }
                    }
                }
                if (current?.pending == true) {
                    key(identity, current.id) {
                        CloudAuthorizationProgress(current, busy,
                            readStatus = { id ->
                                val result = request { u, t -> api.cloudStatus(u, t, id) }
                                (result as? ApiResult.Success)?.value
                            },
                            onUpdate = { result ->
                                if (!busy && lifetime.matches(auth.state.value, current.id)) {
                                    challenge = result
                                    failed = false
                                }
                            },
                            openBrowser = { url ->
                                failed = runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) }.isFailure
                            })
                    }
                }
            }
        },
        confirmButton = {
            TextButton(enabled = !busy, onClick = {
                val current = challenge
                if (busy) return@TextButton
                if (current?.pending == true) {
                    busy = true
                    scope.launch {
                        val result = request { u, t -> api.cloudCancel(u, t, current.id) }
                        if (!lifetime.matches(auth.state.value, current.id)) return@launch
                        when (result) {
                            is ApiResult.Success -> { lifetime.close(); challenge = null; onDismiss() }
                            else -> failed = true
                        }
                        busy = false
                    }
                } else { lifetime.close(); onDismiss() }
            }) { Text(stringResource(if (challenge?.pending == true) R.string.cloud_cancel else R.string.cloud_close)) }
        })
}

@Composable
internal fun cloudProviderLabel(protocol: String): String = when (protocol) {
    "baidu-netdisk" -> stringResource(R.string.cloud_baidu)
    "webdav" -> "WebDAV"
    "s3" -> "S3"
    else -> protocol
}

@Composable
internal fun CloudConnectionChoices(connections: List<CloudConnection>, enabled: Boolean, browse: (CloudConnection) -> Unit) {
    connections.forEach { connection ->
        val access = stringResource(if (connection.canWrite) R.string.cloud_read_write else R.string.cloud_read_only)
        Surface(
            modifier = Modifier.fillMaxWidth().clickable(enabled = enabled, role = Role.Button) { browse(connection) },
            shape = MaterialTheme.shapes.medium,
            color = MaterialTheme.colorScheme.surfaceContainerHigh,
        ) {
            Column(Modifier.padding(12.dp)) {
                Text(connection.name, style = MaterialTheme.typography.titleSmall)
                Text("${cloudProviderLabel(connection.protocol)} · $access · ${connection.id.take(8)}",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

@Composable
internal fun CloudConnectionEditor(
    configured: Boolean, busy: Boolean, name: String, writes: Boolean,
    onName: (String) -> Unit, onWrites: (Boolean) -> Unit, onStart: () -> Unit,
) {
    if (!configured) {
        Text(stringResource(R.string.cloud_not_configured), style = MaterialTheme.typography.bodyMedium)
        return
    }
    OutlinedTextField(
        value = name, onValueChange = { onName(it.filterNot(Char::isISOControl).take(100)) },
        modifier = Modifier.fillMaxWidth(), enabled = !busy, singleLine = true,
        label = { Text(stringResource(R.string.cloud_connection_name)) },
    )
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp)
        .toggleable(writes, enabled = !busy, role = Role.Checkbox, onValueChange = onWrites),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Checkbox(checked = writes, enabled = !busy, onCheckedChange = null)
        Text(stringResource(R.string.cloud_enable_writes))
    }
    Button(enabled = !busy && name.isNotBlank(), onClick = onStart) {
        Text(stringResource(R.string.cloud_connect_baidu))
    }
}

@Composable
internal fun CloudAuthorizationResult(status: String) {
    val message = when (status) {
        "completed" -> R.string.cloud_completed
        "denied" -> R.string.cloud_denied
        "expired" -> R.string.cloud_expired
        "cancelled" -> R.string.cloud_cancelled
        else -> R.string.cloud_auth_failed
    }
    Text(stringResource(message))
}

/** A retry reads the existing session. Only the editor may start a new one. */
@Composable
internal fun CloudAuthorizationProgress(
    session: CloudAuthorizationSession,
    paused: Boolean,
    readStatus: suspend (String) -> CloudAuthorizationSession?,
    onUpdate: (CloudAuthorizationSession) -> Unit,
    openBrowser: (String) -> Unit,
) {
    var interrupted by remember(session.id) { mutableStateOf(false) }
    var expired by remember(session.id, session.expiresAt) { mutableStateOf(!Instant.now().isBefore(session.expiresAt)) }
    LaunchedEffect(session.id, session.expiresAt) {
        delay(Duration.between(Instant.now(), session.expiresAt).toMillis().coerceAtLeast(0))
        expired = true
    }
    LaunchedEffect(session, interrupted, paused, expired) {
        if (paused || expired || interrupted) return@LaunchedEffect
        delay(session.pollIntervalSeconds * 1000L)
        if (!Instant.now().isBefore(session.expiresAt)) return@LaunchedEffect
        val result = readStatus(session.id)
        if (result == null || result.id != session.id) interrupted = true
        else onUpdate(result)
    }
    if (expired) {
        Text(stringResource(R.string.cloud_expired))
        return
    }
    session.userCode?.let { Text(it, style = MaterialTheme.typography.headlineMedium) }
    session.authorizationUrl?.takeIf(CloudAuthorizationWire::safeBaiduUrl)?.let { url ->
        Button(enabled = !paused, onClick = { openBrowser(url) }) {
            Text(stringResource(R.string.cloud_open_browser))
        }
    }
    if (interrupted) {
        Text(stringResource(R.string.cloud_status_interrupted), color = MaterialTheme.colorScheme.error)
        TextButton(enabled = !paused, onClick = { interrupted = false }) {
            Text(stringResource(R.string.cloud_check_status))
        }
    } else if (!paused) Text(stringResource(R.string.cloud_waiting))
}
