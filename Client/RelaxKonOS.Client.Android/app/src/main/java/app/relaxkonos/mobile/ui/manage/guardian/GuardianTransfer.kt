package app.relaxkonos.mobile.ui.manage.guardian

import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.GuardianBackupLimit
import app.relaxkonos.mobile.core.net.GuardianWorkload
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.InputStream

internal fun readGuardianFile(input: InputStream): ByteArray {
    val bytes = ByteArray(GuardianBackupLimit + 1)
    var used = 0
    while (used < bytes.size) {
        val n = input.read(bytes, used, bytes.size - used)
        if (n < 0) break
        require(n > 0)
        used += n
    }
    require(used in 1..GuardianBackupLimit)
    return bytes.copyOf(used)
}

private val GuardianUiState.transferEnabled: Boolean
    get() = !loading && !stale && !unknown && status?.running == true

@Composable
internal fun GuardianRestoreButton(model: GuardianViewModel, owner: SessionState.Active, state: GuardianUiState) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope { Dispatchers.Main.immediate }
    var pending by remember { mutableStateOf<ByteArray?>(null) }
    var picking by remember { mutableStateOf(false) }
    val open = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (!picking) return@rememberLauncherForActivityResult
        if (uri == null || !model.canTransfer(owner)) {
            picking = false
            return@rememberLauncherForActivityResult
        }
        scope.launch {
            try {
                require(uri.scheme == "content")
                val data = withContext(Dispatchers.IO) {
                    currentCoroutineContext().ensureActive()
                    requireNotNull(context.contentResolver.openInputStream(uri)).use(::readGuardianFile)
                }
                if (model.canTransfer(owner)) pending = data
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                if (model.owns(owner)) Toast.makeText(context, R.string.guardian_transfer_import_error, Toast.LENGTH_LONG).show()
            } finally { picking = false }
        }
    }
    TextButton(enabled = owner.controller && state.transferEnabled && !picking && pending == null, onClick = {
        if (picking || pending != null || !model.canTransfer(owner)) return@TextButton
        picking = true
        try { open.launch(arrayOf("*/*")) }
        catch (_: android.content.ActivityNotFoundException) {
            picking = false
            Toast.makeText(context, R.string.guardian_transfer_import_error, Toast.LENGTH_LONG).show()
        }
    }) { Text(stringResource(R.string.guardian_transfer_import)) }
    pending?.let { data ->
        AlertDialog(onDismissRequest = { pending = null },
            title = { Text(stringResource(R.string.guardian_transfer_import_title)) },
            text = { Text(stringResource(R.string.guardian_transfer_import_text)) },
            confirmButton = {
                TextButton(enabled = owner.controller && state.transferEnabled, onClick = {
                    if (pending !== data || !model.canTransfer(owner)) return@TextButton
                    pending = null
                    model.restore(owner, data)
                }) { Text(stringResource(R.string.guardian_transfer_import)) }
            },
            dismissButton = { TextButton(onClick = { pending = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
}

@Composable
internal fun GuardianBackupButton(model: GuardianViewModel, owner: SessionState.Active, state: GuardianUiState, row: GuardianWorkload) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope { Dispatchers.Main.immediate }
    var pending by remember { mutableStateOf<ByteArray?>(null) }
    var busy by remember { mutableStateOf(false) }
    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { uri ->
        val data = pending ?: return@rememberLauncherForActivityResult
        pending = null
        if (uri == null || !model.canTransfer(owner, row)) return@rememberLauncherForActivityResult
        busy = true
        scope.launch {
            try {
                require(uri.scheme == "content")
                withContext(Dispatchers.IO) {
                    currentCoroutineContext().ensureActive()
                    requireNotNull(context.contentResolver.openOutputStream(uri, "wt")).use { it.write(data) }
                }
                if (model.owns(owner)) Toast.makeText(context, R.string.guardian_transfer_exported, Toast.LENGTH_SHORT).show()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                if (model.owns(owner)) Toast.makeText(context, R.string.guardian_transfer_export_error, Toast.LENGTH_LONG).show()
            } finally { busy = false }
        }
    }
    OutlinedButton(enabled = owner.controller && state.transferEnabled && !busy && pending == null, onClick = {
        if (busy || pending != null || !model.canTransfer(owner, row)) return@OutlinedButton
        busy = true
        scope.launch {
            try {
                pending = model.backup(owner, row)
                if (pending != null) save.launch("workload.rkguardian")
                else if (model.owns(owner)) Toast.makeText(context, R.string.guardian_transfer_export_error, Toast.LENGTH_LONG).show()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                pending = null
                if (model.owns(owner)) Toast.makeText(context, R.string.guardian_transfer_export_error, Toast.LENGTH_LONG).show()
            } finally { busy = false }
        }
    }) { Text(stringResource(R.string.guardian_transfer_export)) }
}
