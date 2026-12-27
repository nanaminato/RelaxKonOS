package app.relaxkonos.mobile.ui.manage.docker

import android.net.Uri
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.withResumed
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.DockerBuildContext
import app.relaxkonos.mobile.core.net.DockerImageArchive
import kotlinx.coroutines.*

@Composable
internal fun DockerArchiveActions(model: DockerResourceViewModel, snapshot: DockerResourceState) {
    val context = LocalContext.current
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val scope = rememberCoroutineScope()
    val selected = snapshot.target?.id?.takeIf { it.matches(Regex("sha256:[0-9a-f]{64}")) }
    var picking by remember { mutableStateOf(false) }
    var transferJob by remember { mutableStateOf<Job?>(null) }
    var busy by remember { mutableStateOf(false) }
    var build by remember { mutableStateOf<DockerBuildContext?>(null) }
    var upload by remember { mutableStateOf<DockerImageArchive?>(null) }
    var exporting by remember { mutableStateOf(false) }
    fun current() = scope.isActive && model.archiveCurrent(snapshot) &&
        lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
    fun notice(message: Int) {
        if (current()) Toast.makeText(context, message, Toast.LENGTH_LONG).show()
    }
    DisposableEffect(lifecycle) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) {
                transferJob?.cancel()
                build = null
                upload = null
                exporting = false
            }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }
    fun transfer(uri: Uri?, block: suspend (Uri) -> Unit) {
        if (!picking) return
        picking = false
        if (uri == null || busy) return
        busy = true
        transferJob = scope.launch {
            try {
                lifecycle.withResumed { Unit }
                if (!current()) return@launch
                require(uri.scheme == "content")
                block(uri)
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                notice(R.string.docker_archive_error)
            } finally { busy = false; transferJob = null }
        }
    }
    val chooseBuild = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        transfer(uri) { source ->
            val file = withContext(Dispatchers.IO) {
                requireNotNull(context.contentResolver.openInputStream(source)).use(DockerBuildContext::read)
            }
            if (current()) build = file
        }
    }
    val choose = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        transfer(uri) { source ->
            val file = withContext(Dispatchers.IO) {
                requireNotNull(context.contentResolver.openInputStream(source)).use(DockerImageArchive::read)
            }
            if (current()) upload = file
        }
    }
    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/x-tar")) { uri ->
        transfer(uri) { destination ->
            val file = requireNotNull(model.exportSelected(snapshot))
            if (!current()) return@transfer
            withContext(Dispatchers.IO) {
                ensureActive()
                if (!model.archiveCurrent(snapshot)) return@withContext
                requireNotNull(context.contentResolver.openOutputStream(destination, "wt")).use { stream ->
                    ensureActive()
                    check(model.archiveCurrent(snapshot))
                    file.save(stream)
                }
            }
            notice(R.string.docker_archive_saved)
        }
    }
    fun launchPicker(action: () -> Unit) {
        if (!current() || picking || busy) return
        picking = true
        try { action() } catch (_: Exception) { picking = false; notice(R.string.docker_archive_error) }
    }
    if (busy) LinearProgressIndicator()
    val ready = !picking && !busy && upload == null && build == null && !exporting
    OutlinedButton(enabled = ready, onClick = {
        if (ready) launchPicker { chooseBuild.launch(arrayOf("*/*")) }
    }) { Text(stringResource(R.string.docker_build_action)) }
    build?.let { file ->
        AlertDialog(onDismissRequest = { build = null },
            title = { Text(stringResource(R.string.docker_build_action)) },
            text = { Text(stringResource(R.string.docker_build_consent, requireNotNull(snapshot.owner).serviceId,
                file.size, file.digest), Modifier.verticalScroll(rememberScrollState())) },
            confirmButton = { Button(onClick = {
                if (current() && build === file) {
                    build = null
                    model.reviewBuild(snapshot, file)
                }
            }) { Text(stringResource(R.string.docker_archive_upload)) } },
            dismissButton = { TextButton(onClick = { build = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
    OutlinedButton(enabled = ready, onClick = {
        if (ready) launchPicker { choose.launch(arrayOf("*/*")) }
    }) { Text(stringResource(R.string.docker_resources_import)) }
    if (selected != null) {
        OutlinedButton(enabled = ready, onClick = { if (ready && current()) exporting = true }) {
            Text(stringResource(R.string.docker_archive_export))
        }
        if (exporting) AlertDialog(onDismissRequest = { exporting = false },
            title = { Text(stringResource(R.string.docker_archive_export)) },
            text = { Text(stringResource(R.string.docker_archive_disclose, selected), Modifier.verticalScroll(rememberScrollState())) },
            confirmButton = { Button(onClick = {
                if (exporting) {
                    exporting = false
                    launchPicker { save.launch("image-" + selected.removePrefix("sha256:") + ".tar") }
                }
            }) { Text(stringResource(R.string.docker_archive_export)) } },
            dismissButton = { TextButton(onClick = { exporting = false }) { Text(stringResource(R.string.common_cancel)) } })
    }
    upload?.let { file ->
        AlertDialog(onDismissRequest = { upload = null },
            title = { Text(stringResource(R.string.docker_archive_upload)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(stringResource(R.string.docker_archive_consent, requireNotNull(snapshot.owner).serviceId,
                        file.size, file.layerCount, file.imageId, file.digest))
                }
            },
            confirmButton = { Button(onClick = {
                if (current() && upload === file) {
                    upload = null
                    model.reviewArchive(snapshot, file)
                }
            }) { Text(stringResource(R.string.docker_archive_upload)) } },
            dismissButton = { TextButton(onClick = { upload = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
}
