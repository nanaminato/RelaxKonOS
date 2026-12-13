package app.relaxkonos.mobile.ui.servercenter

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.input.ImeAction
import app.relaxkonos.mobile.ui.common.ClearSearchButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.servercenter.ServerHostTarget
import app.relaxkonos.mobile.ui.common.searchClearIcon
import app.relaxkonos.mobile.ui.common.searchShortcuts
import app.relaxkonos.mobile.ui.common.searchTerms

internal class HostSearch {
    private var query by mutableStateOf(TextFieldValue())
    private val field = FocusRequester()

    private fun clear() {
        query = TextFieldValue()
        field.requestFocus()
    }

    @Composable
    fun backAction(enabled: Boolean): (() -> Unit)? {
        if (!enabled || query.text.isEmpty()) return null
        val keyboard = LocalSoftwareKeyboardController.current
        val focus = LocalFocusManager.current
        return {
            keyboard?.hide()
            focus.clearFocus()
            query = TextFieldValue()
        }
    }

    private fun focusSearch() {
        if (field.requestFocus()) query = query.copy(selection = TextRange(0, query.text.length))
    }

    fun shortcuts(enabled: Boolean, allowClear: Boolean = true) = if (enabled)
        Modifier.searchShortcuts(if (allowClear) query.text else "", focus = ::focusSearch, clear = ::clear)
    else Modifier

    @Composable
    fun results(hosts: List<ServerHostTarget>, enabled: Boolean): List<ServerHostTarget> {
        if (hosts.size < 5) return hosts
        val keyboard = LocalSoftwareKeyboardController.current
        OutlinedTextField(
            value = query, onValueChange = { query = it }, singleLine = true, enabled = enabled,
            modifier = Modifier.fillMaxWidth().focusRequester(field),
            label = { Text(stringResource(R.string.server_center_search_hosts)) },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
            trailingIcon = searchClearIcon(query.text, enabled, ::clear),
        )
        val matches = remember(hosts, query.text) {
            val terms = searchTerms(query.text)
            hosts.filter { host ->
                val address = if (':' in host.sshHost) "[${host.sshHost}]" else host.sshHost
                val endpoint = "${host.sshUserName}@$address:${host.sshPort}"
                terms.all { host.displayName.contains(it, true) || endpoint.contains(it, true) }
            }
        }
        if (matches.isEmpty()) {
            Text(stringResource(R.string.server_center_no_matching_hosts))
            if (enabled) ClearSearchButton { refocus ->
                if (refocus) clear() else query = TextFieldValue()
            }
        }
        return matches
    }
}
