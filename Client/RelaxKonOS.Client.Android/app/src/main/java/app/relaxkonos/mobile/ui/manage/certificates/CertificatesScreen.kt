package app.relaxkonos.mobile.ui.manage.certificates

import android.content.ClipData
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.ui.Alignment
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import kotlinx.coroutines.launch
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.currentStateAsState
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.data.PendingCertificateRequest
import app.relaxkonos.mobile.data.canManageCertificates
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.theme.Spacing
import java.text.DateFormat
import java.util.Date

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun CertificatesScreen(onBack: () -> Unit, active: Boolean, initialOperationId: String? = null, serverHttpsOnly: Boolean = false, modifier: Modifier = Modifier) {
    val container = appContainer()
    val model: CertificatesViewModel = viewModel(factory = viewModelFactory {
        initializer { CertificatesViewModel(container.session, container.certificates, container.operationIndex, container.elevationAnswers) }
    })
    CertificatesContent(model, container.activeSession, onBack, active, initialOperationId, serverHttpsOnly, modifier)
}

@Composable
internal fun CertificatesContent(model: CertificatesViewModel, owner: SessionState.Active?, onBack: () -> Unit, active: Boolean,
    initialOperationId: String? = null, serverHttpsOnly: Boolean = false, modifier: Modifier = Modifier) {
    val state = model.state
    val epoch = model.sessionEpoch
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val lifecycleState by lifecycle.currentStateAsState()
    var domainQuery by remember(owner, epoch) { mutableStateOf("") }
    var section by rememberSaveable(owner, epoch) { mutableStateOf(if (initialOperationId != null) "operations" else if (serverHttpsOnly) "certificates" else "overview") }
    if (active && state.draft == null) CertificateFeedback(state)
    LaunchedEffect(initialOperationId) { if (initialOperationId != null) section = "operations" }
    val available = owner?.capabilities?.contains(ServerCapabilities.CERTIFICATES) == true
    val canManage = available && owner?.canManageCertificates == true
    var confirm by remember(owner, epoch, section, state.busy, state.detail, state.operation, state.operationVerified) { mutableStateOf<Pair<Int, () -> Unit>?>(null) }
    val cancellation = model.cancellation?.takeIf { it.owner === owner }
    WithdrawCertificateConfirmationOnPause(active) { confirm = null; model.dismissCancellation(); model.dismissOrderEvidence(); model.dismissUninstall() }
    DisposableEffect(owner, epoch, section, active) { onDispose { model.dismissCancellation(); model.dismissOrderEvidence(); model.dismissUninstall() } }
    var recovery by remember(owner, epoch) { mutableStateOf(false) }
    var recoverPending by remember(owner, epoch) { mutableStateOf<PendingCertificateRequest?>(null) }
    var recoverId by remember(owner, epoch) { mutableStateOf("") }
    LaunchedEffect(owner, epoch, initialOperationId, active) { if (active && available) { if (initialOperationId != null) model.recover(initialOperationId) else model.refresh() } }
    LaunchedEffect(owner, epoch, active, state.operation?.operationId, state.operationVerified, state.problemCode, state.uncertain, state.draft, lifecycleState, confirm, cancellation, recovery) {
        if (active && lifecycleState.isAtLeast(Lifecycle.State.RESUMED) && confirm == null && cancellation == null && !recovery) model.observeOperation {
            active && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) && confirm == null && model.cancellation == null && !recovery
        }
    }
    BackHandler(active && section == "certificates" && state.selectedId != null && state.draft == null && !state.busy) { model.select(null) }
    WorkspaceColumn(stringResource(if (serverHttpsOnly) R.string.server_https_title else R.string.certificates_title), onBack, listOf(*(if (serverHttpsOnly) emptyArray() else arrayOf(WorkspaceDestination("overview", R.string.workspace_overview))), WorkspaceDestination("certificates", R.string.workspace_certificates), WorkspaceDestination("operations", R.string.workspace_operations)), section, { section = it }, modifier, stateKey = owner to epoch) {
        if (!available) { Text(stringResource(R.string.error_capability_missing)); return@WorkspaceColumn }
        Text(if (serverHttpsOnly) stringResource(R.string.server_https_description) else stringResource(
            R.string.certificates_https_location,
            stringResource(R.string.more_title), stringResource(R.string.host_settings_title), stringResource(R.string.server_https_title),
        ), style = MaterialTheme.typography.bodySmall)
        PageActionRow(refresh = {
            TextButton(onClick = model::refresh, enabled = !state.busy) { ActionLabel(R.string.common_refresh) }
        }, actions = {
            if (canManage && !serverHttpsOnly && section != "operations") {
                OutlinedButton(onClick = { model.create(false) }, enabled = !state.busy) { Text(stringResource(R.string.certificates_issue)) }
                OutlinedButton(onClick = { model.create(true) }, enabled = !state.busy) { Text(stringResource(R.string.certificates_self_signed)) }
            }
            if (section == "operations") TextButton(onClick = { recoverPending = null; recoverId = ""; recovery = true }, enabled = !state.busy) { Text(stringResource(R.string.certificates_recover)) }
        })
        RefreshProgressIndicator(visible = state.busy)

        if (section != "operations" && (state.pending.isNotEmpty() || state.operation != null || state.recoveryOperationId != null)) {
            TextButton(onClick = { section = "operations" }) {
                Text(stringResource(R.string.workspace_operations) + " · " + (state.operation?.operationId ?: state.recoveryOperationId ?: state.pending.size.toString()))
            }
        }
        WorkspaceSection(section == "overview") {
            val certificates = (state.list as? ApiResult.Success)?.value
            SectionCard(stringResource(R.string.workspace_certificates), subtitle = certificates?.size?.toString()) {
                Text(stringResource(R.string.certificates_intro))
            }
        }
        WorkspaceSection(section == "certificates") {
        val list: @Composable () -> Unit = {
            CertificateList(state, model, domainQuery) { domainQuery = it }
        }
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            val hasChoices = (state.list as? ApiResult.Success)?.value?.isNotEmpty() == true
            if (state.selectedId == null && !hasChoices) list()
            else if (maxWidth >= 600.dp) Row(horizontalArrangement = Arrangement.spacedBy(Spacing.md)) {
                Column(Modifier.weight(1f)) { list() }
                Column(Modifier.weight(2f)) { CertificateDetail(state, model, owner, canManage, serverHttpsOnly) { message, action -> confirm = message to action } }
            } else Column {
                if (state.selectedId == null) list() else {
                    TextButton(onClick = { model.select(null) }, enabled = !state.busy) { Text(stringResource(R.string.common_back)) }
                    CertificateDetail(state, model, owner, canManage, serverHttpsOnly) { message, action -> confirm = message to action }
                }
            }
        }
        if (serverHttpsOnly && (state.list as? ApiResult.Success)?.value?.isEmpty() == true) {
            Text(stringResource(R.string.server_https_empty_guidance, stringResource(R.string.nav_manage), stringResource(R.string.certificates_title)))
        }
        }
        WorkspaceSection(section == "operations") {
        if (state.operation == null && state.pending.isEmpty() && state.recoveryOperationId == null) ManagementCard { Text(stringResource(R.string.workspace_records_empty)) }
        state.recoveryOperationId?.takeUnless { it == state.operation?.operationId }?.let { id ->
            ManagementCard {
                Text(id, style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.certificates_unknown), color = MaterialTheme.colorScheme.error)
                TextButton(onClick = { model.recover(id) }, enabled = !state.busy) { ActionLabel(R.string.common_refresh) }
            }
        }
        state.operation?.let { operation ->
            ManagementCard {
            Text(certificateActionLabel(operation.kind), style = MaterialTheme.typography.titleSmall)
            Text(operation.operationId, style = MaterialTheme.typography.bodySmall)
            operation.certificateId?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
            if (state.operationVerified) {
                ExecutionStatusChip(certificateOperationStateLabel(operation.state), operation.state.wire)
                certificateStageDetail(operation)?.let { Text(it) }
                operation.problemCode.takeIf(String::isNotBlank)?.let { Text(certificateProblemLabel(it), color = MaterialTheme.colorScheme.error) }
            } else Text(stringResource(R.string.certificates_unknown), color = MaterialTheme.colorScheme.error)
            PageActionRow(refresh = {
                TextButton(onClick = model::poll, enabled = !state.busy) { ActionLabel(R.string.common_refresh) }
            })
            if (active && state.operationVerified && !operation.state.active &&
                operation.kind in setOf(CertificateAction.Issue, CertificateAction.Renew)) {
                val canRead = !state.busy && lifecycleState.isAtLeast(Lifecycle.State.RESUMED)
                TextButton(enabled = canRead, onClick = { model.readOrder(owner, operation, CertificateRecoveryRead.Observe) }) {
                    Text(stringResource(R.string.certificates_observe_order))
                }
                TextButton(enabled = canRead, onClick = { model.readOrder(owner, operation, CertificateRecoveryRead.Verify) }) {
                    Text(stringResource(R.string.certificates_verify_order))
                }
                if (canManage && operation.kind == CertificateAction.Renew && operation.certificateId != null &&
                    operation.problemCode == "certificate.operation_interrupted") {
                    TextButton(enabled = canRead, onClick = { model.readOrder(owner, operation, CertificateRecoveryRead.Plan) }) {
                        Text(stringResource(R.string.certificates_plan_recovery))
                    }
                }
                model.orderEvidence?.takeIf { it.operation.operationId == operation.operationId }?.let { evidence ->
                    Text(stringResource(R.string.certificates_recovery_status, evidence.status))
                    evidence.activeVersion?.let { Text(stringResource(R.string.certificates_recovery_active_version, it)) }
                    evidence.activeFingerprint?.let { Text(stringResource(R.string.certificates_recovery_active_fingerprint, it)) }
                    evidence.fingerprint?.let { Text(stringResource(R.string.certificates_recovery_fingerprint, it)) }
                    if (canManage && evidence.status == "ready" && evidence.target == "kestrel" && !evidence.planToken.isNullOrBlank()) {
                        TextButton(enabled = canRead, onClick = {
                            confirm = R.string.certificates_apply_recovery_confirm to { model.applyOrderRecovery(owner, evidence) }
                        }) { Text(stringResource(R.string.certificates_apply_recovery)) }
                    }
                }
            }
            if (canManage && state.operationVerified && operation.state.active) TextButton(enabled = !state.busy && !state.uncertain, onClick = {
                model.requestCancellation(owner, operation)
            }) { Text(stringResource(R.string.common_cancel)) }
            if (!state.operationVerified || operation.state.active || operation.state == CertificateOperationState.Cancelled)
                Text(stringResource(R.string.certificates_cancel_note), style = MaterialTheme.typography.bodySmall)
            if (operation.kind == CertificateAction.DeployKestrel) operation.certificateId?.let { id ->
                KestrelFacts(state.deployments[id], (state.list as? ApiResult.Success)?.value?.firstOrNull { it.id == id }) {
                    model.state.operation === operation && model.state.deployments[id] === state.deployments[id] && section == "operations"
                }
                TextButton(enabled = !state.busy, onClick = { model.inspectDeployment(id) }) { Text(stringResource(R.string.certificates_deployment_refresh)) }
            }
            }
        }
        state.pending.forEach { pending ->
            ManagementCard {
            Text(stringResource(R.string.certificates_pending, certificateActionLabel(pending.action), pending.target ?: stringResource(R.string.certificates_new_target)), style = MaterialTheme.typography.bodySmall)
            if (pending.target != null && canManage) TextButton(enabled = !state.busy, onClick = {
                confirm = R.string.certificates_retry_confirm to { model.retry(owner, pending) }
            }) { ActionLabel(R.string.common_retry) }
            TextButton(enabled = !state.busy, onClick = { recoverPending = pending; recoverId = pending.operationId.orEmpty(); recovery = true }) { Text(stringResource(R.string.certificates_recover)) }
            }
        }
        }
    }
    if (active && state.draft != null && owner != null) key(owner, epoch) { CertificateEditor(state, model, owner) }
    if (active) confirm?.let { request -> AlertDialog(onDismissRequest = { confirm = null }, title = { Text(stringResource(R.string.certificates_confirm)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                Text(stringResource(request.first))
                if (request.first == R.string.certificates_delete_confirm) {
                    val certificate = (state.detail as? ApiResult.Success)?.value
                    certificate?.deletionReview?.let { review ->
                        Text(certificate.primaryDomain)
                        Text(certificate.fingerprintSha256.orEmpty())
                        Text(stringResource(R.string.certificates_delete_versions, review.versionCount))
                        if (review.registered) Text(stringResource(if (review.isDefault)
                            R.string.certificates_delete_default else R.string.certificates_delete_registered))
                    }
                }
            }
        }, confirmButton = { Button(enabled = !state.busy && lifecycleState.isAtLeast(Lifecycle.State.RESUMED), onClick = { confirm = null; request.second() }) { Text(stringResource(R.string.certificates_confirm)) } },
        dismissButton = { TextButton(onClick = { confirm = null }) { Text(stringResource(R.string.common_cancel)) } }) }
    if (active && canManage && !serverHttpsOnly && lifecycleState.isAtLeast(Lifecycle.State.RESUMED))
        CertificateUninstallDialogs(model, owner)
    if (active) cancellation?.let { review -> AlertDialog(onDismissRequest = model::dismissCancellation,
        title = { Text(stringResource(R.string.certificates_confirm)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState())) { Text(review.operation.operationId); Text(stringResource(R.string.certificates_cancel_confirm)) } },
        confirmButton = { Button(enabled = !state.busy && lifecycleState.isAtLeast(Lifecycle.State.RESUMED), onClick = { model.cancel(review) }) { Text(stringResource(R.string.certificates_confirm)) } },
        dismissButton = { TextButton(onClick = model::dismissCancellation) { Text(stringResource(R.string.common_cancel)) } }) }
    if (active && recovery) AlertDialog(onDismissRequest = { recovery = false }, modifier = Modifier.imePadding(), title = { Text(stringResource(R.string.certificates_recover)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState())) { Text(stringResource(R.string.certificates_recover_note)); OutlinedTextField(recoverId, { recoverId = it }, singleLine = true, label = { Text(stringResource(R.string.certificates_operation_id)) }) } },
        confirmButton = { Button(enabled = runCatching { InstallationRoutes.operation(recoverId.trim()) }.isSuccess, onClick = {
            model.recover(recoverId, recoverPending); recovery = false
        }) { Text(stringResource(R.string.certificates_recover)) } }, dismissButton = { TextButton(onClick = { recovery = false }) { Text(stringResource(R.string.common_close)) } })
}

private fun ManagedCertificate.matchingDomain(term: String): String? =
    primaryDomain.takeIf { it.contains(term, ignoreCase = true) }
        ?: subjectAlternativeNames.firstOrNull { it.contains(term, ignoreCase = true) }

@Composable
private fun CertificateList(state: CertificatesState, model: CertificatesViewModel, query: String, onQuery: (String) -> Unit) {
    when (val result = state.list) {
        is ApiResult.Success -> {
            if (result.value.isEmpty()) {
                Text(stringResource(R.string.certificates_empty))
                return
            }
            val term = query.trim()
            val matches = result.value.mapNotNull { certificate ->
                certificate.matchingDomain(term)?.let { certificate to it }
            }
            FileSearchField(query, { next ->
                val selected = result.value.firstOrNull { it.id == state.selectedId }
                if (selected != null && selected.matchingDomain(next.trim()) == null) model.select(null)
                onQuery(next)
            }, stringResource(R.string.certificates_search),
                Modifier.fillMaxWidth().pickerResults(matches.isNotEmpty()), enabled = !state.busy)
            if (matches.isEmpty()) Text(stringResource(R.string.certificates_no_matches))
            matches.forEach { (certificate, domain) ->
                OutlinedCard(enabled = !state.busy, onClick = { model.select(certificate.id) }, modifier = Modifier.fillMaxWidth()) { Column(Modifier.padding(Spacing.md), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    Text(certificate.primaryDomain, style = MaterialTheme.typography.titleSmall)
                    if (domain != certificate.primaryDomain) Text(domain, style = MaterialTheme.typography.bodySmall)
                    Text(certificateStatusLabel(certificate.status))
                    certificate.notAfterMillis?.let { Text(stringResource(R.string.certificates_expires, date(it)), style = MaterialTheme.typography.bodySmall) }
                } }
            }
        }
        else -> Text(stringResource(R.string.certificates_unavailable), color = MaterialTheme.colorScheme.error)
    }
}
@Composable
private fun CertificateDetail(state: CertificatesState, model: CertificatesViewModel, owner: SessionState.Active?, canManage: Boolean, serverHttpsOnly: Boolean, confirm: (Int, () -> Unit) -> Unit) {
    if (state.selectedId == null) { Text(stringResource(R.string.certificates_select)); return }
    val certificate = (state.detail as? ApiResult.Success)?.value
    if (certificate == null) {
        Text(stringResource(R.string.certificates_detail_unavailable))
        KestrelFacts(state.deployments[state.selectedId], null) {
            model.state.selectedId == state.selectedId && model.state.deployments[state.selectedId] === state.deployments[state.selectedId]
        }
        TextButton(enabled = !state.busy, onClick = { model.inspectDeployment(requireNotNull(state.selectedId)) }) { Text(stringResource(R.string.certificates_deployment_refresh)) }
        return
    }
    val currentDetail = { model.state.selectedId == certificate.id && model.state.detail === state.detail }
    CertificateValue(certificate.primaryDomain, R.string.certificates_copy_domain, currentDetail, title = true)
    Text(certificate.id, style = MaterialTheme.typography.bodySmall)
    val names = certificate.subjectAlternativeNames
    if (names.isNotEmpty() && names != listOf(certificate.primaryDomain)) {
        SelectionContainer { Text(stringResource(R.string.certificates_san_list, names.joinToString(", "))) }
    }
    Text(certificateStatusLabel(certificate.status))
    Text(stringResource(when (certificate.kind) {
        CertificateKind.Imported -> R.string.certificates_imported
        CertificateKind.Acme -> R.string.certificates_acme
        CertificateKind.SelfSigned -> R.string.certificates_self_signed_note
    }))
    if (certificate.kind == CertificateKind.Acme) Text(certificateChallengeLabel(certificate.challengeType))
    Text(certificateKeyLabel(certificate.keyAlgorithm))
    certificate.issuer?.let { Text(stringResource(R.string.certificates_issuer, it)) }
    certificate.serialNumber?.let { Text(stringResource(R.string.certificates_serial, it)) }
    certificate.fingerprintSha256?.takeIf(String::isNotBlank)?.let { CertificateValue(it, R.string.certificates_copy_fingerprint, currentDetail) }
    certificate.thumbprint?.let { Text(stringResource(R.string.certificates_thumbprint, it), style = MaterialTheme.typography.bodySmall) }
    certificate.notBeforeMillis?.let { Text(stringResource(R.string.certificates_not_before, date(it))) }
    certificate.notAfterMillis?.let { expiry ->
        Text(stringResource(R.string.certificates_expires, date(expiry)))
        if (expiry <= System.currentTimeMillis()) Text(stringResource(R.string.certificates_expired_warning), color = MaterialTheme.colorScheme.error)
        else if (expiry - System.currentTimeMillis() <= 30L * 86400000) Text(stringResource(R.string.certificates_expiring_warning), color = MaterialTheme.colorScheme.error)
    }
    if (certificate.kind == CertificateKind.Acme) {
        certificate.renewalWindowStartMillis?.let { Text(stringResource(R.string.certificates_renewal_start, date(it))) }
        certificate.renewalWindowEndMillis?.let { Text(stringResource(R.string.certificates_renewal_end, date(it))) }
    }
    certificate.lastRenewalAtMillis?.let { Text(stringResource(R.string.certificates_last_renewal, date(it))) }
    certificate.lastRenewalProblemCode?.takeIf(String::isNotBlank)?.let { Text(certificateProblemLabel(it), color = MaterialTheme.colorScheme.error) }
    RenewalHistory(certificate)
    Text(stringResource(R.string.certificates_created, date(certificate.createdAtMillis)), style = MaterialTheme.typography.bodySmall)
    Text(stringResource(R.string.certificates_updated, date(certificate.updatedAtMillis)), style = MaterialTheme.typography.bodySmall)
    if (serverHttpsOnly) {
        KestrelFacts(state.deployments[certificate.id], certificate) {
            currentDetail() && model.state.deployments[certificate.id] === state.deployments[certificate.id]
        }
        TextButton(enabled = !state.busy, onClick = { model.inspectDeployment(certificate.id) }) { Text(stringResource(R.string.certificates_deployment_refresh)) }
    }
    certificate.usageProblem()?.let { Text(certificateUsageLabel(it), color = MaterialTheme.colorScheme.error) }
    if (canManage && owner != null) {
        val enabled = !state.busy && state.pending.none { it.target == certificate.id } && !(state.operation?.certificateId == certificate.id && state.operation.state.active)
        if (serverHttpsOnly) OutlinedButton(enabled = enabled && certificate.usageProblem() == null && (state.deployments[certificate.id] as? ApiResult.Success)?.value?.httpsConfigured == true,
            onClick = { confirm(R.string.certificates_deploy_confirm) { model.action(owner, certificate, CertificateAction.DeployKestrel) } }) { Text(stringResource(R.string.certificates_deploy)) }
        if (!serverHttpsOnly && certificate.kind == CertificateKind.Acme && certificate.status != CertificateStatus.Revoked) {
            OutlinedButton(enabled = enabled, onClick = { confirm(R.string.certificates_renew_confirm) { model.action(owner, certificate, CertificateAction.Renew) } }) { Text(stringResource(R.string.certificates_renew)) }
            OutlinedButton(enabled = enabled, onClick = { confirm(R.string.certificates_revoke_confirm) { model.action(owner, certificate, CertificateAction.Revoke) } }) { Text(stringResource(R.string.certificates_revoke)) }
        }
        if (!serverHttpsOnly) {
            if (certificate.deletionReview == null || certificate.fingerprintSha256.isNullOrBlank())
                Text(stringResource(R.string.certificates_removal_changed))
            else {
                OutlinedButton(enabled = enabled, onClick = { model.reviewUninstall(owner, certificate, listOf(certificate.id)) }) {
                    ActionLabel(R.string.certificates_uninstall_source)
                }
                val leaves = (state.list as? ApiResult.Success)?.value.orEmpty().filter { item ->
                    !item.fingerprintSha256.isNullOrBlank() && state.pending.none { it.target == item.id } &&
                        !(state.operation?.certificateId == item.id && state.operation.state.active)
                }
                if (leaves.size > 1) {
                    var picking by remember(owner, certificate, leaves) { mutableStateOf(false) }
                    OutlinedButton(enabled = enabled, onClick = { picking = true }) {
                        ActionLabel(R.string.certificates_uninstall_batch)
                    }
                    if (picking && enabled) {
                        WithdrawCertificateConfirmationOnPause(true) { picking = false }
                        CertificateUninstallPicker(leaves, { picking = false }) { ids ->
                            picking = false
                            model.reviewUninstall(owner, certificate, ids)
                        }
                    }
                }
                model.uninstallMessage?.let { Text(stringResource(it)) }
                TextButton(enabled = enabled, onClick = {
                    confirm(R.string.certificates_delete_confirm) { model.action(owner, certificate, CertificateAction.Delete) }
                }) { ActionLabel(R.string.common_delete) }
            }
        }
    }
}
@Composable
private fun RenewalHistory(certificate: ManagedCertificate) {
    var expanded by rememberSaveable(certificate.id) { mutableStateOf(false) }
    TextButton(onClick = { expanded = !expanded }) { Text(stringResource(R.string.certificates_renewal_title)) }
    if (!expanded) return
    if (certificate.kind == CertificateKind.Imported) { Text(stringResource(R.string.certificates_imported_note)); return }
    if (certificate.kind == CertificateKind.SelfSigned) { Text(stringResource(R.string.certificates_renewal_self_signed)); return }
    val renewal = certificate.renewal
    if (renewal == null) { Text(stringResource(R.string.certificates_renewal_unavailable)); return }
    Text(stringResource(if (renewal.automaticEnabled) R.string.certificates_renewal_enabled else R.string.certificates_renewal_disabled))
    if (renewal.retryExhausted) Text(stringResource(R.string.certificates_renewal_exhausted, renewal.consecutiveFailures.toString()), color = MaterialTheme.colorScheme.error)
    else renewal.retryAfterMillis?.let { Text(stringResource(R.string.certificates_renewal_retry, date(it))) }
    if (renewal.attempts.isEmpty()) Text(stringResource(R.string.certificates_renewal_empty))
    renewal.attempts.forEach { attempt ->
        val operation = attempt.operation
        HorizontalDivider()
        Text(stringResource(R.string.certificates_renewal_record,
            stringResource(if (attempt.automatic) R.string.certificates_renewal_automatic else R.string.certificates_renewal_manual),
            certificateOperationStateLabel(operation.state), operation.startedAtMillis?.let(::date) ?: "—", operation.completedAtMillis?.let(::date) ?: "—"))
        if (operation.problemCode.isNotBlank()) Text(certificateProblemLabel(operation.problemCode), color = MaterialTheme.colorScheme.error)
        Text(operation.operationId, style = MaterialTheme.typography.bodySmall)
    }
}
@Composable
private fun CertificateValue(value: String, copyLabel: Int, current: () -> Boolean, title: Boolean = false) = key(value, copyLabel) {
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val label = stringResource(copyLabel)
    var failed by remember { mutableStateOf(false) }
    var attached by remember { mutableStateOf(true) }
    DisposableEffect(Unit) { onDispose { attached = false } }
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            SelectionContainer {
                if (title) Text(value, style = MaterialTheme.typography.titleMedium)
                else Text(stringResource(R.string.certificates_fingerprint, value), style = MaterialTheme.typography.bodySmall)
            }
            if (failed) Text(stringResource(R.string.certificates_copy_failed), color = MaterialTheme.colorScheme.error)
        }
        IconButton(onClick = {
            scope.launch {
                if (!attached || !current() || !lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) return@launch
                failed = runCatching { clipboard.setClipEntry(ClipEntry(ClipData.newPlainText(label, value))) }.isFailure
            }
        }) { DesktopIcon(DesktopIcons.copy, contentDescription = label) }
    }
}

@Composable
private fun KestrelFacts(result: ApiResult<KestrelCertificateDeployment>?, certificate: ManagedCertificate?, current: () -> Boolean) {
    Text(stringResource(R.string.certificates_deployment_title), style = MaterialTheme.typography.titleSmall)
    val facts = (result as? ApiResult.Success)?.value
    if (facts == null) { Text(stringResource(R.string.certificates_binding_unverified)); return }
    Text(stringResource(if (facts.httpsConfigured) R.string.certificates_deployment_https else R.string.certificates_problem_kestrel))
    Text(stringResource(if (facts.registered) R.string.certificates_deployment_registered else R.string.certificates_deployment_absent))
    if (!facts.certificateExists) Text(stringResource(R.string.certificates_problem_missing), color = MaterialTheme.colorScheme.error)
    if (facts.registered) {
        Text(stringResource(if (facts.isDefault) R.string.certificates_deployment_default else R.string.certificates_deployment_sni))
        Text(stringResource(R.string.certificates_deployment_hosts, facts.hostNames.joinToString(", ").ifBlank { "—" }))
        facts.fingerprintSha256?.takeIf(String::isNotBlank)?.let { CertificateValue(it, R.string.certificates_copy_deployed, current) }
        facts.notBeforeMillis?.let { Text(stringResource(R.string.certificates_not_before, date(it))) }
        facts.notAfterMillis?.let { Text(stringResource(R.string.certificates_expires, date(it))) }
        if (certificate != null) Text(stringResource(if (facts.matches(certificate)) R.string.certificates_deployment_match else R.string.certificates_deployment_mismatch))
    }
    Text(stringResource(R.string.certificates_checked, date(facts.observedAtMillis)), style = MaterialTheme.typography.bodySmall)
    Text(stringResource(R.string.certificates_deployment_evidence), style = MaterialTheme.typography.bodySmall)
}
@Composable
private fun CertificateEditor(state: CertificatesState, model: CertificatesViewModel, owner: SessionState.Active) {
    val draft = state.draft ?: return
    val locked = state.busy || state.draftLocked
    var discard by remember { mutableStateOf(false) }
    var submit by remember(draft) { mutableStateOf(false) }
    WithdrawCertificateConfirmationOnPause(true) { discard = false; submit = false }
    fun close() { if (!state.busy) { if (draft != state.initialDraft) discard = true else model.closeDraft() } }
    AlertDialog(onDismissRequest = ::close, modifier = Modifier.imePadding(), title = { Text(stringResource(if (draft.selfSigned) R.string.certificates_self_signed else R.string.certificates_issue)) },
        text = { Column(Modifier.heightIn(max = 420.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            CertificateFeedback(state)
            if (draft.selfSigned) Text(stringResource(R.string.certificates_self_signed_note))
            if (state.pending.any { it.target == null }) Text(stringResource(R.string.certificates_restore_form_note))
            val validDomains = draft.domains() != null
            val domainError = draft.domainsText.isNotBlank() && !validDomains
            OutlinedTextField(draft.domainsText, { if (it != draft.domainsText) model.update(draft.copy(domainsText = it, reachable = false)) }, enabled = !locked,
                label = { Text(stringResource(R.string.certificates_domains)) }, modifier = Modifier.fillMaxWidth(),
                isError = domainError, supportingText = if (domainError) {
                    { Text(stringResource(R.string.certificates_invalid_domains)) }
                } else null)
            CertificateKey.entries.forEach { key -> RadioOption(draft.key == key, certificateKeyLabel(key), !locked) { model.update(draft.copy(key = key)) } }
            if (draft.selfSigned) OutlinedTextField(draft.validityDays, { model.update(draft.copy(validityDays = it)) }, enabled = !locked, singleLine = true, isError = draft.validDays == null, label = { Text(stringResource(R.string.certificates_validity_days)) })
            else {
                CertificateChallenge.entries.forEach { challenge -> RadioOption(draft.challenge == challenge, certificateChallengeLabel(challenge), !locked) { if (challenge != draft.challenge) model.update(draft.copy(challenge = challenge, reachable = false)) } }
                if (draft.challenge == CertificateChallenge.Dns01) {
                    Text(stringResource(R.string.certificates_dns_unavailable), color = MaterialTheme.colorScheme.error)
                } else {
                    Text(stringResource(if (draft.challenge == CertificateChallenge.DirectHttp01)
                        R.string.certificates_direct_note else R.string.certificates_webroot_note))
                    val emailError = draft.email.isNotBlank() && !draft.validEmail
                    OutlinedTextField(draft.email, { model.update(draft.copy(email = it)) }, enabled = !locked,
                        singleLine = true, label = { Text(stringResource(R.string.certificates_email)) },
                        modifier = Modifier.fillMaxWidth(), isError = emailError, supportingText = if (emailError) {
                            { Text(stringResource(R.string.certificates_problem_contact)) }
                        } else null)
                    CheckboxOption(draft.acceptedTerms, stringResource(R.string.certificates_terms), !locked) { model.update(draft.copy(acceptedTerms = it)) }
                    CheckboxOption(draft.reachable, stringResource(R.string.certificates_public_confirm), !locked) { model.update(draft.copy(reachable = it)) }
                }
                OutlinedButton(enabled = !state.busy && validDomains, onClick = model::preflight) { Text(stringResource(R.string.certificates_preflight)) }
                val preflight = (state.preflight as? ApiResult.Success)?.value
                preflight?.let { facts ->
                    Text(stringResource(if (facts.canProceed) R.string.certificates_preflight_ready else R.string.certificates_preflight_blocked))
                    Text(stringResource(R.string.certificates_port80, stringResource(when (facts.port80Available) { true -> R.string.certificates_available; false -> R.string.certificates_unavailable_short; null -> R.string.certificates_unknown })))
                    if (facts.requiresAdministrator) Text(stringResource(R.string.certificates_admin_required))
                    if (facts.requiresPublicReachabilityConfirmation) Text(stringResource(R.string.certificates_reachability_note))
                    facts.problemCode.takeIf(String::isNotBlank)?.let { Text(certificateProblemLabel(it), color = MaterialTheme.colorScheme.error) }
                    facts.domains.forEach { domain ->
                        Text(domain.domain, style = MaterialTheme.typography.titleSmall)
                        Text(stringResource(R.string.certificates_dns_addresses, (domain.ipv4 + domain.ipv6).joinToString(", ")))
                        domain.problemCode.takeIf(String::isNotBlank)?.let { Text(certificateProblemLabel(it), color = MaterialTheme.colorScheme.error) }
                    }
                }
                state.preflightAtMillis?.let { Text(stringResource(R.string.certificates_checked, date(it)), style = MaterialTheme.typography.bodySmall) }
            }

            RefreshProgressIndicator(visible = state.busy)
        } }, confirmButton = { Button(enabled = !state.busy && draft.body() != null && (draft.selfSigned || (state.preflight as? ApiResult.Success)?.value?.canProceed == true), onClick = { submit = true }) {
            Text(stringResource(if (state.draftLocked) R.string.common_retry else R.string.certificates_submit))
        } }, dismissButton = { TextButton(onClick = ::close, enabled = !state.busy) { Text(stringResource(R.string.common_close)) } })
    if (discard || submit) AlertDialog(onDismissRequest = { discard = false; submit = false }, title = { Text(stringResource(R.string.certificates_confirm)) },
        text = { Text(stringResource(if (submit) R.string.certificates_submit_confirm else R.string.certificates_discard_confirm)) },
        confirmButton = { Button(enabled = !state.busy, onClick = { if (submit) model.submitDraft(owner, draft) else model.closeDraft(); submit = false; discard = false }) { Text(stringResource(R.string.certificates_confirm)) } },
        dismissButton = { TextButton(onClick = { discard = false; submit = false }) { Text(stringResource(R.string.common_cancel)) } })
}
@Composable
private fun CertificateFeedback(state: CertificatesState) {
    OperationMessageDialog(if (state.busy) null else state.problemCode?.let { certificateProblemLabel(it) }
        ?: if (state.uncertain) stringResource(R.string.certificates_uncertain) else null,
        eventKey = state.feedbackVersion,
        tone = if (state.problemCode == null) StatusTone.Warning else StatusTone.Danger)
}

@Composable
private fun WithdrawCertificateConfirmationOnPause(active: Boolean, withdraw: () -> Unit) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val currentWithdraw by rememberUpdatedState(withdraw)
    DisposableEffect(lifecycle, active) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) currentWithdraw()
        }
        lifecycle.addObserver(observer)
        if (!active) currentWithdraw()
        onDispose { lifecycle.removeObserver(observer) }
    }
}

private fun date(value: Long): String = DateFormat.getDateTimeInstance().format(Date(value))
