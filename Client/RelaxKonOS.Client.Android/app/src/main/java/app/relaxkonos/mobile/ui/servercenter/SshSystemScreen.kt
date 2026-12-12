package app.relaxkonos.mobile.ui.servercenter

import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.viewmodel.compose.viewModel
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.capacityPercent
import app.relaxkonos.mobile.ui.common.validPercent
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.servercenter.SshSystemSnapshot
import app.relaxkonos.mobile.ui.common.KeyValueRow
import app.relaxkonos.mobile.ui.common.MetricTile
import app.relaxkonos.mobile.ui.common.SectionCard
import app.relaxkonos.mobile.ui.common.StatusChip
import app.relaxkonos.mobile.ui.common.StatusTone
import app.relaxkonos.mobile.ui.common.formatSize
import app.relaxkonos.mobile.ui.common.formatUptime
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
fun SshSystemScreen(hostId: String, onExit: () -> Unit, modifier: Modifier = Modifier) {
    val model: SshSystemViewModel = viewModel(key = "ssh-system-$hostId")
    val state by model.state.collectAsStateWithLifecycle()
    val host = (LocalContext.current.applicationContext as RelaxKonApplication)
        .container.serverCenter.hosts().firstOrNull { it.hostId == hostId }
    // 工作区里唯一一处主机切换入口。放在系统页：文件、终端与部署页各自在讲自己的事，
    // 「我在哪台主机上、换一台」是对这台主机的总览，与这里的资源状态同源。
    var switcherOpen by remember(hostId) { mutableStateOf(false) }
    LaunchedEffect(hostId) { model.refresh(hostId) }
    val snapshot = state.snapshot
    Column(modifier.fillMaxSize()) {
    Column(
        Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()).padding(Spacing.lg),
        verticalArrangement = Arrangement.spacedBy(Spacing.md),
    ) {
        SectionCard(
            title = host?.displayName ?: hostId,
            subtitle = host?.let { "${it.sshUserName}@${it.sshHost}:${it.sshPort}" },
            leading = DesktopIcons.host,
            trailing = {
                TextButton(onClick = { switcherOpen = true }) {
                    Text(stringResource(R.string.server_center_switch_host))
                }
            },
        ) {
            StatusChip(
                text = stringResource(R.string.server_center_current_host),
                tone = StatusTone.Primary,
            )
        }
        SectionCard(
            title = stringResource(R.string.ssh_workspace_system),
            subtitle = stringResource(R.string.ssh_workspace_system_subtitle, host?.displayName ?: hostId),
            leading = DesktopIcons.system,
            trailing = {
                IconButton(onClick = { model.refresh(hostId) }, enabled = !state.loading) {
                    DesktopIcon(DesktopIcons.refresh, contentDescription = stringResource(R.string.common_refresh))
                }
            },
        ) {
            when {
                state.loading && snapshot == null -> CircularProgressIndicator()
                snapshot != null -> {
                    SystemMetrics(snapshot)
                    if (state.problem) Text(stringResource(R.string.ssh_workspace_system_unavailable), color = MaterialTheme.colorScheme.error)
                }
                state.problem -> Text(stringResource(R.string.ssh_workspace_system_unavailable), color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
        OutlinedButton(onClick = onExit, modifier = Modifier.fillMaxWidth().padding(horizontal = Spacing.lg, vertical = Spacing.sm)) {
            Text(stringResource(R.string.ssh_workspace_exit))
        }
    }
    if (switcherOpen) {
        SshHostSwitcherDialog(currentHostId = hostId, onDismiss = { switcherOpen = false })
    }
}

@Composable
private fun CapacityTile(label: String, used: Long, total: Long, modifier: Modifier = Modifier) {
    val usage = capacityPercent(used, total)
    MetricTile(
        label = label,
        value = usage?.let { stringResource(R.string.home_value_percent, it) }
            ?: stringResource(R.string.ssh_workspace_metric_unavailable),
        supporting = usage?.let {
            stringResource(R.string.home_value_used_of_total, formatSize(used).orEmpty(), formatSize(total).orEmpty())
        },
        progress = usage?.let { (it / 100).toFloat() },
        modifier = modifier,
    )
}

@Composable
internal fun SystemMetrics(snapshot: SshSystemSnapshot) {
    val cpu = snapshot.cpuPercent.validPercent()
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val stacked = maxWidth < 260.dp * LocalDensity.current.fontScale
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            maxItemsInEachRow = if (stacked) 1 else 2,
            horizontalArrangement = Arrangement.spacedBy(Spacing.lg),
            verticalArrangement = Arrangement.spacedBy(Spacing.md),
        ) {
            MetricTile(
                label = stringResource(R.string.home_label_cpu),
                value = cpu?.let { stringResource(R.string.home_value_percent, it) }
                    ?: stringResource(R.string.ssh_workspace_metric_unavailable),
                progress = cpu?.let { (it / 100).toFloat() },
                modifier = Modifier.weight(1f),
            )
            CapacityTile(stringResource(R.string.home_label_memory), snapshot.memoryUsedBytes,
                snapshot.memoryTotalBytes, Modifier.weight(1f))
        }
    }
    snapshot.disks.forEach { disk ->
        CapacityTile(stringResource(R.string.ssh_workspace_system_disk, disk.name),
            disk.usedBytes, disk.totalBytes, Modifier.fillMaxWidth())
    }
    KeyValueRow(stringResource(R.string.home_label_uptime), formatUptime(snapshot.uptimeSeconds))
    if (snapshot.system.isNotBlank()) KeyValueRow(stringResource(R.string.ssh_workspace_system_platform), snapshot.system)
}
