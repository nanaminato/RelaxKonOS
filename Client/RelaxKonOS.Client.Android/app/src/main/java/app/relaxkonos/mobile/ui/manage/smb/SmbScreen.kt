package app.relaxkonos.mobile.ui.manage.smb

import androidx.compose.runtime.saveable.rememberSaveable
import androidx.activity.compose.BackHandler
import kotlinx.coroutines.launch
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.BorderStroke
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.manage.components.ComponentDependencyAction
import app.relaxkonos.mobile.ui.manage.operations.*
import app.relaxkonos.mobile.ui.nav.Routes
import app.relaxkonos.mobile.ui.theme.Spacing
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import java.text.DateFormat
import java.util.Date

private class SmbLeaveReview(val draft: SmbDraft, val editor: Any, val action: () -> Unit)

@OptIn(ExperimentalLayoutApi::class)
@Composable fun SmbScreen(onBack: () -> Unit, modifier: Modifier = Modifier, onOpenComponents: () -> Unit = {}) {
    val container = appContainer()
    val model: SmbViewModel = viewModel(factory = viewModelFactory {
        initializer { SmbViewModel(container.session, container.smb, container.installations, container.operationIndex, container.elevationAnswers) }
    })
    SmbContent(model, container.activeSession, onBack, modifier, onOpenComponents)
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun SmbContent(model: SmbViewModel, owner: SessionState.Active?, onBack: () -> Unit,
    modifier: Modifier = Modifier, onOpenComponents: () -> Unit = {}) {
    val state = model.state
    val interactionVersion = model.interactionVersion
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val currentInteraction = { owner != null && model.state.owner === owner &&
        model.interactionVersion == interactionVersion && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) }
    val visible = state.owner === owner; val facts = state.facts.takeIf { visible }
    val canManage = visible && owner?.privilegedOperations == true
    val ready = canManage && !state.busy && state.pending.isEmpty() && !state.pendingInstallation && state.installation?.state?.active != true &&
        (state.installation == null || state.installationVerified) && facts?.capabilities?.supported == true && facts.status.state.manageable && !facts.usersUnavailable
    var section by rememberSaveable(owner) { mutableStateOf("overview") }
    var diagnostics by rememberSaveable(owner) { mutableStateOf(false) }
    var selected by remember(owner) { mutableStateOf<String?>(null) }
    var draft by remember(owner) { mutableStateOf<SmbDraft?>(null) }
    var draftEditor by remember(owner) { mutableStateOf(Any()) }
    var draftFacts by remember(owner) { mutableStateOf<SmbFacts?>(null) }
    val review = model.changeReview?.takeIf { it.owner === owner }
    var leave by remember(owner) { mutableStateOf<SmbLeaveReview?>(null) }
    val cancel = model.installationCancellation?.takeIf { it.owner === owner }
    var recover by remember(owner) { mutableStateOf(false) }; var operationId by remember(owner) { mutableStateOf("") }; var identified by remember(owner) { mutableStateOf(false) }
    val navigate: (() -> Unit) -> Unit = { action ->
        if (currentInteraction()) {
            val currentDraft = draft
            if (currentDraft != null) leave = SmbLeaveReview(currentDraft, draftEditor, action) else action()
        }
    }
    LaunchedEffect(owner, state.owner) { if (visible && owner != null) model.refresh() }
    LaunchedEffect(owner, state.saved) { if (visible && state.saved > 0) draft = null }
    DisposableEffect(owner) { onDispose { model.stop() } }
    var lifecycleEpoch by remember(owner, lifecycle) { mutableIntStateOf(0) }
    DisposableEffect(owner, lifecycle) {
        model.setInteractionActive(lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED))
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) model.setInteractionActive(true)
            if (event == Lifecycle.Event.ON_PAUSE) model.setInteractionActive(false)
            if (event == Lifecycle.Event.ON_PAUSE || event == Lifecycle.Event.ON_RESUME) lifecycleEpoch++
            if (event == Lifecycle.Event.ON_PAUSE) { model.withdrawConfirmation(); leave = null; model.withdrawInstallationCancellation(); recover = false; identified = false }
        }
        lifecycle.addObserver(observer)
        onDispose { model.setInteractionActive(false); lifecycle.removeObserver(observer) }
    }
    val observationEpoch = lifecycleEpoch
    LaunchedEffect(owner, state.installation?.operationId, state.installation?.state, state.installationVerified,
        state.busy, state.feedbackVersion, observationEpoch, visible, cancel) {
        if (visible && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) && cancel == null) model.observeInstallation {
            lifecycleEpoch == observationEpoch && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) && model.installationCancellation == null
        }
    }
    BackHandler(section == "shares" && (draft != null || selected != null)) { navigate { draft = null; selected = null } }
    val pages = buildList {
        add(WorkspaceDestination("overview", R.string.workspace_overview))
        if (facts?.shares != null || draft != null && draftFacts?.capabilities?.nativeSharesSupported == true) add(WorkspaceDestination("shares", R.string.workspace_shares))
        if (facts?.capabilities?.sambaCredentialsSupported == true) add(WorkspaceDestination("users", R.string.workspace_users))
        add(WorkspaceDestination("records", R.string.smb_records))
    }
    LaunchedEffect(pages) { if (pages.none { it.id == section }) section = "overview" }
    WorkspaceColumn(stringResource(R.string.smb_title), { navigate(onBack) }, pages, section, { destination -> navigate { draft = null; section = destination } }, modifier, stateKey = owner, titleActions = { ComponentDependencyAction(Routes.MANAGE_SMB, onOpenComponents) }) {
        Text(stringResource(R.string.smb_intro))
        if (!canManage) Text(stringResource(R.string.smb_observer_help), style = MaterialTheme.typography.bodySmall)
        if (owner?.capabilities?.contains(ServerCapabilities.FILE_SERVICES) != true) { Text(stringResource(R.string.error_capability_missing)); return@WorkspaceColumn }
        PageActionRow(refresh = {
            TextButton(enabled = !state.busy, onClick = { navigate { draft = null; model.refresh() } }) { ActionLabel(R.string.common_refresh) }
        })
        RefreshProgressIndicator(visible = visible && state.busy)
        OperationMessageDialog(state.problem?.takeIf { visible && !state.busy }?.let { smbProblem(it) },
            eventKey = owner to state.feedbackVersion)
        if (visible && section != "records" && state.receipt?.configurationOnly == true)
            Text(stringResource(R.string.smb_patch_config))
        if (visible && section != "records" && (state.pending.isNotEmpty() || state.pendingInstallation || state.installation != null && !state.installationVerified)) {
            TextButton(onClick = { navigate { draft = null; section = "records" } }) { Text(stringResource(R.string.smb_records_attention)) }
        }
        if (visible && section == "records") state.pending.forEach { pending ->
            SmbPanel {
            val conditional = pending.kind.isReviewed
            if (conditional) Text(stringResource(R.string.smb_receipt_id, pending.markerId))
            Text(stringResource(if (conditional) R.string.smb_patch_pending else R.string.smb_pending), color = MaterialTheme.colorScheme.error)
            Text(smbActionLabel(pending.kind)); pending.target?.let { Text(it) }
            pending.receiptId?.let { Text(stringResource(R.string.smb_receipt_id, it), style = MaterialTheme.typography.bodySmall) }
            key(interactionVersion, state.feedbackVersion, pending) {
                OutlinedButton(enabled = !state.busy, onClick = {
                    model.accept(interactionVersion, requireNotNull(owner), pending)
                }) { Text(stringResource(if (conditional) R.string.smb_patch_query else R.string.smb_accept_facts)) }
            }
            }
        }
        if (facts == null && section != "records") Text(stringResource(R.string.smb_unverified))
        if (facts != null) {
WorkspaceSection(section == "overview") {
            SmbPanel {
            Text(stringResource(R.string.smb_title), style = MaterialTheme.typography.titleMedium)
            ExecutionStatusChip(smbStateLabel(facts.status.state), facts.status.state.wire, task = false)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                SmbStatusBadge(stringResource(if (facts.status.serviceActive) R.string.smb_service_active else R.string.smb_service_inactive), facts.status.serviceActive)
                SmbStatusBadge(stringResource(if (facts.status.port445Listening) R.string.smb_port_listening else R.string.smb_port_not_listening), facts.status.port445Listening)
            }
            state.checkedAtMillis?.let { Text(stringResource(R.string.operations_checked, DateFormat.getDateTimeInstance().format(Date(it))), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) }
            TextButton(onClick = { diagnostics = !diagnostics }) { Text(stringResource(if (diagnostics) R.string.smb_advanced_hide else R.string.smb_advanced)) }
            if (diagnostics) {
            facts.status.version?.let { Text(it) }
            Text(stringResource(if (facts.capabilities.windowsShareSecuritySupported) R.string.smb_windows_note else R.string.smb_linux_note))
            }
            facts.status.healthProblemCode?.takeIf(String::isNotBlank)?.let { Text(smbProblem(it), color = MaterialTheme.colorScheme.error) }
            facts.capabilities.problemCode?.takeIf(String::isNotBlank)?.let { Text(smbProblem(it)) }
            FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                if (canManage) SmbChangeKind.entries.filter { it in setOf(SmbChangeKind.Start, SmbChangeKind.Stop, SmbChangeKind.Restart) }.forEach { action ->
                    val allowed = if (action == SmbChangeKind.Start) facts.status.state == SmbRuntimeState.Stopped else facts.status.state == SmbRuntimeState.Running
                    key(interactionVersion, action) { OutlinedButton(enabled = ready && facts.capabilities.serviceControlSupported && allowed && draft == null, onClick = { model.requestChange(interactionVersion, requireNotNull(owner), facts, SmbChange(action)) }) { Text(smbActionLabel(action)) } }
                }
            }
            }
            SmbConnectionCard(facts.connection) {
                currentInteraction() && section == "overview" && model.state.facts === facts
            }
            if (facts.shares != null || facts.users != null) SmbPanel {
                FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    facts.shares?.let { shares ->
                        Text(stringResource(R.string.workspace_shares) + " · " + shares.size)
                    }
                    facts.users?.let { users ->
                        Text(stringResource(R.string.workspace_users) + " · " + users.size)
                    }
                }
            }
}
                }
        if (visible && section == "records") {
        Text(stringResource(R.string.smb_records_help), style = MaterialTheme.typography.bodySmall)
        if (state.pendingInstallation) SmbPanel {
            Text(stringResource(R.string.installation_pending, installationServiceLabel(InstallationService.Smb), installationKindLabel(InstallationKind.Install)), color = MaterialTheme.colorScheme.error)
        }
        if (canManage) TextButton(enabled = !state.busy, onClick = { identified = false; recover = true }) { Text(stringResource(R.string.installation_recover)) }
        state.installation?.let { operation ->
            SmbPanel {
            Text(stringResource(R.string.smb_install), style = MaterialTheme.typography.titleMedium)
            Text(operation.operationId, style = MaterialTheme.typography.bodySmall)
            if (state.installationVerified) {
                ExecutionStatusChip(installationStateLabel(operation.state), operation.state.wire)
                installationStageDetail(operation)?.let { Text(it) }
                operation.progress?.let { Text(stringResource(R.string.installation_stage_progress, it)) }
                operation.problemCode?.let { Text(installationProblemLabel(it)) }
                if (operation.state.active && operation.cancellable && canManage) OutlinedButton(enabled = !state.busy, onClick = { model.requestInstallationCancellation(requireNotNull(owner), operation) }) { Text(stringResource(R.string.operations_request_cancel)) }
            } else Text(stringResource(R.string.smb_unverified))
            }
        }
        state.patchReceipt?.let { result -> SmbPanel {
            Text(stringResource(R.string.smb_receipt_id, result.id))
            Text(stringResource(when {
                !result.resolved && result.committed == true -> R.string.smb_patch_native
                !result.resolved -> R.string.smb_patch_pending
                result.stage == "compensated" -> R.string.smb_patch_compensated
                result.stage == "verified" -> R.string.smb_patch_verified
                result.stage == "configurationOnly" -> R.string.smb_patch_config
                else -> R.string.smb_patch_rejected
            }))
        } }
        state.receipt?.let { receipt -> SmbPanel {
            Text(stringResource(R.string.smb_receipt_id, receipt.operationId), style = MaterialTheme.typography.titleSmall)
            if (receipt.configurationOnly) Text(stringResource(R.string.smb_patch_config))
            else SmbStatusBadge(installationStateLabel(if (receipt.succeeded) InstallationState.Succeeded else InstallationState.Failed), receipt.succeeded)
            receipt.problemCode?.let { Text(smbProblem(it), color = MaterialTheme.colorScheme.error) }
            Text(stringResource(R.string.smb_receipt_note), style = MaterialTheme.typography.bodySmall)
        } }
        if (state.pending.isEmpty() && !state.pendingInstallation && state.installation == null && state.receipt == null && state.patchReceipt == null) SmbPanel { Text(stringResource(R.string.smb_records_empty)) }
        }
        if (facts != null && facts.capabilities.supported && facts.status.state.manageable) {
            if (section == "shares" && facts.shares != null && (draft == null || facts.capabilities.nativeSharesSupported)) {
                val canManageShares = ready && facts.capabilities.nativeSharesSupported && facts.completeShares
                if (!facts.completeShares) Text(stringResource(if (facts.shareOutcome == "partial") R.string.smb_partial else R.string.smb_not_observed))
                OutlinedButton(enabled = canManageShares && facts.canCreateShare && draft == null, onClick = {
                    if (currentInteraction() && !model.state.busy && draft == null && model.state.facts == facts) {
                        selected = null; draftEditor = Any(); draftFacts = facts; draft = SmbDraft()
                    }
                }) { Text(stringResource(R.string.smb_create)) }
                BoxWithConstraints(Modifier.fillMaxWidth()) {
                    val wide = maxWidth >= 600.dp
                    Row(horizontalArrangement = Arrangement.spacedBy(Spacing.md)) {
                        if (wide || draft == null && selected == null) Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                            if (facts.completeShares && facts.shares?.isEmpty() == true) SmbPanel { Text(stringResource(R.string.smb_no_shares)) }
                            facts.shares.orEmpty().forEach { share ->
                                OutlinedCard(onClick = { navigate { draft = null; selected = share.id } }, modifier = Modifier.fillMaxWidth(),
                                    border = BorderStroke(if (selected == share.id) 2.dp else 1.dp, if (selected == share.id) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outlineVariant)) {
                                    Column(Modifier.padding(Spacing.md), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                        Text(share.name, style = MaterialTheme.typography.titleMedium)
                                        Text(share.path, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                        FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                            SmbStatusBadge(stringResource(if (share.diskFlags != null && share.diskFlags.available == null) R.string.smb_unknown_flag else if (share.enabled) R.string.smb_enabled else R.string.smb_disabled), share.enabled)
                                            SmbStatusBadge(stringResource(if (share.diskFlags != null && share.diskFlags.readOnly == null) R.string.smb_unknown_flag else if (share.readOnly) R.string.smb_read_only else R.string.smb_read_write))
                                            SmbStatusBadge(stringResource(if (share.diskFlags != null && share.diskFlags.guestAllowed == null) R.string.smb_unknown_flag else if (share.guestAllowed) R.string.smb_guest else R.string.smb_guest_disabled))
                                        }
                                        Text(smbOriginLabel(share), style = MaterialTheme.typography.bodySmall)
                                    }
                                }
                            }
                        }
                        val editing = draft
                        val editor = draftEditor
                        val chosen = facts.shares?.firstOrNull { it.id == selected }
                        if (editing != null || chosen != null) Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                            if (editing != null) {
                                val currentEditor = { currentInteraction() && leave == null && model.changeReview == null && draftEditor === editor && draft != null }
                                val changeDraft: (SmbDraft) -> Unit = { if (currentEditor() && !model.state.busy) draft = it }
                                val dismissDraft = { if (currentEditor()) navigate { draft = null } }
                                if (editing.id == null) key(editor, interactionVersion) {
                                    SmbCreationEditor(model, requireNotNull(owner), facts, editing, ready && facts.canCreateShare,
                                        changeDraft, dismissDraft) { currentEditor() && draft === editing }
                                } else {
                                    val editable = draftFacts === facts && chosen != null &&
                                        chosen.id == editing.id && facts.canEditPermissions(chosen)
                                    SmbShareEditor(editing, facts, canManageShares && editable, changeDraft, {}, dismissDraft, interactionVersion to editor)
                                    if (editable && chosen != null) key(editor, interactionVersion) {
                                        PermissionReviewPanel(model, requireNotNull(owner), facts, chosen, editing, canManageShares) {
                                            currentEditor() && draft === editing && selected == chosen.id && model.state.facts === facts
                                        }
                                    }
                                }
                            }
                            else if (chosen != null) SmbPanel {
                                Text(chosen.name, style = MaterialTheme.typography.titleMedium); SelectionContainer { Text(chosen.path) }; chosen.description?.let { Text(it) }
                                Text(stringResource(if (chosen.diskFlags != null && chosen.diskFlags.available == null) R.string.smb_unknown_flag else if (chosen.enabled) R.string.smb_enabled else R.string.smb_disabled))
                                Text(stringResource(if (chosen.diskFlags != null && chosen.diskFlags.readOnly == null) R.string.smb_unknown_flag else if (chosen.readOnly) R.string.smb_read_only else R.string.smb_read_write))
                                Text(stringResource(if (chosen.diskFlags != null && chosen.diskFlags.guestAllowed == null) R.string.smb_unknown_flag else if (chosen.guestAllowed) R.string.smb_guest else R.string.smb_guest_disabled))
                                key(interactionVersion, chosen.id, facts.connection) {
                                    SmbAddresses(facts.connection, chosen.name) {
                                        currentInteraction() && section == "shares" && selected == chosen.id &&
                                            draft == null && model.state.facts === facts
                                    }
                                }
                                if (!state.busy && facts.capabilities.sharePermissionReadSupported && chosen.shareRef.isNotEmpty()) key(chosen.shareRef, interactionVersion) {
                                    SmbPermissionPanel { if (currentInteraction()) model.permissions(requireNotNull(owner), facts, chosen) else null }
                                }
                                if (canManage && facts.capabilities.configurationValidationSupported && chosen.patchEligible) {
                                    key(chosen.shareRef, interactionVersion) {
                                        SmbPatchPanel(model, requireNotNull(owner), facts, chosen, ready) {
                                            currentInteraction() && section == "shares" && selected == chosen.id &&
                                                draft == null && model.state.facts === facts
                                        }
                                    }
                                }
                                if (!chosen.permissionsReadable) Text(stringResource(R.string.smb_acl_unknown))
                                if (chosen.permissionsReadable) chosen.permissions.forEach { Text(it.principal + " · " + smbAccessLabel(it.access)) }
                                Text(smbOriginLabel(chosen), style = MaterialTheme.typography.bodySmall)
                                chosen.removalBlock?.let {
                                    Text(stringResource(when (it) {
                                        SmbRemovalBlock.Identity -> R.string.smb_remove_identity
                                        SmbRemovalBlock.Evidence -> R.string.smb_remove_evidence
                                    }), style = MaterialTheme.typography.bodySmall)
                                }
                                FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                    Button(enabled = canManageShares && facts.canEditPermissions(chosen), onClick = {
                                        if (currentInteraction() && !model.state.busy && draft == null && model.state.facts == facts) {
                                            draftEditor = Any(); draftFacts = facts; draft = SmbDraft.from(chosen, facts.capabilities.windowsShareSecuritySupported)
                                        }
                                    }) { Text(stringResource(R.string.smb_edit)) }
                                }
                                TextButton(onClick = { selected = null }) { Text(stringResource(R.string.common_close)) }
                            }
                        }
                    }
                }
            } else if (section == "users" && facts.capabilities.sambaCredentialsSupported) {
                Text(stringResource(R.string.smb_users_note))
                if (facts.usersUnavailable) Text(stringResource(R.string.smb_not_observed))
                if (facts.users?.isEmpty() == true) SmbPanel { Text(stringResource(R.string.smb_no_users)) }
                facts.users.orEmpty().forEach { user ->
                    SmbPanel {
                    Text(user.username, style = MaterialTheme.typography.titleMedium)
                    SmbStatusBadge(stringResource(if (user.enabled) R.string.smb_user_enabled else R.string.smb_user_disabled), user.enabled)
                    if (!user.eligible) Text(stringResource(R.string.smb_user_ineligible))
                    key(interactionVersion) { FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    OutlinedButton(enabled = ready && user.eligible, onClick = { model.requestChange(interactionVersion, requireNotNull(owner), facts, SmbChange(if (user.enabled) SmbChangeKind.DisableUser else SmbChangeKind.EnableUser, user.username)) }) { Text(smbActionLabel(if (user.enabled) SmbChangeKind.DisableUser else SmbChangeKind.EnableUser)) }
                    OutlinedButton(enabled = ready && user.eligible, onClick = { model.requestChange(interactionVersion, requireNotNull(owner), facts, SmbChange(SmbChangeKind.Password, user.username)) }) { Text(stringResource(R.string.smb_password)) }
                    } }
                    }
                }
            }
        }
        if (visible && draft != null && (facts == null || !facts.capabilities.supported || !facts.capabilities.nativeSharesSupported || !facts.status.state.manageable)) {
            val retainedFacts = draftFacts
            val retainedDraft = requireNotNull(draft)
            val retainedEditor = draftEditor
            if (retainedFacts != null) {
                val currentEditor = { currentInteraction() && leave == null && draftEditor === retainedEditor && draft === retainedDraft }
                SmbRetainedShareEditor(retainedDraft, retainedFacts, state.busy,
                    { if (currentEditor()) model.refresh() }, { if (currentEditor()) navigate { draft = null } }, interactionVersion to retainedEditor)
            }
        }
    }
    review?.let { current -> key(current) {
        SmbConfirmationDialog(current.confirmation, state.busy, ready, { model.dismissConfirmation(current) }) { secret ->
            model.change(current, secret)
        }
    } }
    val leaving = leave
    if (leaving != null) key(leaving) {
        val currentDecision = { currentInteraction() && leave === leaving && draft === leaving.draft && draftEditor === leaving.editor }
        val continueEditing = { if (currentDecision()) leave = null }
        AlertDialog(onDismissRequest = continueEditing, title = { Text(stringResource(R.string.smb_discard)) }, text = { Text(stringResource(R.string.smb_discard_note)) },
            confirmButton = { TextButton(onClick = {
                if (currentDecision()) { leave = null; leaving.action() }
            }) { Text(stringResource(R.string.smb_discard_action)) } }, dismissButton = { TextButton(onClick = continueEditing) { Text(stringResource(R.string.common_cancel)) } })
    }
    cancel?.let { cancellation -> key(cancellation) { AlertDialog(onDismissRequest = { model.dismissInstallationCancellation(cancellation) }, title = { Text(stringResource(R.string.operations_request_cancel)) }, text = { Text(stringResource(R.string.operations_cancel_explanation)) },
        confirmButton = { Button(onClick = { model.cancelInstall(cancellation) }) { Text(stringResource(R.string.common_cancel)) } }, dismissButton = { TextButton(onClick = { model.dismissInstallationCancellation(cancellation) }) { Text(stringResource(R.string.common_close)) } }) } }
    if (recover) AlertDialog(onDismissRequest = { recover = false }, title = { Text(stringResource(R.string.installation_recover)) }, text = { Column {
        Text(stringResource(R.string.installation_recover_help)); OutlinedTextField(operationId, { operationId = it }, singleLine = true, label = { Text(stringResource(R.string.installation_operation_id)) })
        if (state.pendingInstallation) SmbCheck(identified, true, R.string.smb_identify_original) { identified = it }
    } }, confirmButton = { Button(enabled = !state.busy && (!state.pendingInstallation || identified) && runCatching { InstallationRoutes.operation(operationId.trim()) }.isSuccess,
        onClick = { recover = false; model.recoverInstall(operationId, identified) }) { ActionLabel(R.string.common_refresh) } }, dismissButton = { TextButton(onClick = { recover = false }) { Text(stringResource(R.string.common_cancel)) } })
}

@Composable private fun SmbPermissionPanel(read: suspend () -> SmbPermissionDetails?) {
    val scope = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    var details by remember { mutableStateOf<SmbPermissionDetails?>(null) }
    OutlinedButton(enabled = !busy, onClick = {
        if (!busy) {
            busy = true
            failed = false
            details = null
            scope.launch {
                try {
                    details = read()
                    failed = details == null
                } finally { busy = false }
            }
        }
    }) { Text(stringResource(R.string.smb_inspect)) }
    if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
    if (failed) Text(stringResource(R.string.smb_inspect_failed))
    details?.let { info ->
        SmbPanel {
            if (info.outcome != "complete") Text(stringResource(R.string.smb_evidence_partial))
            SmbAclLine(R.string.smb_permissions, info.shareAcl)
            val unix = info.unixDirectory
            if (unix == null) SmbAclLine(R.string.smb_directory, info.directoryAcl)
            else {
                Text(stringResource(R.string.smb_directory) + " · " + unix.mode.toString(8).padStart(4, '0'))
                Text(stringResource(R.string.smb_posix, smbFlag(unix.hasAccessAcl), smbFlag(unix.hasDefaultAcl)))
            }
            info.configuration?.let {
                Text(stringResource(R.string.smb_disk, smbFlag(it.readOnly), smbFlag(it.available), smbFlag(it.guestAllowed)))
            }
            Text(stringResource(R.string.smb_effective_note), style = MaterialTheme.typography.bodySmall)
        }
    }
}

@Composable internal fun smbFlag(value: Boolean?) = stringResource(when (value) {
    true -> R.string.smb_yes
    false -> R.string.smb_no
    null -> R.string.smb_unknown_flag
})

@Composable private fun SmbAclLine(label: Int, acl: SmbAcl?) {
    val kind = stringResource(when (acl?.kind) {
        "present" -> R.string.smb_acl_present
        "empty" -> R.string.smb_acl_empty
        "absent" -> R.string.smb_acl_absent
        else -> R.string.smb_unknown_flag
    })
    Text(stringResource(label) + " · " + kind)
    if (acl != null) Text(stringResource(R.string.smb_aces, smbFlag(acl.hasDeny), smbFlag(acl.hasInherited)))
}

@Composable internal fun SmbPanel(content: @Composable ColumnScope.() -> Unit) {
    OutlinedCard(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(Spacing.md), verticalArrangement = Arrangement.spacedBy(Spacing.sm), content = content)
    }
}

@Composable private fun SmbStatusBadge(label: String, active: Boolean = false) {
    Surface(shape = MaterialTheme.shapes.small, color = if (active) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surfaceContainerHigh,
        contentColor = if (active) MaterialTheme.colorScheme.onPrimaryContainer else MaterialTheme.colorScheme.onSurfaceVariant) {
        Text(label, Modifier.padding(horizontal = Spacing.sm, vertical = 4.dp), style = MaterialTheme.typography.labelLarge)
    }
}

@Composable private fun SmbConnectionCard(connection: SmbConnection, current: () -> Boolean) {
    OutlinedCard(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(Spacing.md), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            Text(stringResource(R.string.smb_connect), style = MaterialTheme.typography.titleMedium)
            Text(stringResource(R.string.smb_connect_help), style = MaterialTheme.typography.bodySmall)
            SmbAddresses(connection, null, current)
        }
    }
}

@Suppress("DEPRECATION")
@Composable private fun SmbAddresses(connection: SmbConnection, share: String?, current: () -> Boolean) {
    val clipboard = LocalClipboardManager.current
    val segment = share?.let {
        java.net.URLEncoder.encode(it, "UTF-8").replace("+", "%20").replace("*", "%2A").replace("%7E", "~")
    }.orEmpty()
    listOf(
        Triple(R.string.smb_windows_address, R.string.smb_copy_windows, connection.windowsUncPrefix + share.orEmpty()),
        Triple(R.string.smb_uri_address, R.string.smb_copy_uri, connection.smbUriPrefix + segment),
    ).forEach { (label, copy, address) ->
        Row(Modifier.fillMaxWidth(), verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(stringResource(label), style = MaterialTheme.typography.labelLarge)
                SelectionContainer { Text(address) }
            }
            IconButton(onClick = { if (current()) clipboard.setText(AnnotatedString(address)) }) {
                DesktopIcon(DesktopIcons.copy, contentDescription = stringResource(copy))
            }
        }
    }
}
