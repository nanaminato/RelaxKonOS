package app.relaxkonos.mobile.ui.manage.docker

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DockerInventory
import app.relaxkonos.mobile.core.net.DockerSourceReport
import app.relaxkonos.mobile.core.net.DockerSourceSelection
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

@Composable
internal fun ComposeSourceDialog(project: DockerInventory.Project,
    review: suspend (DockerSourceSelection) -> ApiResult<DockerSourceReport>, close: () -> Unit) {
    // Never retain source paths, tickets or reviews across screens and logins.
    var root by remember { mutableStateOf("") }
    var files by remember { mutableStateOf("compose.yaml") }
    var environment by remember { mutableStateOf("") }
    var profiles by remember { mutableStateOf("") }
    var running by remember { mutableStateOf(false) }
    var problem by remember { mutableIntStateOf(0) }
    var report by remember { mutableStateOf<DockerSourceReport?>(null) }
    val scope = rememberCoroutineScope()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val dismiss by rememberUpdatedState(close)
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, event -> if (event == Lifecycle.Event.ON_PAUSE) dismiss() }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }
    val scroll = rememberScrollState()
    LaunchedEffect(report, problem) {
        if (report != null || problem != 0) scroll.scrollTo(0)
    }
    LaunchedEffect(report) {
        val until = report?.expiresAt ?: return@LaunchedEffect
        delay((until * 1000 - System.currentTimeMillis()).coerceAtLeast(0))
        report = null
        problem = R.string.docker_source_stale
    }
    fun lines(value: String) = value.lines().map { it.trim() }.filter { it.isNotEmpty() }
    val request = DockerSourceSelection(root, lines(files), lines(environment), lines(profiles))
    fun clear() { report = null; problem = 0 }
    fun submit() {
        if (running || !request.valid() || !lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) return
        clear()
        running = true
        scope.launch {
            try {
                when (val result = review(request)) {
                    is ApiResult.Success -> if (result.value.issues.isEmpty()) report = result.value
                        else problem = R.string.docker_source_blocked
                    is ApiResult.Problem -> problem = when (result.status) {
                        403 -> R.string.docker_source_denied
                        409, 428 -> R.string.docker_source_stale
                        else -> R.string.docker_source_failed
                    }
                    is ApiResult.Transport -> problem = R.string.docker_source_failed
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                problem = R.string.docker_source_failed
            } finally { running = false }
        }
    }
    AlertDialog(onDismissRequest = close,
        title = { Text(stringResource(R.string.docker_source_title, requireNotNull(project.name))) },
        text = {
            Column(Modifier.verticalScroll(scroll), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (problem != 0) Text(stringResource(problem), color = MaterialTheme.colorScheme.error)
                report?.services?.forEach { row ->
                    val label = when (row.change) {
                        "create" -> R.string.docker_source_create
                        "possible_replacement" -> R.string.docker_source_replace
                        else -> R.string.docker_source_retain
                    }
                    Text(stringResource(label, row.service), style = MaterialTheme.typography.titleSmall)
                    Text(stringResource(R.string.docker_source_counts, row.existing, row.mounts, row.ports))
                }
                Text(stringResource(R.string.docker_source_note))
                @Composable fun field(label: Int, value: String, change: (String) -> Unit) {
                    OutlinedTextField(value, { if (!running) { clear(); change(it) } }, Modifier.fillMaxWidth(),
                        label = { Text(stringResource(label)) }, enabled = !running,
                        singleLine = label == R.string.docker_source_root, maxLines = if (label == R.string.docker_source_root) 1 else 4)
                }
                field(R.string.docker_source_root, root) { root = it }
                field(R.string.docker_source_files, files) { files = it }
                field(R.string.docker_source_env, environment) { environment = it }
                field(R.string.docker_source_profiles, profiles) { profiles = it }
                if (root.isNotEmpty() && !request.valid()) Text(stringResource(R.string.docker_source_invalid),
                    color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            TextButton(enabled = request.valid() && !running, onClick = ::submit) {
                Text(stringResource(if (running) R.string.common_loading else R.string.docker_preview))
            }
        },
        dismissButton = { TextButton(onClick = close) { Text(stringResource(R.string.common_close)) } })
}
