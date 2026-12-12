package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import app.relaxkonos.mobile.R

@Composable
internal fun rememberFileListState(path: String, query: String, hostId: String? = null) =
    key(hostId, path) {
        val directory = rememberLazyListState()
        if (query.isEmpty()) directory else key(query) { rememberLazyListState() }
    }

@Composable
internal fun FileSearchField(
    query: String,
    onQuery: (String) -> Unit,
    label: String,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    focusOnOpen: Boolean = false,
) {
    val field = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    if (focusOnOpen) LaunchedEffect(Unit) { field.requestFocus() }
    OutlinedTextField(
        query, onQuery, modifier.focusRequester(field),
        enabled = enabled, singleLine = true, label = { Text(label) },
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
        trailingIcon = {
            if (query.isNotEmpty()) {
                TextButton(enabled = enabled, onClick = {
                    onQuery("")
                    field.requestFocus()
                }) { Text(stringResource(R.string.catalog_clear_search)) }
            }
        },
    )
}
