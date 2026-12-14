package app.relaxkonos.mobile.ui.more

import app.relaxkonos.mobile.core.foldSearchWidth
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.ui.Alignment
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.error
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.ui.unit.dp
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.*

private class HostSettingsOwnerKey(private val owner: SessionState.Active) {
    override fun equals(other: Any?) = other is HostSettingsOwnerKey && other.owner === owner
    override fun hashCode() = System.identityHashCode(owner)
}
@Composable
fun HostSettingsScreen(onBack: (() -> Unit)?, onSystemBack: (() -> Unit)?, modifier: Modifier = Modifier, onOpenServerHttps: () -> Unit = {},
    active: Boolean = true) {
    val container = appContainer(); val owner = container.activeSession ?: return
    val scope = rememberCoroutineScope()
    val editor = remember(HostSettingsOwnerKey(owner),scope) { HostSettingsEditor(owner,container.hostSettings,{container.activeSession === owner},scope,container.elevationAnswers) }
    HostSettingsPresentation(editor, active, onBack, onSystemBack, onOpenServerHttps, modifier)
}

@Composable
internal fun HostSettingsPresentation(editor: HostSettingsEditor, active: Boolean, onBack: (() -> Unit)?, onSystemBack: (() -> Unit)?,
    onOpenServerHttps: () -> Unit, modifier: Modifier = Modifier) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(editor) { onDispose { editor.close() } }
    DisposableEffect(editor,lifecycle,active) {
        fun update() = editor.lifecycle(active && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED))
        val observer = LifecycleEventObserver { _,_ -> update() }
        lifecycle.addObserver(observer); update()
        onDispose { lifecycle.removeObserver(observer); editor.lifecycle(false) }
    }
    val guard = LocalSettingsNavigationGuard.current
    DisposableEffect(guard, editor, active) {
        if (active) guard?.host = editor
        onDispose { if (guard?.host === editor) guard.host = null }
    }
    BackHandler(active && onSystemBack != null) { onSystemBack?.let { editor.leave(it) } }
    if (active) HostSettingsContent(editor, onBack, onOpenServerHttps, modifier)
}

@Composable
internal fun HostSettingsContent(editor: HostSettingsEditor, onBack: (() -> Unit)?,
    onOpenServerHttps: () -> Unit, modifier: Modifier = Modifier) {
    val owner = editor.owner
    Column(modifier.fillMaxSize().imePadding().verticalScroll(rememberScrollState()).padding(Spacing.lg),verticalArrangement=Arrangement.spacedBy(Spacing.md)) {
        ScreenHeader(stringResource(R.string.host_settings_title), onBack = onBack?.let { { editor.leave(it) } })
        Text(stringResource(R.string.host_settings_scope),style=MaterialTheme.typography.bodySmall)
        Text(owner.serviceId,style=MaterialTheme.typography.bodySmall)
        if (ServerCapabilities.CERTIFICATES in owner.capabilities) {
            OutlinedButton(onClick = { editor.leave(onOpenServerHttps) }, enabled = !editor.busy) { Text(stringResource(R.string.server_https_title)) }
        }
        FlowRow(horizontalArrangement=Arrangement.spacedBy(Spacing.sm)) {
            HostSettingKind.entries.forEach { kind -> FilterChip(selected=kind == editor.kind,onClick={editor.select(kind)},enabled=!editor.busy&&!editor.dirty,
                label={Text(stringResource(kind.label()))}) }
        }
        OperationMessageDialog(editor.error?.takeUnless { editor.busy }?.let { stringResource(it) },
            eventKey = editor.feedbackVersion)
        editor.references.filter { it.unresolved }.forEach { ref ->
            Text(stringResource(R.string.host_settings_pending), color = MaterialTheme.colorScheme.error)
            HostOperationCard(editor, ref)
        }
        RefreshProgressIndicator(visible = editor.busy)
        when(editor.kind) {
            HostSettingKind.Time -> editor.time?.let { facts ->
                val deviceZone = remember { java.util.TimeZone.getDefault().id }
                val offsetAt = IsoInstant.toEpochMillis(facts.observedAt)
                val locale = androidx.compose.ui.platform.LocalConfiguration.current.locales[0]
                val observed = remember(facts.zoneId, offsetAt, locale) {
                    HostTimeZoneChoices.observedLabel(facts.zoneId, offsetAt, locale)
                }
                SectionCard(stringResource(R.string.host_settings_current)) {
                    KeyValueRow(stringResource(R.string.host_settings_zone), facts.zoneId)
                    KeyValueRow(stringResource(R.string.host_settings_zone_offset), HostTimeZoneChoices.offsetLabel(facts.zoneId,offsetAt) ?: "—")
                    KeyValueRow(stringResource(R.string.host_settings_effect_label), stringResource(effectLabel(facts.effectiveState)))
                    KeyValueRow(stringResource(R.string.host_settings_observed), observed ?: "—")
                }
                SectionCard(stringResource(R.string.host_settings_zone), subtitle=stringResource(R.string.host_settings_zones,facts.zones.size)) {
                    var browsing by remember { mutableStateOf(false) }
                    val choices = remember(facts.zones, facts.zoneId, deviceZone, editor.value, offsetAt) {
                        HostTimeZoneChoices.suggestions(offsetAt, facts.zones, editor.value, facts.zoneId, deviceZone)
                    }
                    HostZoneField(editor.value, editor.value in facts.zones, choices.isNotEmpty(), !editor.busy) {
                        editor.value = it
                    }
                    // Typing is the shortcut, not the only way in: knowing that Shanghai lives under
                    // Asia, or that the list runs to hundreds of IDs, is not something to ask of the user.
                    TextButton(onClick={browsing=true},enabled=!editor.busy) { Text(stringResource(R.string.host_settings_zone_browse)) }
                    // A bounded list rather than one row per match: the host ships hundreds of IDs, and
                    // laying the first twelve of them out inline pushed the plan actions off the page.
                    val featured = editor.value.isBlank()
                    val matches = remember(facts.zones, editor.value, offsetAt) {
                        HostTimeZoneChoices.matchCount(offsetAt, facts.zones, editor.value)
                    }
                    if (choices.isNotEmpty()) {
                        Text(stringResource(if(featured) R.string.host_settings_zone_featured else R.string.host_settings_zone_matches,matches),style=MaterialTheme.typography.titleSmall)
                        LazyColumn(Modifier.fillMaxWidth().heightIn(max=264.dp)) {
                            itemsIndexed(choices,key={_,zone -> zone}) { index,zone ->
                                if(index>0) HorizontalDivider(color=MaterialTheme.colorScheme.outlineVariant.copy(alpha=0.5f))
                                TimeZoneRow(zone,facts.zoneId,deviceZone,editor.value,offsetAt,!editor.busy) { editor.value=zone }
                            }
                        }
                        if(matches>choices.size) Text(stringResource(R.string.host_settings_zone_matches_limited,choices.size),style=MaterialTheme.typography.bodySmall)
                    }
                    if(browsing) HostTimeZonePicker(facts.zones,facts.zoneId,deviceZone,editor.value,offsetAt,!editor.busy,
                        { editor.value=it; browsing=false },{ browsing=false })
                }
            }
            HostSettingKind.Identity -> editor.identity?.let { facts ->
                KeyValueRow(stringResource(R.string.host_settings_current),facts.name)
                if (facts.pendingName != facts.name) KeyValueRow(stringResource(R.string.host_settings_pending_name), facts.pendingName)
                KeyValueRow(stringResource(R.string.host_settings_observed),formatTimestamp(IsoInstant.toEpochMillis(facts.observedAt)).orEmpty())
                Text(stringResource(R.string.host_settings_effect,stringResource(effectLabel(facts.effectiveState))))
                HostNameField(editor.value, facts.maximumLength, !editor.busy) { editor.value = it }
            }
            HostSettingKind.Environment -> {
                Text(stringResource(R.string.host_settings_environment_note),style=MaterialTheme.typography.bodySmall)
                if (!owner.serverPlatform.equals("windows",true) && editor.environmentAuthorizationRequired && !editor.busy) {
                    Text(stringResource(R.string.host_settings_environment_authorization_required),color=MaterialTheme.colorScheme.error)
                    Button(onClick={editor.load()},enabled=!editor.dirty) { Text(stringResource(R.string.host_settings_environment_retry)) }
                }
                val windows = owner.serverPlatform.equals("windows", true)
                val loaded = if (windows) editor.windowsEnvironments.isNotEmpty() else editor.environment != null
                var query by remember(owner, loaded) { mutableStateOf("") }
                if (loaded) EnvironmentSearch(
                    query,
                    canClearOnBack = !editor.busy && !editor.dirty && !editor.environmentEditing && editor.plan == null,
                ) { query = it }
                if (windows) {
                    listOf(HostEnvironmentScope.HostUser, HostEnvironmentScope.HostMachine).forEach { targetScope ->
                        WindowsEnvironmentGroup(editor, targetScope, query)
                    }
                } else {
                    editor.environment?.let { facts ->
                        Text(facts.target.resourceId, style = MaterialTheme.typography.bodySmall)
                        Text(stringResource(R.string.host_settings_effect, stringResource(effectLabel(facts.effectiveState))))
                        KeyValueRow(stringResource(R.string.host_settings_observed),
                            formatTimestamp(IsoInstant.toEpochMillis(facts.observedAt)).orEmpty())
                        LinuxEnvironmentRows(facts.variables, query, !editor.busy && !editor.dirty && !editor.environmentEditing) {
                            editor.beginEnvironmentEdit(editor.environmentScope, it)
                        }
                    }
                }

            }
        }
        PageActionRow(refresh = {
                TextButton(onClick={editor.load()},enabled=!editor.busy&&!editor.dirty) { ActionLabel(R.string.common_refresh) }
        }, actions = {
            TextButton(onClick={editor.discard()},enabled=!editor.busy&&editor.dirty) { Text(stringResource(R.string.host_settings_discard)) }
            if (editor.kind != HostSettingKind.Environment)
                Button(onClick={editor.preview()},enabled=editor.canPreview) { Text(stringResource(R.string.host_settings_preview)) }
        })
        val history = editor.references.filter { !it.unresolved && it.kind == editor.kind }.take(20)
        if (history.isNotEmpty()) Text(stringResource(R.string.host_settings_history), style = MaterialTheme.typography.titleMedium)
        history.forEach { HostOperationCard(editor, it) }
    }
    if (editor.environmentEditing && editor.resumed && editor.plan == null) {
        val invalidEntry = remember(editor.environmentScope, editor.name, editor.delete) { mutableStateOf<String?>(null) }
        SettingsReview(
            title=stringResource(if(editor.environmentScope == HostEnvironmentScope.HostUser) R.string.host_settings_user else R.string.host_settings_machine),
            confirm=stringResource(R.string.host_settings_preview), onDismiss={if(!editor.busy) editor.discard()},
            onConfirm=editor::preview, confirmEnabled=editor.canPreview && invalidEntry.value == null, dismissEnabled=!editor.busy
        ) {
            val windows = owner.serverPlatform.equals("windows", true)
            EnvironmentField(editor.name, isName = true, windows = windows, enabled = !editor.busy,
                readOnly = editor.existingVariable || invalidEntry.value != null) { editor.name = it }
            if (editor.delete) {
                Text(stringResource(R.string.host_settings_delete))
                Text(editor.name)
            } else {
                if(editor.name.equals("PATH",ignoreCase=editor.environment?.caseSensitiveNames == false)) {
                    key(editor.name,editor.environmentScope) { EnvironmentPathList(editor.value, requireNotNull(editor.environment).pathSeparator, !editor.busy, invalidEntry) { editor.value=it } }
                } else {
                    EnvironmentField(editor.value, isName = false, windows = windows, enabled = !editor.busy) {
                        editor.value = it
                    }
                }
                if(owner.serverPlatform.equals("windows",true)) {
                CheckboxOption(editor.expand, stringResource(R.string.host_settings_expand), !editor.busy) { editor.expand = it }
                Text(stringResource(R.string.host_settings_expand_hint),style=MaterialTheme.typography.bodySmall)
                }
                if(!owner.serverPlatform.equals("windows",true) && editor.existingVariable) {
                    CheckboxOption(editor.delete, stringResource(R.string.host_settings_delete), !editor.busy && invalidEntry.value == null) { editor.delete = it }
                }
            }
            if(editor.delete && !owner.serverPlatform.equals("windows",true)) {
                TextButton(onClick={editor.delete=false},enabled=!editor.busy) { Text(stringResource(R.string.common_edit)) }
            }
            if(editor.busy) WaitingBar(Modifier.fillMaxWidth())
        }
    }
    editor.plan?.let { plan ->
        HostPlanReview(plan, editor.kind, editor.busy, editor::dismissPlan, editor::apply)
    }
    editor.rollbackReview?.let { review -> SettingsReview(stringResource(R.string.host_settings_rollback),stringResource(R.string.host_settings_rollback),editor::dismissRollback,editor::rollback) {
        Text(stringResource(review.first.kind.label()), style = MaterialTheme.typography.titleMedium)
        HostOperationDetails(review.first, review.second)
        Text(stringResource(R.string.host_settings_rollback_note))
    } }
    if(editor.leaveReview) SettingsReview(stringResource(R.string.host_settings_discard),stringResource(R.string.host_settings_discard),editor::dismissLeave,editor::confirmLeave) { Text(stringResource(R.string.host_settings_leave)) }
}
@Composable
private fun HostOperationCard(editor: HostSettingsEditor, ref: HostSettingsReference) {
    val op = editor.operations[ref.id]
    SectionCard(stringResource(ref.kind.label())) {
        HostOperationDetails(ref, op)
        FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            TextButton(onClick = { editor.query(ref) }, enabled = !editor.busy) {
                Text(stringResource(R.string.host_settings_query))
            }
            if (!ref.unresolved && op?.state == "applied" && op.observedRevision != null) {
                TextButton(
                    onClick = { editor.reviewRollback(ref) },
                    enabled = !editor.busy && editor.owner.privilegedOperations && editor.references.none { it.unresolved },
                ) { Text(stringResource(R.string.host_settings_rollback)) }
            }
        }
    }
}

@Composable
private fun HostOperationDetails(ref: HostSettingsReference, op: HostSettingsOperation?) {
    if (op != null && !(ref.unresolved && op.terminal)) {
        Text(stringResource(stateLabel(op.state)), style = MaterialTheme.typography.titleSmall)
        formatTimestamp(IsoInstant.toEpochMillis(op.updatedAt))?.let {
            KeyValueRow(stringResource(R.string.host_settings_updated), it)
        }
        KeyValueRow(stringResource(R.string.host_settings_effect_label), stringResource(effectLabel(op.effectiveState)))
    }
    KeyValueRow(stringResource(R.string.host_settings_target), ref.target.resourceId)
    KeyValueRow(stringResource(R.string.host_settings_operation_id), ref.id)
}

@Composable
internal fun HostPlanReview(
    plan: HostSettingsPlan,
    kind: HostSettingKind,
    busy: Boolean,
    onDismiss: () -> Unit,
    onApply: () -> Unit,
) {
    val expiry = remember(plan.expiresAt) { plan.expiryMillis() }
    var expired by remember(plan.id, expiry) { mutableStateOf(expiry <= System.currentTimeMillis()) }
    LaunchedEffect(plan.id, expiry) {
        while (!expired) {
            val remaining = expiry - System.currentTimeMillis()
            if (remaining <= 0) expired = true else delay(remaining.coerceAtMost(30_000L))
        }
    }
    SettingsReview(
        title = stringResource(R.string.host_settings_preview),
        confirm = stringResource(R.string.host_settings_apply),
        onDismiss = onDismiss,
        onConfirm = {
            if (expiry <= System.currentTimeMillis()) expired = true
            else if (!busy) onApply()
        },
        confirmEnabled = !expired && !busy,
        dismissEnabled = !busy,
    ) {
        if (expired) {
            Text(stringResource(R.string.host_settings_review_expired), color = MaterialTheme.colorScheme.error)
        } else {
            val localTime = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.MEDIUM)
                .format(java.util.Date(expiry))
            Text(stringResource(R.string.host_settings_plan_expiry, localTime))
        }
        KeyValueRow(stringResource(R.string.host_settings_target), plan.target.resourceId)
        KeyValueRow(stringResource(R.string.host_settings_effect_label), stringResource(effectLabel(plan.effectiveState)))
        if (kind == HostSettingKind.Environment) Text(stringResource(R.string.host_settings_review_note))
        plan.differences.forEach { diff ->
            Text(if (kind == HostSettingKind.Environment) diff.settingId else stringResource(kind.label()),
                style = MaterialTheme.typography.titleSmall)
            if (kind == HostSettingKind.Environment) {
                Text(stringResource(when {
                    diff.after == null -> R.string.common_delete
                    diff.before == null -> R.string.host_settings_path_new
                    else -> R.string.host_settings_replace_value
                }))
            } else {
                KeyValueRow(stringResource(R.string.host_settings_current), diff.before ?: "—")
                KeyValueRow(stringResource(R.string.host_settings_after), diff.after ?: "—")
            }
        }
    }
}

@Composable
private fun SettingsReview(title:String,confirm:String,onDismiss:()->Unit,onConfirm:()->Unit,confirmEnabled:Boolean=true,dismissEnabled:Boolean=true,content:@Composable ColumnScope.()->Unit) {
    Dialog(onDismissRequest={if(dismissEnabled) onDismiss()},properties=DialogProperties(usePlatformDefaultWidth=false)) {
        BoxWithConstraints(Modifier.imePadding().padding(Spacing.md)) {
            Surface(Modifier.widthIn(max=560.dp).fillMaxWidth().heightIn(max=maxHeight * 0.85f),shape=MaterialTheme.shapes.large) {
                Column(Modifier.padding(Spacing.lg),verticalArrangement=Arrangement.spacedBy(Spacing.md)) {
                    Text(title,style=MaterialTheme.typography.titleLarge)
                    Column(Modifier.weight(1f,fill=false).verticalScroll(rememberScrollState()),verticalArrangement=Arrangement.spacedBy(Spacing.sm),content=content)
                    FlowRow(Modifier.fillMaxWidth(),horizontalArrangement=Arrangement.spacedBy(Spacing.sm,androidx.compose.ui.Alignment.End)) {
                        TextButton(onClick=onDismiss,enabled=dismissEnabled) { Text(stringResource(R.string.common_cancel)) }
                        Button(onClick=onConfirm,enabled=confirmEnabled) { Text(confirm) }
                    }
                }
            }
        }
    }
}
/**
 * The whole supported-ID list as a picker, opened from the field rather than typed into it.
 *
 * The field's own filter answers "I already know the ID"; it is no answer to "which ID do I want",
 * which is the question actually being asked when a host clock is wrong. So the picker lists
 * everything the host offers, grouped by area and searchable in place, with the same offset labels
 * and the same two markers as the inline list — a row reads the same in both.
 */
@Composable
internal fun HostTimeZonePicker(zones: List<String>, hostZone: String, deviceZone: String, current: String,
    offsetAt: Long?, enabled: Boolean, onSelect: (String) -> Unit, onDismiss: () -> Unit, modifier: Modifier = Modifier) {
    var input by remember { mutableStateOf(TextFieldValue()) }
    val query = input.text
    Dialog(onDismissRequest=onDismiss,properties=DialogProperties(usePlatformDefaultWidth=false)) {
        BoxWithConstraints(modifier.imePadding().padding(Spacing.sm)) {
            val compact = maxHeight < 360.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
            val title = stringResource(R.string.host_settings_zone_picker_title)
            Surface(
                Modifier.widthIn(max = 560.dp).fillMaxWidth()
                    .heightIn(max = if (compact) maxHeight else maxHeight * 0.85f)
                    .semantics { paneTitle = title },
                shape = MaterialTheme.shapes.large,
            ) {
                val field = remember { FocusRequester() }
                val keyboard = LocalSoftwareKeyboardController.current
                val focus = LocalFocusManager.current
                fun clearSearch() {
                    input = TextFieldValue()
                    field.requestFocus()
                }
                BackHandler(enabled && query.isNotEmpty()) {
                    keyboard?.hide()
                    focus.clearFocus()
                    input = TextFieldValue()
                }
                val shortcuts = if (enabled) Modifier.searchShortcuts(query, focus = {
                    field.requestFocus()
                    input = input.copy(selection = TextRange(0, query.length), composition = null)
                }, clear = ::clearSearch) else Modifier
                Column(
                    shortcuts.padding(if (compact) Spacing.sm else Spacing.lg),
                    verticalArrangement = Arrangement.spacedBy(if (compact) Spacing.xs else Spacing.md),
                ) {
                    if (!compact) Text(title, style = MaterialTheme.typography.titleLarge)
                    Row(Modifier.fillMaxWidth(), verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                        OutlinedTextField(
                            input, { if (it.text.length <= 256) input = it },
                            label = { Text(stringResource(R.string.host_settings_zone_picker_search), maxLines = 1, overflow = TextOverflow.Ellipsis) },
                            singleLine = true, enabled = enabled, modifier = Modifier.weight(1f).focusRequester(field),
                            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                            keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
                            trailingIcon = searchClearIcon(query, enabled, ::clearSearch),
                        )
                        if (compact) TextButton(onClick = onDismiss) {
                            Text(stringResource(R.string.common_cancel))
                        }
                    }
                    val directory = rememberLazyListState()
                    val showDirectory = query.isBlank()
                    val listState = if (showDirectory) directory else key(query) { rememberLazyListState() }
                    val regions = remember(zones) { HostTimeZoneChoices.regions(zones) }
                    val matches = remember(zones, query, offsetAt) { HostTimeZoneChoices.matches(offsetAt, zones, query) }
                    if (showDirectory && !compact) {
                        Text(stringResource(R.string.host_settings_zone_picker_all, zones.size), style = MaterialTheme.typography.bodySmall)
                    }
                    key(showDirectory) {
                        LazyColumn(Modifier.fillMaxWidth().weight(1f,fill=false), state = listState) {
                            if (!showDirectory && matches.isEmpty()) {
                                item { EmptyHint(stringResource(R.string.host_settings_zone_no_match)) }
                            }
                            if(showDirectory) regions.forEach { region ->
                                item(key="area-"+region.area) {
                                    // The heading is the ID's own first segment, so it can be trusted to
                                    // describe the rows under it.
                                    Text(stringResource(regionLabel(region.area)),style=MaterialTheme.typography.titleSmall,
                                        modifier=Modifier.padding(top=Spacing.sm,bottom=Spacing.xs))
                                }
                                items(region.zones,key={it}) { zone ->
                                    TimeZoneRow(zone,hostZone,deviceZone,current,offsetAt,enabled) { onSelect(zone) }
                                }
                            } else items(matches,key={it}) { zone ->
                                TimeZoneRow(zone,hostZone,deviceZone,current,offsetAt,enabled) { onSelect(zone) }
                            }
                        }
                    }
                    if (!compact) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                        TextButton(onClick=onDismiss) { Text(stringResource(R.string.common_cancel)) }
                    }
                }
            }
        }
    }
}

/**
 * One time-zone row, shared by the field's filter and the picker.
 *
 * The offset and the two markers are what turn a bare ID into a decision, and a second copy of this
 * row would be the thing that drifts the next time either list changes.
 */
@Composable
private fun TimeZoneRow(zone: String, hostZone: String, deviceZone: String, current: String, offsetAt: Long?,
    enabled: Boolean, onSelect: () -> Unit) {
    ListRow(title=zone,selected=zone==current,
        supporting=listOfNotNull(HostTimeZoneChoices.offsetLabel(zone,offsetAt),
            stringResource(R.string.host_settings_zone_current).takeIf { zone==hostZone },
            stringResource(R.string.host_settings_zone_device).takeIf { zone==deviceZone }).joinToString(" · "),
        trailing={ RadioButton(selected=zone==current,onClick=null,enabled=enabled) },
        onClick={ if(enabled) onSelect() })
}

/** The heading of a picker group; anything this build does not know is grouped rather than dropped. */
private fun regionLabel(area: String) = when(area) {
    "Africa" -> R.string.host_settings_zone_region_africa
    "America" -> R.string.host_settings_zone_region_america
    "Antarctica" -> R.string.host_settings_zone_region_antarctica
    "Arctic" -> R.string.host_settings_zone_region_arctic
    "Asia" -> R.string.host_settings_zone_region_asia
    "Atlantic" -> R.string.host_settings_zone_region_atlantic
    "Australia" -> R.string.host_settings_zone_region_australia
    "Europe" -> R.string.host_settings_zone_region_europe
    "Indian" -> R.string.host_settings_zone_region_indian
    "Pacific" -> R.string.host_settings_zone_region_pacific
    "Etc" -> R.string.host_settings_zone_region_etc
    else -> R.string.host_settings_zone_region_other
}
private fun HostSettingKind.label() = when(this) { HostSettingKind.Time -> R.string.host_settings_time; HostSettingKind.Identity -> R.string.host_settings_identity; HostSettingKind.Environment -> R.string.host_settings_environment }
private fun effectLabel(value:String) = when(value) { "immediate" -> R.string.host_settings_immediate; "newProcess" -> R.string.host_settings_new_process; "newLogin" -> R.string.host_settings_new_login; "serviceRestart" -> R.string.host_settings_service_restart; "hostRestart" -> R.string.host_settings_host_restart; else -> R.string.host_settings_unknown }
private fun stateLabel(value:String) = when(value) { "prepared" -> R.string.host_settings_prepared; "applying" -> R.string.host_settings_applying; "applied" -> R.string.host_settings_applied; "failed" -> R.string.host_settings_failed; "partiallyApplied" -> R.string.host_settings_partial; "unknown" -> R.string.host_settings_unknown; "awaitingConfirmation" -> R.string.host_settings_awaiting; "rolledBack" -> R.string.host_settings_rolled_back; "recoveryRequired" -> R.string.host_settings_recovery; else -> R.string.host_settings_unknown }

@Composable
internal fun HostNameField(value: String, maximum: Int, enabled: Boolean, onChange: (String) -> Unit) {
    val problem = when {
        HostSettingsRules.hostname(value, maximum) -> null
        value.isBlank() -> stringResource(R.string.host_settings_hostname_required)
        value.length > maximum -> stringResource(R.string.host_settings_hostname_length, value.length, maximum)
        value.startsWith('-') || value.endsWith('-') -> stringResource(R.string.host_settings_hostname_hyphen)
        value.all { it in '0'..'9' } -> stringResource(R.string.host_settings_hostname_numeric)
        else -> stringResource(R.string.host_settings_hostname_rule)
    }
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        label = { Text(stringResource(R.string.host_settings_hostname)) },
        enabled = enabled,
        singleLine = true,
        isError = problem != null,
        supportingText = { Text(problem ?: stringResource(R.string.host_settings_hostname_count, value.length, maximum)) },
        modifier = Modifier.fillMaxWidth().semantics { if (problem != null) error(problem) },
    )
}

@Composable
internal fun HostZoneField(value: String, exact: Boolean, hasChoices: Boolean, enabled: Boolean, onChange: (String) -> Unit) {
    val searching = value.isNotBlank() && !exact
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        label = { Text(stringResource(R.string.host_settings_zone)) },
        enabled = enabled,
        singleLine = true,
        isError = searching && !hasChoices,
        supportingText = if (!searching) null else {{
            Text(stringResource(if (hasChoices) R.string.host_settings_zone_pick_match
                else R.string.host_settings_zone_unsupported))
        }},
        trailingIcon = if (value.isEmpty()) null else {{
            IconButton(onClick = { onChange("") }, enabled = enabled) {
                Icon(Icons.Filled.Close, contentDescription = stringResource(R.string.host_settings_zone_clear))
            }
        }},
        modifier = Modifier.fillMaxWidth(),
    )
}

@Composable
internal fun EnvironmentField(
    text: String,
    isName: Boolean,
    windows: Boolean,
    enabled: Boolean,
    readOnly: Boolean = false,
    onChange: (String) -> Unit,
) {
    val problem = when {
        isName && text.length > HostSettingsRules.NameLimit -> R.string.host_settings_name_length
        isName && text.isNotEmpty() && !HostSettingsRules.environmentName(text, windows) ->
            if (windows) R.string.host_settings_windows_name_rule else R.string.host_settings_linux_name_rule
        !isName && text.length > HostSettingsRules.ValueLimit -> R.string.host_settings_value_length
        !isName && !HostSettingsRules.environmentValue(text) -> R.string.host_settings_value_invalid
        else -> null
    }
    OutlinedTextField(
        value = text,
        onValueChange = onChange,
        readOnly = readOnly,
        singleLine = isName,
        enabled = enabled,
        minLines = if (isName) 1 else 6,
        maxLines = if (isName) 1 else 12,
        label = { Text(stringResource(if (isName) R.string.host_settings_variable else R.string.host_settings_value)) },
        isError = problem != null,
        supportingText = if (problem == null) null else {{ Text(stringResource(problem)) }},
        modifier = Modifier.fillMaxWidth(),
    )
}

@Composable
private fun EnvironmentChoice(
    selected: Boolean,
    enabled: Boolean,
    onSelect: () -> Unit,
    content: @Composable RowScope.() -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val foreground = if (selected) colors.onSecondaryContainer else colors.onSurface
    Row(
        Modifier.fillMaxWidth().heightIn(min = 48.dp)
            .background(if (selected) colors.secondaryContainer else colors.surface)
            .selectable(selected, enabled, Role.RadioButton, onClick = onSelect)
            .padding(Spacing.sm),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        RadioButton(selected, onClick = null, enabled = enabled,
            colors = RadioButtonDefaults.colors(selectedColor = foreground))
        CompositionLocalProvider(LocalContentColor provides foreground) { content() }
    }
}

@Composable
internal fun EnvironmentPathList(
    value: String,
    separator: String,
    enabled: Boolean,
    invalidEntry: MutableState<String?>,
    onValueChange: (String) -> Unit,
) {
    val draft = invalidEntry.value
    val canChangeList = enabled && draft == null
    var selected by remember { mutableIntStateOf(-1) }
    val entryFocus = remember { FocusRequester() }
    val entries = value.split(separator)
    val listState = androidx.compose.foundation.lazy.rememberLazyListState()
    fun update(next: List<String>, index: Int) {
        val raw = next.joinToString(separator)
        if (raw.length <= HostSettingsRules.ValueLimit) {
            selected = index.coerceAtMost(next.lastIndex)
            onValueChange(raw)
        }
    }
    var focusEntry by remember { mutableStateOf(false) }
    LaunchedEffect(focusEntry, selected, entries.size) {
        if (focusEntry) {
            focusEntry = false
            if (enabled && selected in entries.indices) entryFocus.requestFocus()
        }
        if (selected in entries.indices) listState.animateScrollToItem(selected)
    }
    val hasSelection = selected in entries.indices
    Text(stringResource(R.string.host_settings_path_entries), style=MaterialTheme.typography.titleSmall)
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val wide = maxWidth >= 600.dp
        val actions: @Composable () -> Unit = {
            TextButton(onClick = {
                focusEntry = true
                update(entries + "", entries.size)
            }, enabled = canChangeList && value.length + separator.length <= HostSettingsRules.ValueLimit) {
                Text(stringResource(R.string.host_settings_path_new))
            }
            TextButton(onClick={entryFocus.requestFocus()},enabled=enabled && hasSelection) { Text(stringResource(R.string.common_edit)) }
            TextButton(
                onClick = {
                    val next = entries.filterIndexed { index, _ -> index != selected }
                    update(next.ifEmpty { listOf("") }, selected)
                },
                enabled = canChangeList && hasSelection && value.isNotEmpty(),
            ) { ActionLabel(R.string.common_delete) }
            TextButton(onClick={
                val next=entries.toMutableList(); val index=selected
                java.util.Collections.swap(next,index,index-1); update(next,index-1)
            },enabled=canChangeList && hasSelection && selected>0) { Text(stringResource(R.string.host_settings_path_up)) }
            TextButton(onClick={
                val next=entries.toMutableList(); val index=selected
                java.util.Collections.swap(next,index,index+1); update(next,index+1)
            },enabled=canChangeList && hasSelection && selected<entries.lastIndex) { Text(stringResource(R.string.host_settings_path_down)) }
        }
        Column(verticalArrangement=Arrangement.spacedBy(Spacing.sm)) {
            Row(horizontalArrangement=Arrangement.spacedBy(Spacing.sm)) {
                LazyColumn(Modifier.weight(1f).heightIn(max=320.dp).selectableGroup(),state=listState) {
                    itemsIndexed(entries) { index, entry ->
                        EnvironmentChoice(selected == index, canChangeList, { selected = index }) {
                            Text(entry.ifEmpty { stringResource(R.string.host_settings_path_empty) },
                                style = MaterialTheme.typography.bodyMedium)
                        }
                    }
                }
                if(wide) Column(content={actions()})
            }
            if(!wide) FlowRow(horizontalArrangement=Arrangement.spacedBy(Spacing.sm),content={actions()})
            val current = entries.getOrNull(selected).orEmpty()
            val remaining = HostSettingsRules.ValueLimit - (value.length - current.length)
            val problem = when {
                draft == null -> null
                draft.contains(separator) -> stringResource(R.string.host_settings_path_separator, separator)
                else -> stringResource(R.string.host_settings_path_too_long)
            }
            val hint = problem ?: if (entries.any { it.isEmpty() })
                stringResource(R.string.host_settings_path_empty_warning) else null
            OutlinedTextField(
                value = draft ?: current,
                onValueChange = { text ->
                    if (hasSelection) {
                        if (text.contains(separator) || text.length > remaining) {
                            invalidEntry.value = text
                        } else {
                            invalidEntry.value = null
                            val next = entries.toMutableList()
                            next[selected] = text
                            update(next, selected)
                        }
                    }
                },
                enabled = enabled && hasSelection,
                label = {
                    Text(if (hasSelection) stringResource(R.string.host_settings_path_position, selected + 1, entries.size)
                        else stringResource(R.string.host_settings_path_select))
                },
                isError = problem != null,
                maxLines = 5,
                supportingText = if (hint == null) null else {{ Text(hint) }},
                modifier = Modifier.fillMaxWidth().focusRequester(entryFocus)
                    .semantics { if (problem != null) error(problem) },
            )
            if (draft != null) {
                TextButton(enabled = enabled, onClick = {
                    invalidEntry.value = null
                    focusEntry = true
                }) { Text(stringResource(R.string.host_settings_path_revert)) }
            }
        }
    }
}

@Composable
internal fun EnvironmentSearch(query: String, canClearOnBack: Boolean, onQuery: (String) -> Unit) {
    val manager = LocalFocusManager.current
    val focus = remember { FileSearchFocus() }
    BackHandler(enabled = canClearOnBack && query.isNotEmpty()) {
        manager.clearFocus()
        focus.clear(refocus = false, onQuery = onQuery)
    }
    FileSearchField(query, onQuery, stringResource(R.string.host_settings_variable_filter),
        focus.shortcuts(Modifier.fillMaxWidth(), query, onQuery), search = focus)
}

@Composable
private fun matchingVariables(variables: List<HostEnvironmentVariable>, query: String) =
    remember(variables, query) {
        val terms = searchTerms(query.foldSearchWidth())
        if (terms.isEmpty()) variables else variables.filter { variable ->
            val name = variable.name.foldSearchWidth()
            terms.all { name.contains(it, ignoreCase = true) }
        }
    }

@Composable
private fun EnvironmentCount(count: Int, query: String) {
    Text(if (count == 0 && query.isNotBlank()) stringResource(R.string.host_settings_variable_no_matches)
        else stringResource(R.string.host_settings_variable_count, count), style = MaterialTheme.typography.bodySmall)
}

@Composable
private fun environmentValueLabel(variable: HostEnvironmentVariable): String = when {
    variable.masked || variable.rawValue == null -> stringResource(R.string.host_settings_masked)
    variable.rawValue.isEmpty() -> stringResource(R.string.host_settings_empty_value)
    else -> variable.rawValue
}

@Composable
internal fun LinuxEnvironmentRows(variables: List<HostEnvironmentVariable>, query: String, enabled: Boolean,
    onEdit: (HostEnvironmentVariable?) -> Unit) {
    val matches = matchingVariables(variables, query)
    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        TextButton(enabled = enabled, onClick = { onEdit(null) }) { Text(stringResource(R.string.host_settings_path_new)) }
        Box(Modifier.heightIn(min = 48.dp), contentAlignment = Alignment.CenterStart) {
            EnvironmentCount(matches.size, query)
        }
    }
    val state = rememberFileListState("environment", query)
    LazyColumn(Modifier.fillMaxWidth().heightIn(max = 360.dp), state = state) {
        items(matches, key = { it.name }) { variable ->
            var expanded by remember(variable) { mutableStateOf(false) }
            var overflow by remember(variable) { mutableStateOf(false) }
            val preview = variable.expandedPreview?.takeIf { !variable.masked && it != variable.rawValue }
            Column(Modifier.fillMaxWidth().padding(vertical = Spacing.xs)) {
                TextButton(enabled = enabled && !variable.masked && variable.rawValue != null,
                    onClick = { onEdit(variable) }) { Text(variable.name) }
                if (variable.warnings.isNotEmpty()) {
                    Text(stringResource(R.string.host_settings_warning), style = MaterialTheme.typography.bodySmall)
                }
                val raw = environmentValueLabel(variable)
                Text(raw, style = MaterialTheme.typography.bodySmall,
                    maxLines = if (expanded) Int.MAX_VALUE else 2, overflow = TextOverflow.Ellipsis,
                    onTextLayout = { if (!expanded) overflow = it.hasVisualOverflow })
                if (expanded && preview != null) {
                    Text(stringResource(R.string.host_settings_expanded, preview), style = MaterialTheme.typography.bodySmall)
                }
                if (expanded || overflow || preview != null) {
                    TextButton(onClick = { expanded = !expanded }) {
                        Text(stringResource(if (expanded) R.string.common_collapse else R.string.common_expand))
                    }
                }
            }
        }
    }
}

@Composable
internal fun WindowsEnvironmentRows(variables: List<HostEnvironmentVariable>, query: String, enabled: Boolean,
    onEdit: (HostEnvironmentVariable?, Boolean) -> Unit) {
    val matches = matchingVariables(variables, query)
    var selectedName by remember { mutableStateOf<String?>(null) }
    val selected = matches.firstOrNull { it.name == selectedName }
    LaunchedEffect(selected) { if (selected == null) selectedName = null }
    if (query.isNotBlank()) EnvironmentCount(matches.size, query)
    val state = rememberFileListState("environment", query)
    LazyColumn(Modifier.fillMaxWidth().heightIn(max = 280.dp).selectableGroup(), state = state) {
        itemsIndexed(matches,key={_,variable -> variable.name}) { _,variable ->
            EnvironmentChoice(selectedName == variable.name, enabled, { selectedName = variable.name }) {
                if (selectedName == variable.name) {
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                        Text(variable.name, style = MaterialTheme.typography.titleSmall)
                        Text(environmentValueLabel(variable), style = MaterialTheme.typography.bodySmall,
                            maxLines = 3, overflow = TextOverflow.Ellipsis)
                        if (!variable.masked) variable.expandedPreview?.takeIf { it != variable.rawValue }?.let {
                            Text(stringResource(R.string.host_settings_expanded, it), style = MaterialTheme.typography.bodySmall,
                                maxLines = 3, overflow = TextOverflow.Ellipsis)
                        }
                        if (variable.warnings.isNotEmpty()) {
                            Text(stringResource(R.string.host_settings_warning), style = MaterialTheme.typography.bodySmall)
                        }
                    }
                } else {
                    Text(variable.name, Modifier.weight(0.4f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(environmentValueLabel(variable), Modifier.weight(0.6f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }
    FlowRow(horizontalArrangement=Arrangement.spacedBy(Spacing.sm)) {
        TextButton(onClick={onEdit(null, false)},enabled=enabled) { Text(stringResource(R.string.host_settings_path_new)) }
        TextButton(onClick={onEdit(selected, false)},enabled=enabled && selected!=null && selected.rawValue!=null) { Text(stringResource(R.string.common_edit)) }
        TextButton(onClick={onEdit(selected, true)},enabled=enabled && selected!=null) { ActionLabel(R.string.common_delete) }
    }
}

@Composable
private fun WindowsEnvironmentGroup(editor: HostSettingsEditor, targetScope: HostEnvironmentScope, query: String) {
    val facts = editor.windowsEnvironments[targetScope]
    val enabled = !editor.busy && !editor.dirty && !editor.environmentEditing
    SectionCard(stringResource(if(targetScope==HostEnvironmentScope.HostUser) R.string.host_settings_user else R.string.host_settings_machine)) {
        if (facts != null) {
            key(targetScope, facts.revision) {
                WindowsEnvironmentRows(facts.variables, query, enabled) { variable, delete ->
                    editor.beginEnvironmentEdit(targetScope, variable, delete)
                }
            }
        } else if(targetScope in editor.environmentAuthorizationScopes) {
            Text(stringResource(R.string.host_settings_environment_authorization_required),color=MaterialTheme.colorScheme.error)
            TextButton(onClick=editor::load,enabled=enabled) { Text(stringResource(R.string.host_settings_environment_retry)) }
        } else if(!editor.busy) {
            Text(stringResource(R.string.host_settings_unavailable))
        }
    }
}
