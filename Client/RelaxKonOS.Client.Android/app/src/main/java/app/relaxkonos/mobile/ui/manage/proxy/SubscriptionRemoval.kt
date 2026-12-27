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

// Only live composition state holds the proof. Backgrounding or refreshing
// invalidates the interaction key, including slow replies and open dialogs.
@Composable
internal fun SubscriptionRemoval(model: ProxyViewModel, owner: SessionState.Active, version: Long,
    interaction: Long, ready: Boolean, row: ProxySubscription? = null) {
    if (!owner.controller || row?.active == true) return
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var loading by remember { mutableStateOf(false) }
    var candidates by remember { mutableStateOf<List<SubscriptionTarget>?>(null) }
    var confirmation by remember { mutableStateOf<SubscriptionRemovalReview?>(null) }
    fun current() = model.ownsTransfer(owner, version) && model.isCurrentInteraction(interaction, owner)
    fun notifyUser(message: Int) {
        if (current()) Toast.makeText(context, message, Toast.LENGTH_LONG).show()
    }
    fun review(target: SubscriptionTarget?) {
        if (!ready || !current() || loading) return
        candidates = null
        loading = true
        scope.launch {
            try {
                if (target == null) {
                    val rows = model.orphans(owner, version, interaction)
                    when {
                        rows == null -> notifyUser(R.string.mihomo_removal_unavailable)
                        rows.isEmpty() -> notifyUser(R.string.mihomo_no_orphans)
                        else -> candidates = rows
                    }
                } else {
                    confirmation = model.reviewRemoval(owner, version, interaction, target)
                    if (confirmation == null) notifyUser(R.string.mihomo_removal_unavailable)
                }
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { notifyUser(R.string.mihomo_removal_unavailable) }
            finally { loading = false }
        }
    }
    TextButton(enabled = ready && !loading, onClick = {
        if (row == null) review(null)
        else runCatching { SubscriptionTarget(row.id, row.profileId, false) }
            .onSuccess { review(it) }.onFailure { notifyUser(R.string.mihomo_removal_unavailable) }
    }) { Text(stringResource(if (row == null) R.string.mihomo_orphans else R.string.mihomo_remove_subscription)) }

    candidates?.let { rows ->
        AlertDialog(onDismissRequest = { candidates = null }, title = { Text(stringResource(R.string.mihomo_orphans)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    rows.forEach { target ->
                        TextButton(onClick = { review(target) }) {
                            Text(stringResource(R.string.mihomo_removal_ids, target.id, target.profileId))
                        }
                    }
                }
            },
            confirmButton = { TextButton(onClick = { candidates = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
    confirmation?.let { plan ->
        AlertDialog(onDismissRequest = { confirmation = null },
            title = { Text(stringResource(R.string.mihomo_remove_subscription)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(stringResource(if (plan.target.missing) R.string.mihomo_remove_orphan_hint else R.string.mihomo_remove_hint))
                    Text(stringResource(R.string.mihomo_removal_ids, plan.target.id, plan.target.profileId))
                    Text(plan.planId, style = MaterialTheme.typography.bodySmall)
                }
            },
            confirmButton = {
                Button(enabled = ready && !loading, onClick = {
                    if (confirmation !== plan) return@Button
                    confirmation = null
                    if (plan.expiresMillis <= System.currentTimeMillis()) notifyUser(R.string.mihomo_removal_unavailable)
                    else model.remove(owner, version, interaction, plan)
                }) { Text(stringResource(R.string.mihomo_remove_subscription)) }
            },
            dismissButton = { TextButton(onClick = { confirmation = null }) { Text(stringResource(R.string.common_cancel)) } })
    }
}
