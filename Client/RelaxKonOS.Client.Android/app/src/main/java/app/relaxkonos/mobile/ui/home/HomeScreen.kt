package app.relaxkonos.mobile.ui.home

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.foundation.rememberScrollState
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.KeyboardArrowUp
import androidx.compose.material3.Icon
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.ui.semantics.onClick
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.Surface
import app.relaxkonos.mobile.ui.common.ApplicationTiles
import app.relaxkonos.mobile.ui.common.CatalogApplication
import app.relaxkonos.mobile.ui.common.mobileApplications
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import app.relaxkonos.mobile.ui.common.appContainer
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.capacityPercent
import app.relaxkonos.mobile.ui.common.validPercent
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.data.RecentOperation
import app.relaxkonos.mobile.data.RecentOperationKind
import app.relaxkonos.mobile.ui.common.ActionFeedback
import app.relaxkonos.mobile.ui.common.ExecutionEligibilityNotice
import app.relaxkonos.mobile.ui.common.IconBadge
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.SectionCard
import app.relaxkonos.mobile.ui.common.collectAsStateValue
import app.relaxkonos.mobile.ui.common.formatSize
import app.relaxkonos.mobile.ui.common.formatTimestamp
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Radius
import app.relaxkonos.mobile.ui.theme.Spacing

/** Server summary and capability-filtered application desktop, using only current-session facts. */
@Composable
fun HomeScreen(
    session: SessionState.Active,
    onOpenHelp: () -> Unit,
    modifier: Modifier = Modifier,
    onOpenRoute: (String) -> Unit = {},
    onSwitchLogin: () -> Unit = {},
    onOpenModule: (String) -> Unit = {},
) {
    val container = appContainer()
    val viewModel: HomeViewModel = viewModel(factory = viewModelFactory {
        initializer { HomeViewModel(container.session, container.system, container.recentOperations) { serviceId ->
            val tunnel = container.loginTunnels.all().firstOrNull { it.serviceId == serviceId }
            if (tunnel != null) "${tunnel.host}:${tunnel.port} → ${tunnel.remoteUrl}"
            else container.managedLogins.hostFor(serviceId)?.displayName
                ?: serviceId.takeIf { it.startsWith("http://") || it.startsWith("https://") }
        } }
    })
    HomeContent(viewModel, session, onOpenHelp, modifier,
        mobileApplications(session.capabilities, session.privilegedOperations,
            app.relaxkonos.mobile.ui.common.rememberServerModuleDirectory(session), onOpenModule, onOpenRoute), onSwitchLogin)
}

@Composable
internal fun HomeContent(
    viewModel: HomeViewModel,
    session: SessionState.Active,
    onOpenHelp: () -> Unit,
    modifier: Modifier = Modifier,
    applications: List<CatalogApplication> = emptyList(),
    onSwitchLogin: () -> Unit = {},
) {
    LaunchedEffect(session) { viewModel.refresh() }
    val current = viewModel.owns(session)
    val snapshot = viewModel.snapshot.takeIf { current }
    val recentOperations = androidx.compose.runtime.key(session.sessionInstanceId) {
        viewModel.recentOperations(session).collectAsStateValue()
    }
    val scroll = rememberScrollState()
    val returnTarget = rememberSaveable(session.sessionInstanceId) { mutableStateOf<String?>(null) }
    Column(
        modifier = modifier.fillMaxSize()
            .onFocusChanged { if (applications.isEmpty() && it.hasFocus) returnTarget.value = null }
            .focusGroup()
            .verticalScroll(scroll).padding(Spacing.lg),
        verticalArrangement = Arrangement.spacedBy(Spacing.lg),
    ) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Spacing.md)) {
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                Text(session.workspaceName, style = MaterialTheme.typography.headlineSmall)
                Text(session.userName, style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            FilledTonalIconButton(onClick = onSwitchLogin) {
                DesktopIcon(DesktopIcons.connections, size = 22.dp,
                    contentDescription = stringResource(R.string.desktop_switch_server))
            }
        }
        viewModel.message?.takeIf { current }?.let { banner ->
            ActionFeedback(banner,
                onRetry = { if (viewModel.owns(session)) viewModel.refresh() },
                onDismiss = { if (viewModel.owns(session)) viewModel.dismissMessage() },
            )
        }
        Surface(shape = RoundedCornerShape(Radius.xl), color = MaterialTheme.colorScheme.secondaryContainer) {
            Column(Modifier.fillMaxWidth().padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(stringResource(R.string.connections_active), style = MaterialTheme.typography.titleMedium)
                        Text(viewModel.connectionDescription(session.serviceId) ?: stringResource(R.string.home_connection_remote),
                            style = MaterialTheme.typography.bodySmall)
                    }
                    FilledTonalIconButton(
                        onClick = { if (viewModel.owns(session)) viewModel.refresh() },
                        enabled = current && !viewModel.loading && viewModel.metricsAvailable,
                    ) {
                        DesktopIcon(DesktopIcons.refresh, size = 20.dp, contentDescription = stringResource(R.string.common_refresh))
                    }
                }
                when {
                    !viewModel.metricsAvailable -> Text(stringResource(R.string.home_metrics_absent), style = MaterialTheme.typography.bodySmall)
                    snapshot == null -> Text(stringResource(if (viewModel.loading) R.string.common_loading else R.string.home_metrics_empty), style = MaterialTheme.typography.bodySmall)
                    else -> {
                        if (viewModel.loading) {
                            Text(
                                stringResource(R.string.home_metrics_refreshing),
                                modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                                style = MaterialTheme.typography.bodySmall,
                            )
                        }
                        if (viewModel.receivedOlderSample && snapshot.healthy) {
                            Text(
                                stringResource(R.string.home_metrics_older),
                                modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                                style = MaterialTheme.typography.bodySmall,
                            )
                        } else if (!snapshot.healthy) {
                            Text(
                                stringResource(if (snapshot.health.error != null) R.string.monitor_sampler_error else R.string.monitor_sample_stale),
                                modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                                color = MaterialTheme.colorScheme.error,
                                style = MaterialTheme.typography.bodySmall,
                            )
                            formatTimestamp(snapshot.lastSampleMillis)?.let { time ->
                                Text(stringResource(R.string.monitor_last_success, time), style = MaterialTheme.typography.bodySmall)
                            }
                        }
                        val unavailable = stringResource(R.string.home_metric_unavailable)
                        val cpu = if (snapshot.healthy) snapshot.cpuPercent.validPercent() else null
                        val memory = if (snapshot.healthy) capacityPercent(snapshot.memoryUsedBytes, snapshot.memoryTotalBytes) else null
                        BoxWithConstraints(Modifier.fillMaxWidth()) {
                            val cpuLabel = stringResource(R.string.home_label_cpu)
                            val memoryLabel = stringResource(R.string.home_label_memory)
                            if (maxWidth < 200.dp * LocalDensity.current.fontScale) {
                                Column(verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                    HomeMetric(cpuLabel, cpu)
                                    HomeMetric(memoryLabel, memory)
                                }
                            } else {
                                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                                    HomeMetric(cpuLabel, cpu, Modifier.weight(1f))
                                    HomeMetric(memoryLabel, memory, Modifier.weight(1f))
                                }
                            }
                        }
                        val disks = snapshot.filesystems
                        if (disks.isNotEmpty()) {
                            val multiple = disks.size > 1
                            val expanded = rememberSaveable(session.sessionInstanceId, multiple) { mutableStateOf(false) }
                            val summary = remember { BringIntoViewRequester() }
                            val reveal = remember { mutableStateOf(false) }
                            if (reveal.value) LaunchedEffect(Unit) {
                                withFrameNanos { }
                                summary.bringIntoView()
                                reveal.value = false
                            }
                            Column(Modifier.fillMaxWidth().bringIntoViewRequester(summary),
                                verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                disks.take(if (expanded.value) disks.size else 1).forEach { disk ->
                                    val percent = if (snapshot.healthy) capacityPercent(disk.usedBytes, disk.totalBytes) else null
                                    val usage = if (percent != null) stringResource(R.string.home_value_used_of_total,
                                        formatSize(disk.usedBytes).orEmpty(), formatSize(disk.totalBytes).orEmpty())
                                    else unavailable
                                    UsageSummary(percent) {
                                        Text(disk.id + " · " + usage, style = MaterialTheme.typography.bodySmall)
                                    }
                                }
                                if (multiple) androidx.compose.material3.TextButton(onClick = {
                                    reveal.value = expanded.value
                                    expanded.value = !expanded.value
                                }) {
                                    Text(if (expanded.value) stringResource(R.string.home_disks_first)
                                        else stringResource(R.string.home_disks_all, disks.size))
                                }
                            }
                        }
                    }
                }
            }
        }
        if (!session.executionEligibility.available) ExecutionEligibilityNotice(
            reason = session.executionEligibility.reason,
            privilegedFilesAvailable = session.executionEligibility.privilegedFilesAvailable)
        // The grid consumes its saved focus on entry. Wait until it has real targets.
        if (applications.isNotEmpty()) {
            ApplicationTiles(applications, scroll = scroll, returnTarget = returnTarget)
        }
        if (recentOperations.isNotEmpty()) {
            SectionCard(title = stringResource(R.string.home_recent_title), leading = DesktopIcons.history) {
                androidx.compose.runtime.key(session.sessionInstanceId) {
                    recentOperations.take(3).forEach { operation ->
                        androidx.compose.runtime.key(operation.id) { RecentOperationRow(operation) }
                    }
                }
            }
        }
        androidx.compose.material3.TextButton(onClick = onOpenHelp, modifier = Modifier.align(Alignment.End)) {
            Text(stringResource(R.string.help_title))
        }
    }
}

/** One recorded operation: what happened, where, and when. */
@Composable
private fun RecentOperationRow(operation: RecentOperation) {
    val expanded = rememberSaveable { mutableStateOf(false) }
    val clipped = remember { mutableStateOf(false) }
    val action = stringResource(if (expanded.value) R.string.common_collapse else R.string.common_expand)
    ListRow(
        title = recentOperationLabel(operation),
        modifier = if (clipped.value) Modifier.semantics { onClick(label = action, action = null) } else Modifier,
        onClick = if (clipped.value) ({ expanded.value = !expanded.value }) else null,
        trailing = if (clipped.value) ({
            Icon(
                if (expanded.value) Icons.Filled.KeyboardArrowUp else Icons.Filled.KeyboardArrowDown,
                contentDescription = null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }) else null,
        subtitle = operation.target,
        supporting = formatTimestamp(operation.atEpochMillis),
        leading = { IconBadge(icon = recentOperationIcon(operation.kind)) },
        subtitleMaxLines = if (expanded.value) Int.MAX_VALUE else 2,
        onSubtitleLayout = { layout ->
            clipped.value = layout.hasVisualOverflow || layout.lineCount > 2
        },
    )
}

/**
 * The glyph for a recorded operation.
 *
 * These are the same marks the file screen offers the action with, so a recorded "rename" is
 * recognisable as the command the user ran.
 */
private fun recentOperationIcon(kind: RecentOperationKind): Int = when (kind) {
    RecentOperationKind.CreateDirectory -> DesktopIcons.newFolder
    RecentOperationKind.Rename -> DesktopIcons.rename
    RecentOperationKind.Delete -> DesktopIcons.delete
    RecentOperationKind.Copy -> DesktopIcons.copy
    RecentOperationKind.Move -> DesktopIcons.move
    RecentOperationKind.Upload -> DesktopIcons.upload
    RecentOperationKind.Download -> DesktopIcons.download
    RecentOperationKind.EndProcess -> DesktopIcons.delete
}

@Composable
private fun recentOperationLabel(operation: RecentOperation): String = stringResource(
    when (operation.kind) {
        RecentOperationKind.CreateDirectory -> R.string.home_recent_create_directory
        RecentOperationKind.Rename -> R.string.home_recent_rename
        RecentOperationKind.Delete -> R.string.home_recent_delete
        RecentOperationKind.Copy -> R.string.home_recent_copy
        RecentOperationKind.Move -> R.string.home_recent_move
        RecentOperationKind.Upload -> R.string.home_recent_upload
        RecentOperationKind.Download -> R.string.home_recent_download
        RecentOperationKind.EndProcess -> R.string.home_recent_end_process
    },
)

@Composable
private fun HomeMetric(label: String, percent: Double?, modifier: Modifier = Modifier) {
    UsageSummary(percent, modifier) {
        Text(label, style = MaterialTheme.typography.labelMedium)
        Text(
            if (percent == null) stringResource(R.string.home_metric_unavailable)
            else stringResource(R.string.home_value_percent, percent),
            style = MaterialTheme.typography.titleMedium,
        )
    }
}

@Composable
private fun UsageSummary(percent: Double?, modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    val fraction = percent?.let { (it / 100).toFloat() }
    Column(modifier.fillMaxWidth().semantics(mergeDescendants = true) {
        if (fraction != null) progressBarRangeInfo = ProgressBarRangeInfo(fraction, 0f..1f)
    }) {
        content()
        if (fraction != null) LinearProgressIndicator(
            progress = { fraction },
            modifier = Modifier.fillMaxWidth().padding(top = Spacing.xs).clearAndSetSemantics { },
            color = MaterialTheme.colorScheme.onSecondaryContainer,
            trackColor = MaterialTheme.colorScheme.onSecondaryContainer.copy(alpha = 0.16f),
            drawStopIndicator = {},
        )
    }
}
