package app.relaxkonos.mobile.ui.manage.components

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.semantics.Role
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.foldSearchWidth
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.common.ClearSearchButton
import app.relaxkonos.mobile.ui.common.FileSearchField
import app.relaxkonos.mobile.ui.common.FileSearchFocus
import app.relaxkonos.mobile.ui.common.PageActionRow
import app.relaxkonos.mobile.ui.common.filterScrollKey
import app.relaxkonos.mobile.ui.common.searchTerms
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionCard
import app.relaxkonos.mobile.ui.common.appContainer
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** Visible/resumed observation and explicit frozen-plan submission; committed references outlive the UI. */
@Composable
internal fun ServerModulesPanel(owner: SessionState.Active, onBack: () -> Unit, modifier: Modifier = Modifier, initialModuleId: String? = null) {
    val container = appContainer()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val scope = rememberCoroutineScope()
    var packages by remember(owner) { mutableStateOf(false) }
    if (packages) {
        ServerModulePackagesPanel(owner, onBack = { packages = false }, modifier)
        return
    }
    var facts by remember(owner) { mutableStateOf<List<ServerModuleFact>?>(null) }
    var status by remember(owner) { mutableStateOf("") }
    var operations by remember(owner) { mutableStateOf("") }
    var revision by remember(owner) { mutableIntStateOf(0) }
    var policyEditing by remember(owner) { mutableStateOf(false) }
    var selected by remember(owner) { mutableStateOf(setOf<String>()) }
    var detail by remember(owner, initialModuleId) { mutableStateOf(initialModuleId) }
    var plan by remember(owner) { mutableStateOf<ServerModulePlan?>(null) }
    var planExpired by remember(owner) { mutableStateOf(false) }
    var busy by remember(owner) { mutableStateOf(false) }
    var actionJob by remember(owner) { mutableStateOf<Job?>(null) }
    LaunchedEffect(plan?.id) {
        planExpired = false
        plan?.let {
            val remaining = java.time.Duration.between(java.time.Instant.now(), java.time.OffsetDateTime.parse(it.expiresAt).toInstant()).toMillis()
            delay(remaining.coerceAtLeast(0)); planExpired = true
        }
    }
    DisposableEffect(owner, lifecycle) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) { actionJob?.cancel(); plan = null; policyEditing = false }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer); actionJob?.cancel() }
    }
    val filters = remember(owner, initialModuleId) { ServerModuleFilters() }
    BackHandler(plan != null || policyEditing) {
        if (plan != null) {
            if (!busy) plan = null
        } else policyEditing = false
    }
    LaunchedEffect(owner, lifecycle, revision) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            facts = null
            while (true) {
                if (!busy && plan == null && !policyEditing) {
                    busy = true
                    try {
                        when (val result = container.serverModules.read(owner)) {
                            is ApiResult.Success -> {
                                facts = result.value
                                selected = selected.intersect(result.value.map { it.id }.toSet())
                                val recovered = container.serverModules.recover(owner, result.value)
                                if (recovered.isNotEmpty()) operations = recovered.joinToString("\n") { original ->
                                    original.operation?.let { operation ->
                                        val policyMatches = original.plan.policy == null || original.plan.moduleIds.all { id -> result.value.singleOrNull { it.id == id }?.effectivePolicy == original.plan.policy }
                                        val matches = original.plan.action in setOf("Wake", "TrySleep", "Stop", "Restart") || policyMatches && result.value.filter { it.effectiveEnabled }.map { it.id }.toSet() == operation.enabledIds.toSet()
                                        "${operation.id} · ${if (operation.state == "Succeeded" && !matches) "module-effective-target-mismatch" else operation.state} · ${operation.problemCode ?: ""}\n" +
                                            operation.moduleResults.joinToString("\n") { "${it.moduleId} · ${it.succeeded} · ${it.problemCode ?: ""}" }
                                    } ?: "${original.plan.id} · module-not-submitted"
                                }
                                status = if (detail != null && result.value.none { it.id == detail }) "module-not-found" else ""
                            }
                            is ApiResult.Problem -> { facts = null; status = result.code }
                            is ApiResult.Transport -> { facts = null; status = "module-state-unavailable" }
                        }
                    } catch (cancelled: CancellationException) { throw cancelled }
                    catch (_: Exception) { facts = null; status = "module-state-unavailable" }
                    finally { busy = false }
                }
                delay(3000)
            }
        }
    }
    fun preview(action: String, strategy: String? = null, grace: Int? = null, targetIds: Set<String> = selected) {
        val snapshot = facts ?: return
        if (busy) return
        busy = true
        actionJob = scope.launch {
            try {
                when (val result = container.serverModules.previewAction(owner, snapshot, targetIds, action, strategy, grace)) {
                    is ApiResult.Success -> plan = result.value
                    is ApiResult.Problem -> status = result.code
                    is ApiResult.Transport -> status = "module-state-unavailable"
                }
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { status = "module-state-unavailable" }
            finally { busy = false }
        }
    }
    if (policyEditing) ServerModulePolicyDialog(
        targets = facts.orEmpty().filter { it.id in selected },
        busy = busy,
        onDismiss = { policyEditing = false },
        onPreview = { strategy, grace ->
            policyEditing = false
            preview("SetResidencyPolicy", strategy, grace)
        },
    )
    plan?.let { review ->
        ServerModuleReviewDialog(review, busy, planExpired, onDismiss = { plan = null }) {
            if (busy || !java.time.Instant.now().isBefore(java.time.OffsetDateTime.parse(review.expiresAt).toInstant())) {
                if (!busy) planExpired = true
            } else {
                busy = true
                actionJob = scope.launch {
                    try {
                        operations = "module-awaiting-reconnection"
                        when (val result = container.serverModules.apply(owner, review)) {
                            is ApiResult.Success -> { operations = "${result.value.id} · ${result.value.state}"; plan = null; selected = emptySet(); revision++ }
                            is ApiResult.Problem -> { status = result.code; plan = null }
                            is ApiResult.Transport -> { status = "module-state-unavailable"; plan = null; revision++ }
                        }
                    } catch (cancelled: CancellationException) { throw cancelled }
                    catch (_: Exception) { status = "module-state-unavailable"; plan = null }
                    finally { busy = false }
                }
            }
        }
    }
    Column(modifier.fillMaxSize().padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        ServerModuleHeader(filters, detail, plan == null && !policyEditing, { detail = null }, onBack)
        key(owner) {
            ServerModuleBrowser(
                rows = facts, busy = busy, selected = selected, detail = detail, filters = filters,
                onDetail = {
                    detail = it
                    if (status == "module-not-found") status = ""
                },
                onSelection = { selected = it; plan = null },
                modifier = Modifier.weight(1f),
                controls = {
                    PageActionRow(
                        refresh = {
                            OutlinedButton(enabled = !busy, onClick = { plan = null; revision++ }) {
                                Text(stringResource(R.string.common_refresh))
                            }
                        },
                        actions = {
                            if (owner.controller) OutlinedButton(enabled = !busy, onClick = { packages = true }) {
                                Text(stringResource(R.string.module_packages_title))
                            }
                        },
                    )
                    if (status.isNotEmpty()) { Text(stringResource(if (status == "module-not-found") R.string.server_modules_not_found else R.string.server_modules_unknown)); Text(status) }
                    if (operations.isNotEmpty()) Text(operations, Modifier.heightIn(max = 120.dp).verticalScroll(rememberScrollState()))
                    facts?.takeIf { it.isNotEmpty() }?.let { rows ->
                        if (rows.any { it.recoveryState == "host-recovery" }) {
                            Text(stringResource(R.string.server_modules_recovery_mode))
                            Button(enabled = !busy && rows.all { "Enable" in it.allowedActions }, onClick = {
                                preview("Enable", targetIds = rows.map { it.id }.toSet())
                            }) { Text(stringResource(R.string.server_modules_restore_all)) }
                        }
                        Text(stringResource(R.string.server_modules_summary, rows.first().serviceId,
                            rows.count { it.effectiveEnabled }, rows.size, rows.count { it.residencyState in setOf("active", "resident") }))
                    }
                },
                actions = { targets ->
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                        OutlinedButton(enabled = !busy && targets.all { "Enable" in it.allowedActions } && targets.any { !it.desiredEnabled }, onClick = { preview("Enable") }) { Text(stringResource(R.string.server_modules_enable)) }
                        OutlinedButton(enabled = !busy && targets.all { "Disable" in it.allowedActions } && targets.any { it.desiredEnabled }, onClick = { preview("Disable") }) { Text(stringResource(R.string.server_modules_disable)) }
                        listOf("Stop" to R.string.module_packages_stop, "Restart" to R.string.module_packages_restart, "Remove" to R.string.module_packages_remove).forEach { (action, label) ->
                            OutlinedButton(enabled = !busy && targets.all { action in it.allowedActions }, onClick = { preview(action) }) { Text(stringResource(label)) }
                        }
                        OutlinedButton(enabled = !busy && targets.all { "Wake" in it.allowedActions }, onClick = { preview("Wake") }) { Text(stringResource(R.string.server_modules_wake)) }
                        OutlinedButton(enabled = !busy && targets.all { "TrySleep" in it.allowedActions }, onClick = { preview("TrySleep") }) { Text(stringResource(R.string.server_modules_sleep)) }
                        OutlinedButton(enabled = !busy && targets.all { "SetResidencyPolicy" in it.allowedActions }, onClick = {
                            policyEditing = true
                        }) { Text(stringResource(R.string.server_modules_policy)) }
                    }
                },
            )
        }
    }
}

internal class ServerModuleFilters {
    var query by mutableStateOf("")
    var pending by mutableStateOf(false)
}

@Composable
internal fun ServerModuleHeader(
    filters: ServerModuleFilters, detail: String?, enabled: Boolean,
    closeDetail: () -> Unit, onBack: () -> Unit,
) {
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    fun back() {
        if (!enabled) return
        when {
            detail != null -> closeDetail()
            filters.query.isNotEmpty() -> {
                keyboard?.hide()
                focus.clearFocus()
                filters.query = ""
            }
            filters.pending -> filters.pending = false
            else -> onBack()
        }
    }
    BackHandler(enabled && (detail != null || filters.query.isNotEmpty() || filters.pending), ::back)
    ScreenHeader(stringResource(R.string.server_modules_title), onBack = ::back)
}

@Composable
internal fun ServerModuleBrowser(
    rows: List<ServerModuleFact>?,
    busy: Boolean,
    selected: Set<String>,
    detail: String?,
    onDetail: (String?) -> Unit,
    onSelection: (Set<String>) -> Unit,
    modifier: Modifier = Modifier,
    controls: @Composable () -> Unit,
    actions: @Composable (List<ServerModuleFact>) -> Unit,
    filters: ServerModuleFilters,
) {
    val query = filters.query
    val pending = filters.pending
    val search = remember { FileSearchFocus() }
    val terms = remember(query) { searchTerms(query.foldSearchWidth()) }
    val matches = rows.orEmpty().filter { row ->
        val id = row.id.foldSearchWidth()
        (!pending || row.restartRequired) && terms.all { id.contains(it, ignoreCase = true) }
    }
    fun filter(value: String) {
        filters.query = value
        onDetail(null)
    }
    val currentDetail = detail?.takeIf { id -> matches.any { it.id == id } }
    val catalog = rememberScrollState()
    val filtered = pending || terms.isNotEmpty()
    val filterKey = remember(terms) { terms.filterScrollKey() }
    val results = if (filtered) key(filterKey, pending) { rememberScrollState() } else catalog
    val keys = if (rows.isNullOrEmpty()) modifier else search.shortcuts(modifier, query, ::filter)
    Column(Modifier.imePadding().then(keys), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        if (!rows.isNullOrEmpty()) {
            FileSearchField(query, ::filter, stringResource(R.string.server_modules_search),
                Modifier.fillMaxWidth(), search = search)
        }
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val wide = maxWidth >= 720.dp
            val scroll = if (!wide && currentDetail != null) key(currentDetail) { rememberScrollState() } else results
            Row(horizontalArrangement = Arrangement.spacedBy(Spacing.md)) {
                Column(Modifier.weight(1f).verticalScroll(scroll), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) catalog@{
                    controls()
                    if (rows == null) return@catalog
                    if (rows.isEmpty()) {
                        Text(stringResource(R.string.server_modules_empty))
                        return@catalog
                    }
                    Row(Modifier.fillMaxWidth().toggleable(pending, role = Role.Switch) {
                        filters.pending = it
                        onDetail(null)
                    }, verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                        Switch(checked = pending, onCheckedChange = null)
                        Text(stringResource(R.string.server_modules_pending), Modifier.padding(start = Spacing.sm))
                    }
                    val targets = rows.filter { it.id in selected }
                    if (targets.isNotEmpty()) {
                        Text(stringResource(R.string.server_modules_selected, targets.joinToString { it.id }),
                            style = MaterialTheme.typography.titleSmall)
                        if (targets.size == selected.size) actions(targets)
                    }
                    if (matches.isEmpty()) {
                        Text(stringResource(R.string.server_modules_no_matches))
                        ClearSearchButton { refocus ->
                            filters.pending = false
                            search.clear(refocus, ::filter)
                        }
                    }
                    for (row in matches) {
                        if (!wide && currentDetail != null && row.id != currentDetail) continue
                        key(row.id) {
                            SectionCard(title = row.id) {
                                Row {
                                    Checkbox(checked = row.id in selected, enabled = !busy && row.allowedActions.isNotEmpty(),
                                        onCheckedChange = { onSelection(if (it) selected + row.id else selected - row.id) })
                                    TextButton(onClick = { onDetail(row.id) }) { Text(stringResource(R.string.server_modules_details)) }
                                }
                                if (!wide) ServerModuleFacts(row, currentDetail != null)
                            }
                        }
                    }
                }
                if (wide) {
                    val current = if (detail == null) matches.firstOrNull() else matches.firstOrNull { it.id == detail }
                    if (current != null) key(current.id) {
                        Column(Modifier.weight(1f).verticalScroll(rememberScrollState())) {
                            SectionCard(title = current.id) { ServerModuleFacts(current, true) }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun strategyLabel(strategy: String) = when (strategy) {
    "KeepLoaded" -> stringResource(R.string.server_modules_strategy_keep_loaded)
    "IdleDelayed" -> stringResource(R.string.server_modules_strategy_idle_delayed)
    "ReleaseOnLogout" -> stringResource(R.string.server_modules_strategy_release_on_logout)
    else -> strategy
}

@Composable
private fun policyLabel(policy: ServerModuleResidencyPolicy): String {
    val label = strategyLabel(policy.strategy)
    return stringResource(R.string.server_modules_delay, label, policy.idleGraceSeconds)
}

@Composable
internal fun ServerModuleFacts(row: ServerModuleFact, detailed: Boolean) {
    val enabled = stringResource(R.string.server_modules_enabled)
    val disabled = stringResource(R.string.server_modules_disabled)
    val summary = mutableListOf(if (row.effectiveEnabled) enabled else disabled)
    if (row.desiredEnabled != row.effectiveEnabled) {
        summary += stringResource(R.string.server_modules_target, if (row.desiredEnabled) enabled else disabled)
    }
    if (row.restartRequired) summary += stringResource(R.string.server_modules_restart_needed)
    Text(summary.joinToString(" · "))
    row.installedVersion?.let { Text(stringResource(R.string.server_modules_version, it)) }
    row.residencyState?.let {
        val state = when (it) {
            "active" -> stringResource(R.string.server_modules_active)
            "resident" -> stringResource(R.string.server_modules_resident)
            else -> it
        }
        Text(stringResource(R.string.server_modules_state, state))
    }
    if (!detailed) return
    row.activeLeases?.let { Text(stringResource(R.string.server_modules_leases, it)) }
    val current = row.effectivePolicy?.let { policyLabel(it) } ?: row.strategy?.let { strategyLabel(it) }
    current?.let { Text(stringResource(R.string.server_modules_current_policy, it)) }
    row.desiredPolicy?.let {
        val target = policyLabel(it)
        if (target != current) Text(stringResource(R.string.server_modules_target_policy, target))
    }
    if (row.requires.isNotEmpty()) Text(stringResource(R.string.server_modules_requires, row.requires.joinToString()))
    if (row.requiredBy.isNotEmpty()) Text(stringResource(R.string.server_modules_required_by, row.requiredBy.joinToString()))
    row.blockedBy?.takeIf { it.isNotBlank() }?.let { Text(it) }
    row.failure?.takeIf { it.isNotBlank() }?.let { Text(it) }
    if (row.recoveryState != "none") Text(stringResource(R.string.server_modules_recovery, row.recoveryState))
    row.observedAt?.let { Text(stringResource(R.string.server_modules_observed, it)) }
    row.lastUsedAt?.let { Text(stringResource(R.string.server_modules_used, it)) }
    row.lastReleasedAt?.let { Text(stringResource(R.string.server_modules_released, it)) }
    row.lastWakeMilliseconds?.let { Text(stringResource(R.string.server_modules_wake_time, it.toString())) }
    row.deniedActions.forEach { Text(it) }
}

@Composable
internal fun ServerModulePolicyDialog(
    targets: List<ServerModuleFact>,
    busy: Boolean,
    onDismiss: () -> Unit,
    onPreview: (String, Int) -> Unit,
) {
    val policies = targets.map { it.desiredPolicy }.distinct()
    val mixed = policies.size > 1
    val initial = policies.singleOrNull()
    var strategy by remember(targets) { mutableStateOf(initial?.strategy ?: if (mixed) "" else "IdleDelayed") }
    var grace by remember(targets) { mutableStateOf(initial?.idleGraceSeconds?.toString() ?: if (mixed) "" else "300") }
    val seconds = grace.toIntOrNull()?.takeIf { it in 0..604800 }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_modules_policy)) },
        text = {
            Column(Modifier.heightIn(max = 400.dp).verticalScroll(rememberScrollState())) {
                Text(stringResource(R.string.server_modules_selected, targets.joinToString { it.id }))
                if (mixed) Text(stringResource(R.string.server_modules_mixed_policy))
                Column(Modifier.selectableGroup()) {
                    listOf(
                        "KeepLoaded" to R.string.server_modules_strategy_keep_loaded,
                        "IdleDelayed" to R.string.server_modules_strategy_idle_delayed,
                        "ReleaseOnLogout" to R.string.server_modules_strategy_release_on_logout,
                    ).forEach { (value, label) ->
                        val selected = strategy == value
                        Row(
                            Modifier.fillMaxWidth().heightIn(min = 48.dp)
                                .selectable(selected, role = Role.RadioButton) { strategy = value },
                            verticalAlignment = androidx.compose.ui.Alignment.CenterVertically,
                        ) {
                            RadioButton(selected, onClick = null, modifier = Modifier.padding(horizontal = Spacing.sm))
                            Text(stringResource(label))
                        }
                    }
                }
                OutlinedTextField(
                    value = grace,
                    onValueChange = { grace = it },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    label = { Text(stringResource(R.string.server_modules_grace)) },
                    isError = seconds == null && grace.isNotEmpty(),
                    supportingText = { Text(stringResource(R.string.server_modules_grace_range)) },
                )
            }
        },
        confirmButton = {
            TextButton(enabled = !busy && targets.isNotEmpty() && strategy.isNotEmpty() && seconds != null,
                onClick = { seconds?.let { onPreview(strategy, it) } }) {
                Text(stringResource(R.string.server_modules_policy_preview))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.common_cancel)) } },
    )
}

@Composable
internal fun ServerModuleReviewDialog(
    review: ServerModulePlan,
    busy: Boolean,
    expired: Boolean,
    onDismiss: () -> Unit,
    onConfirm: () -> Unit,
) {
    val action = when (review.action) {
        "Enable" -> R.string.server_modules_apply_enable
        "Disable" -> R.string.server_modules_apply_disable
        "Wake" -> R.string.server_modules_apply_wake
        "TrySleep" -> R.string.server_modules_sleep
        "Stop" -> R.string.module_packages_stop
        "Restart" -> R.string.module_packages_restart
        "Remove" -> R.string.module_packages_remove
        "SetResidencyPolicy" -> R.string.server_modules_apply_policy
        else -> null
    }
    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text(stringResource(R.string.server_modules_review)) },
        text = {
            Column(Modifier.heightIn(max = 460.dp).verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(stringResource(R.string.server_modules_service, review.serviceId))
                Text(stringResource(R.string.server_modules_selected, review.moduleIds.joinToString()))
                if (review.action == "Remove") Text(stringResource(R.string.module_packages_remove_note))
                review.policy?.let { Text(policyLabel(it)) }
                if (review.added.isNotEmpty()) Text(stringResource(R.string.server_modules_added, review.added.joinToString()))
                if (review.removed.isNotEmpty()) Text(stringResource(R.string.server_modules_removed, review.removed.joinToString()))
                if (review.restartRequired) Text(stringResource(R.string.server_modules_restart_note))
                if (action == null) Text(stringResource(R.string.server_modules_blocked, review.action))
                review.blockers.forEach {
                    Text(stringResource(R.string.server_modules_blocked, it), color = MaterialTheme.colorScheme.error)
                }
                ModulePlanExpiry(review.expiresAt, expired)
            }
        },
        confirmButton = {
            Button(enabled = action != null && !busy && !expired && review.blockers.isEmpty(), onClick = onConfirm) {
                Text(stringResource(action ?: R.string.server_modules_confirm))
            }
        },
        dismissButton = {
            TextButton(enabled = !busy, onClick = onDismiss) { Text(stringResource(R.string.common_cancel)) }
        },
    )
}

@Composable
internal fun ModulePlanExpiry(expiresAt: String, expired: Boolean) {
    if (expired) {
        Text(stringResource(R.string.server_modules_expired), color = MaterialTheme.colorScheme.error)
    } else {
        val expiry = java.time.OffsetDateTime.parse(expiresAt).atZoneSameInstant(java.time.ZoneId.systemDefault())
        Text(stringResource(R.string.server_modules_expires,
            expiry.format(java.time.format.DateTimeFormatter.ofLocalizedDateTime(java.time.format.FormatStyle.MEDIUM))))
    }
}
