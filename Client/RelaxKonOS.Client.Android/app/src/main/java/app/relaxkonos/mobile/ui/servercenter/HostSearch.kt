package app.relaxkonos.mobile.ui.servercenter

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.servercenter.ServerHostTarget
import app.relaxkonos.mobile.ui.common.searchClearIcon
import app.relaxkonos.mobile.ui.common.searchShortcuts
import app.relaxkonos.mobile.ui.common.searchTerms

internal class HostSearch {
    private var query by mutableStateOf("")
    private val field = FocusRequester()

    private fun clear() {
        query = ""
        field.requestFocus()
    }

    fun shortcuts(enabled: Boolean) = if (enabled)
        Modifier.searchShortcuts(query, focus = { field.requestFocus() }, clear = ::clear)
    else Modifier

    @Composable
    fun results(hosts: List<ServerHostTarget>, enabled: Boolean): List<ServerHostTarget> {
        if (hosts.size < 5) return hosts
        OutlinedTextField(
            value = query, onValueChange = { query = it }, singleLine = true, enabled = enabled,
            modifier = Modifier.fillMaxWidth().focusRequester(field),
            label = { Text(stringResource(R.string.server_center_search_hosts)) },
            trailingIcon = searchClearIcon(query, enabled, ::clear),
        )
        val matches = remember(hosts, query) {
            val terms = searchTerms(query)
            hosts.filter { host ->
                val address = if (':' in host.sshHost) "[${host.sshHost}]" else host.sshHost
                val endpoint = "${host.sshUserName}@$address:${host.sshPort}"
                terms.all { host.displayName.contains(it, true) || endpoint.contains(it, true) }
            }
        }
        if (matches.isEmpty()) Text(stringResource(R.string.server_center_no_matching_hosts))
        return matches
    }
}
