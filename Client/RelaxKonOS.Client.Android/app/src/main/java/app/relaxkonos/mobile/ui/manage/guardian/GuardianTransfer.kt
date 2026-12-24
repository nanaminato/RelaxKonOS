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
    val scope = rememberCoroutineScope()
    var pending by remember { mutableStateOf<ByteArray?>(null) }
    var picking by remember { mutableStateOf(false) }
    val open = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (!picking) return@rememberLauncherForActivityResult
        picking = false
        if (uri != null && model.owns(owner)) scope.launch {
            try {
                require(uri.scheme == "content")
                val data = withContext(Dispatchers.IO) {
                    requireNotNull(context.contentResolver.openInputStream(uri)).use(::readGuardianFile)
                }
                if (model.owns(owner)) pending = data
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                if (model.owns(owner)) Toast.makeText(context, R.string.guardian_transfer_import_error, Toast.LENGTH_LONG).show()
            }
        }
    }
    TextButton(enabled = state.transferEnabled && !picking && pending == null, onClick = {
        picking = true
        open.launch(arrayOf("*/*"))
    }) { Text(stringResource(R.string.guardian_transfer_import)) }
    pending?.let { data ->
        AlertDialog(onDismissRequest = { pending = null },
            title = { Text(stringResource(R.string.guardian_transfer_import_title)) },
            text = { Text(stringResource(R.string.guardian_transfer_import_text)) },
            confirmButton = {
                TextButton(enabled = state.transferEnabled, onClick = {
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
    val scope = rememberCoroutineScope()
    var pending by remember { mutableStateOf<ByteArray?>(null) }
    var busy by remember { mutableStateOf(false) }
    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { uri ->
        val data = pending ?: return@rememberLauncherForActivityResult
        pending = null
        if (uri != null && model.owns(owner)) scope.launch {
            busy = true
            try {
                require(uri.scheme == "content")
                withContext(Dispatchers.IO) {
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
    OutlinedButton(enabled = state.transferEnabled && !busy && pending == null, onClick = {
        busy = true
        scope.launch {
            try {
                pending = model.backup(owner, row)
                if (pending != null) save.launch("workload.rkguardian")
                else if (model.owns(owner)) Toast.makeText(context, R.string.guardian_transfer_export_error, Toast.LENGTH_LONG).show()
            } finally { busy = false }
        }
    }) { Text(stringResource(R.string.guardian_transfer_export)) }
}
