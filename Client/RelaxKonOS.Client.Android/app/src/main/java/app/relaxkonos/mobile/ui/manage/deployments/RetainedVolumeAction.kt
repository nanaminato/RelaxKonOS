package app.relaxkonos.mobile.ui.manage.deployments

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.SecureFlagPolicy
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.DeploymentBrowser
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.*

/** The last instance can be gone. List retired volumes independently of the detail pane. */
@Composable
internal fun RetainedVolumeAction(browser: DeploymentBrowser, owner: SessionState.Active, enabled: Boolean) {
    if (!owner.controller) return
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val scope = rememberCoroutineScope()
    val active by rememberUpdatedState(enabled)
    var open by remember(browser, owner) { mutableStateOf(false) }
    var job by remember(browser, owner) { mutableStateOf<Job?>(null) }
    var rows by remember(browser, owner) { mutableStateOf(emptyList<RetainedVolume>()) }
    var approval by remember(browser, owner) { mutableStateOf<VolumeReview?>(null) }
    var message by remember(browser, owner) { mutableIntStateOf(0) }
    fun current() = active && browser.canManageVolumes(owner) && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
    fun close() {
        open = false
        approval = null
        rows = emptyList()
        job?.cancel()
        job = null
        message = 0
    }
    DisposableEffect(browser, owner, lifecycle) {
        val observer = LifecycleEventObserver { _, event -> if (event == Lifecycle.Event.ON_PAUSE) close() }
        lifecycle.addObserver(observer)
        onDispose {
            lifecycle.removeObserver(observer)
            close()
        }
    }
    LaunchedEffect(enabled) { if (!enabled) close() }
    fun runAction(failure: Int = R.string.volume_refused, block: suspend CoroutineScope.() -> Unit) {
        if (job != null || !current()) return
        open = true
        message = 0
        val task = scope.launch(start = CoroutineStart.LAZY) {
            try { block() }
            catch (cancel: CancellationException) { throw cancel }
            catch (_: Exception) { if (current()) message = failure }
            finally { if (job === coroutineContext.job) job = null }
        }
        job = task
        task.start()
    }

    TextButton(enabled = enabled && !open, onClick = {
        runAction {
            val response = browser.retainedVolumes(owner)
            ensureActive()
            if (current()) {
                rows = (response as ApiResult.Success).value
                if (rows.isEmpty()) message = R.string.volume_empty
            }
        }
    }) { Text(stringResource(R.string.volume_title)) }
    if (!open || !enabled) return
    val review = approval
    AlertDialog(
        properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
        onDismissRequest = ::close,
        title = { Text(stringResource(R.string.volume_title)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                when {
                    job != null -> CircularProgressIndicator()
                    message != 0 -> Text(stringResource(message))
                    review != null -> Text(stringResource(R.string.volume_confirm, review.volume.name, review.volume.applicationId))
                    else -> rows.forEach { row ->
                        Column {
                            Text(row.name, style = MaterialTheme.typography.titleSmall)
                            Text(row.applicationId)
                            row.lastAttempt?.let {
                                Text(stringResource(when (it.outcome) {
                                    VolumeOutcome.Removed -> R.string.volume_done
                                    VolumeOutcome.Rejected -> R.string.volume_rejected
                                    VolumeOutcome.Unverified -> R.string.volume_unknown
                                }))
                                Text(it.plan)
                            }
                            if (row.eligible) TextButton(onClick = {
                                runAction {
                                    val response = browser.reviewVolume(owner, row)
                                    ensureActive()
                                    if (current()) approval = (response as ApiResult.Success).value.also {
                                        check(it.volume == row && it.valid())
                                    }
                                }
                            }) { Text(stringResource(R.string.volume_review)) }
                        }
                    }
                }
            }
        },
        confirmButton = {
            if (review != null && job == null) TextButton(onClick = {
                if (review === approval) runAction(R.string.volume_unknown) {
                    approval = null
                    rows = emptyList()
                    val response = browser.removeVolume(owner, review, ::current)
                    ensureActive()
                    if (current()) message = when {
                        response is ApiResult.Problem && response.status in setOf(400, 403, 409) -> R.string.volume_refused
                        response !is ApiResult.Success || response.value.plan != review.plan -> R.string.volume_unknown
                        response.value.outcome == VolumeOutcome.Removed -> R.string.volume_done
                        response.value.outcome == VolumeOutcome.Rejected -> R.string.volume_rejected
                        else -> R.string.volume_unknown
                    }
                }
            }) { Text(stringResource(R.string.volume_delete)) }
        },
        dismissButton = { TextButton(onClick = ::close) {
            Text(stringResource(if (review == null) R.string.common_close else R.string.common_cancel))
        } },
    )
}
