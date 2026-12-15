package app.relaxkonos.mobile.ui.files

import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.TextRange
import app.relaxkonos.mobile.ui.common.SearchMatchIndicator
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.ImeAction
import app.relaxkonos.mobile.core.foldSearchWidth
import app.relaxkonos.mobile.ui.common.searchTerms
import app.relaxkonos.mobile.ui.common.filterScrollKey
import app.relaxkonos.mobile.ui.common.searchShortcuts
import app.relaxkonos.mobile.ui.common.searchClearIcon
import app.relaxkonos.mobile.ui.common.IconBadge
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.WaitingBar
import app.relaxkonos.mobile.ui.common.formatSize
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import androidx.compose.ui.semantics.disabled
import androidx.compose.ui.semantics.semantics
import android.provider.OpenableColumns
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.AppContainer
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.*
import java.io.File

/** One dialog instance owns one connection. SAF results never use a subsequently selected account. */
@Composable
fun CloudBrowserDialog(container: AppContainer, connection: CloudConnection, onDismiss: () -> Unit) {
    val identity by container.session.state.collectAsState()
    key(identity, connection.id) { CloudBrowserContent(container, connection, identity, onDismiss) }
}

@Composable
private fun CloudBrowserContent(container: AppContainer, connection: CloudConnection, identity: Any, onDismiss: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val lifetime = remember { CloudAuthorizationLifetime(identity) }
    DisposableEffect(Unit) { onDispose { lifetime.close() } }
    var busy by remember { mutableStateOf(false) }
    var notice by remember { mutableStateOf<Int?>(null) }
    var pendingDownload by remember { mutableStateOf<CloudEntry?>(null) }
    var pendingUpload by remember { mutableStateOf<String?>(null) }
    suspend fun <T> request(call: suspend (String, String) -> ApiResult<T>): ApiResult<T> =
        container.session.authenticated { url, token ->
            if (lifetime.live(container.session.state.value)) call(url, token) else ApiResult.Transport(null)
        }
    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { uri ->
        val entry = pendingDownload
        pendingDownload = null
        if (uri == null) busy = false
        if (uri != null && entry != null && lifetime.live(container.session.state.value)) scope.launch {
            busy = true
            val result = request { u, t -> container.gateway.cloudDownload(u, t, connection.id, entry.reference) {
                check(lifetime.live(container.session.state.value))
                requireNotNull(context.contentResolver.openOutputStream(uri, "wt"))
            } }
            if (lifetime.live(container.session.state.value)) {
                notice = if (result is ApiResult.Success) R.string.cloud_download_done else R.string.cloud_files_failed
                busy = false
            }
        }
    }
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        val reference = pendingUpload
        pendingUpload = null
        if (uri == null) busy = false
        if (uri != null && reference != null && lifetime.live(container.session.state.value)) scope.launch {
            busy = true
            var staged: File? = null
            try {
                val name = withContext(Dispatchers.IO) {
                    context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
                        if (it.moveToFirst()) it.getString(0) else null
                    } ?: error("No document name")
                }
                val file = withContext(Dispatchers.IO) {
                    File.createTempFile("cloud-upload-", ".tmp", context.cacheDir).also { target ->
                        staged = target
                        requireNotNull(context.contentResolver.openInputStream(uri)).use { input -> target.outputStream().use { output ->
                            val buffer = ByteArray(64 * 1024)
                            var length = 0L
                            while (true) {
                                currentCoroutineContext().ensureActive()
                                val count = input.read(buffer)
                                if (count < 0) break
                                length += count
                                require(length <= 1024L * 1024 * 1024) // bound temporary storage to 1 GiB
                                output.write(buffer, 0, count)
                            }
                        } }
                    }
                }
                val result = request { u, t -> container.gateway.cloudUpload(u, t, connection.id, reference, name, file) }
                if (lifetime.live(container.session.state.value)) {
                    notice = if (result is ApiResult.Success) R.string.cloud_upload_queued else R.string.cloud_files_failed
                }
            } catch (error: CancellationException) { throw error
            } catch (error: Exception) { if (lifetime.live(container.session.state.value)) notice = R.string.cloud_files_failed
            } finally { staged?.delete(); busy = false }
        }
    }
    CloudDirectoryDialog(connection, busy, notice, onDismiss,
        fetch = { reference, cursor ->
            notice = null
            val result = request { u, t -> container.gateway.cloudEntries(u, t, connection.id, reference, cursor) }
            if (!lifetime.live(container.session.state.value)) throw CancellationException()
            (result as? ApiResult.Success)?.value
        },
        upload = { reference ->
            if (!busy) {
                busy = true
                pendingUpload = reference
                pick.launch(arrayOf("*/*"))
            }
        },
        download = { entry ->
            if (!busy) {
                busy = true
                pendingDownload = entry
                save.launch(entry.name)
            }
        })
}

// Refresh and retry can target the same location. Each read needs its own cancellation identity.
private class CloudRead(val target: CloudLocation)

// Keep navigation and filter state for earlier pages, never a second copy of their listings.
private class CloudLocation(
    val name: String,
    val reference: String = "",
    val parent: CloudLocation? = null,
    val cursor: String? = null,
    val previous: CloudLocation? = null,
) {
    val pageNumber: Int = (previous?.pageNumber ?: 0) + 1
    var filter by mutableStateOf<TextFieldValue?>(null)
        private set

    fun editFilter(value: TextFieldValue?) {
        fun key(input: TextFieldValue?) = searchTerms(input?.text.orEmpty().foldSearchWidth()).filterScrollKey()
        if (value?.text != filter?.text && key(value) != key(filter)) {
            filteredRow = 0
            filteredOffset = 0
        }
        filter = value
    }

    var filteredRow = 0
    var filteredOffset = 0
    var firstRow = 0
    var offset = 0
}

@Composable
private fun CloudParents(current: CloudLocation, enabled: Boolean, navigate: (CloudLocation) -> Unit) {
    var expanded by remember(current, enabled) { mutableStateOf(false) }
    Box {
        IconButton(enabled = enabled, onClick = { expanded = true }) {
            DesktopIcon(DesktopIcons.overflow, contentDescription = stringResource(R.string.files_parent_folders))
        }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            for (folder in generateSequence(current.parent) { it.parent }) {
                DropdownMenuItem(
                    text = { Text(folder.name, maxLines = 2, overflow = TextOverflow.Ellipsis) },
                    trailingIcon = if (folder.pageNumber > 1) {
                        { Text(stringResource(R.string.cloud_page_number, folder.pageNumber)) }
                    } else null,
                    onClick = {
                        expanded = false
                        if (enabled) navigate(folder)
                    },
                )
            }
        }
    }
}

@Composable
internal fun CloudDirectoryDialog(
    connection: CloudConnection,
    transferring: Boolean,
    notice: Int?,
    onDismiss: () -> Unit,
    fetch: suspend (String, String?) -> CloudDirectory?,
    upload: (String) -> Unit,
    download: (CloudEntry) -> Unit,
    modifier: Modifier = Modifier,
) {
    var location by remember { mutableStateOf(CloudLocation(connection.name)) }
    var request by remember { mutableStateOf<CloudRead?>(CloudRead(location)) }
    var retry by remember { mutableStateOf<CloudLocation?>(null) }
    var page by remember { mutableStateOf<CloudDirectory?>(null) }
    val current = location
    val input = current.filter
    val query = input?.text
    val terms = remember(query) { searchTerms(query.orEmpty().foldSearchWidth()) }
    val entries = page?.entries.orEmpty()
    val matches = remember(page, terms) {
        if (terms.isEmpty()) entries else entries.filter { entry ->
            val name = entry.name.foldSearchWidth()
            terms.all { name.contains(it, ignoreCase = true) }
        }
    }
    val unfiltered = remember(current) { LazyListState(current.firstRow, current.offset) }
    val scroll = if (terms.isEmpty()) unfiltered else remember(current, terms.filterScrollKey()) {
        LazyListState(current.filteredRow, current.filteredOffset)
    }
    val field = remember { FocusRequester() }
    var focusFilter by remember(current) { mutableStateOf(false) }
    var editing by remember(current) { mutableStateOf(false) }
    val editFilter = current::editFilter
    fun find() {
        if (page == null || transferring || request != null) return
        if (query == null) editFilter(TextFieldValue())
        focusFilter = true
    }
    val read = request
    val busy = transferring || read != null
    val canCancelRead = read != null && page != null && !transferring
    val closeButton = remember { FocusRequester() }
    var cancelFocused by remember(read) { mutableStateOf(false) }
    fun cancelRead() {
        if (!canCancelRead || request !== read) return
        if (cancelFocused) {
            if (query != null) focusFilter = true else closeButton.requestFocus()
        }
        request = null
    }
    fun navigate(target: CloudLocation) {
        if (transferring || request != null) return
        current.firstRow = unfiltered.firstVisibleItemIndex
        current.offset = unfiltered.firstVisibleItemScrollOffset
        if (terms.isNotEmpty()) {
            current.filteredRow = scroll.firstVisibleItemIndex
            current.filteredOffset = scroll.firstVisibleItemScrollOffset
        }
        request = CloudRead(target)
    }
    LaunchedEffect(read) {
        val pending = read?.target ?: return@LaunchedEffect
        retry = null
        val result = fetch(pending.reference, pending.cursor)
        ensureActive()
        if (request !== read) return@LaunchedEffect
        if (result != null) {
            // A retry keeps its cursor but uses the live query. A parent owns a separate filter.
            if (pending.previous === current || current.previous === pending) {
                pending.editFilter(current.filter)
            }
            page = result
            location = pending
        } else retry = pending
        request = null
    }
    AlertDialog(
        modifier = modifier.searchShortcuts(query.orEmpty(), ::find,
            clear = { if (canCancelRead) cancelRead() else editFilter(TextFieldValue()) },
            onEmptyEscape = when {
                canCancelRead -> ::cancelRead
                query != null -> ({ editFilter(null) })
                else -> null
            }),
        onDismissRequest = {
            val parent = current.parent
            if (canCancelRead) cancelRead()
            else if (query != null) editFilter(null)
            else if (parent == null) onDismiss() else navigate(parent)
        },
        title = {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                current.parent?.let { parent ->
                    IconButton(enabled = !busy, onClick = { navigate(parent) }) {
                        DesktopIcon(DesktopIcons.parentDirectory, contentDescription = stringResource(R.string.cloud_parent))
                    }
                }
                Text(current.name, Modifier.weight(1f), maxLines = 2, overflow = TextOverflow.Ellipsis)
                if (page != null) {
                    IconButton(enabled = !busy, onClick = { if (query == null) find() else editFilter(null) }) {
                        if (query == null) DesktopIcon(DesktopIcons.search, contentDescription = stringResource(R.string.cloud_filter_page))
                        else Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.cloud_end_filter))
                    }
                }
                if (current.parent?.parent != null) CloudParents(current, !busy, ::navigate)
            }
        },
        text = {
            BoxWithConstraints(Modifier.fillMaxWidth()) {
                // Keep controls in the first list item when fixed chrome would consume the file viewport.
                val minimumHeight = if (notice != null) 300.dp else 220.dp
                val short = maxHeight < minimumHeight * LocalDensity.current.fontScale.coerceAtLeast(1f)
                // Capture focus before the old field leaves the fixed header or scrollable row.
                val draft = remember(current, short) { input.takeIf { editing } }
                LaunchedEffect(current, short) {
                    if (draft != null && current.filter?.text == draft.text) {
                        // Losing focus collapses the outgoing field's selection.
                        editFilter(draft.copy(composition = null))
                        focusFilter = true
                    }
                }
                LaunchedEffect(focusFilter, short) {
                    if (short && focusFilter) scroll.requestScrollToItem(0)
                }
                val header: @Composable () -> Unit = {
                    if (query == null) {
                        val provider = cloudProviderLabel(connection.protocol)
                        Text(if (current.parent == null) provider else "${connection.name} · $provider",
                            style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    } else {
                        LaunchedEffect(focusFilter) {
                            if (focusFilter) field.requestFocus()
                            focusFilter = false
                        }
                        val keyboard = LocalSoftwareKeyboardController.current
                        val count = if (terms.isNotEmpty() && page != null)
                            stringResource(R.string.cloud_filter_count, matches.size, entries.size) else null
                        OutlinedTextField(
                            input, editFilter,
                            Modifier.fillMaxWidth().focusRequester(field).onFocusChanged { editing = it.isFocused }
                                .semantics { if (count != null) stateDescription = count },
                            leadingIcon = { SearchMatchIndicator(if (count == null) 0 else matches.size) },
                            label = { Text(stringResource(R.string.cloud_filter_page)) },
                            singleLine = true, readOnly = busy,
                            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                            keyboardActions = KeyboardActions(onSearch = {
                                keyboard?.hide()
                                if (!busy && terms.isNotEmpty()) {
                                    if (matches.isEmpty()) {
                                        editFilter(input.copy(selection = TextRange(0, query.length), composition = null))
                                    }
                                    scroll.requestScrollToItem(0)
                                }
                            }),
                            trailingIcon = searchClearIcon(query, enabled = !busy) { editFilter(TextFieldValue()) },
                        )
                    }
                    if (busy) WaitingBar(Modifier.fillMaxWidth())
                }
                val paging: @Composable () -> Unit = {
                    val next = page?.nextCursor
                    if (current.previous != null || next != null) {
                        Row(
                            Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            IconButton(enabled = !busy && current.previous != null,
                                onClick = { current.previous?.let(::navigate) }) {
                                DesktopIcon(DesktopIcons.back, contentDescription = stringResource(R.string.cloud_previous_page))
                            }
                            Text(stringResource(R.string.cloud_page_number, current.pageNumber),
                                style = MaterialTheme.typography.labelLarge)
                            IconButton(enabled = !busy && next != null, onClick = {
                                if (next != null) navigate(CloudLocation(current.name, current.reference, current.parent, next, current))
                            }) {
                                DesktopIcon(DesktopIcons.disclosure, contentDescription = stringResource(R.string.cloud_next_page))
                            }
                        }
                    }
                    retry?.let { target ->
                        TextButton(enabled = !busy, onClick = { navigate(target) }) {
                            Text(stringResource(R.string.cloud_read_retry))
                        }
                    }
                    notice?.let { Text(stringResource(it), style = MaterialTheme.typography.bodySmall) }
                }
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    if (!short) header()
                    LazyColumn(Modifier.weight(1f, fill = false).heightIn(max = 360.dp), state = scroll) {
                        item {
                            if (short) {
                                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    header()
                                    paging()
                                }
                            }
                            FlowRow {
                                TextButton(enabled = !busy, onClick = { navigate(current) }) { Text(stringResource(R.string.cloud_refresh)) }
                                if (connection.canWrite) {
                                    TextButton(enabled = !busy && page != null, onClick = { if (request == null) upload(current.reference) }) {
                                        Text(stringResource(R.string.cloud_upload))
                                    }
                                }
                            }
                        }
                        if (page != null && matches.isEmpty()) {
                            val emptyLabel = when {
                                entries.isNotEmpty() -> R.string.cloud_no_page_matches
                                page?.nextCursor != null || current.previous != null -> R.string.cloud_empty_page
                                else -> R.string.cloud_empty
                            }
                            item { Text(stringResource(emptyLabel)) }
                        }
                        items(matches) { entry ->
                            CloudEntryRow(entry, enabled = !busy) {
                                if (entry.isDirectory) navigate(CloudLocation(entry.name, entry.reference, current))
                                else if (request == null) download(entry)
                            }
                        }
                    }
                    if (!short) paging()
                }
            }
        },
        dismissButton = if (canCancelRead) {
            {
                TextButton(onClick = ::cancelRead, modifier = Modifier.onFocusChanged { cancelFocused = it.isFocused }) {
                    Text(stringResource(R.string.cloud_cancel_read))
                }
            }
        } else null,
        confirmButton = {
            TextButton(onClick = onDismiss, modifier = Modifier.focusRequester(closeButton)) {
                Text(stringResource(R.string.cloud_close))
            }
        },
    )
}

@Composable
internal fun CloudEntryRow(entry: CloudEntry, enabled: Boolean, onOpen: () -> Unit) {
    val details = if (entry.isDirectory) null else {
        val extension = entry.name.substringAfterLast('.', "")
            .takeIf { it.length in 1..12 && it.all(Char::isLetterOrDigit) && entry.name.lastIndexOf('.') > 0 }
            ?.uppercase()
        listOfNotNull(extension, formatSize(entry.size?.takeIf { it >= 0 }))
            .joinToString(" · ").ifEmpty { null }
    }
    ListRow(
        title = entry.name,
        subtitle = details,
        supporting = stringResource(if (entry.isDirectory) R.string.cloud_folder else R.string.cloud_download),
        leading = { IconBadge(DesktopIcons.fileFor(entry.name, entry.isDirectory)) },
        modifier = if (enabled) Modifier else Modifier.semantics(mergeDescendants = true) { disabled() },
        onClick = onOpen.takeIf { enabled },
    )
}
