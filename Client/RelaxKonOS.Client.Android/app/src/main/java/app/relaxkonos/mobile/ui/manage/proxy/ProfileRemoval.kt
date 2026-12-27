package app.relaxkonos.mobile.ui.manage.proxy

import android.widget.Toast
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

@Composable
internal fun ProfileRemoval(model: ProxyViewModel, owner: SessionState.Active, version: Long,
    interaction: Long, ready: Boolean, profile: ProxyProfile) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var loading by remember { mutableStateOf(false) }
    var confirmation by remember { mutableStateOf<ProfileRemovalReview?>(null) }
    fun current() = model.ownsTransfer(owner, version) && model.isCurrentInteraction(interaction, owner)
    fun notifyUser(message: Int) {
        if (current()) Toast.makeText(context, message, Toast.LENGTH_LONG).show()
    }
    TextButton(enabled = ready && !loading, onClick = {
        if (!current() || loading || confirmation != null) return@TextButton
        loading = true
        scope.launch {
            try {
                confirmation = model.reviewProfileRemoval(owner, version, interaction, profile)
                if (confirmation == null) notifyUser(R.string.mihomo_profile_removal_unavailable)
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { notifyUser(R.string.mihomo_profile_removal_unavailable) }
            finally { loading = false }
        }
    }) { Text(stringResource(R.string.mihomo_remove_profile)) }
    confirmation?.let { plan ->
        AlertDialog(onDismissRequest = { confirmation = null },
            title = { Text(stringResource(R.string.mihomo_remove_profile)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(stringResource(R.string.mihomo_remove_profile_hint))
                    Text(plan.name)
                    Text(plan.id)
                    Text(stringResource(R.string.mihomo_revision, plan.revision))
                    Text(plan.planId, style = MaterialTheme.typography.bodySmall)
                }
            },
            confirmButton = {
                Button(enabled = ready && !loading, onClick = {
                    if (confirmation !== plan) return@Button
                    confirmation = null
                    if (plan.expiresMillis <= System.currentTimeMillis()) notifyUser(R.string.mihomo_profile_removal_unavailable)
                    else model.removeProfile(owner, version, interaction, profile, plan)
                }) { Text(stringResource(R.string.mihomo_remove_profile)) }
            },
            dismissButton = { TextButton(onClick = { confirmation = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
}
