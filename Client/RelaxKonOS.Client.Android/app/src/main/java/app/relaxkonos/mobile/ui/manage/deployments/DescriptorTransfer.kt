package app.relaxkonos.mobile.ui.manage.deployments

import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.BackupRecoveryRepository
import app.relaxkonos.mobile.ui.common.appContainer
import kotlinx.coroutines.*
import java.io.InputStream

internal fun readDescriptorFile(stream: InputStream): DeploymentDescriptor {
    val data = ByteArray(DescriptorLimit + 1)
    var size = 0
    while (size < data.size) {
        val count = stream.read(data, size, data.size - size)
        if (count == -1) break
        require(count > 0)
        size += count
    }
    require(size in 1..DescriptorLimit)
    return DeploymentDescriptor.read(data.copyOf(size))
}

@Composable
internal fun DescriptorTransfer(owner: SessionState.Active, enabled: Boolean, exportId: String? = null,
    existing: List<DeploymentApplication> = emptyList(), refresh: () -> Unit = {},
    repository: BackupRecoveryRepository = appContainer().backupRecovery) {
    if (!repository.canTransfer(owner)) return
    val context = LocalContext.current
    val scope = rememberCoroutineScope { Dispatchers.Main.immediate }
    var pending by remember { mutableStateOf<DeploymentDescriptor?>(null) }
    var busy by remember { mutableStateOf(false) }
    val available by rememberUpdatedState(enabled)
    fun current() = repository.canTransfer(owner) && available
    fun notice(message: Int) {
        if (repository.canTransfer(owner)) Toast.makeText(context, message, Toast.LENGTH_LONG).show()
    }
    fun perform(block: suspend () -> Unit) {
        busy = true
        scope.launch {
            try { block() }
            catch (e: CancellationException) { throw e }
            catch (_: Exception) { notice(R.string.descriptor_error) }
            finally { busy = false }
        }
    }
    if (exportId != null) {
        val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { uri ->
            val file = pending ?: return@rememberLauncherForActivityResult
            pending = null
            if (uri == null || !current() || file.applicationId != exportId) return@rememberLauncherForActivityResult
            perform {
                require(uri.scheme == "content")
                withContext(Dispatchers.IO) {
                    currentCoroutineContext().ensureActive()
                    requireNotNull(context.contentResolver.openOutputStream(uri, "wt")).use { it.write(file.bytes()) }
                }
                notice(R.string.descriptor_saved)
            }
        }
        OutlinedButton(enabled = enabled && !busy && pending == null, onClick = {
            if (!current() || busy || pending != null) return@OutlinedButton
            perform {
                val result = repository.exportDescriptor(owner, exportId)
                if (!current()) return@perform
                val file = (result as? ApiResult.Success)?.value
                require(file != null && file.applicationId == exportId)
                pending = file
                try { save.launch(exportId + ".rkdeploy") }
                catch (e: Exception) { pending = null; throw e }
            }
        }) { Text(stringResource(R.string.descriptor_export)) }
        return
    }

    var picking by remember { mutableStateOf(false) }
    val open = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (!picking) return@rememberLauncherForActivityResult
        picking = false
        if (uri == null || !current()) return@rememberLauncherForActivityResult
        perform {
            require(uri.scheme == "content")
            val file = withContext(Dispatchers.IO) {
                requireNotNull(context.contentResolver.openInputStream(uri)).use(::readDescriptorFile)
            }
            if (current()) pending = file
        }
    }
    TextButton(enabled = enabled && !busy && pending == null && !picking, onClick = {
        if (!current() || busy || pending != null || picking) return@TextButton
        picking = true
        try { open.launch(arrayOf("*/*")) }
        catch (_: Exception) { picking = false; notice(R.string.descriptor_error) }
    }) { Text(stringResource(R.string.descriptor_restore)) }
    pending?.let { file ->
        val exists = existing.any { it.id == file.applicationId }
        AlertDialog(onDismissRequest = { pending = null },
            title = { Text(stringResource(R.string.descriptor_restore)) },
            text = { Text(stringResource(if (exists) R.string.descriptor_exists else R.string.descriptor_confirm, file.applicationId)) },
            confirmButton = {
                TextButton(enabled = !exists && enabled && !busy, onClick = {
                    if (pending !== file || busy || !current() || exists) return@TextButton
                    pending = null
                    perform {
                        val result = repository.restoreDescriptor(owner, file)
                        if (!repository.canTransfer(owner)) return@perform
                        if ((result as? ApiResult.Success)?.value?.id != file.applicationId) notice(R.string.descriptor_error)
                        refresh()
                    }
                }) { Text(stringResource(R.string.descriptor_restore)) }
            },
            dismissButton = { TextButton(onClick = { pending = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
}
