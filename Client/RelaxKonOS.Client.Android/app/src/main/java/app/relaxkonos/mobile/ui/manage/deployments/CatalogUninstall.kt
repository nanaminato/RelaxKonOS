package app.relaxkonos.mobile.ui.manage.deployments

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.SecureFlagPolicy
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.DeploymentBrowser
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.*

/** Exists only for the selected retained revision while its view is in the foreground. */
internal class CatalogUninstall(
    private val browser: DeploymentBrowser, private val owner: SessionState.Active, private val application: String,
    private val revision: String, private val scope: CoroutineScope,
) {
    var review by mutableStateOf<CatalogRemovalReview?>(null)
        private set
    var grant by mutableStateOf<CatalogUninstallGrant?>(null)
        private set
    var busy by mutableStateOf(false)
        private set
    var message by mutableIntStateOf(0)
        private set
    private var job: Job? = null

    fun dismiss() {
        review = null
        grant = null
        job?.cancel()
    }

    fun start(foreground: () -> Boolean) {
        if (busy || review != null || !foreground()) return
        message = 0
        busy = true
        job = scope.launch(start = CoroutineStart.UNDISPATCHED) {
            try {
                val value = browser.reviewRemoval(owner, application, revision, uninstall = true)
                ensureActive()
                if (!foreground()) return@launch
                review = value
                if (value == null) message = R.string.catalog_grant_failed
            } finally { busy = false }
        }
    }

    fun issue(plan: CatalogRemovalReview, foreground: () -> Boolean) {
        if (busy || review !== plan) return
        review = null
        if (!foreground() || !browser.currentUninstall(owner, plan)) {
            message = R.string.catalog_grant_failed
            return
        }
        busy = true
        job = scope.launch(start = CoroutineStart.UNDISPATCHED) {
            var issued: CatalogUninstallGrant? = null
            var outcome = R.string.backup_uninstall_uncertain
            try {
                // A dispatched response may arrive after pause. Keep it only long enough to revoke.
                withContext(NonCancellable) {
                    val response = runCatching {
                        withTimeout(40_000) { browser.authorizeUninstall(owner, plan, foreground) }
                    }.getOrNull()
                    issued = (response as? ApiResult.Success)?.value
                    if (response is ApiResult.Problem && response.status in 400..499) outcome = R.string.catalog_grant_failed
                }
                ensureActive()
                val result = issued ?: return@launch
                if (!foreground() || !browser.currentUninstall(owner, plan)) return@launch
                val expiry = Instant.parse(result.expiresAt)
                if (!expiry.isAfter(Instant.now())) return@launch
                grant = result
                while (foreground() && browser.currentUninstall(owner, plan)) {
                    val remaining = Duration.between(Instant.now(), expiry).toMillis()
                    if (remaining <= 0) break
                    delay(remaining.coerceAtMost(250))
                }
            } finally {
                grant = null
                withContext(NonCancellable) {
                    issued?.let { value ->
                        val response = runCatching { withTimeout(8_000) { browser.revokeUninstall(owner, value) } }.getOrNull()
                        if (response is ApiResult.Success) outcome = R.string.backup_uninstall_revoked
                    }
                    busy = false
                    message = outcome
                }
            }
        }
    }
}

@Composable
internal fun CatalogUninstallAction(editor: CatalogUninstall, enabled: Boolean) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val active by rememberUpdatedState(enabled)
    fun foreground() = active && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
    DisposableEffect(editor, lifecycle) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) editor.dismiss()
        }
        lifecycle.addObserver(observer)
        onDispose {
            lifecycle.removeObserver(observer)
            editor.dismiss()
        }
    }
    LaunchedEffect(enabled) { if (!enabled) editor.dismiss() }
    TextButton(onClick = { editor.start(::foreground) }, enabled = enabled && !editor.busy && editor.review == null) {
        Text(stringResource(R.string.catalog_grant))
    }
    if (editor.message != 0) Text(stringResource(editor.message))
    if (!foreground()) return
    val secure = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn)
    editor.review?.let { plan ->
        AlertDialog(
            properties = secure,
            onDismissRequest = editor::dismiss,
            title = { Text(stringResource(R.string.catalog_grant)) },
            text = { Text(stringResource(R.string.catalog_grant_confirm, plan.name, plan.applicationId,
                plan.revisionCount, plan.secretVersionCount, plan.preservedVolumeCount),
                Modifier.verticalScroll(rememberScrollState())) },
            confirmButton = { TextButton(onClick = { editor.issue(plan, ::foreground) }) {
                Text(stringResource(R.string.backup_uninstall_issue))
            } },
            dismissButton = { TextButton(onClick = editor::dismiss) { Text(stringResource(R.string.common_cancel)) } },
        )
    }
    editor.grant?.let { grant ->
        var reveal by remember(grant) { mutableStateOf(false) }
        AlertDialog(
            properties = secure,
            onDismissRequest = editor::dismiss,
            title = { Text(stringResource(R.string.catalog_grant)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(stringResource(R.string.catalog_grant_note, grant.applicationId, grant.planId, grant.expiresAt))
                    TextButton(onClick = { reveal = !reveal }) {
                        Text(stringResource(if (reveal) R.string.backup_uninstall_hide else R.string.backup_uninstall_show))
                    }
                    if (reveal) Text(grant.authorizationId, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = editor::dismiss) { Text(stringResource(R.string.common_close)) } },
        )
    }
}
