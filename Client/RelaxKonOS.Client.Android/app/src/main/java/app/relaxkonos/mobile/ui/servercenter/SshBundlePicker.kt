package app.relaxkonos.mobile.ui.servercenter

import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.relaxkonos.mobile.ui.common.RefreshProgressIndicator

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.common.DirectoryButton
import app.relaxkonos.mobile.ui.common.FileSearchField
import app.relaxkonos.mobile.ui.common.pickerResults
import app.relaxkonos.mobile.ui.common.FileSearchFocus
import app.relaxkonos.mobile.ui.common.NoFileMatches
import androidx.compose.ui.platform.LocalFocusManager
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.rememberFileListState
import app.relaxkonos.mobile.ui.common.rememberPickerFolder
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.platform.LocalContext
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.ui.theme.Spacing
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.data.UsageMemoryScope
import app.relaxkonos.mobile.servercenter.SshFileEntry

/** Browses the already trusted SSH workspace using the same SFTP session rules as its Files tab. */
@Composable
internal fun SshBundlePicker(hostId: String, onDismiss: () -> Unit, onSelect: (String) -> Unit) {
    val app = LocalContext.current.applicationContext as RelaxKonApplication
    val container = app.container
    val purpose = "ssh.bundle.$hostId"
    val memory = remember(container, hostId) { container.usageMemory.capture(container.activeSession) { container.activeSession } }
    val session by container.session.state.collectAsStateWithLifecycle()
    val remembered = remember(memory) { memory.directory(purpose, true) }
    var restoreStarted by remember(hostId) { mutableStateOf(false) }
    var restoring by remember(hostId) { mutableStateOf(false) }
    val model = remember(app, hostId) { app.container.createSshFilesController() }
    DisposableEffect(model) { onDispose { model.close() } }
    SshBundlePickerSessionGuard(session, memory, model::stop, onDismiss)
    val state by model.state.collectAsStateWithLifecycle()
    val revision = container.serverCenter.workspaceRevision
    rememberSshFilesResumed(model, hostId, revision) { memory.isCurrent }
    LaunchedEffect(state.connected, state.busy, state.problem, remembered) {
        if (!memory.isCurrent) { onDismiss(); return@LaunchedEffect }
        if (!restoreStarted && state.connected && !state.busy) {
            restoreStarted = true
            if (!remembered.isNullOrBlank() && remembered != state.path) {
                restoring = true
                model.navigate(remembered)
            }
        } else if (restoring && !state.busy) {
            restoring = false
            if (state.problem != null) model.navigate("/")
        }
    }

    SshBundlePickerContent(state, onDismiss,
        onUp = { if (memory.isCurrent) model.up() else onDismiss() },
        onRetry = { if (memory.isCurrent) model.reload() else onDismiss() },
        onOpen = { entry ->
            if (!memory.isCurrent) {
                model.stop()
                onDismiss()
            } else if (entry.isDirectory) model.open(entry) else {
                memory.rememberDirectory(purpose, true, entry.path.substringBeforeLast('/').ifBlank { "/" })
                onSelect(entry.path)
            }
        })
}

@Composable
internal fun SshBundlePickerSessionGuard(
    session: SessionState,
    memory: UsageMemoryScope,
    onStop: () -> Unit,
    onDismiss: () -> Unit,
) {
    LaunchedEffect(session, memory) {
        if (!memory.isCurrent) {
            onStop()
            onDismiss()
        }
    }
}

@Composable
internal fun SshBundlePickerContent(
    state: SshFilesUiState,
    onDismiss: () -> Unit,
    onUp: () -> Unit,
    onRetry: () -> Unit,
    onOpen: (SshFileEntry) -> Unit,
) {
    var showingPath by remember(state.path) { mutableStateOf(false) }
    Dialog(onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        val keyboard = LocalSoftwareKeyboardController.current
        var query by remember(state.path) { mutableStateOf("") }
        val focus = LocalFocusManager.current
        val search = remember(state.path) { FileSearchFocus() }
        val term = query.trim()
        val matches = remember(term) { FileBrowserPolicy.nameFilter(term) }
        val ready = state.connected && !state.busy && state.problem == null
        val candidates = state.entries.filter {
            !it.isSymbolicLink && (it.isDirectory || it.name.endsWith(".zip", ignoreCase = true))
        }
        val entries = candidates.filter { matches(it.name) }
            .sortedWith(FileBrowserPolicy.pickerOrder({ it.isDirectory }, { it.name }))
        val listState = rememberFileListState(state.path, term)
        val rememberFolder = rememberPickerFolder(state.path, ready, listState) { child ->
            entries.indexOfFirst { it.isDirectory && it.path == child }
        }
        val canGoUp = state.path != "/" && !state.busy
        fun up() {
            keyboard?.hide()
            onUp()
        }
        BackHandler(enabled = !showingPath && (query.isNotEmpty() || canGoUp)) {
            if (query.isEmpty()) up() else {
                keyboard?.hide()
                focus.clearFocus()
                query = ""
            }
        }
        Surface(Modifier.fillMaxSize().safeDrawingPadding().imePadding(), color = MaterialTheme.colorScheme.surface) {
            Column(search.shortcuts(Modifier, query) { query = it }.fillMaxSize().padding(Spacing.lg),
                verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text(stringResource(R.string.ssh_workspace_deploy_remote_bundle_path),
                        style = MaterialTheme.typography.titleMedium, modifier = Modifier.weight(1f))
                    TextButton(onClick = onDismiss) { Text(stringResource(R.string.common_cancel)) }
                }
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = { up() }, enabled = canGoUp) {
                        DesktopIcon(DesktopIcons.parentDirectory, contentDescription = stringResource(R.string.files_action_up))
                    }
                    DirectoryButton(state.path, enabled = true, modifier = Modifier.weight(1f)) { showingPath = true }
                    IconButton(onClick = onRetry, enabled = !state.busy) {
                        DesktopIcon(DesktopIcons.refresh, contentDescription = stringResource(R.string.common_refresh))
                    }
                }
                FileSearchField(query, { query = it }, stringResource(R.string.common_search),
                    Modifier.fillMaxWidth().pickerResults(ready && entries.isNotEmpty()), search = search)
                RefreshProgressIndicator(visible = state.busy)
                LazyColumn(Modifier.weight(1f).fillMaxWidth(), state = listState) {
                    if (state.problem != null) item {
                        Column {
                            Text(sshFileProblemText(state.problem),
                                color = MaterialTheme.colorScheme.error)
                            TextButton(onClick = onRetry, enabled = !state.busy) { ActionLabel(R.string.common_retry) }
                        }
                    }
                    if (ready) {
                        if (candidates.isEmpty()) item {
                            Text(stringResource(R.string.ssh_bundle_folder_empty))
                        } else if (entries.isEmpty()) item {
                            NoFileMatches(onClear = { refocus -> search.clear(refocus) { query = it } })
                        }
                        items(entries, key = { it.path }) { entry ->
                            ListRow(
                                title = entry.name,
                                leading = { DesktopIcon(if (entry.isDirectory) DesktopIcons.folder else DesktopIcons.file, size = 28.dp) },
                                onClick = {
                                    keyboard?.hide()
                                    if (entry.isDirectory) rememberFolder(entry.path)
                                    onOpen(entry)
                                },
                            )
                        }
                    }
                }
            }
        }
    }
    if (showingPath) AlertDialog(
        onDismissRequest = { showingPath = false },
        title = { Text(stringResource(R.string.files_label_path)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState())) { SelectionContainer { Text(state.path) } } },
        confirmButton = { TextButton(onClick = { showingPath = false }) { Text(stringResource(R.string.common_close)) } },
    )
}
