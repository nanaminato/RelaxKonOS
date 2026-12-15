package app.relaxkonos.mobile.ui.servercenter

import app.relaxkonos.mobile.ui.common.directoryShortcut
import app.relaxkonos.mobile.ui.common.directoryParents
import app.relaxkonos.mobile.ui.common.dismissDirectoryOnEscape
import app.relaxkonos.mobile.ui.common.WaitingBar
import app.relaxkonos.mobile.servercenter.SshFileTransferRules

import app.relaxkonos.mobile.ui.common.rememberUsageCreateDocument
import app.relaxkonos.mobile.ui.common.rememberUsageOpenDocumentTree
import app.relaxkonos.mobile.ui.common.rememberUsageOpenMultipleDocuments

import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.common.FileNameActionLabel
import app.relaxkonos.mobile.ui.common.FileNameField
import app.relaxkonos.mobile.ui.common.OperationMessageDialog
import android.app.Application
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.OpenableColumns
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.ImeAction
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import app.relaxkonos.mobile.ui.common.ActionFeedback
import app.relaxkonos.mobile.ui.common.StatusTone
import app.relaxkonos.mobile.ui.common.UiMessage
import androidx.compose.foundation.lazy.items
import app.relaxkonos.mobile.ui.common.rememberFileListState
import app.relaxkonos.mobile.ui.common.rememberFolderReturn
import app.relaxkonos.mobile.ui.common.FileSearchField
import app.relaxkonos.mobile.ui.common.FileSearchFocus
import app.relaxkonos.mobile.ui.common.NoFileMatches
import app.relaxkonos.mobile.ui.common.searchShortcuts
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.AlertDialogDefaults
import androidx.compose.ui.platform.LocalDensity
import app.relaxkonos.mobile.ui.common.FileBrowserLayout
import app.relaxkonos.mobile.ui.common.FileSortButton
import app.relaxkonos.mobile.ui.common.FileMenuToggle
import app.relaxkonos.mobile.data.FileSort
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Checkbox
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.ui.text.style.TextOverflow
import app.relaxkonos.mobile.ui.common.EmptyState
import app.relaxkonos.mobile.ui.common.TransferProgressContent
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.clickable
import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import app.relaxkonos.mobile.ui.common.DirectoryToolbar
import androidx.compose.ui.unit.dp
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.compose.ui.platform.LocalContext
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.servercenter.SshCredential
import app.relaxkonos.mobile.servercenter.SshCredentialKind
import app.relaxkonos.mobile.servercenter.SshFileEntry
import app.relaxkonos.mobile.ui.common.FileDeleteDialog
import app.relaxkonos.mobile.ui.common.IconBadge
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.KeyValueRow
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionCard
import app.relaxkonos.mobile.ui.common.formatSize
import app.relaxkonos.mobile.ui.common.formatTimestamp
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Spacing
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

data class SshFilesUiState(
    val cacheEnabled: Boolean = false,
    val showingCachedFiles: Boolean = false,
    val hostId: String = "",
    val path: String = "/",
    val entries: List<SshFileEntry> = emptyList(),
    val connected: Boolean = false,
    val busy: Boolean = false,
    val transfer: app.relaxkonos.mobile.ui.common.TransferProgress? = null,
    val uploading: Boolean = false,
    val problem: String? = null,
    val feedbackVersion: Long = 0,
    val nameResult: SshFileEntry? = null,
    val selected: SshFileEntry? = null,
    val detailEntry: SshFileEntry? = null,
    val preview: SshPreview = SshPreview.None,
    val newDirectory: String? = null,
    val nameIntent: SshNameIntent? = null,
    val pasteIntent: SshPasteIntent? = null,
    val adoptIntent: SshAdoptIntent? = null,
    val deleteTarget: SshFileEntry? = null,
    val deleteEntries: List<SshFileEntry> = emptyList(),
    val renameTarget: SshFileEntry? = null,
    val renameName: String = "",
    val uploadIntent: SshUploadIntent? = null,
    val downloadIntent: SshDownloadIntent? = null,
    val downloadLaunchPending: Boolean = false,
    val selecting: Boolean = false,
    val selectedPaths: Set<String> = emptySet(),
    val clipboard: SshClipboard? = null,
    val unknown: Boolean = false,
    val checked: List<SshFileCheck> = emptyList(),
    val detailIntent: SshDetailIntent? = null,
    val discardIntent: SshDiscardIntent? = null,
    val writesSettling: Boolean = false,
    // null closes the field. An empty string keeps it open for typing.
    val search: String? = null,
    val sort: FileSort = FileSort.Name,
    val descending: Boolean = false,
    val history: List<String> = listOf("/"),
    val historyIndex: Int = 0,
) {
    val visibleEntries: List<SshFileEntry> get() {
        val comparator: Comparator<SshFileEntry> = when (sort) {
            FileSort.Name -> Comparator { a, b -> FileBrowserPolicy.compareNames(a.name, b.name) }
            FileSort.Modified -> compareBy { it.modifiedAtEpochMillis ?: Long.MIN_VALUE }
            FileSort.Type -> compareBy { if (it.isSymbolicLink) "link" else it.name.substringAfterLast('.', "").lowercase(java.util.Locale.ROOT) }
            FileSort.Size -> compareBy { it.size ?: -1 }
        }
        val matches = FileBrowserPolicy.nameFilter(search.orEmpty())
        return entries.filter { matches(it.name) }
            .sortedWith(compareByDescending<SshFileEntry> { it.isDirectory && !it.isSymbolicLink }.then(if (descending) comparator.reversed() else comparator))
    }
}
private data class SshUploadSelection(val intent: SshUploadIntent, val uris: List<Uri> = emptyList(), val tree: Uri? = null)


sealed interface SshPreview {
    data object None : SshPreview
    data class Text(val entry: SshFileEntry, val content: String, val changed: Boolean = false) : SshPreview
    data class Image(val entry: SshFileEntry, val bitmap: Bitmap) : SshPreview
}

internal val SshFileEntry.isText: Boolean get() = name.substringAfterLast('.', "").lowercase() in
    setOf("txt", "md", "json", "xml", "yaml", "yml", "toml", "ini", "conf", "log", "sh", "kt", "java", "cs", "js", "ts", "py", "html", "css")
internal val SshFileEntry.isImage: Boolean get() = name.substringAfterLast('.', "").lowercase() in
    setOf("png", "jpg", "jpeg", "webp", "gif", "bmp")

internal fun Modifier.sshFileSearchShortcuts(
    state: SshFilesUiState,
    editingAddress: Boolean,
    search: FileSearchFocus,
    model: SshFilesController,
    openAddress: () -> Unit,
): Modifier {
    if (!state.connected || state.busy || state.detailEntry != null || editingAddress) return this
    val query = state.search
    val keys = directoryShortcut(
        enabled = true,
        up = if (state.path != "/") model::up else null,
        back = if (state.historyIndex > 0) model::backDirectory else null,
        forward = if (state.historyIndex < state.history.lastIndex) model::forwardDirectory else null,
        open = openAddress,
    ).let { keys ->
        if (state.selecting || query == "") keys.dismissDirectoryOnEscape(model::backFromFiles) else keys
    }
    return if (query == null) keys.searchShortcuts("", focus = { model.search("") }, clear = {})
    else search.shortcuts(keys, query, model::search)
}

@Composable
internal fun SshFilesBackHandler(state: SshFilesUiState, model: SshFilesController) {
    BackHandler(enabled = state.detailEntry != null || !state.busy && (state.selecting || state.search != null || state.path != "/")) {
        model.backFromFiles()
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SshFilesScreen(hostId: String, modifier: Modifier = Modifier) {
    val container = (LocalContext.current.applicationContext as RelaxKonApplication).container
    key(hostId, container.serverCenter.workspaceRevision) { SshFilesContent(hostId, modifier) }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun SshFilesContent(hostId: String, modifier: Modifier) {
    val container = (LocalContext.current.applicationContext as RelaxKonApplication).container
    val model = container.sshFiles
    val workspaceRevision = container.serverCenter.workspaceRevision
    val resumed = rememberSshFilesResumed(model, hostId, workspaceRevision) { true }
    val state by model.state.collectAsStateWithLifecycle()
    val detailIntent = state.detailIntent
    SshFilesBackHandler(state, model)
    var pendingUpload by remember(hostId, workspaceRevision) { mutableStateOf<SshUploadSelection?>(null) }
    var launchedUpload by remember(hostId, workspaceRevision) { mutableStateOf<SshUploadIntent?>(null) }
    var pendingDownload by remember(hostId, workspaceRevision) { mutableStateOf<Pair<SshDownloadIntent, Uri?>?>(null) }
    var launchedDownload by remember(hostId, workspaceRevision) { mutableStateOf<SshDownloadIntent?>(null) }
    var showTransferHelp by remember(hostId) { mutableStateOf(false) }
    val directoryButton = remember { FocusRequester() }
    var editAddress by remember(hostId, state.path) { mutableStateOf(false) }
    val fileListState = rememberFileListState(state.path, state.search.orEmpty(), hostId)
    var fileActions by remember(hostId) { mutableStateOf(false) }
    val pickUpload = rememberLauncherForActivityResult(rememberUsageOpenMultipleDocuments("SshFilesScreen.upload-files.$hostId")) { uris ->
        launchedUpload?.takeUnless { it.folder }?.let { pendingUpload = SshUploadSelection(it, uris); launchedUpload = null }
    }
    val pickTree = rememberLauncherForActivityResult(rememberUsageOpenDocumentTree("SshFilesScreen.upload-folder.$hostId")) { uri ->
        launchedUpload?.takeIf { it.folder }?.let { pendingUpload = SshUploadSelection(it, tree = uri); launchedUpload = null }
    }
    val saveDownload = rememberLauncherForActivityResult(rememberUsageCreateDocument("application/octet-stream", "SshFilesScreen.download.$hostId")) { uri -> launchedDownload?.let { pendingDownload = it to uri }; launchedDownload = null }
    LaunchedEffect(resumed, pendingUpload, pendingDownload, state.busy, state.hostId) {
        if (resumed && !model.state.value.busy && state.hostId == hostId && container.serverCenter.sshFilesHostId == hostId) {
            pendingUpload?.let { model.upload(it.intent, it.uris, it.tree); pendingUpload = null }
            pendingDownload?.let { model.downloadTo(it.second, it.first); pendingDownload = null }
        }
    }
    LaunchedEffect(resumed, state.downloadLaunchPending, state.downloadIntent, launchedDownload, pendingDownload) {
        val expected = state.downloadIntent
        if (resumed && state.downloadLaunchPending && expected != null && launchedDownload == null && pendingDownload == null) {
            launchedDownload = expected
            model.downloadLaunchHandled(expected)
            val target = expected.entries.first()
            saveDownload.launch(if (expected.zip) target.name + ".zip" else target.name)
        }
    }
    val visibleEntries = remember(state.entries, state.search, state.sort, state.descending) { state.visibleEntries }
    val rememberFolder = rememberFolderReturn(
        state.path, state.connected && !state.busy && state.problem == null && state.search.isNullOrBlank(),
        fileListState, hostId,
    ) { child -> visibleEntries.indexOfFirst { it.isDirectory && !it.isSymbolicLink && it.path == child } }
    val search = remember(state.path, state.search != null) { FileSearchFocus() }
    FileBrowserLayout(state.path, state.connected && state.detailEntry == null, state.busy,
        modifier.sshFileSearchShortcuts(state, editAddress, search, model) { editAddress = true }, controls = { inlineHistory ->
        SshFileActivity(state, model::cancelTransfer)
        if (state.unknown) {
            Text(stringResource(R.string.ssh_files_unknown), color = MaterialTheme.colorScheme.error)
            TextButton(model::checkUnknown, enabled = !state.busy) { Text(stringResource(R.string.ssh_files_check_unknown)) }
            Column(Modifier.heightIn(max = 160.dp).verticalScroll(rememberScrollState())) {
            state.checked.forEach { check -> Text(stringResource(R.string.ssh_files_check_result, check.path, stringResource(when (check.exists) {
                true -> R.string.ssh_files_exists; false -> R.string.ssh_files_missing; null -> R.string.ssh_files_check_failed
            })), style = MaterialTheme.typography.bodySmall) }
            }
            TextButton(onClick = model::requestAdopt, enabled = !state.busy && !state.writesSettling && state.checked.isNotEmpty() && state.checked.all { it.exists != null }) { Text(stringResource(R.string.ssh_files_adopt_facts)) }
        }
        SshFilesFeedback(state)
        if (state.connected && !state.busy && !state.unknown && state.problem == null && state.detailEntry == null)
            SshNameFeedback(state.nameResult, visibleEntries, fileListState, model::consumeNameResult)
        if (!state.connected) {
            if (!state.busy) OutlinedButton(model::reload, modifier = Modifier.fillMaxWidth()) { ActionLabel(R.string.common_retry) }
        } else {
            val detail = state.detailEntry
            if (detail != null) {
                SshFileDetailPane(state, model)
            } else {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text(stringResource(R.string.ssh_files_title), modifier = Modifier.weight(1f), style = MaterialTheme.typography.headlineSmall)
                    TextButton(onClick = { showTransferHelp = true }) { Text(stringResource(R.string.ssh_files_transfer_help)) }
                }
                DirectoryToolbar(
                    path = state.path,
                    inlineHistory = inlineHistory,
                    enabled = !state.busy,
                    onAddress = { editAddress = !editAddress },
                    onUp = if (state.path != "/") model::up else null,
                    onAncestor = { model.navigate(it) },
                    onRefresh = { model.reload() },
                    onBack = if (state.historyIndex > 0) model::backDirectory else null,
                    onForward = if (state.historyIndex < state.history.lastIndex) model::forwardDirectory else null,
                    compactBack = true,
                    addressModifier = Modifier.focusRequester(directoryButton),
                )
                if (editAddress) {
                    SshDirectoryEditor(
                        path = state.path,
                        busy = state.busy,
                        canForward = state.historyIndex < state.history.lastIndex,
                        onNavigate = { model.navigate(it, fromAddress = true) },
                        onForward = if (inlineHistory) null else model::forwardDirectory,
                        onDismiss = {
                            model.cancelAddressRead()
                            editAddress = false
                            if (!state.busy) directoryButton.requestFocus()
                        },
                    )
                }
                state.search?.let { query ->
                    FileSearchField(query, model::search, stringResource(R.string.ssh_files_search),
                        Modifier.fillMaxWidth(), enabled = !state.busy, focusOnOpen = true, search = search,
                        noMatches = state.hasConfirmedFilterMiss(visibleEntries))
                }
                Row(modifier = Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    val searching = state.search != null
                    TextButton(onClick = { model.search(if (searching) null else "") }, enabled = !state.busy) {
                        Text(stringResource(if (searching) R.string.common_close else R.string.files_search))
                    }
                    Spacer(Modifier.weight(1f))
                    FileSortButton(state.sort, state.descending, enabled = !state.busy, onSort = model::sort)
                    androidx.compose.foundation.layout.Box {
                        TextButton(onClick = { fileActions = true }, enabled = !state.busy) { Text(stringResource(R.string.files_actions)) }
                        DropdownMenu(expanded = fileActions, onDismissRequest = { fileActions = false }) {
                            DropdownMenuItem(text = { Text(stringResource(R.string.ssh_files_upload)) }, enabled = !state.unknown && launchedUpload == null && pendingUpload == null,
                                onClick = {
                                    fileActions = false
                                    if (launchedUpload == null && pendingUpload == null) model.requestUpload(folder = false)?.let {
                                        launchedUpload = it; pickUpload.launch(arrayOf("*/*"))
                                    }
                                })
                            FileMenuToggle(stringResource(R.string.files_cache_enabled), state.cacheEnabled) {
                                model.toggleFileListCache()
                                fileActions = false
                            }
                            if (!state.selecting) DropdownMenuItem(text = { Text(stringResource(R.string.files_select)) },
                                onClick = { fileActions = false; model.selectMode() })
                            if (!inlineHistory) {
                                DropdownMenuItem(text = { Text(stringResource(R.string.ssh_files_forward)) }, enabled = state.historyIndex < state.history.lastIndex,
                                    onClick = { fileActions = false; model.forwardDirectory() })
                            }
                            DropdownMenuItem(text = { Text(stringResource(R.string.ssh_files_new_folder)) }, enabled = !state.unknown,
                                onClick = { fileActions = false; model.beginCreateDirectory() })
                            DropdownMenuItem(text = { Text(stringResource(R.string.ssh_files_upload_folder)) }, enabled = !state.unknown && launchedUpload == null && pendingUpload == null,
                                onClick = {
                                    fileActions = false
                                    if (launchedUpload == null && pendingUpload == null) model.requestUpload(folder = true)?.let {
                                        launchedUpload = it; pickTree.launch(null)
                                    }
                                })
                        }
                    }
                }
                SshSelectionActions(state, model, visibleEntries)
                SshClipboardActions(state, model)
                if (state.showingCachedFiles) Text(stringResource(R.string.files_cache_refreshing))
            }
        }
    }) { listModifier ->
        LazyColumn(listModifier, state = fileListState, verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
            if (visibleEntries.isEmpty()) item { SshEmptyFileList(state, visibleEntries) { search.clear(it, model::search) } }
            items(visibleEntries, key = { it.path }) { entry ->
                SshFileRow(
                    entry, state.selecting, entry.path in state.selectedPaths, state.selected?.path == entry.path,
                    state.busy, onOpen = {
                        if (entry.isDirectory && !entry.isSymbolicLink && !state.selecting && !state.busy)
                            rememberFolder(entry.path)
                        model.open(entry)
                    },
                ) {
                    SshEntryMenu(entry, model::beginRename, { model.askDelete(it) }, { model.requestDownload(it) },
                        { model.clipboard(it, false) }, { model.clipboard(it, true) }, state.busy, state.unknown)
                }
            }
            state.selected?.takeIf { !it.isDirectory }?.let { selected ->
                item(key = "selected-preview") {
                    SectionCard(title = selected.name, subtitle = formatSize(selected.size), leading = DesktopIcons.fileFor(selected.name, false)) {
                        FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                            OutlinedButton({ model.requestDownload(selected) }, enabled = !state.busy) { Text(stringResource(R.string.ssh_files_download)) }
                            TextButton({ model.beginRename(selected) }, enabled = !state.busy) { Text(stringResource(R.string.ssh_files_rename)) }
                            TextButton({ model.askDelete(selected) }, enabled = !state.busy) { Text(stringResource(R.string.ssh_files_delete)) }
                        }
                        key(detailIntent) { Preview(state.preview, { value -> detailIntent?.let { model.updateText(value, it) } },
                            { detailIntent?.let(model::saveText) }, state.busy || state.unknown || detailIntent == null || state.discardIntent != null) }
                    }
                }
            }
        }
    }
    if (showTransferHelp) AlertDialog(onDismissRequest = { showTransferHelp = false },
        title = { Text(stringResource(R.string.ssh_files_transfer_help)) },
        text = { Text(stringResource(R.string.ssh_files_transfer_note)) },
        confirmButton = { TextButton(onClick = { showTransferHelp = false }) { Text(stringResource(R.string.common_close)) } })
    SshFileDiscardConfirmation(state, model)
    SshFileApprovals(state, model)
    SshFileNameEditor(state, model)
    if (state.deleteEntries.isNotEmpty()) SshFileDeleteConfirmation(state.deleteEntries, state.busy, model::delete, model::dismissDelete)
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SshSelectionActions(state: SshFilesUiState, model: SshFilesController, visible: List<SshFileEntry>) {
    val count = state.selectedPaths.size
    if (!state.selecting && count == 0) {
        if (!state.search.isNullOrEmpty()) {
            Text(stringResource(R.string.ssh_files_shown, visible.size, state.entries.size),
                style = MaterialTheme.typography.bodySmall)
        }
        return
    }
    val summary = if (state.search.isNullOrEmpty()) stringResource(R.string.ssh_files_selected, count)
        else stringResource(R.string.ssh_files_counts, visible.size, state.entries.size, count)
    Text(summary, Modifier.semantics { liveRegion = LiveRegionMode.Polite }, style = MaterialTheme.typography.bodySmall)
    val hasLink = state.entries.any { it.isSymbolicLink && it.path in state.selectedPaths }
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        if (state.selecting) {
            TextButton(model::selectMode, enabled = !state.busy) { Text(stringResource(R.string.files_selection_done)) }
            val clear = visible.isNotEmpty() && visible.all { it.path in state.selectedPaths }
            TextButton(if (clear) model::clearChecks else model::selectAllVisible, enabled = !state.busy && visible.isNotEmpty()) {
                Text(stringResource(if (clear) R.string.files_clear_checks else R.string.ssh_files_select_all))
            }
        }
        if (state.selectedPaths.isNotEmpty()) {
            TextButton({ model.clipboard(cut = false) }, enabled = !state.busy && !state.unknown && !hasLink) { Text(stringResource(R.string.ssh_files_copy)) }
            TextButton({ model.clipboard(cut = true) }, enabled = !state.busy && !state.unknown && !hasLink) { Text(stringResource(R.string.ssh_files_cut)) }
            TextButton({ model.askDelete() }, enabled = !state.busy && !state.unknown) { Text(stringResource(R.string.ssh_files_delete)) }
            TextButton({ model.requestDownload() }, enabled = !state.busy && !hasLink) { Text(stringResource(R.string.ssh_files_download)) }
        }
    }
    if (hasLink) Text(stringResource(R.string.ssh_files_symlink_transfer), style = MaterialTheme.typography.bodySmall)
}

@Composable
internal fun SshFileRow(
    entry: SshFileEntry,
    selecting: Boolean,
    checked: Boolean,
    showingDetails: Boolean,
    busy: Boolean,
    onOpen: () -> Unit,
    menu: @Composable () -> Unit,
) {
    val selected = if (selecting) checked else showingDetails
    ListRow(
        title = entry.name,
        titleMaxLines = if (selected) Int.MAX_VALUE else 2,
        subtitle = if (entry.isDirectory) stringResource(R.string.ssh_files_folder) else formatSize(entry.size),
        supporting = formatTimestamp(entry.modifiedAtEpochMillis),
        leading = {
            if (selecting) Checkbox(checked = checked, onCheckedChange = null, enabled = !busy)
            else IconBadge(DesktopIcons.fileFor(entry.name, entry.isDirectory))
        },
        trailing = if (selecting) null else menu,
        onClick = if (selecting && busy) null else onOpen,
        selected = selected,
        checkable = selecting,
    )
}

@Composable
private fun SshEntryMenu(
    entry: SshFileEntry,
    onRename: (SshFileEntry) -> Unit,
    onDelete: (SshFileEntry) -> Unit,
    onDownload: (SshFileEntry) -> Unit,
    onCopy: (SshFileEntry) -> Unit,
    onCut: (SshFileEntry) -> Unit,
    busy: Boolean,
    unknown: Boolean,
) {
    var expanded by remember { mutableStateOf(false) }
    IconButton(onClick = { expanded = true }, enabled = !busy) {
        DesktopIcon(DesktopIcons.overflow, contentDescription = stringResource(R.string.ssh_files_actions))
    }
    DropdownMenu(expanded, { expanded = false }) {
        if (!entry.isSymbolicLink) DropdownMenuItem({ Text(stringResource(R.string.ssh_files_download)) }, { onDownload(entry); expanded = false })
        if (!entry.isSymbolicLink) DropdownMenuItem({ Text(stringResource(R.string.ssh_files_copy)) }, { onCopy(entry); expanded = false }, enabled = !unknown)
        if (!entry.isSymbolicLink) DropdownMenuItem({ Text(stringResource(R.string.ssh_files_cut)) }, { onCut(entry); expanded = false }, enabled = !unknown)
        DropdownMenuItem({ Text(stringResource(R.string.ssh_files_rename)) }, { onRename(entry); expanded = false }, enabled = !unknown)
        DropdownMenuItem({ Text(stringResource(R.string.ssh_files_delete)) }, { onDelete(entry); expanded = false }, enabled = !unknown)
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun SshFileDetail(
    entry: SshFileEntry,
    preview: SshPreview,
    busy: Boolean,
    unknown: Boolean,
    onBack: () -> Unit,
    onDownload: () -> Unit,
    onRename: () -> Unit,
    onDelete: () -> Unit,
    onTextChanged: (String) -> Unit,
    onSaveText: () -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.md), modifier = Modifier.fillMaxWidth()) {
        ScreenHeader(
            title = entry.name,
            subtitle = entry.path,
            onBack = onBack,
            backAlignment = Alignment.Top,
        )
        SectionCard(title = stringResource(R.string.ssh_files_properties), leading = DesktopIcons.fileFor(entry.name, false)) {
            KeyValueRow(stringResource(R.string.ssh_files_property_type), if (entry.isSymbolicLink) stringResource(R.string.ssh_files_link) else stringResource(R.string.ssh_files_file))
            KeyValueRow(stringResource(R.string.ssh_files_property_size), formatSize(entry.size).orEmpty())
            KeyValueRow(stringResource(R.string.ssh_files_property_modified), formatTimestamp(entry.modifiedAtEpochMillis).orEmpty())
        }
        SectionCard(title = stringResource(R.string.ssh_files_actions)) {
            FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                OutlinedButton(onDownload, enabled = !busy) { Text(stringResource(R.string.ssh_files_download)) }
                TextButton(onRename, enabled = !busy && !unknown && (preview as? SshPreview.Text)?.changed != true) { Text(stringResource(R.string.ssh_files_rename)) }
                TextButton(onDelete, enabled = !busy && !unknown && (preview as? SshPreview.Text)?.changed != true) { Text(stringResource(R.string.ssh_files_delete)) }
            }
        }
        SectionCard(title = stringResource(R.string.ssh_files_preview)) {
            Preview(preview, onTextChanged, onSaveText, busy || unknown)
        }
    }
}

@Composable private fun Preview(preview: SshPreview, onChange: (String) -> Unit, onSave: () -> Unit, busy: Boolean) = when (preview) {
    SshPreview.None -> Unit
    is SshPreview.Image -> Image(preview.bitmap.asImageBitmap(), preview.entry.name, Modifier.fillMaxWidth())
    is SshPreview.Text -> Column(verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        OutlinedTextField(preview.content, onChange, Modifier.fillMaxWidth(), label = { Text(preview.entry.name) }, minLines = 8, maxLines = 20, enabled = !busy)
        Button(onSave, enabled = preview.changed && !busy) { Text(stringResource(R.string.ssh_files_save)) }
    }
}

@Composable
internal fun SshFileNameEditor(state: SshFilesUiState, model: SshFilesController) {
    val nameIntent = state.nameIntent
    key(nameIntent) {
        state.newDirectory?.let { value -> NameDialog(stringResource(R.string.ssh_files_new_folder), value,
            { text -> nameIntent?.let { model.setNewDirectory(text, it) } },
            { nameIntent?.let(model::createDirectory) }, { nameIntent?.let(model::cancelCreateDirectory) },
            state.busy, state.unknown, state.problem, active = nameIntent != null) }
        state.renameTarget?.let { entry -> NameDialog(stringResource(R.string.ssh_files_rename), state.renameName,
            { text -> nameIntent?.let { model.setRename(text, it) } },
            { nameIntent?.let(model::rename) }, { nameIntent?.let(model::cancelRename) },
            state.busy, state.unknown, state.problem, entry, active = nameIntent != null) }
    }
}

@Composable
internal fun NameDialog(title: String, value: String, onValue: (String) -> Unit, onConfirm: () -> Unit, onDismiss: () -> Unit,
    busy: Boolean, unknown: Boolean, problem: String?, target: SshFileEntry? = null, active: Boolean = true) {
    val effectiveName = value.trim()
    val valid = SshFileTransferRules.safeName(effectiveName)
    val changed = value != target?.name && effectiveName != target?.name
    val editable = active && !busy && !unknown
    val allowed = editable && valid && changed
    fun submit() { if (allowed) onConfirm() }
    AlertDialog(
        modifier = Modifier.imePadding(),
        onDismissRequest = { if (active && !busy) onDismiss() },
        title = { Text(title) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                problem?.let { Text(sshFileProblemText(it), color = MaterialTheme.colorScheme.error) }
                if (unknown) Text(stringResource(R.string.ssh_files_unknown), color = MaterialTheme.colorScheme.error)
                FileNameField(value, onValue, target?.name.orEmpty(), target?.isDirectory == false, editable,
                    R.string.ssh_files_invalid_name.takeUnless { valid }, ::submit)
                if (valid && changed && effectiveName != value) {
                    Text(stringResource(R.string.ssh_files_effective_name, effectiveName),
                        style = MaterialTheme.typography.bodySmall)
                }
            }
        },
        confirmButton = {
            Button(onClick = ::submit, enabled = allowed) {
                FileNameActionLabel(active && busy && !unknown, target?.let { R.string.ssh_files_rename })
            }
        },
        dismissButton = { TextButton(onDismiss, enabled = active && !busy) { Text(stringResource(R.string.common_cancel)) } },
    )
}

@Composable
internal fun SshFileActivity(state: SshFilesUiState, onCancel: () -> Unit) {
    if (!state.busy) return
    val transfer = state.transfer
    var expanded by remember(transfer?.fileName) { mutableStateOf(false) }
    var clipped by remember(transfer?.fileName) { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth(), verticalAlignment = if (expanded) Alignment.Top else Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        if (transfer == null) {
            WaitingBar(Modifier.weight(1f))
        } else {
            val toggle = if (expanded || clipped) Modifier.clickable(
                onClickLabel = stringResource(if (expanded) R.string.common_collapse else R.string.common_expand),
            ) { expanded = !expanded } else Modifier
            Text(transfer.fileName.ifBlank { stringResource(R.string.ssh_files_transfer_running) },
                Modifier.weight(1f).then(toggle), maxLines = if (expanded) Int.MAX_VALUE else 2,
                overflow = TextOverflow.Ellipsis,
                onTextLayout = { if (!expanded) clipped = it.hasVisualOverflow })
        }
        TextButton(onClick = onCancel) { Text(stringResource(R.string.common_cancel)) }
    }
    if (transfer != null) TransferProgressContent(transfer)
}

private val SshFilesUiState.hasConfirmedListing: Boolean
    get() = connected && !busy && !showingCachedFiles && problem == null && !unknown

internal fun SshFilesUiState.hasConfirmedFilterMiss(visible: List<SshFileEntry>): Boolean =
    visible.isEmpty() && hasConfirmedListing && entries.isNotEmpty() && !search.isNullOrBlank()

@Composable
internal fun SshEmptyFileList(state: SshFilesUiState, visible: List<SshFileEntry>, onClear: (Boolean) -> Unit) {
    if (state.hasConfirmedFilterMiss(visible)) NoFileMatches(onClear)
    else if (state.hasConfirmedListing && state.entries.isEmpty()) EmptyState(stringResource(R.string.files_empty))
}

@Composable
internal fun SshNameFeedback(
    result: SshFileEntry?,
    visible: List<SshFileEntry>,
    list: LazyListState,
    consume: (SshFileEntry) -> Unit,
) {
    if (result == null) return
    val index = visible.indexOf(result)
    if (index < 0) {
        ActionFeedback(
            message = UiMessage(R.string.files_result_hidden, listOf(result.name), tone = StatusTone.Success),
            onRetry = null,
            onDismiss = { consume(result) },
        )
    } else {
        LaunchedEffect(result, list, index) {
            list.scrollToItem(index)
            consume(result)
        }
    }
}

@Composable
internal fun SshFilesFeedback(state: SshFilesUiState) {
    OperationMessageDialog(state.problem?.takeUnless {
        state.busy || state.newDirectory != null || state.renameTarget != null
    }?.let { sshFileProblemText(it) }, eventKey = state.feedbackVersion)
}

@Composable internal fun sshFileProblemText(problem: String): String = stringResource(when (problem) {
    "text-unreadable" -> R.string.ssh_files_text_unreadable
    "cleanup-failed" -> R.string.ssh_files_cleanup_failed
    "text-too-large" -> R.string.ssh_files_text_too_large
    "image-unreadable" -> R.string.ssh_files_image_unreadable
    "invalid-path" -> R.string.ssh_files_invalid_path
    "invalid-name" -> R.string.ssh_files_invalid_name
    "transfer-limit" -> R.string.ssh_files_transfer_limit
    "source-changed" -> R.string.ssh_files_source_changed
    "symlink-transfer" -> R.string.ssh_files_symlink_transfer
    "same-path" -> R.string.ssh_files_paste_same_path
    "paste-self" -> R.string.ssh_files_paste_self
    "destination-exists" -> R.string.ssh_files_destination_exists
    else -> R.string.ssh_files_connection_failed
})

private class SshDeleteConfirmationIdentity(private val entries: List<SshFileEntry>) {
    override fun equals(other: Any?) = other is SshDeleteConfirmationIdentity && other.entries === entries
    override fun hashCode() = System.identityHashCode(entries)
}

@Composable
internal fun SshFileDeleteConfirmation(entries: List<SshFileEntry>, busy: Boolean,
    onDelete: (List<SshFileEntry>) -> Unit, onDismiss: (List<SshFileEntry>) -> Unit) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    key(SshDeleteConfirmationIdentity(entries)) {
        val single = entries.singleOrNull()
        val title = when {
            single == null -> stringResource(R.string.ssh_files_delete_selection, entries.size)
            single.isSymbolicLink -> stringResource(R.string.ssh_files_delete_link)
            single.isDirectory -> stringResource(R.string.ssh_files_delete_folder)
            else -> stringResource(R.string.ssh_files_delete_file)
        }
        val message = buildList {
            if (entries.any { it.isDirectory && !it.isSymbolicLink }) add(stringResource(R.string.ssh_files_delete_contents))
            if (entries.any { it.isSymbolicLink }) add(stringResource(R.string.ssh_files_delete_link_note))
            add(stringResource(if (single == null) R.string.ssh_files_delete_many_note else R.string.ssh_files_delete_note))
        }.joinToString(" ")
        FileDeleteDialog(
            title = title,
            warning = message,
            entries = entries,
            path = { it.path },
            onConfirm = { if (lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) onDelete(entries) },
            onDismiss = { if (lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) onDismiss(entries) },
            busy = busy,
        )
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SshClipboardActions(state: SshFilesUiState, model: SshFilesController) {
    val clipboard = state.clipboard ?: return
    val problem = remember(clipboard, state.path) { clipboard.pasteProblem(state.path) }
    val summary = if (clipboard.cut) R.string.files_clipboard_move else R.string.files_clipboard_copy
    Text(stringResource(summary, clipboard.entries.size))
    if (problem != null) Text(sshFileProblemText(problem), style = MaterialTheme.typography.bodySmall)
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        TextButton(model::requestPaste, enabled = !state.busy && !state.unknown && problem == null) {
            Text(stringResource(R.string.ssh_files_paste))
        }
        TextButton(model::clearClipboard, enabled = !state.busy) { Text(stringResource(R.string.files_clipboard_clear)) }
    }
}

@Composable
internal fun SshPasteReview(expected: SshPasteIntent) {
    BoxWithConstraints(Modifier.heightIn(max = 400.dp)) {
        val pinned = maxHeight >= 220.dp * LocalDensity.current.fontScale
        val destination: @Composable () -> Unit = {
            Column(Modifier.fillMaxWidth().background(AlertDialogDefaults.containerColor).padding(bottom = Spacing.xs)) {
                Text(stringResource(R.string.files_destination_directory), style = MaterialTheme.typography.labelMedium)
                SelectionContainer(Modifier.horizontalScroll(rememberScrollState(), reverseScrolling = true)) {
                    Text(expected.directory, maxLines = 1, softWrap = false)
                }
            }
        }
        LazyColumn(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            if (pinned) stickyHeader(key = "destination") { destination() }
            else item(key = "destination") { destination() }
            item { Text(stringResource(R.string.ssh_files_paste_confirm)) }
            item { Text(stringResource(R.string.files_batch_confirmation, expected.clipboard.entries.size)) }
            items(expected.clipboard.entries) { Text(it.path, style = MaterialTheme.typography.bodySmall) }
        }
    }
}

@Composable
internal fun SshFileApprovals(state: SshFilesUiState, model: SshFilesController) {
    state.pasteIntent?.let { expected -> key(expected) {
        AlertDialog(onDismissRequest = { model.cancelPaste(expected) }, title = { Text(stringResource(if (expected.clipboard.cut) R.string.files_move_title else R.string.files_copy_title)) },
            text = { SshPasteReview(expected) },
            confirmButton = { TextButton(enabled = !state.busy && !state.unknown && state.clipboard === expected.clipboard && state.path == expected.directory,
                onClick = { model.paste(expected) }) {
                    Text(stringResource(if (expected.clipboard.cut) R.string.files_action_move else R.string.files_action_copy))
                } },
            dismissButton = { TextButton({ model.cancelPaste(expected) }) { Text(stringResource(R.string.common_cancel)) } })
    } }
    state.adoptIntent?.let { expected -> key(expected) {
        AlertDialog(onDismissRequest = { model.cancelAdopt(expected) }, title = { Text(stringResource(R.string.ssh_files_adopt_facts)) },
            text = { Column(Modifier.heightIn(max = 400.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(stringResource(R.string.ssh_files_adopt_note))
                expected.checks.forEach { check -> Text(stringResource(R.string.ssh_files_check_result, check.path,
                    stringResource(when (check.exists) {
                        true -> R.string.ssh_files_exists; false -> R.string.ssh_files_missing; null -> R.string.ssh_files_check_failed
                    })), style = MaterialTheme.typography.bodySmall) }
            } },
            confirmButton = { TextButton(enabled = !state.busy && !state.writesSettling && state.checked === expected.checks &&
                expected.checks.isNotEmpty() && expected.checks.all { it.exists != null }, onClick = { model.adoptFacts(expected) }) {
                Text(stringResource(R.string.ssh_files_adopt_facts)) } },
            dismissButton = { TextButton({ model.cancelAdopt(expected) }) { Text(stringResource(R.string.common_cancel)) } })
    } }
}

@Composable
internal fun SshFileDetailPane(state: SshFilesUiState, model: SshFilesController) {
    val entry = state.detailEntry ?: return
    val expected = state.detailIntent
    key(expected) {
        SshFileDetail(entry, state.preview, state.busy || expected == null || state.discardIntent != null, state.unknown,
            onBack = { expected?.let(model::closeDetail) },
            onDownload = { if (expected != null && model.state.value.detailIntent === expected) model.requestDownload(entry) },
            onRename = { if (expected != null && model.state.value.detailIntent === expected) model.beginRename(entry) },
            onDelete = { if (expected != null && model.state.value.detailIntent === expected) model.askDelete(entry) },
            onTextChanged = { value -> expected?.let { model.updateText(value, it) } },
            onSaveText = { expected?.let(model::saveText) })
    }
}

@Composable
internal fun SshFileDiscardConfirmation(state: SshFilesUiState, model: SshFilesController) {
    state.discardIntent?.let { expected -> key(expected) {
        AlertDialog(onDismissRequest = { model.cancelDiscard(expected) },
            title = { Text(stringResource(R.string.ssh_files_discard_title)) },
            text = { Text(stringResource(R.string.ssh_files_discard_note)) },
            confirmButton = { TextButton({ model.discardDetail(expected) }, enabled = !state.busy) { Text(stringResource(R.string.ssh_files_discard)) } },
            dismissButton = { TextButton({ model.cancelDiscard(expected) }, enabled = !state.busy) { Text(stringResource(R.string.common_cancel)) } })
    } }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SshDirectoryEditor(
    path: String,
    busy: Boolean,
    canForward: Boolean,
    onNavigate: (String) -> Unit,
    onForward: (() -> Unit)?,
    onDismiss: () -> Unit,
) {
    var address by remember(path) { mutableStateOf(TextFieldValue(path, TextRange(0, path.length))) }
    val field = remember { FocusRequester() }
    LaunchedEffect(path) { if (!busy) field.requestFocus() }
    val target = remember(address.text) { SshFileTransferRules.directoryPath(address.text) }
    val dismissKeys = Modifier.dismissDirectoryOnEscape(onDismiss)
    fun go() {
        if (busy || target == null) return
        if (target == path) onDismiss() else onNavigate(target)
    }
    BackHandler(onBack = onDismiss)
    OutlinedTextField(
        trailingIcon = directoryParents(path, !busy) { parent ->
            address = TextFieldValue(parent, TextRange(parent.length))
            onNavigate(parent)
        },
        value = address,
        onValueChange = { address = it },
        isError = target == null,
        supportingText = if (target == null) {
            { Text(stringResource(R.string.ssh_files_invalid_path)) }
        } else null,
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Go),
        keyboardActions = KeyboardActions(onGo = { go() }),
        readOnly = busy,
        singleLine = true,
        modifier = dismissKeys.fillMaxWidth().focusRequester(field),
        label = { Text(stringResource(R.string.ssh_files_address)) },
    )
    FlowRow(modifier = dismissKeys) {
        TextButton(onClick = { go() }, enabled = !busy && target != null) { Text(stringResource(R.string.ssh_files_go)) }
        if (onForward != null) TextButton(onForward, enabled = !busy && canForward) { Text(stringResource(R.string.ssh_files_forward)) }
        TextButton(onDismiss) { Text(stringResource(R.string.common_cancel)) }
    }
}
