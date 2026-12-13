package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.OutlinedTextField
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.input.ImeAction

@Composable
internal fun rememberFileListState(path: String, query: String, hostId: String? = null) =
    key(hostId, path) {
        val directory = rememberLazyListState()
        if (query.isEmpty()) directory else key(query) { rememberLazyListState() }
    }

internal class FileSearchFocus {
    val field = FocusRequester()
    var draft by mutableStateOf(TextFieldValue())

    fun clear(refocus: Boolean = true, onQuery: (String) -> Unit) {
        draft = TextFieldValue()
        onQuery("")
        if (refocus) field.requestFocus()
    }

    fun shortcuts(modifier: Modifier, query: String, onQuery: (String) -> Unit) =
        modifier.searchShortcuts(query, focus = {
            field.requestFocus()
            draft = TextFieldValue(query, TextRange(0, query.length))
        }, clear = { clear(onQuery = onQuery) })
}

@Composable
internal fun NoFileMatches(onClear: (refocus: Boolean) -> Unit, modifier: Modifier = Modifier) {
    val input = LocalInputModeManager.current
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    EmptyState(stringResource(R.string.files_search_empty), modifier, action = {
        Button(onClick = {
            val refocus = input.inputMode == InputMode.Keyboard
            if (!refocus) {
                keyboard?.hide()
                focus.clearFocus()
            }
            onClear(refocus)
        }) { Text(stringResource(R.string.catalog_clear_search)) }
    })
}

@Composable
internal fun FileSearchField(
    query: String,
    onQuery: (String) -> Unit,
    label: String,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    focusOnOpen: Boolean = false,
    search: FileSearchFocus = remember { FileSearchFocus() },
) {
    val field = search.field
    val keyboard = LocalSoftwareKeyboardController.current
    if (focusOnOpen) LaunchedEffect(Unit) { field.requestFocus() }
    OutlinedTextField(
        value = if (search.draft.text == query) search.draft else TextFieldValue(query, TextRange(query.length)),
        onValueChange = {
            search.draft = it
            if (it.text != query) onQuery(it.text)
        },
        modifier = modifier.focusRequester(field),
        enabled = enabled, singleLine = true, label = { Text(label) },
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
        trailingIcon = searchClearIcon(query, enabled) { search.clear(onQuery = onQuery) },
    )
}
