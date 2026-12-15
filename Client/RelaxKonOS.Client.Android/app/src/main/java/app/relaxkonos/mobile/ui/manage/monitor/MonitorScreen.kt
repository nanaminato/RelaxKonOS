package app.relaxkonos.mobile.ui.manage.monitor

import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.activity.compose.BackHandler
import androidx.compose.ui.Alignment
import app.relaxkonos.mobile.core.foldSearchWidth
import app.relaxkonos.mobile.ui.common.refreshShortcut
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.focusable
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.customActions
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.*
import app.relaxkonos.mobile.ui.manage.TaskDetailFocus
import app.relaxkonos.mobile.ui.manage.rememberTaskDetailFocus
import app.relaxkonos.mobile.ui.manage.closeTaskDetailOnEscape
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.geometry.Offset
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.awaitCancellation

@Composable
fun MonitorScreen(onBack: (() -> Unit)?, modifier: Modifier = Modifier, active: Boolean = true) {
    val container = appContainer()
    val model: MonitorViewModel = viewModel(factory = viewModelFactory {
        initializer { MonitorViewModel(container.session, container.system) }
    })
    val auth by appContainer().session.state.collectAsStateWithLifecycle()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(active, lifecycle, auth, model.available) {
        if (!active || !model.available) return@LaunchedEffect
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            try { model.observe(); awaitCancellation() } finally { model.stopObserving() }
        }
    }
    DisposableEffect(model) { onDispose { model.stopObserving() } }
    MonitorContent(model, onBack, modifier, active)
}

@Composable
internal fun MonitorContent(model: MonitorViewModel, onBack: (() -> Unit)?, modifier: Modifier = Modifier, active: Boolean = true) {
    val state by model.state.collectAsStateWithLifecycle()
    val reading = state.currentReading
    // Missing devices in a failed sample do not confirm removal. Keep identity, never old values.
    val inventory = reading ?: state.history.lastOrNull { it.healthy } ?: state.snapshot
    val resources = remember(state.info, inventory, model.selected, reading == null) {
        val entries = performanceResources(state.info, inventory)
        val selected = model.selected
        if (inventory != null && reading == null && selected != null && entries.none { it.key == selected.key })
            entries + selected else entries
    }
    val current = model.selected?.let { selection -> resources.firstOrNull { it.key == selection.key } }
    LaunchedEffect(state.accessDenied, reading != null, model.selected?.key, current?.key) {
        if (state.accessDenied || (reading != null && current == null && model.selected != null)) {
            model.select(null)
        }
    }
    var split by remember { mutableStateOf(false) }
    var searching by key(model.sessionId, state.accessDenied) {
        rememberSaveable { mutableStateOf(false) }
    }
    // A retained split-pane selection is not a request to leave the filtered list.
    var openedResult by key(model.sessionId, state.accessDenied, searching) {
        rememberSaveable { mutableStateOf(false) }
    }
    val singleDetail = current.takeIf { !searching || openedResult }
    val showSingleDetail = !split && singleDetail != null
    var query by key(model.sessionId, state.accessDenied) {
        rememberSaveable(stateSaver = TextFieldValue.Saver) { mutableStateOf(TextFieldValue()) }
    }
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    val navigation = rememberTaskDetailFocus(model.sessionId)
    fun closeDetails() {
        navigation.close(current?.key)
        model.select(null)
    }
    val searchFocus = remember { FocusRequester() }
    val canSearch = !showSingleDetail && model.available && !state.accessDenied && resources.isNotEmpty()
    fun openSearch() {
        if (searching) {
            query = query.copy(selection = TextRange(0, query.text.length))
            searchFocus.requestFocus()
        } else searching = true
    }
    fun closeSearch() {
        if (!split) model.select(null)
        focus.clearFocus()
        query = TextFieldValue()
        searching = false
    }
    LaunchedEffect(searching) { if (searching && canSearch) searchFocus.requestFocus() }
    BackHandler(enabled = active && (showSingleDetail || searching)) {
        if (showSingleDetail) closeDetails() else closeSearch()
    }
    val terms = remember(query.text) { searchTerms(query.text.foldSearchWidth()) }
    val mounts = remember(state.info) { state.info?.filesystems?.associate { it.id to it.mountPoint }.orEmpty() }
    val identities = remember(resources, mounts) { resourceIdentities(resources, mounts) }
    val matchDetails = identities.mapValuesTo(mutableMapOf()) { listOf(it.value) }
    val visible = if (terms.isEmpty()) resources else resources.filter { resource ->
        val kind = resourceKindLabel(resource).foldSearchWidth()
        val title = resourceTitle(resource).foldSearchWidth()
        val mount = if (resource.kind == PerformanceKind.Filesystem) mounts[resource.id] else null
        val path = mount?.foldSearchWidth()
        val id = resource.id.foldSearchWidth()
        val details = linkedSetOf<String>()
        identities[resource.key]?.let(details::add)
        for (term in terms) {
            when {
                title.contains(term, true) || kind.contains(term, true) -> continue
                mount != null && path?.contains(term, true) == true -> details.add(mount)
                id.contains(term, true) -> details.add(resource.id)
                else -> return@filter false
            }
        }
        if (details.isNotEmpty()) matchDetails[resource.key] = details.toList()
        true
    }
    val allResources = key(model.sessionId, state.accessDenied) { rememberLazyListState() }
    val listState = if (terms.isEmpty()) allResources else
        key(model.sessionId, state.accessDenied, terms) { rememberLazyListState() }
    fun clearQuery() {
        query = TextFieldValue()
        searchFocus.requestFocus()
    }
    val shortcuts = if (active && showSingleDetail) Modifier.closeTaskDetailOnEscape(::closeDetails)
    else if (active && canSearch) Modifier.searchShortcuts(query.text, ::openSearch, ::clearQuery,
        if (searching) ::closeSearch else null) else Modifier
    val canRefresh = active && model.available && state.phase != PerformancePhase.Connecting
    Column(modifier.then(shortcuts).refreshShortcut(canRefresh, model::retry).fillMaxSize().padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        ScreenHeader(title = stringResource(R.string.manage_monitor_title),
            onBack = if (showSingleDetail) ::closeDetails else if (searching) ::closeSearch else onBack)
        if (!model.available) { EmptyHint(stringResource(R.string.error_capability_missing)); return@Column }
        val sample = state.snapshot
        val healthIssue = when {
            sample?.health?.error != null -> R.string.monitor_sampler_error
            sample?.isStale == true -> R.string.monitor_sample_stale
            else -> null
        }
        val live = state.phase == PerformancePhase.Live && reading != null
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                StatusChip(stringResource(when (state.phase) {
                    PerformancePhase.Live -> if (live) R.string.monitor_live else R.string.monitor_connected
                    PerformancePhase.Connecting -> R.string.monitor_connecting
                    PerformancePhase.Snapshot -> R.string.monitor_snapshot_mode
                    PerformancePhase.Failed -> R.string.monitor_unavailable
                    PerformancePhase.Idle -> R.string.common_loading
                }), tone = if (live) StatusTone.Success else StatusTone.Warning)
            }
            if (canSearch && !searching) IconButton(onClick = ::openSearch) {
                DesktopIcon(DesktopIcons.search, size = 22.dp, contentDescription = stringResource(R.string.common_search))
            }
            FilledTonalIconButton(onClick = model::retry, enabled = canRefresh) {
                DesktopIcon(DesktopIcons.refresh, size = 22.dp, contentDescription = stringResource(R.string.common_refresh))
            }
        }
        if (sample != null) {
            val lastSuccess = sample.lastSampleMillis.takeIf { healthIssue != null }
            val time = lastSuccess ?: IsoInstant.toEpochMillis(sample.timestamp)
            val label = when {
                lastSuccess != null -> R.string.monitor_last_success
                healthIssue != null || state.phase == PerformancePhase.Failed -> R.string.monitor_last_report
                else -> R.string.monitor_sample_time
            }
            Column {
                if (healthIssue != null) Text(stringResource(healthIssue), color = MaterialTheme.colorScheme.error)
                Text(stringResource(label, formatTimestamp(time).orEmpty()), style = MaterialTheme.typography.bodySmall)
            }
        }
        state.problem?.failureMessage()?.let { problem ->
            ActionFeedback(problem, onRetry = if (canRefresh) model::retry else null, onDismiss = model::dismissProblem)
        }
        if (state.accessDenied) {
            EmptyHint(stringResource(R.string.monitor_access_denied))
            return@Column
        }
        if (resources.isEmpty()) {
            if (state.phase == PerformancePhase.Live || state.phase == PerformancePhase.Snapshot)
                EmptyHint(stringResource(R.string.manage_monitor_empty))
            return@Column
        }
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val twoPanes = monitorUsesTwoPanes(maxWidth.value, maxHeight.value, LocalDensity.current.fontScale)
            SideEffect {
                split = twoPanes
                if (twoPanes || current == null) openedResult = false
            }
            val selected = if (twoPanes) current?.takeIf { it in visible } ?: visible.firstOrNull() else singleDetail
            val detailState = key(model.sessionId, selected?.key) { rememberLazyListState() }
            val choose: (PerformanceResource) -> Unit = {
                if (!navigation.open(it.key)) focus.clearFocus()
                openedResult = searching && !twoPanes
                model.select(it)
            }
            Row(Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                if (twoPanes || selected == null) {
                    val listWidth = (280 * LocalDensity.current.fontScale).coerceAtMost(400f).dp
                    Column(if (twoPanes) Modifier.width(listWidth) else Modifier.fillMaxWidth(),
                        verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                        var target by remember(model.sessionId, active, searching, query.text,
                            visible.firstOrNull()?.key, visible.lastOrNull()?.key) { mutableStateOf<String?>(null) }
                        fun enterResults(last: Boolean) {
                            keyboard?.hide()
                            if (!active || visible.isEmpty()) return
                            val index = if (last) visible.lastIndex else 0
                            target = visible[index].key
                            listState.requestScrollToItem(index)
                        }
                        val matchStatus = if (searching && terms.isNotEmpty())
                            stringResource(R.string.monitor_match_count, visible.size, resources.size) else null
                        if (searching) OutlinedTextField(
                            value = query, onValueChange = { query = it },
                            leadingIcon = { SearchMatchIndicator(if (matchStatus == null) 0 else visible.size) },
                            modifier = Modifier.fillMaxWidth().semantics {
                                if (matchStatus != null) stateDescription = matchStatus
                            }.focusRequester(searchFocus).onPreviewKeyEvent { event ->
                                if (event.type != KeyEventType.KeyDown || event.isAltPressed || event.isMetaPressed ||
                                    event.isCtrlPressed || event.isShiftPressed ||
                                    (event.key != Key.DirectionUp && event.key != Key.DirectionDown)
                                ) return@onPreviewKeyEvent false
                                if (event.nativeKeyEvent.repeatCount == 0) enterResults(event.key == Key.DirectionUp)
                                true
                            }, singleLine = true,
                            label = { Text(stringResource(R.string.monitor_search)) },
                            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search, autoCorrectEnabled = false),
                            keyboardActions = KeyboardActions(onSearch = { enterResults(false) }),
                            trailingIcon = searchClearIcon(query.text, onClear = ::clearQuery),
                        )
                        if (visible.isEmpty()) EmptyHint(stringResource(R.string.manage_search_empty))
                        else ResourceList(visible, matchDetails, selected, state, choose, listState, navigation,
                            Modifier.weight(1f).fillMaxWidth(), target, { target = null }, if (searching) ::openSearch else null)
                    }
                }
                selected?.let { PerformanceDetails(it, identities[it.key], state, detailState,
                    Modifier.weight(1f).then(if (twoPanes) Modifier else navigation.detail(it.key, active))) }
            }
        }
    }
}

@Composable
private fun resourceTitle(resource: PerformanceResource): String = when (resource.kind) {
    PerformanceKind.Cpu, PerformanceKind.Memory -> resourceKindLabel(resource)
    else -> resource.name?.takeIf { it.isNotBlank() } ?: resource.id
}

@Composable
private fun resourceKindLabel(resource: PerformanceResource): String = stringResource(when (resource.kind) {
    PerformanceKind.Cpu -> R.string.home_label_cpu
    PerformanceKind.Memory -> R.string.home_label_memory
    PerformanceKind.Filesystem -> R.string.monitor_filesystem
    PerformanceKind.Disk -> R.string.monitor_disk
    PerformanceKind.Network -> R.string.monitor_network
})

@Composable
private fun ResourceList(resources: List<PerformanceResource>, matchDetails: Map<String, List<String>>,
    selected: PerformanceResource?, state: PerformanceState,
    select: (PerformanceResource) -> Unit, listState: LazyListState, navigation: TaskDetailFocus, modifier: Modifier,
    target: String?, onFocused: () -> Unit, returnToSearch: (() -> Unit)?) {
    val reading = state.currentReading
    LazyColumn(modifier, state = listState, verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        items(resources, key = { it.key }) { resource ->
            val request = remember { FocusRequester() }
            // The destination can be offscreen. Wait until its lazy row is composed.
            if (resource.key == target) LaunchedEffect(target) {
                request.requestFocus()
                onFocused()
            }
            val row = navigation.row(resource.key).focusRequester(request).fillMaxWidth().onPreviewKeyEvent { event ->
                if (returnToSearch == null || event.type != KeyEventType.KeyDown || event.isAltPressed ||
                    event.isMetaPressed || event.isCtrlPressed || event.isShiftPressed ||
                    !((event.key == Key.DirectionUp && resource.key == resources.first().key) ||
                        (event.key == Key.DirectionDown && resource.key == resources.last().key))
                ) return@onPreviewKeyEvent false
                if (event.nativeKeyEvent.repeatCount == 0) returnToSearch()
                true
            }
            Card(onClick = { select(resource) }, modifier = row, shape = MaterialTheme.shapes.medium,
                colors = CardDefaults.cardColors(containerColor = if (selected?.key == resource.key) MaterialTheme.colorScheme.secondaryContainer else MaterialTheme.colorScheme.surface)) {
                Column(Modifier.fillMaxWidth().padding(Spacing.md), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                        IconBadge(icon = when (resource.kind) {
                            PerformanceKind.Disk, PerformanceKind.Filesystem -> DesktopIcons.storage
                            PerformanceKind.Network -> DesktopIcons.connections
                            else -> DesktopIcons.monitor
                        })
                        Column(Modifier.weight(1f)) {
                            Text(resourceTitle(resource), style = MaterialTheme.typography.titleMedium)
                            if (resource.kind != PerformanceKind.Cpu && resource.kind != PerformanceKind.Memory) {
                                Text(resourceKindLabel(resource), style = MaterialTheme.typography.labelMedium,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                        }
                        DesktopIcon(DesktopIcons.disclosure, size = 18.dp)
                    }
                    matchDetails[resource.key]?.forEach { detail ->
                        Text(detail, style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                    val value = when (resource.kind) {
                        PerformanceKind.Cpu -> percent(reading?.cpu?.totalPercent)
                        PerformanceKind.Memory -> bytes(reading?.memory?.usedBytes)
                        PerformanceKind.Filesystem -> percent(reading?.filesystems?.firstOrNull { it.id == resource.id }?.validUsage())
                        PerformanceKind.Disk -> rate(reading?.disks?.firstOrNull { it.id == resource.id }?.takeIf { state.info?.capabilities?.diskIo != false }?.readBytesPerSecond)
                        PerformanceKind.Network -> rate(reading?.networks?.firstOrNull { it.id == resource.id }?.receiveBytesPerSecond)
                    }
                    Text(value, style = MaterialTheme.typography.headlineSmall, color = MaterialTheme.colorScheme.primary)
                    val utilization = when (resource.kind) {
                        PerformanceKind.Cpu -> reading?.cpu?.totalPercent.validPercent()
                        PerformanceKind.Memory -> reading?.memory?.let(::memoryPercent)
                        PerformanceKind.Filesystem -> reading?.filesystems?.firstOrNull { it.id == resource.id }?.validUsage()
                        else -> null
                    }
                    if (utilization != null) LinearProgressIndicator(progress = { (utilization / 100).toFloat().coerceIn(0f, 1f) }, modifier = Modifier.fillMaxWidth())
                    val supporting = when (resource.kind) {
                        PerformanceKind.Cpu -> stringResource(R.string.monitor_utilization)
                        PerformanceKind.Memory -> stringResource(R.string.monitor_total) + " " + bytes(reading?.memory?.totalBytes)
                        PerformanceKind.Filesystem -> stringResource(R.string.monitor_available) + " " + bytes(reading?.filesystems?.firstOrNull { it.id == resource.id }?.availableBytes)
                        PerformanceKind.Disk -> stringResource(R.string.monitor_read) + " · " + stringResource(R.string.monitor_write) + " " + rate(reading?.disks?.firstOrNull { it.id == resource.id }?.takeIf { state.info?.capabilities?.diskIo != false }?.writeBytesPerSecond)
                        PerformanceKind.Network -> stringResource(R.string.monitor_receive) + " · " + stringResource(R.string.monitor_send) + " " + rate(reading?.networks?.firstOrNull { it.id == resource.id }?.sendBytesPerSecond)
                    }
                    Text(supporting, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
    }
}

@Composable
private fun PerformanceDetails(resource: PerformanceResource, identity: String?, state: PerformanceState, listState: LazyListState, modifier: Modifier) {
    val info = state.info; val snapshot = state.currentReading
    val rows = metricRows(resource, state)
    val primary: (PerformanceSnapshot) -> Double? = when (resource.kind) {
        PerformanceKind.Cpu -> { sample -> sample.cpu.totalPercent.validPercent() }
        PerformanceKind.Memory -> { sample -> memoryPercent(sample.memory) }
        PerformanceKind.Filesystem -> { sample -> sample.filesystems.firstOrNull { it.id == resource.id }?.validUsage() }
        PerformanceKind.Disk -> { sample -> if (info?.capabilities?.diskIo == false) null else sample.disks.firstOrNull { it.id == resource.id }?.readBytesPerSecond?.toDouble() }
        PerformanceKind.Network -> { sample -> sample.networks.firstOrNull { it.id == resource.id }?.receiveBytesPerSecond?.toDouble() }
    }
    val secondary: ((PerformanceSnapshot) -> Double?)? = when (resource.kind) {
        PerformanceKind.Disk -> { sample -> if (info?.capabilities?.diskIo == false) null else sample.disks.firstOrNull { it.id == resource.id }?.writeBytesPerSecond?.toDouble() }
        PerformanceKind.Network -> { sample -> sample.networks.firstOrNull { it.id == resource.id }?.sendBytesPerSecond?.toDouble() }
        else -> null
    }
    val rateChart = resource.kind == PerformanceKind.Disk || resource.kind == PerformanceKind.Network
    val firstLabel = stringResource(when (resource.kind) { PerformanceKind.Disk -> R.string.monitor_read; PerformanceKind.Network -> R.string.monitor_receive; else -> R.string.monitor_utilization })
    val secondLabel = if (secondary != null) stringResource(if (resource.kind == PerformanceKind.Disk) R.string.monitor_write else R.string.monitor_send) else null
    LazyColumn(modifier, state = listState, verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        item {
            Column {
                Text(resourceTitle(resource), style = MaterialTheme.typography.titleLarge)
                if (identity != null) SelectionContainer {
                    Text(identity, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
        }
        item { key(resource.key) { TrendChart(state.history, primary, secondary, firstLabel, secondLabel, rateChart) } }
        item { SectionCard(title = stringResource(R.string.monitor_details), leading = DesktopIcons.system) {
            rows.forEach { (label, value) ->
                if (label != R.string.monitor_mount || value != identity) MetricRow(stringResource(label), value)
            }
        } }
        if (resource.kind == PerformanceKind.Cpu) {
            if (info?.capabilities?.perLogicalCpu == false || snapshot?.cpu?.perLogicalCpuPercent.isNullOrEmpty()) {
                item { EmptyHint(stringResource(R.string.monitor_per_cpu_unavailable)) }
            } else {
                item { Text(stringResource(R.string.monitor_per_cpu), style = MaterialTheme.typography.titleMedium) }
                items(snapshot!!.cpu.perLogicalCpuPercent.size) { index ->
                    val value = snapshot.cpu.perLogicalCpuPercent[index].validPercent()
                    Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                        MetricRow(stringResource(R.string.monitor_cpu_index, index), percent(value))
                        if (value != null) LinearProgressIndicator(progress = { (value / 100).toFloat() }, modifier = Modifier.fillMaxWidth())
                    }
                }
            }
        }
        if (resource.kind == PerformanceKind.Network) {
            val network = info?.networks?.firstOrNull { it.id == resource.id }
            val addresses = network?.addresses.orEmpty() + state.addresses.filter { it.interfaceName == network?.name }.map { it.address }
            item { SectionCard(title = stringResource(R.string.monitor_addresses), leading = DesktopIcons.system) {
                if (addresses.isEmpty()) EmptyHint(stringResource(R.string.monitor_unknown))
                else addresses.distinct().forEach { address -> SelectionContainer { Text(address) } }
            } }
        }
    }
}

@Composable
private fun metricRows(resource: PerformanceResource, state: PerformanceState): List<Pair<Int, String>> {
    val info = state.info; val snapshot = state.currentReading
    return when (resource.kind) {
        PerformanceKind.Cpu -> {
            val cpu = snapshot?.cpu; val hardware = info?.cpu; val capabilities = info?.capabilities
            listOf(
                R.string.monitor_model to (hardware?.model ?: unknown()),
                R.string.monitor_utilization to percent(cpu?.totalPercent),
                R.string.monitor_cpu_user to percent(cpu?.userPercent), R.string.monitor_cpu_system to percent(cpu?.systemPercent),
                R.string.monitor_cpu_idle to percent(cpu?.idlePercent), R.string.monitor_iowait to percent(cpu?.iowaitPercent?.takeIf { capabilities?.cpuIowait != false }),
                R.string.monitor_frequency to frequency(cpu?.currentFrequencyMHz?.takeIf { capabilities?.cpuFrequency != false }),
                R.string.monitor_base_frequency to frequency(hardware?.baseFrequencyMHz),
                R.string.monitor_process_count to count(cpu?.processCount?.toLong()), R.string.monitor_thread_count to count(cpu?.threadCount?.toLong()),
                R.string.monitor_handles to count(cpu?.handleCount), R.string.home_label_uptime to (snapshot?.let { formatUptime(it.uptimeSeconds) } ?: unknown()),
                R.string.monitor_sockets to count(hardware?.socketCount?.toLong()), R.string.monitor_cores to count(hardware?.physicalCoreCount?.toLong()),
                R.string.monitor_logical_cpu to count(hardware?.logicalProcessorCount?.toLong()),
                R.string.monitor_virtualization to (hardware?.virtualizationEnabled?.let { stringResource(if (it) R.string.monitor_enabled else R.string.monitor_disabled) } ?: unknown()),
                R.string.monitor_l1 to bytes(hardware?.l1CacheBytes), R.string.monitor_l2 to bytes(hardware?.l2CacheBytes), R.string.monitor_l3 to bytes(hardware?.l3CacheBytes),
            )
        }
        PerformanceKind.Memory -> {
            val memory = snapshot?.memory
            listOf(R.string.monitor_utilization to percent(memory?.let(::memoryPercent)),
                R.string.monitor_total to bytes(memory?.totalBytes ?: info?.memory?.totalBytes), R.string.monitor_used to bytes(memory?.usedBytes),
                R.string.monitor_available to bytes(memory?.availableBytes), R.string.monitor_cached to bytes(memory?.cachedBytes),
                R.string.monitor_buffered to bytes(memory?.bufferedBytes), R.string.monitor_swap_used to bytes(memory?.swapUsedBytes),
                R.string.monitor_swap_total to bytes(memory?.swapTotalBytes ?: info?.memory?.swapTotalBytes))
        }
        PerformanceKind.Filesystem -> {
            val identity = info?.filesystems?.firstOrNull { it.id == resource.id }; val current = snapshot?.filesystems?.firstOrNull { it.id == resource.id }
            listOf(R.string.monitor_mount to (identity?.mountPoint ?: unknown()), R.string.monitor_total to bytes(current?.totalBytes),
                R.string.monitor_used to bytes(current?.usedBytes), R.string.monitor_available to bytes(current?.availableBytes), R.string.monitor_utilization to percent(current?.validUsage()))
        }
        PerformanceKind.Disk -> {
            val identity = info?.disks?.firstOrNull { it.id == resource.id }
            val current = snapshot?.disks?.firstOrNull { it.id == resource.id }?.takeIf { info?.capabilities?.diskIo != false }
            val mounts = identity?.filesystemIds.orEmpty().mapNotNull { id -> info?.filesystems?.firstOrNull { it.id == id }?.mountPoint }
            listOf(R.string.monitor_model to (identity?.model ?: unknown()), R.string.monitor_mount to mounts.joinToString("\n").ifEmpty { unknown() },
                R.string.monitor_read to rate(current?.readBytesPerSecond), R.string.monitor_write to rate(current?.writeBytesPerSecond),
                R.string.monitor_read_iops to number(current?.readIops), R.string.monitor_write_iops to number(current?.writeIops),
                R.string.monitor_activity to percent(current?.activityPercent),
                R.string.monitor_queue to number(current?.queueLength?.takeIf { info?.capabilities?.diskQueueLength != false }),
                R.string.monitor_latency to (current?.latencyMs?.takeIf { info?.capabilities?.diskLatency != false }?.let { stringResource(R.string.monitor_milliseconds, it) } ?: unknown()))
        }
        PerformanceKind.Network -> {
            val identity = info?.networks?.firstOrNull { it.id == resource.id }; val current = snapshot?.networks?.firstOrNull { it.id == resource.id }
            val errors = info?.capabilities?.networkErrors != false
            listOf(R.string.monitor_link_speed to (identity?.linkSpeedBitsPerSecond?.let { stringResource(R.string.monitor_mbps, it / 1_000_000.0) } ?: unknown()),
                R.string.monitor_receive to rate(current?.receiveBytesPerSecond), R.string.monitor_send to rate(current?.sendBytesPerSecond),
                R.string.monitor_bytes_received to bytes(current?.bytesReceived), R.string.monitor_bytes_sent to bytes(current?.bytesSent),
                R.string.monitor_packets_received to count(current?.receivePackets), R.string.monitor_packets_sent to count(current?.sendPackets),
                R.string.monitor_receive_errors to count(current?.receiveErrors?.takeIf { errors }), R.string.monitor_send_errors to count(current?.sendErrors?.takeIf { errors }),
                R.string.monitor_receive_dropped to count(current?.receiveDropped?.takeIf { errors }), R.string.monitor_send_dropped to count(current?.sendDropped?.takeIf { errors }))
        }
    }
}

private fun FilesystemUsage.validUsage(): Double? =
    if (totalBytes > 0 && usedBytes in 0..totalBytes) percent.validPercent() else null

private fun memoryPercent(memory: MemoryRealtimeMetrics): Double? = capacityPercent(memory.usedBytes, memory.totalBytes)
@Composable private fun unknown() = stringResource(R.string.monitor_unknown)
@Composable private fun bytes(value: Long?) = formatSize(value) ?: unknown()
@Composable private fun percent(value: Double?) = value.validPercent()?.let { stringResource(R.string.home_value_percent, it) } ?: unknown()
@Composable private fun number(value: Double?) = value?.let { stringResource(R.string.monitor_number, it) } ?: unknown()
@Composable private fun count(value: Long?) = value?.let { stringResource(R.string.monitor_count, it) } ?: unknown()
@Composable private fun rate(value: Long?) = value?.let { stringResource(R.string.monitor_rate, bytes(it)) } ?: unknown()
@Composable private fun frequency(value: Double?) = value?.let { stringResource(R.string.monitor_mhz, it) } ?: unknown()
@Composable private fun MetricRow(label: String, value: String) {
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        Text(label, style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
        SelectionContainer { Text(value, style = MaterialTheme.typography.bodyLarge) }
    }
}

private fun DrawScope.trendDash() = PathEffect.dashPathEffect(floatArrayOf(6.dp.toPx(), 4.dp.toPx()))

@Composable
private fun TrendLegend(label: String, peak: Double?, rateChart: Boolean, color: Color, dashed: Boolean,
    selected: Boolean, onToggle: () -> Unit) {
    val value = if (rateChart) rate(peak?.toLong()) else percent(peak)
    val action = if (peak == null) Modifier else Modifier.toggleable(selected) { onToggle() }
    Row(Modifier.fillMaxWidth().then(action).heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        Canvas(Modifier.size(28.dp, 8.dp)) {
            drawLine(color, Offset(0f, center.y), Offset(size.width, center.y), 2.dp.toPx(),
                pathEffect = if (dashed) trendDash() else null)
        }
        Text(stringResource(R.string.monitor_trend_peak, label, value),
            style = if (selected) MaterialTheme.typography.titleSmall else MaterialTheme.typography.bodyMedium,
            color = if (selected) color else LocalContentColor.current)
    }
}

@Composable
internal fun TrendChart(history: List<PerformanceSnapshot>, primary: (PerformanceSnapshot) -> Double?, secondary: ((PerformanceSnapshot) -> Double?)?,
    firstLabel: String, secondLabel: String?, rateChart: Boolean) {
    val first = trendPoints(history, primary)
    val second = secondary?.let { trendPoints(history, it) }.orEmpty()
    val firstPeak = latestPeak(first)
    val secondPeak = latestPeak(second)
    var inspectSecond by remember(firstPeak != null, secondPeak != null) { mutableStateOf<Boolean?>(null) }
    var cursor by remember { mutableStateOf<Pair<Long, String>?>(null) }
    val selectedIndex = cursor?.let { key ->
        history.indexOfFirst { it.sequence == key.first && it.timestamp == key.second }.takeIf { it >= 0 }
    }
    if (cursor != null && selectedIndex == null) SideEffect { cursor = null }
    val inspected = inspectSecond?.let { if (it) secondPeak else firstPeak }
    val selectAt by rememberUpdatedState<(Float, Boolean) -> Unit> { fraction, toggle ->
        val target = first.maxOf { it.timeMillis } - (1.0 - fraction) * 60_000
        // Later snapshots win ties, including two samples sharing a timestamp.
        val index = first.indices.reversed().minBy { kotlin.math.abs(first[it].timeMillis - target) }
        val key = history[index].sequence to history[index].timestamp
        cursor = if (toggle && cursor == key) null else key
        inspectSecond = null
    }
    val firstColor = MaterialTheme.colorScheme.primary
    val secondColor = MaterialTheme.colorScheme.tertiary
    val grid = MaterialTheme.colorScheme.outlineVariant
    val validSamples = first.indices.count { first[it].value != null || second.getOrNull(it)?.value != null }
    val description = stringResource(R.string.monitor_trend_description, validSamples)
    SectionCard(title = stringResource(R.string.monitor_trend), leading = DesktopIcons.system) {
        if (firstPeak == null && secondPeak == null) EmptyHint(stringResource(R.string.monitor_trend_empty))
        else {
            val ceiling = if (rateChart) maxOf(1.0, firstPeak?.value ?: 0.0, secondPeak?.value ?: 0.0) else 100.0
            TrendLegend(firstLabel, firstPeak?.value, rateChart, firstColor, false, inspectSecond == false) {
                cursor = null
                inspectSecond = if (inspectSecond == false) null else false
            }
            if (secondLabel != null) TrendLegend(secondLabel, secondPeak?.value, rateChart, secondColor, true, inspectSecond == true) {
                cursor = null
                inspectSecond = if (inspectSecond == true) null else true
            }
            if (inspected != null) {
                Text(stringResource(R.string.monitor_sample_time, java.text.DateFormat.getTimeInstance(java.text.DateFormat.MEDIUM).format(java.util.Date(inspected.timeMillis))),
                    style = MaterialTheme.typography.bodySmall)
                if (secondLabel != null) {
                    val other = if (inspectSecond == true) first else second
                    val label = if (inspectSecond == true) firstLabel else secondLabel
                    // Consecutive sequences can share a timestamp. Pair values from the same snapshot.
                    val selected = if (inspectSecond == true) second else first
                    val reading = other.getOrNull(selected.indexOfFirst { it === inspected })?.value
                    val value = if (rateChart) rate(reading?.toLong()) else percent(reading)
                    Text("$label · $value", style = MaterialTheme.typography.bodySmall)
                }
            }
            val scale = if (rateChart) rate(ceiling.toLong()) else percent(ceiling)
            Text(stringResource(R.string.monitor_trend_scale, scale), style = MaterialTheme.typography.labelSmall)
            val latest = first.maxOf { it.timeMillis }
            val readings = if (selectedIndex != null) {
                val time = stringResource(R.string.monitor_sample_time, java.text.DateFormat.getTimeInstance(java.text.DateFormat.MEDIUM)
                    .format(java.util.Date(first[selectedIndex].timeMillis)))
                @Composable fun reading(label: String, value: Double?): String {
                    val text = when {
                        value == null -> stringResource(R.string.monitor_no_reading)
                        rateChart -> rate(value.toLong())
                        else -> percent(value)
                    }
                    return "$label · $text"
                }
                listOfNotNull(time, reading(firstLabel, first[selectedIndex].value),
                    secondLabel?.let { reading(it, second.getOrNull(selectedIndex)?.value) })
            } else emptyList()
            fun select(index: Int?): Boolean {
                cursor = index?.let { history[it].sequence to history[it].timestamp }
                inspectSecond = null
                return true
            }
            val previous = selectedIndex?.minus(1) ?: history.lastIndex
            val next = selectedIndex?.plus(1) ?: 0
            val previousLabel = stringResource(R.string.monitor_previous_sample)
            val nextLabel = stringResource(R.string.monitor_next_sample)
            val clearLabel = stringResource(R.string.monitor_clear_sample)
            Canvas(Modifier.fillMaxWidth().height(140.dp).semantics {
                contentDescription = description
                if (readings.isNotEmpty()) stateDescription = readings.joinToString(" · ")
                customActions = buildList {
                    if (previous >= 0) add(CustomAccessibilityAction(previousLabel) { select(previous) })
                    if (next < history.size) add(CustomAccessibilityAction(nextLabel) { select(next) })
                    if (selectedIndex != null) add(CustomAccessibilityAction(clearLabel) { select(null) })
                }
            }.onPreviewKeyEvent { event ->
                if (event.type != KeyEventType.KeyDown || event.isCtrlPressed || event.isAltPressed ||
                    event.isShiftPressed || event.isMetaPressed) return@onPreviewKeyEvent false
                when (event.key) {
                    Key.DirectionLeft -> select(previous.coerceAtLeast(0))
                    Key.DirectionRight -> select(next.coerceAtMost(history.lastIndex))
                    Key.MoveHome -> select(0)
                    Key.MoveEnd -> select(history.lastIndex)
                    Key.Spacebar -> selectedIndex != null && select(null)
                    else -> false
                }
            }.focusable()
                .pointerInput(Unit) {
                    val inset = 2.dp.toPx()
                    fun fraction(x: Float) = ((x - inset) / (size.width - 2 * inset).coerceAtLeast(1f)).coerceIn(0f, 1f)
                    detectHorizontalDragGestures(onDragStart = { selectAt(fraction(it.x), false) }) { change, _ ->
                        selectAt(fraction(change.position.x), false)
                    }
                }
                .pointerInput(Unit) {
                    val inset = 2.dp.toPx()
                    detectTapGestures { tap ->
                        selectAt(((tap.x - inset) / (size.width - 2 * inset).coerceAtLeast(1f)).coerceIn(0f, 1f), true)
                    }
                }) {
                val radius = 2.dp.toPx().coerceAtMost(size.minDimension / 2)
                val width = size.width - 2 * radius
                val height = size.height - 2 * radius
                repeat(5) { level ->
                    val y = radius + height * level / 4
                    drawLine(grid, Offset(radius, y), Offset(size.width - radius, y))
                }
                fun position(value: TrendPoint) =
                    radius + width * ((value.timeMillis - latest) / 60_000.0 + 1).coerceIn(0.0, 1.0).toFloat()
                fun point(value: TrendPoint): Offset {
                    val ratio = (value.value!! / ceiling).coerceIn(0.0, 1.0)
                    return Offset(position(value), radius + height * (1 - ratio.toFloat()))
                }
                fun series(values: List<TrendPoint>, color: Color, dashed: Boolean) {
                    val stroke = Stroke(2.dp.toPx(), pathEffect = if (dashed) trendDash() else null)
                    trendSegments(values).forEach { segment ->
                        val path = Path()
                        segment.forEachIndexed { index, value ->
                            val at = point(value)
                            if (index == 0) path.moveTo(at.x, at.y) else path.lineTo(at.x, at.y)
                            if (index == segment.lastIndex) drawCircle(color, radius, at)
                        }
                        drawPath(path, color, style = stroke)
                    }
                }
                series(first, firstColor, false)
                series(second, secondColor, true)
                if (selectedIndex != null) {
                    val x = position(first[selectedIndex])
                    drawLine(firstColor, Offset(x, radius), Offset(x, radius + height), 1.dp.toPx())
                    fun mark(value: TrendPoint?, color: Color) {
                        if (value?.value != null) drawCircle(color, radius, point(value), style = Stroke(2.dp.toPx()))
                    }
                    mark(first[selectedIndex], firstColor)
                    mark(second.getOrNull(selectedIndex), secondColor)
                } else if (inspected != null) {
                    val at = point(inspected)
                    val tint = if (inspectSecond == true) secondColor else firstColor
                    drawLine(tint, Offset(at.x, radius), Offset(at.x, radius + height), 1.dp.toPx())
                    drawCircle(tint, radius, at, style = Stroke(2.dp.toPx()))
                }
            }
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                Text(stringResource(R.string.monitor_sixty_seconds), style = MaterialTheme.typography.labelSmall)
                Text(stringResource(R.string.monitor_latest), style = MaterialTheme.typography.labelSmall)
            }
            readings.forEach { Text(it, style = MaterialTheme.typography.bodySmall) }
        }
    }
}
