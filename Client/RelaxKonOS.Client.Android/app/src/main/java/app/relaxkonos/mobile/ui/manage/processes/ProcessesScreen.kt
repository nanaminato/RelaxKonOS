package app.relaxkonos.mobile.ui.manage.processes

import app.relaxkonos.mobile.ui.common.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.Icon
import androidx.compose.foundation.focusable
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.isAltPressed
import androidx.compose.ui.input.key.isCtrlPressed
import androidx.compose.ui.input.key.isMetaPressed
import androidx.compose.ui.input.key.isShiftPressed
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import app.relaxkonos.mobile.ui.common.searchClearIcon
import app.relaxkonos.mobile.ui.common.refreshShortcut
import app.relaxkonos.mobile.ui.common.searchShortcuts
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.ui.draw.rotate
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import app.relaxkonos.mobile.core.net.RemoteProcess
import app.relaxkonos.mobile.ui.manage.monitor.monitorUsesTwoPanes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.key
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import app.relaxkonos.mobile.core.net.ProcessSort
import app.relaxkonos.mobile.ui.common.appContainer
import app.relaxkonos.mobile.ui.common.formatTimestamp
import app.relaxkonos.mobile.core.net.IsoInstant
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.ConfirmDangerousDialog
import app.relaxkonos.mobile.ui.common.EmptyState
import app.relaxkonos.mobile.ui.common.ActionFeedback
import app.relaxkonos.mobile.ui.common.IconBadge
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionGroup
import app.relaxkonos.mobile.ui.common.formatSize
import app.relaxkonos.mobile.ui.common.text
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.manage.ManageViewModel
import app.relaxkonos.mobile.ui.theme.Spacing


/**
 * Process list.
 *
 * Paging, filtering and the selected ordering are applied by the server. Ending a process is a dangerous operation, so it goes through the
 * confirmation of the original instance; host OS permissions remain authoritative.
 *
 * The rows live in a [SectionGroup] rather than loose on the backdrop: a process list is a set of
 * interchangeable entries, and a shared container is what says so.
 */
@Composable
fun ProcessesScreen(
    onBack: (() -> Unit)?,
    modifier: Modifier = Modifier,
    active: Boolean = true,
) {
    val container = appContainer()
    val viewModel: ManageViewModel = viewModel(factory = viewModelFactory {
        initializer { ManageViewModel(container.session, container.system, container.recentOperations, container.elevations, container.elevationAnswers) }
    })

    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val auth by appContainer().session.state.collectAsStateWithLifecycle()
    LaunchedEffect(active, lifecycle, auth, viewModel.processesAvailable) {
        if (!active || !viewModel.processesAvailable) return@LaunchedEffect
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            viewModel.observeProcesses()
        }
    }
    DisposableEffect(viewModel) { onDispose { viewModel.stopProcessObserving() } }
    ProcessesContent(viewModel, onBack, modifier, active)
}

@Composable
internal fun ProcessesContent(
    viewModel: ManageViewModel,
    onBack: (() -> Unit)?,
    modifier: Modifier = Modifier,
    active: Boolean = true,
) = key(viewModel.processSessionId) {
    var twoPanes by remember { mutableStateOf(false) }
    val paged = viewModel.processPage > 1 || viewModel.hasNextPage
    val singleDetail = !twoPanes && viewModel.processSelected != null
    val inputMode = LocalInputModeManager.current
    var keyboardEntry by remember { mutableStateOf(false) }
    var returnRow by remember { mutableStateOf<String?>(null) }
    fun closeDetails() {
        returnRow = viewModel.processSelected?.takeIf { keyboardEntry && inputMode.inputMode == InputMode.Keyboard }?.rowKey()
        viewModel.selectProcess(null)
    }
    BackHandler(enabled = active && singleDetail) { closeDetails() }
    var sorting by remember { mutableStateOf(false) }
    var showSearch by rememberSaveable {
        mutableStateOf(viewModel.processFilter.isNotEmpty() || viewModel.appliedFilter != null)
    }
    val searchFocus = remember { FocusRequester() }
    var selection by remember(viewModel) { mutableStateOf(TextRange(viewModel.processFilter.length)) }
    var composition by remember(viewModel) { mutableStateOf<TextRange?>(null) }
    fun findProcesses() {
        selection = TextRange(0, viewModel.processFilter.length)
        composition = null
        if (showSearch) searchFocus.requestFocus() else showSearch = true
    }
    fun resetSearch() {
        selection = TextRange.Zero
        composition = null
        viewModel.resetProcessSearch()
    }
    val keyboard = LocalSoftwareKeyboardController.current
    val searchText = viewModel.processFilter.ifEmpty { viewModel.appliedFilter.orEmpty() }
    fun clearSearch() {
        resetSearch()
        searchFocus.requestFocus()
        keyboard?.show()
    }
    val searchToggle = remember { FocusRequester() }
    fun closeSearch() {
        keyboard?.hide()
        searchToggle.requestFocus()
        showSearch = false
        resetSearch()
    }
    val canRefresh = active && viewModel.processesAvailable && !viewModel.processesLoading
    val canSearch = active && viewModel.processesAvailable && !singleDetail &&
        (!viewModel.processesLoading || viewModel.readingProcesses)
    fun refreshPage() = viewModel.loadProcesses()
    val canCloseSearch = canSearch && showSearch
    BackHandler(enabled = canCloseSearch) { closeSearch() }
    val shortcuts = if (active && singleDetail) {
        Modifier.onPreviewKeyEvent { event ->
            if (event.key != Key.Escape || event.type != KeyEventType.KeyDown || event.isCtrlPressed ||
                event.isShiftPressed || event.isAltPressed || event.isMetaPressed) return@onPreviewKeyEvent false
            if (event.nativeKeyEvent.repeatCount == 0) closeDetails()
            true
        }
    } else if (canSearch) {
        Modifier.searchShortcuts(
            query = if (showSearch) searchText else "",
            focus = ::findProcesses,
            clear = ::clearSearch,
            onEmptyEscape = if (canCloseSearch) ::closeSearch else null,
        )
    } else Modifier

    // The list is the page: every row of chrome above it costs a process entry on a phone, so the
    // search field is expanded only on request (or while a filter is applied), and the sorting bar,
    // the sample time and the execution mode share compact rows.
    Column(
        modifier = modifier.then(shortcuts).refreshShortcut(canRefresh, ::refreshPage)
            .fillMaxSize().padding(horizontal = Spacing.lg, vertical = Spacing.md),
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        ScreenHeader(
            title = stringResource(R.string.manage_processes_title),
            onBack = when {
                singleDetail -> ::closeDetails
                canCloseSearch -> ::closeSearch
                else -> onBack
            },
        )

        // The feedback dialog dismisses its message before invoking the retry callback.
        val retryPage = viewModel.failedProcessPage ?: viewModel.processPage
        ProcessFeedback(viewModel.processMessage, viewModel.killMessage,
            { viewModel.loadProcesses(retryPage) },
            { viewModel.loadProcesses() }, viewModel::dismissProcessMessage, viewModel::dismissKillMessage)

        if (!viewModel.processesAvailable) {
            EmptyState(
                text = stringResource(R.string.error_capability_missing),
                icon = DesktopIcons.notice,
            )
            return@Column
        }

        LaunchedEffect(showSearch) {
            if (showSearch && !singleDetail) searchFocus.requestFocus()
        }
        if (showSearch && !singleDetail) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
            ) {
                OutlinedTextField(
                    value = TextFieldValue(viewModel.processFilter, selection, composition),
                    onValueChange = {
                        selection = it.selection
                        composition = it.composition
                        viewModel.updateProcessFilter(it.text)
                    },
                    modifier = Modifier.weight(1f).focusRequester(searchFocus),
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = {
                        if (!viewModel.processesLoading) { keyboard?.hide(); viewModel.searchProcesses() }
                    }),
                    trailingIcon = searchClearIcon(
                        searchText,
                        enabled = canSearch,
                        onClear = ::clearSearch,
                    ),
                    label = { Text(stringResource(R.string.manage_processes_filter)) },
                    supportingText = if (viewModel.processItems.isNotEmpty() &&
                        viewModel.processFilter.trim() != viewModel.appliedFilter.orEmpty()) {
                        {
                            val applied = viewModel.appliedFilter
                            Text(
                                if (applied == null) stringResource(R.string.manage_processes_showing_all)
                                else stringResource(R.string.manage_processes_showing_filter, applied),
                                maxLines = 1, overflow = TextOverflow.Ellipsis,
                            )
                        }
                    } else null,
                    leadingIcon = { DesktopIcon(icon = DesktopIcons.search, size = 20.dp) },
                    shape = MaterialTheme.shapes.medium,
                )
                Button(onClick = { keyboard?.hide(); viewModel.searchProcesses() }, enabled = !viewModel.processesLoading) {
                    Text(stringResource(R.string.common_search))
                }
            }
        }

        val refresh: @Composable () -> Unit = {
            FilledTonalIconButton(onClick = ::refreshPage, enabled = canRefresh) {
                DesktopIcon(DesktopIcons.refresh, size = 22.dp, contentDescription = stringResource(R.string.common_refresh))
            }
        }
        if (!singleDetail) Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Spacing.xs)) {
            androidx.compose.foundation.layout.Box {
                TextButton(onClick = { sorting = true }, enabled = !viewModel.processesLoading) {
                    Text(stringResource(processSortLabel(viewModel.processSort)))
                }
                DropdownMenu(expanded = sorting, onDismissRequest = { sorting = false }) {
                    ProcessSort.entries.forEach { sort -> DropdownMenuItem(text = { Text(stringResource(processSortLabel(sort))) },
                        onClick = { sorting = false; viewModel.changeProcessSort(sort) }) }
                }
            }
            TextButton(onClick = { viewModel.toggleProcessDirection() }, enabled = !viewModel.processesLoading) {
                Text(stringResource(if (viewModel.processDescending) R.string.manage_processes_descending else R.string.manage_processes_ascending))
            }
            androidx.compose.foundation.layout.Spacer(Modifier.weight(1f))
            IconButton(
                onClick = { if (showSearch) closeSearch() else showSearch = true },
                enabled = canSearch,
                modifier = Modifier.focusRequester(searchToggle),
            ) {
                if (showSearch) {
                    Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.taskmanager_close_filter))
                } else {
                    DesktopIcon(DesktopIcons.search, size = 22.dp, contentDescription = stringResource(R.string.manage_processes_filter))
                }
            }
            refresh()
        }

        RefreshProgressIndicator(visible = viewModel.processesLoading)

        // Sample time and the execution mode share one line: both describe the list below, and two
        // separate rows would take the height of a whole process entry away from it.
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            val sampledAt = viewModel.processSampledAt
            if (viewModel.processItems.isNotEmpty() && viewModel.processReadIssue != null) {
                val failedPage = viewModel.failedProcessPage
                Text(if (failedPage != null) stringResource(R.string.manage_processes_page_failed, failedPage)
                    else stringResource(R.string.manage_processes_stale),
                    color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall,
                    modifier = Modifier.weight(1f).padding(horizontal = Spacing.sm))
            } else if (sampledAt != null) {
                Text(
                    if (singleDetail || paged) stringResource(R.string.manage_processes_sampled_at,
                        formatTimestamp(IsoInstant.toEpochMillis(sampledAt)).orEmpty())
                    else stringResource(R.string.manage_processes_summary, viewModel.processTotalCount,
                        formatTimestamp(IsoInstant.toEpochMillis(sampledAt)).orEmpty()),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f).padding(horizontal = Spacing.sm),
                )
            } else androidx.compose.foundation.layout.Spacer(Modifier.weight(1f))
            if (singleDetail) refresh() else TextButton(onClick = { viewModel.toggleProcessMode() }, enabled = !viewModel.processesLoading) {
                Text(stringResource(if (viewModel.processAdministratorMode) R.string.taskmanager_normal_mode else R.string.taskmanager_administrator_mode))
            }
        }
        // Keep only the unfiltered scroll position while a different server query is loading.
        val unfilteredList = key(viewModel.unfilteredListKey) { rememberLazyListState() }
        if (viewModel.processItems.isEmpty()) {
            val applied = viewModel.appliedFilter
            val issue = viewModel.processReadIssue
            val noMatches = !viewModel.processesLoading && issue == null && applied != null
            EmptyState(
                text = when {
                    viewModel.processesLoading -> stringResource(R.string.common_loading)
                    issue != null -> stringResource(issue)
                    noMatches -> stringResource(R.string.manage_processes_no_matches, applied.orEmpty())
                    else -> stringResource(R.string.manage_processes_empty)
                },
                modifier = Modifier.weight(1f).verticalScroll(rememberScrollState()),
                icon = DesktopIcons.processes,
                action = if (noMatches && canSearch) {
                    { TextButton(onClick = ::clearSearch) { Text(stringResource(R.string.catalog_clear_search)) } }
                } else null,
            )
        } else {
            val listState = if (viewModel.appliedFilter == null) unfilteredList else
                key(viewModel.appliedFilter, viewModel.processPage, viewModel.processSort, viewModel.processDescending,
                    viewModel.processAdministratorMode) { rememberLazyListState() }
            BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
                val scale = LocalDensity.current.fontScale
                val compactPager = maxWidth.value < 420 * scale
                val split = monitorUsesTwoPanes(maxWidth.value, maxHeight.value - if (paged) 48 else 0, scale)
                SideEffect { twoPanes = split }
                val selected = viewModel.processSelected
                if (!split && selected != null) {
                    val detailFocus = remember { FocusRequester() }
                    LaunchedEffect(selected.rowKey(), active) {
                        if (active && keyboardEntry && inputMode.inputMode == InputMode.Keyboard) detailFocus.requestFocus()
                    }
                    ProcessDetails(selected, viewModel, Modifier.fillMaxSize().focusRequester(detailFocus).focusable(), split = false)
                } else {
                    Column(Modifier.fillMaxSize()) {
                        if (split) {
                            Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                                ProcessList(viewModel, listState, Modifier.width((360 * scale).coerceAtMost(460f).dp))
                                if (selected != null) ProcessDetails(selected, viewModel, Modifier.weight(1f), split = true)
                                else Text(stringResource(R.string.manage_processes_select_details), modifier = Modifier.weight(1f))
                            }
                        } else ProcessList(viewModel, listState, Modifier.weight(1f).fillMaxWidth(),
                            returnRow = returnRow, onRestored = { returnRow = null },
                            onOpen = { keyboardEntry = it && inputMode.inputMode == InputMode.Keyboard })
                        if (paged) ProcessPager(viewModel, compactPager)
                    }
                }
            }
        }
    }

    ProcessTerminationConfirmation(viewModel)
}

@Composable
internal fun ProcessTerminationConfirmation(viewModel: ManageViewModel) {
    viewModel.killTarget?.let { process ->
        ConfirmDangerousDialog(
            title = stringResource(R.string.manage_processes_kill_title),
            message = stringResource(R.string.manage_processes_kill_instance_message, process.name, process.pid, process.startTime.orEmpty()),
            confirmLabel = stringResource(R.string.manage_processes_kill),
            busy = viewModel.processesLoading,
            onConfirm = { viewModel.confirmKill() },
            onDismiss = {
                viewModel.cancelKill()
            },
        )
    }
}

@Composable
private fun ProcessPager(model: ManageViewModel, compact: Boolean) {
    @Composable
    fun pageAction(previous: Boolean) {
        val label = stringResource(if (previous) R.string.manage_processes_previous else R.string.manage_processes_next)
        val enabled = !model.processesLoading && (if (previous) model.processPage > 1 else model.hasNextPage)
        val change = { model.loadProcesses(model.processPage + if (previous) -1 else 1) }
        if (compact) {
            IconButton(onClick = change, enabled = enabled, modifier = Modifier.rotate(if (previous) 0f else 180f)) {
                DesktopIcon(DesktopIcons.back, size = 22.dp, contentDescription = label)
            }
        } else TextButton(onClick = change, enabled = enabled) { Text(label) }
    }
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        pageAction(true)
        Text(stringResource(R.string.manage_processes_page, model.processPage,
            model.processTotalCount.coerceAtLeast(model.processItems.size)),
            modifier = Modifier.weight(1f), style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant, textAlign = TextAlign.Center)
        pageAction(false)
    }
}

@Composable
internal fun ProcessFeedback(readMessage: UiMessage?, killMessage: UiMessage?, onRetryRead: () -> Unit, onRead: () -> Unit,
    onDismissRead: () -> Unit, onDismissKill: () -> Unit) {
    readMessage?.let { ActionFeedback(it, onRetry = onRetryRead, onDismiss = onDismissRead) }
    killMessage?.let { message ->
        if (message.resId == R.string.manage_processes_kill_unknown) {
            Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                Text(message.text(), color = MaterialTheme.colorScheme.error)
                Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    TextButton(onClick = onRead) { Text(stringResource(R.string.common_retry)) }
                    TextButton(onClick = onDismissKill) { Text(stringResource(R.string.common_dismiss)) }
                }
            }
        } else ActionFeedback(message, onRetry = onRead, onDismiss = onDismissKill)
    }
}

private fun processSortLabel(sort: ProcessSort): Int = when (sort) {
    ProcessSort.Cpu -> R.string.manage_processes_sort_cpu
    ProcessSort.Memory -> R.string.manage_processes_sort_memory
    ProcessSort.Name -> R.string.manage_processes_sort_name
    ProcessSort.Pid -> R.string.manage_processes_sort_pid
}

private fun RemoteProcess.rowKey() = "$pid:$startTime"

@Composable
private fun ProcessList(model: ManageViewModel, state: LazyListState, modifier: Modifier,
    returnRow: String? = null, onRestored: () -> Unit = {}, onOpen: (Boolean) -> Unit = {}) {
    // The outgoing list can still measure during a filter change. Keep its page intact.
    val page = model.processItems
    SectionGroup(modifier) {
        LazyColumn(state = state, verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
            items(page, key = { it.rowKey() }) { process ->
                val rowModifier = if (returnRow == process.rowKey()) {
                    val focus = remember { FocusRequester() }
                    LaunchedEffect(focus) {
                        focus.requestFocus()
                        onRestored()
                    }
                    Modifier.focusRequester(focus)
                } else Modifier
                // Two lines per entry: the name, then the sampled facts. A third line costs ~20dp of
                // list height for every visible process, and the owner is already in the details.
                var focused by remember { mutableStateOf(false) }
                ListRow(title = process.name, modifier = rowModifier.onFocusChanged { focused = it.isFocused },
                    supporting = listOfNotNull(
                        stringResource(R.string.manage_processes_pid, process.pid),
                        stringResource(R.string.manage_processes_cpu, process.cpuPercent),
                        formatSize(process.memoryBytes),
                    ).joinToString(" · "),
                    leading = { IconBadge(icon = DesktopIcons.processes) },
                    onClick = { onOpen(focused); model.selectProcess(process) }, selected = model.processSelected?.let { it.pid == process.pid && it.startTime == process.startTime } == true)
            }
        }
    }
}

@Composable
private fun ProcessDetails(process: RemoteProcess, model: ManageViewModel, modifier: Modifier, split: Boolean) {
    val rows = listOf(
        R.string.manage_processes_sort_cpu to stringResource(R.string.home_value_percent, process.cpuPercent),
        R.string.manage_processes_sort_memory to formatSize(process.memoryBytes).orEmpty(),
        R.string.home_label_user to (process.userName ?: stringResource(R.string.monitor_unknown)),
        R.string.monitor_thread_count to stringResource(R.string.monitor_count, process.threadCount.toLong()),
        R.string.manage_processes_started_at to (process.startTime ?: stringResource(R.string.monitor_unknown)),
    )
    val detailState = key(process.pid, process.startTime) { rememberLazyListState() }
    Column(modifier, verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            SelectionContainer(Modifier.weight(1f)) {
                Text(stringResource(R.string.manage_processes_pid, process.pid),
                    style = MaterialTheme.typography.titleMedium, modifier = Modifier.testTag("process-identity"))
            }
            if (split) IconButton(onClick = { model.selectProcess(null) }) {
                Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.taskmanager_close_details))
            }
        }
        LazyColumn(Modifier.weight(1f).fillMaxWidth().testTag("process-details"),
            state = detailState, verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
            item {
                SelectionContainer {
                    Text(process.name, style = MaterialTheme.typography.titleLarge,
                        modifier = Modifier.semantics { heading() })
                }
            }
            items(rows) { (label, value) ->
                Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                    Text(stringResource(label), style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    SelectionContainer { Text(value, style = MaterialTheme.typography.bodyLarge) }
                }
            }
            item {
                Button(onClick = { model.requestKill(process) }, enabled = process.startTime != null && !model.processesLoading && model.processReadIssue == null,
                    colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.error)) { Text(stringResource(R.string.manage_processes_kill)) }
                if (process.startTime == null) Text(stringResource(R.string.manage_processes_instance_unavailable))
            }
        }
    }
}
