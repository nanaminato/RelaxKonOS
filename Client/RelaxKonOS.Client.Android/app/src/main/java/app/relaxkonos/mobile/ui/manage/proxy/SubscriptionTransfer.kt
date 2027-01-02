package app.relaxkonos.mobile.ui.manage.proxy

import app.relaxkonos.mobile.core.net.DefinitionEnvelope
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.manage.useDefinitionDocument
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.*
import java.io.InputStream

internal fun readSubscriptionFile(input: InputStream): ByteArray {
    val bytes = ByteArray(SubscriptionBackupLimit + 1)
    var size = 0
    while (size < bytes.size) {
        val count = input.read(bytes, size, bytes.size - size)
        if (count == -1) break
        require(count > 0)
        size += count
    }
    require(size in 1..SubscriptionBackupLimit)
    return DefinitionEnvelope.checked(bytes.copyOf(size), SubscriptionBackupLimit, DefinitionEnvelope.Subscription)
}

// The system picker pauses the activity. Keep the byte buffer only for this owner
// and observation. A fresh interaction is required to confirm a restore on return.
@Composable
internal fun SubscriptionTransfer(model: ProxyViewModel, owner: SessionState.Active, version: Long,
    enabled: Boolean, row: ProxySubscription? = null) {
    if (!owner.controller) return
    val context = LocalContext.current
    val scope = rememberCoroutineScope { Dispatchers.Main.immediate }
    var busy by remember { mutableStateOf(false) }
    var payload by remember { mutableStateOf<ByteArray?>(null) }
    val interaction = model.interactionVersion
    fun current() = model.ownsTransfer(owner, version)
    fun failed() {
        if (current()) Toast.makeText(context, R.string.mihomo_transfer_failed, Toast.LENGTH_LONG).show()
    }
    if (row != null) {
        val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { uri ->
            val data = payload ?: return@rememberLauncherForActivityResult
            payload = null
            scope.launch {
                try {
                    if (uri == null || !current()) return@launch
                    require(uri.scheme == "content")
                    useDefinitionDocument(
                        { model.currentLogin(owner) }, { context.contentResolver.openOutputStream(uri, "wt") }) { it.write(data) }
                    if (current()) Toast.makeText(context, R.string.mihomo_backup_saved, Toast.LENGTH_SHORT).show()
                } catch (e: CancellationException) { throw e }
                catch (_: Exception) { failed() }
                finally { busy = false }
            }
        }
        TextButton(enabled = enabled && !busy, onClick = {
            if (!model.isCurrentInteraction(interaction, owner) || busy || !current()) return@TextButton
            busy = true
            scope.launch {
                try {
                    val bytes = model.backup(owner, version, row)
                    if (bytes == null || !model.isCurrentInteraction(interaction, owner)) {
                        busy = false
                        if (bytes == null) failed()
                        return@launch
                    }
                    payload = bytes
                    save.launch("subscription.rksub")
                } catch (e: CancellationException) { busy = false; throw e }
                catch (_: Exception) { busy = false; payload = null; failed() }
            }
        }) { Text(stringResource(R.string.mihomo_backup)) }
        return
    }

    val open = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (!busy) return@rememberLauncherForActivityResult
        scope.launch {
            try {
                if (uri == null || !current()) return@launch
                require(uri.scheme == "content")
                val bytes = useDefinitionDocument(
                    { model.currentLogin(owner) }, { context.contentResolver.openInputStream(uri) }, ::readSubscriptionFile)
                if (current()) payload = bytes
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) { failed() }
            finally { busy = false }
        }
    }
    TextButton(enabled = enabled && !busy && payload == null, onClick = {
        if (!model.isCurrentInteraction(interaction, owner) || busy || !current()) return@TextButton
        busy = true
        try { open.launch(arrayOf("*/*")) }
        catch (_: Exception) { busy = false; failed() }
    }) { Text(stringResource(R.string.mihomo_restore)) }
    payload?.let { bytes ->
        var address by remember(interaction, bytes) { mutableStateOf("") }
        var invalid by remember(interaction, bytes) { mutableStateOf(false) }
        AlertDialog(onDismissRequest = { payload = null },
            title = { Text(stringResource(R.string.mihomo_restore)) },
            text = {
                Column {
                    Text(stringResource(R.string.mihomo_restore_hint))
                    OutlinedTextField(value = address, onValueChange = { address = it; invalid = false },
                        singleLine = true, label = { Text(stringResource(R.string.mihomo_restore_link)) },
                        isError = invalid, visualTransformation = PasswordVisualTransformation(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password))
                }
            },
            confirmButton = {
                TextButton(enabled = enabled && address.isNotBlank(), onClick = {
                    if (payload !== bytes || !current() || !model.isCurrentInteraction(interaction, owner)) return@TextButton
                    val request = runCatching { SubscriptionRestore(bytes, address.trim()) }.getOrNull()
                    if (request == null) { invalid = true; return@TextButton }
                    address = ""
                    payload = null
                    model.restore(owner, version, interaction, request)
                }) { Text(stringResource(R.string.mihomo_restore)) }
            },
            dismissButton = { TextButton(onClick = { payload = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
}
