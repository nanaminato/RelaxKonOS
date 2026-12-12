package app.relaxkonos.mobile.ui.more

import androidx.compose.runtime.staticCompositionLocalOf

/** Host fields are cleared on hide. Proxy drafts survive category changes until the workspace closes. */
internal class SettingsNavigationGuard {
    var host: HostSettingsEditor? = null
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
