package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.OutlinedTextField
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.foldSearchWidth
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
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.input.key.*
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.input.ImeAction

@Composable
internal fun rememberFileListState(path: String, query: String, hostId: String? = null) =
    key(hostId, path) {
        val directory = rememberLazyListState()
        // Name filters match every term, ignoring order, width and case. Preserve the
        // viewport through equivalent edits without rewriting the user's search draft.
        val terms = remember(query) {
            searchTerms(query.foldSearchWidth()).filterScrollKey()
        }
        if (terms.isEmpty()) directory else key(terms) { rememberLazyListState() }
    }

// Keep only the folder entered at each parent, scoped to this browser and session.
// Resolve against the fresh listing because backend ordering and membership may change.
@Composable
internal fun rememberFolderReturn(
    path: String,
    ready: Boolean,
    list: LazyListState,
    ownerId: String? = null,
    history: FolderReturnHistory = remember(ownerId) { FolderReturnHistory() },
    indexOfFolder: (String) -> Int,
): (String) -> Unit {
    LaunchedEffect(history, path, ready) {
        if (!ready) return@LaunchedEffect
        val child = history.take(path) ?: return@LaunchedEffect
        val index = indexOfFolder(child)
        if (index >= 0) list.scrollToItem(index)
    }
    return { child -> history.enter(path, child) }
}

internal class FolderReturnHistory {
    private val parents = linkedMapOf<String, String>()
    fun clear() = parents.clear()
    fun take(path: String) = parents.remove(path)
    fun enter(path: String, child: String) {
        parents.remove(path)
        parents[path] = child
        // Address-bar jumps can leave unvisited ancestors. Bound them like file navigation history.
        if (parents.size > 100) parents.remove(parents.keys.first())
    }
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
    EmptyState(stringResource(R.string.files_search_empty), modifier, action = {
        ClearSearchButton(onClear)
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
    noMatches: Boolean = false,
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
        keyboardActions = KeyboardActions(onSearch = {
            if (noMatches && query.isNotBlank() && search.draft.composition == null) {
                search.draft = TextFieldValue(query, TextRange(0, query.length))
            }
            keyboard?.hide()
        }),
        trailingIcon = searchClearIcon(query, enabled) { search.clear(onQuery = onQuery) },
    )
}

@Composable
internal fun Modifier.pickerResults(hasResults: Boolean): Modifier {
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    return this.onPreviewKeyEvent { event ->
        if (event.type != KeyEventType.KeyDown || event.key != Key.DirectionDown ||
            event.isAltPressed || event.isMetaPressed || event.isCtrlPressed || event.isShiftPressed
        ) return@onPreviewKeyEvent false
        keyboard?.hide()
        if (hasResults) focus.moveFocus(FocusDirection.Down)
        true
    }
}
