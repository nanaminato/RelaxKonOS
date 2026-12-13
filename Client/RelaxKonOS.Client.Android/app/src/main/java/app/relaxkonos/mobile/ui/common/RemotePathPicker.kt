package app.relaxkonos.mobile.ui.common

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.annotation.StringRes
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusDirection
import androidx.compose.ui.input.key.*
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import app.relaxkonos.mobile.core.net.DirectoryListing
import app.relaxkonos.mobile.core.net.RemoteEntry
import androidx.compose.ui.platform.LocalDensity
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.ui.theme.Spacing
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons

enum class RemotePathKind { File, Directory }

/** Keeps manual entry available while offering a browser for paths on the connected server. */
@Composable
fun RemotePathField(
    value: String,
    onValueChange: (String) -> Unit,
    @StringRes label: Int,
    kind: RemotePathKind,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
) {
    var browsing by remember { mutableStateOf(false) }
    Column(modifier, verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        OutlinedTextField(value, onValueChange, label = { Text(stringResource(label)) },
            singleLine = true, modifier = Modifier.fillMaxWidth(), enabled = enabled)
        OutlinedButton(onClick = { browsing = true }, enabled = enabled) {
            Text(stringResource(R.string.remote_path_browse))
        }
    }
    if (browsing && enabled) RemotePathPicker(
        kind = kind,
        initialPath = value,
        title = label,
        onDismiss = { browsing = false },
        onSelect = { onValueChange(it); browsing = false },
    )
}

@Composable
fun RemotePathPicker(
    kind: RemotePathKind,
    initialPath: String = "",
    @StringRes title: Int,
    onDismiss: () -> Unit,
    onSelect: (String) -> Unit,
    fileFilter: (String) -> Boolean = { true },
    @StringRes emptyMessage: Int = R.string.remote_path_empty,
) {
    val container = appContainer()
    val files = container.files
    val elevations = container.elevationAnswers
    val purpose = LocalContext.current.resources.getResourceEntryName(title) + ":" + kind.name
    val memory = remember(container, purpose) { container.usageMemory.capture(container.activeSession) { container.activeSession } }
    val session = container.session.state.collectAsStateValue()
    LaunchedEffect(session, memory) {
        if (!memory.isCurrent) onDismiss()
    }
    val remembered = remember(memory) { memory.directory(purpose, true) }
    var restoring by remember(memory, initialPath) { mutableStateOf(initialPath.isBlank() && !remembered.isNullOrBlank()) }
    var path by remember(initialPath, kind, memory) {
        mutableStateOf(when {
            initialPath.isBlank() -> remembered.orEmpty()
            kind == RemotePathKind.Directory -> initialPath
            else -> files.navigationParentOf(initialPath)
        })
    }
    val select: (String) -> Unit = { selected ->
        if (memory.isCurrent) {
            memory.rememberDirectory(purpose, true, if (kind == RemotePathKind.Directory) selected else files.navigationParentOf(selected))
            onSelect(selected)
        } else onDismiss()
    }
    var refresh by remember { mutableIntStateOf(0) }
    var listing by remember(path, refresh) { mutableStateOf<DirectoryListing?>(null) }
    var error by remember(path, refresh) { mutableStateOf<UiMessage?>(null) }
    val loading = listing == null && error == null
    var generation by remember { mutableIntStateOf(0) }
    var showingPath by remember(path) { mutableStateOf(false) }
    val parent = files.navigationParentOf(path)
    val canGoUp = path.isNotBlank() && parent != path
    val keyboardVisible = WindowInsets.ime.getBottom(LocalDensity.current) > 0

    LaunchedEffect(path, refresh) {
        val request = ++generation
        if (!memory.isCurrent) { onDismiss(); return@LaunchedEffect }
        val restoringDirectory = restoring
        restoring = false
        val requestedPath = path
        val requestedRefresh = refresh
        try {
            val result = files.list(requestedPath, if (restoringDirectory) ElevationAnswerProvider.Declines else elevations)
            if (!memory.isCurrent) { onDismiss(); return@LaunchedEffect }
            if (request != generation || path != requestedPath || refresh != requestedRefresh) return@LaunchedEffect
            when (result) {
                is ApiResult.Success -> listing = result.value
                else -> if (restoringDirectory && requestedPath.isNotBlank()) {
                    path = ""
                } else error = result.fileReadFailureMessage()
            }
        } catch (cancelled: kotlinx.coroutines.CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            if (!memory.isCurrent) { onDismiss(); return@LaunchedEffect }
            if (request == generation && path == requestedPath && refresh == requestedRefresh) {
                if (restoringDirectory && requestedPath.isNotBlank()) path = ""
                else error = UiMessage(R.string.files_read_failed)
            }
        }
    }

    Dialog(onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        BackHandler(enabled = canGoUp) { path = parent }
        Surface(Modifier.fillMaxSize().safeDrawingPadding().imePadding(), color = MaterialTheme.colorScheme.surface) {
            Column(Modifier.fillMaxSize().padding(horizontal = Spacing.lg),
                verticalArrangement = Arrangement.spacedBy(if (keyboardVisible) Spacing.xs else Spacing.sm)) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text(stringResource(title), style = MaterialTheme.typography.titleLarge,
                        modifier = Modifier.weight(1f))
                    TextButton(onClick = onDismiss) { Text(stringResource(R.string.common_cancel)) }
                }
                Surface(color = MaterialTheme.colorScheme.surfaceContainer,
                    shape = MaterialTheme.shapes.medium) {
                    Row(Modifier.fillMaxWidth().padding(if (keyboardVisible) 0.dp else Spacing.xs), verticalAlignment = Alignment.CenterVertically) {
                        IconButton(onClick = { path = parent }, enabled = canGoUp) {
                            DesktopIcon(DesktopIcons.parentDirectory, contentDescription = stringResource(R.string.files_action_up))
                        }
                        Text((listing?.path ?: path).ifBlank { stringResource(R.string.remote_path_roots) },
                            style = MaterialTheme.typography.bodyMedium,
                            modifier = Modifier.weight(1f).clickable(role = Role.Button) { showingPath = true }
                                .heightIn(min = 48.dp).wrapContentHeight(Alignment.CenterVertically),
                            maxLines = 1, overflow = TextOverflow.StartEllipsis)
                        IconButton(onClick = { refresh++ }, enabled = !loading) {
                            DesktopIcon(DesktopIcons.refresh, contentDescription = stringResource(R.string.common_refresh))
                        }
                    }
                }
                RemotePathContent(
                    path, listing, error, kind, fileFilter, emptyMessage,
                    onNavigate = { path = it }, onSelect = select, onRetry = { refresh++ },
                    bottomPadding = if (keyboardVisible) 0.dp else Spacing.sm,
                )
            }
        }
    }
    if (showingPath) AlertDialog(
        onDismissRequest = { showingPath = false },
        title = { Text(stringResource(R.string.files_label_path)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState())) {
            SelectionContainer { Text((listing?.path ?: path).ifBlank { stringResource(R.string.remote_path_roots) }) }
        } },
        confirmButton = { TextButton(onClick = { showingPath = false }) { Text(stringResource(R.string.common_close)) } },
    )
}


@Composable
internal fun ColumnScope.RemotePathContent(
    path: String,
    listing: DirectoryListing?,
    error: UiMessage?,
    kind: RemotePathKind,
    fileFilter: (String) -> Boolean,
    @StringRes emptyMessage: Int,
    onNavigate: (String) -> Unit,
    onSelect: (String) -> Unit,
    onRetry: () -> Unit,
    bottomPadding: Dp,
) {
    RemotePathResults(path, listing, error, kind, fileFilter, emptyMessage, onNavigate, onSelect, onRetry)
    if (kind == RemotePathKind.Directory) {
        HorizontalDivider()
        val current = listing?.path?.takeIf { error == null && it.isNotBlank() }
        Button(
            onClick = { current?.let(onSelect) },
            enabled = current != null,
            modifier = Modifier.fillMaxWidth().padding(bottom = bottomPadding),
        ) { Text(stringResource(R.string.remote_path_select_directory)) }
    }
}

@Composable
internal fun ColumnScope.RemotePathResults(
    path: String,
    listing: DirectoryListing?,
    error: UiMessage?,
    kind: RemotePathKind,
    fileFilter: (String) -> Boolean,
    @StringRes emptyMessage: Int,
    onNavigate: (String) -> Unit,
    onSelect: (String) -> Unit,
    onRetry: () -> Unit,
) {
    var query by remember(path) { mutableStateOf("") }
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    val search = remember(path) { FileSearchFocus() }
    val shortcuts = search.shortcuts(Modifier, query) { query = it }
    BackHandler(enabled = query.isNotEmpty()) {
        keyboard?.hide()
        focus.clearFocus()
        query = ""
    }
    val term = query.trim()
    val matches = remember(term) { FileBrowserPolicy.nameFilter(term) }
    val candidates = listing?.entries.orEmpty().filter {
        it.isDirectory || (kind == RemotePathKind.File && fileFilter(it.name))
    }
    val entries = candidates.filter { matches(it.name) }.sortedWith(compareByDescending<RemoteEntry> { it.isDirectory }.thenBy(String.CASE_INSENSITIVE_ORDER) { it.name })
    FileSearchField(query, { query = it }, stringResource(R.string.common_search),
        shortcuts.fillMaxWidth().onPreviewKeyEvent { event ->
            if (event.type != KeyEventType.KeyDown || event.key != Key.DirectionDown ||
                event.isAltPressed || event.isMetaPressed || event.isCtrlPressed || event.isShiftPressed
            ) return@onPreviewKeyEvent false
            keyboard?.hide()
            if (error == null && entries.isNotEmpty()) focus.moveFocus(FocusDirection.Down)
            true
        }, search = search)
    RefreshProgressIndicator(visible = listing == null && error == null)
    val listState = rememberFileListState(path, term)
    Box(shortcuts.weight(1f).fillMaxWidth()) {
        if (error != null) {
            EmptyState(
                text = error.text(),
                modifier = Modifier.verticalScroll(rememberScrollState()),
                action = { OutlinedButton(onClick = onRetry) { ActionLabel(R.string.common_retry) } },
            )
            return@Box
        }
        if (listing == null) return@Box
        if (candidates.isEmpty()) {
            Text(stringResource(emptyMessage), modifier = Modifier.align(Alignment.Center),
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        } else if (entries.isEmpty()) {
            NoFileMatches(
                onClear = { refocus -> search.clear(refocus) { query = it } },
                modifier = Modifier.align(Alignment.Center).verticalScroll(rememberScrollState()),
            )
        } else {
            LazyColumn(Modifier.fillMaxSize(), state = listState) {
                items(entries, key = { it.path }) { entry ->
                    ListItem(modifier = Modifier.clickable(role = Role.Button) {
                        keyboard?.hide()
                        if (entry.isDirectory) onNavigate(entry.path) else onSelect(entry.path)
                    }, headlineContent = {
                        Text(entry.name, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }, leadingContent = {
                        DesktopIcon(if (entry.isDirectory) DesktopIcons.folder else DesktopIcons.file, size = 28.dp)
                    }, colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surface))
                    HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant.copy(alpha = 0.5f))
                }
            }
        }
    }
}
