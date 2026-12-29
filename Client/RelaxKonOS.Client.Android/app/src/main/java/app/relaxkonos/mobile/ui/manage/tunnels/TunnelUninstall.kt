package app.relaxkonos.mobile.ui.manage.tunnels

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.SecureFlagPolicy
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.TunnelFacts
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

internal fun TunnelFacts.canUninstall(profile: TunnelProfile, definition: TunnelDefinition?): Boolean {
    if (profiles.singleOrNull { it.id == profile.id } !== profile) return false
    val rows = definitions.filter { it.profileId == profile.id }
    if (definition == null) return rows.isEmpty()
    return rows.singleOrNull { it.id == definition.id } === definition &&
        rows.none { it.state == TunnelConnectionState.Connected || it.state == TunnelConnectionState.Starting }
}

internal enum class TunnelHandoffResult { Cancelled, ReviewFailed, Unknown, Revoked }

internal class TunnelUninstall(val sessionId: String, val name: String) {
    private val confirmed = CompletableDeferred<Boolean>()
    private val closed = CompletableDeferred<Unit>()
    var review by mutableStateOf<TunnelUninstallReview?>(null)
        private set
    var grant by mutableStateOf<TunnelUninstallGrant?>(null)
        private set

    fun confirm(value: TunnelUninstallReview) {
        if (review === value && !closed.isCompleted && value.expires > System.currentTimeMillis()) {
            review = null
            confirmed.complete(true)
        }
    }

    fun close() {
        review = null
        grant = null
        closed.complete(Unit)
        confirmed.complete(false)
    }

    suspend fun run(plan: TunnelUninstallReview, valid: () -> Boolean,
        issue: suspend () -> ApiResult<TunnelUninstallGrant>,
        revoke: suspend (TunnelUninstallGrant) -> ApiResult<Unit>): TunnelHandoffResult {
        if (closed.isCompleted || !valid()) return TunnelHandoffResult.Cancelled
        review = plan
        val accepted = withTimeoutOrNull(plan.expires - System.currentTimeMillis()) { confirmed.await() }
        review = null
        if (accepted != true || closed.isCompleted || !valid() || plan.expires <= System.currentTimeMillis())
            return TunnelHandoffResult.Cancelled
        val issued = (issue() as? ApiResult.Success)?.value ?: return TunnelHandoffResult.Unknown
        var revoked = false
        try {
            if (!closed.isCompleted && valid() && issued.review === plan && issued.expires > System.currentTimeMillis()) {
                grant = issued
                withTimeoutOrNull(issued.expires - System.currentTimeMillis()) { closed.await() }
            }
        } finally {
            close()
            revoked = withContext(NonCancellable) {
                withTimeoutOrNull(8000) { revoke(issued) } is ApiResult.Success
            }
        }
        return if (revoked) TunnelHandoffResult.Revoked else TunnelHandoffResult.Unknown
    }
}

@Composable
internal fun TunnelUninstallDialog(handoff: TunnelUninstall) {
    val grant = handoff.grant
    val review = grant?.review ?: handoff.review ?: return
    val target = review.target
    var reveal by remember(grant) { mutableStateOf(false) }
    AlertDialog(
        properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
        onDismissRequest = handoff::close,
        title = { Text(stringResource(R.string.tunnels_uninstall)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                Text(handoff.name)
                Text(target.id)
                Text(stringResource(R.string.tunnels_revision, target.revision))
                Text(stringResource(if (target.dataId == TunnelRoutes.PROFILE_TARGET)
                    R.string.tunnels_uninstall_profile else R.string.tunnels_uninstall_definition))
                Text(stringResource(R.string.tunnels_uninstall_operation, review.operation))
                if (grant != null) {
                    val expiry = Instant.ofEpochMilli(grant.expires).atZone(ZoneId.systemDefault())
                        .format(DateTimeFormatter.ofPattern("HH:mm:ss"))
                    Text(stringResource(R.string.tunnels_uninstall_help, expiry))
                    Text("Linux  --tunnel-authorizations", fontFamily = FontFamily.Monospace)
                    Text("Windows  -TunnelAuthorizations", fontFamily = FontFamily.Monospace)
                    TextButton(onClick = { reveal = !reveal }) {
                        Text(stringResource(if (reveal) R.string.tunnels_uninstall_hide else R.string.tunnels_uninstall_show))
                    }
                    if (reveal) Text(grant.code, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            }
        },
        confirmButton = {
            if (grant == null) TextButton(onClick = { handoff.confirm(review) }) { Text(stringResource(R.string.tunnels_uninstall_issue)) }
            else TextButton(onClick = handoff::close) { Text(stringResource(R.string.tunnels_uninstall_close)) }
        },
        dismissButton = {
            if (grant == null) TextButton(onClick = handoff::close) { Text(stringResource(R.string.common_cancel)) }
        }
    )
}
