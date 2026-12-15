package app.relaxkonos.mobile.ui.more

import androidx.compose.runtime.*
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.ConfirmDangerousDialog

/** Host fields are cleared on hide. Proxy drafts survive category changes until the workspace closes. */
internal class SettingsNavigationGuard {
    var host by mutableStateOf<HostSettingsEditor?>(null)
    var retainedProxy by mutableStateOf<OutboundProxyEditor?>(null)
    val hasDraft get() = host?.dirty == true || retainedProxy?.dirty == true
    val busy get() = host?.busy == true || retainedProxy?.busy == true
    var proxy: OutboundProxyEditor? = null

    fun changeCategory(destination: () -> Unit) {
        val editor = host
        if (editor == null) destination() else editor.leave(destination)
    }

    fun leaveWorkspace(destination: () -> Unit) {
        val editor = proxy
        if (editor != null && editor.dirty) editor.leave(destination) else changeCategory(destination)
    }
}

internal val LocalSettingsNavigationGuard = staticCompositionLocalOf<SettingsNavigationGuard?> { null }

internal enum class SessionExit { Switch, SignOut }
private class ExitRequest(val kind: SessionExit, val proceed: () -> Unit)

/** Review the session change once, before logout can dispose the settings workspace. */
@Composable
internal fun rememberSessionExit(sessionKey: Any?, active: Boolean = true): (SessionExit, () -> Unit) -> Unit {
    val guard = LocalSettingsNavigationGuard.current
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    var pending by remember(sessionKey, active, lifecycle, guard) { mutableStateOf<ExitRequest?>(null) }
    DisposableEffect(sessionKey, active, lifecycle, guard) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) pending = null
        }
        lifecycle.addObserver(observer)
        onDispose { pending = null; lifecycle.removeObserver(observer) }
    }
    fun ready() = active && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) && guard?.busy != true
    pending?.let { request ->
        val switching = request.kind == SessionExit.Switch
        val title = stringResource(if (switching) R.string.more_switch_login else R.string.more_sign_out)
        ConfirmDangerousDialog(
            title = title,
            message = stringResource(when {
                switching -> R.string.more_switch_discard
                guard?.hasDraft == true -> R.string.more_sign_out_discard
                else -> R.string.more_sign_out_message
            }),
            confirmLabel = title,
            confirmEnabled = ready(),
            onConfirm = {
                if (pending === request && ready()) {
                    pending = null
                    request.proceed()
                }
            },
            onDismiss = { if (pending === request) pending = null },
        )
    }
    return { kind, proceed ->
        if (pending == null && ready()) {
            if (kind == SessionExit.Switch && guard?.hasDraft != true) proceed()
            else pending = ExitRequest(kind, proceed)
        }
    }
}
