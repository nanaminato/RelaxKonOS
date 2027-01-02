package app.relaxkonos.mobile.ui.manage.certificates

import app.relaxkonos.mobile.core.auth.AuthSession
import androidx.compose.runtime.*
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope

import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.Job
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.time.Instant
import app.relaxkonos.mobile.R

internal data class CertificatesState(val busy: Boolean = false, val list: ApiResult<List<ManagedCertificate>>? = null,
    val deployments: Map<String, ApiResult<KestrelCertificateDeployment>> = emptyMap(),
    val selectedId: String? = null, val detail: ApiResult<ManagedCertificate>? = null,
    val draft: CertificateDraft? = null, val initialDraft: CertificateDraft? = null, val draftLocked: Boolean = false, val preflight: ApiResult<CertificatePreflight>? = null,
    val preflightAtMillis: Long? = null, val operation: CertificateOperation? = null, val operationVerified: Boolean = false,
    val recoveryOperationId: String? = null,
    val pending: List<PendingCertificateRequest> = emptyList(), val problemCode: String? = null, val uncertain: Boolean = false,
    val feedbackVersion: Long = 0)
internal class CertificateCancellation(val owner: SessionState.Active, val operation: CertificateOperation)
internal class CertificatesViewModel(private val session: AuthSession, private val repository: CertificateRepository,
    private val operationIndex: OperationIndex, private val elevationAnswers: ElevationAnswerProvider) : ViewModel() {
    private class Handoff {
        var decision = CompletableDeferred<Boolean>()
        val closed = CompletableDeferred<Unit>()
    }
    fun isUninstallOwner(expected: SessionState.Active?) = expected != null && expected === activeSession && expected === owner
    private var handoff: Handoff? = null
    var uninstallReview by mutableStateOf<CertificateUninstallReview?>(null); private set
    var uninstallGrants by mutableStateOf(emptyList<CertificateUninstallGrant>()); private set
    var uninstallStep by mutableStateOf(0); private set
    var uninstallTotal by mutableStateOf(0); private set
    var uninstallMessage by mutableStateOf<Int?>(null); private set

    fun dismissUninstall() {
        uninstallReview = null
        uninstallGrants = emptyList()
        handoff?.decision?.complete(false)
        handoff?.closed?.complete(Unit)
    }

    fun confirmUninstall(review: CertificateUninstallReview) {
        if (uninstallReview !== review) return
        uninstallReview = null
        handoff?.decision?.complete(true)
    }

    fun reviewUninstall(expectedOwner: SessionState.Active, certificate: ManagedCertificate, selection: List<String>) {
        val ids = selection.toList()
        val inventory = (state.list as? ApiResult.Success)?.value
        fun selected() = owner === expectedOwner && activeSession === expectedOwner && expectedOwner.canManageCertificates &&
            state.selectedId == certificate.id && (state.detail as? ApiResult.Success)?.value == certificate &&
            (state.list as? ApiResult.Success)?.value === inventory
        if (!selected() || state.busy || handoff != null || certificate.deletionReview == null ||
            ids.size !in 1..16 || ids.distinct().size != ids.size ||
            ids.any { id -> state.pending.any { it.target == id } ||
                state.operation?.let { it.certificateId == id && it.state.active } == true }) return
        val rows = ids.map { id ->
            if (id == certificate.id) certificate else inventory?.singleOrNull { it.id == id } ?: return
        }
        if (rows.any { it.fingerprintSha256.isNullOrBlank() }) return
        val flow = Handoff()
        handoff = flow
        uninstallTotal = ids.size
        fun current() = handoff === flow && !flow.closed.isCompleted && selected()
        work { active ->
            val issued = mutableListOf<CertificateUninstallGrant>()
            val reviews = mutableListOf<CertificateUninstallReview>()
            var message: Int? = R.string.certificates_uninstall_failed
            var deadline = Instant.MAX
            fun valid() = current() && deadline > Instant.now()
            try {
                for ((index, row) in rows.withIndex()) {
                    if (!valid()) return@work
                    val detail = if (row.id == certificate.id) certificate else
                        (repository.certificate(active, row.id) as? ApiResult.Success)?.value ?: return@work
                    if (!valid() || detail.id != row.id || detail.primaryDomain != row.primaryDomain ||
                        detail.fingerprintSha256 != row.fingerprintSha256 || detail.deletionReview == null) return@work
                    val review = (repository.reviewUninstall(active, detail) as? ApiResult.Success)?.value ?: return@work
                    deadline = minOf(deadline, review.localDeadline)
                    if (!valid() || review.certificate != detail || reviews.any { it.plan == review.plan }) return@work
                    flow.decision = CompletableDeferred()
                    uninstallStep = index + 1
                    uninstallReview = review
                    val confirmed = withTimeoutOrNull(deadline.toEpochMilli() - System.currentTimeMillis()) {
                        flow.decision.await()
                    } ?: return@work
                    if (!confirmed) { message = null; return@work }
                    reviews.add(review)
                }
                for (review in reviews) {
                    if (!valid()) return@work
                    message = R.string.certificates_uninstall_uncertain
                    val grant = (repository.authorizeUninstall(active, elevationAnswers, review, ::valid)
                        as? ApiResult.Success)?.value ?: return@work
                    if (grant.review !== review) return@work
                    issued.add(grant)
                    deadline = minOf(deadline, grant.expiry)
                    message = R.string.certificates_uninstall_failed
                }
                if (!valid()) return@work
                uninstallGrants = issued.toList()
                withTimeoutOrNull(deadline.toEpochMilli() - System.currentTimeMillis()) { flow.closed.await() }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                // Keep server response details out of the UI.
            } finally {
                if (handoff === flow) { uninstallReview = null; uninstallGrants = emptyList() }
                val revoked = withContext(NonCancellable) {
                    issued.map { grant -> async {
                        activeSession === active && runCatching {
                            withTimeoutOrNull(8000) { repository.revokeUninstall(active, grant) }
                        }.getOrNull() is ApiResult.Success
                    } }.awaitAll()
                }
                if (revoked.any { !it }) message = R.string.certificates_uninstall_uncertain
                else if (issued.size == rows.size) message = R.string.certificates_uninstall_closed
                if (handoff === flow) {
                    handoff = null
                    if (selected()) uninstallMessage = message
                }
            }
        }
    }

    private var workGeneration = 0L
    var cancellation by mutableStateOf<CertificateCancellation?>(null); private set
    fun dismissCancellation() { cancellation = null }
    fun requestCancellation(active: SessionState.Active, operation: CertificateOperation) {
        if (owner === active && activeSession === active && active.canManageCertificates && !state.busy &&
            state.operationVerified && !state.uncertain && state.operation == operation && operation.state.active)
            cancellation = CertificateCancellation(active, operation)
    }
    suspend fun observeOperation(canObserve: () -> Boolean) {
        val originalOwner = owner ?: return
        val id = state.operation?.operationId ?: return
        fun current() = owner === originalOwner && activeSession === originalOwner && state.operation?.operationId == id && canObserveOperation() && canObserve()
        while (current()) {
            val generation = workGeneration
            kotlinx.coroutines.delay(1500)
            if (!current() || generation != workGeneration) return
            if (!state.busy) poll()?.join()
        }
    }
    private fun canObserveOperation() = state.operationVerified && state.operation?.state?.active == true &&
        !state.uncertain && state.problemCode == null && state.draft == null && cancellation == null

    private val activeSession get() = session.state.value as? SessionState.Active
    private var owner: SessionState.Active? = null
    private var feedbackSequence = 0L
    var sessionEpoch by mutableIntStateOf(0)
        private set
    var state by mutableStateOf(CertificatesState())
        private set
    var orderEvidence by mutableStateOf<CertificateRecoveryEvidence?>(null)
        private set
    private var orderReadGeneration = 0L
    private var orderOriginal: CertificateOperation? = null

    init { viewModelScope.launch { session.state.collect { next ->
        if (next !== owner) { dismissUninstall(); handoff = null; uninstallMessage = null; dismissCancellation(); dismissOrderEvidence(); owner = next as? SessionState.Active; state = CertificatesState(); sessionEpoch++ }
    } } }
    fun refresh() = work { active ->
        dismissOrderEvidence()
        state = state.copy(list = null, detail = null, deployments = emptyMap(), operationVerified = false)
        val list = repository.list(active); verify(active)
        state = state.copy(list = list, pending = repository.pending(active))
        failure(list)
        state.selectedId?.let { detail(active, it) }
        (state.operation?.operationId ?: state.recoveryOperationId ?: operationIndex.forOwner(active)
            .firstOrNull { it.domain == OperationDomain.Certificate }?.operationId)?.let { id ->
            state = state.copy(recoveryOperationId = id, operationVerified = false)
            val result = repository.operation(active, id, state.operation); verify(active)
            if (result is ApiResult.Success) state = state.copy(operation = result.value, operationVerified = true, recoveryOperationId = null)
            else failure(result)
        }
    }
    fun select(id: String?) {
        if (state.busy) return
        dismissCancellation()
        state = state.copy(selectedId = id, detail = null)
        if (id != null) work { active -> detail(active, id) }
    }
    private suspend fun detail(active: SessionState.Active, id: String) {
        state = state.copy(detail = null, deployments = state.deployments - id)
        val result = repository.certificate(active, id); verify(active)
        state = state.copy(detail = result); if (result !is ApiResult.Success) failure(result)
        deployment(active, id)
    }
    fun inspectDeployment(id: String) = work { active -> deployment(active, id) }
    private suspend fun deployment(active: SessionState.Active, id: String) {
        state = state.copy(deployments = state.deployments - id)
        val result = repository.kestrel(active, id); verify(active)
        state = state.copy(deployments = state.deployments + (id to result))
    }
    fun create(selfSigned: Boolean) {
        if (state.busy || activeSession?.canManageCertificates != true) return
        dismissCancellation()
        val draft = CertificateDraft(selfSigned)
        state = state.copy(draft = draft, initialDraft = draft, draftLocked = false, preflight = null, preflightAtMillis = null, problemCode = null, uncertain = false)
    }
    fun update(draft: CertificateDraft) {
        val previous = state.draft ?: return
        if (state.busy || state.draftLocked || previous == draft) return
        state = state.copy(draft = draft, preflight = null, preflightAtMillis = null)
    }
    fun closeDraft() { if (!state.busy) state = state.copy(draft = null, initialDraft = null, draftLocked = false, preflight = null, preflightAtMillis = null) }
    fun preflight() = work { active ->
        if (!active.canManageCertificates) return@work
        val draft = state.draft ?: return@work
        val domains = draft.domains() ?: return@work
        state = state.copy(preflight = null, preflightAtMillis = null)
        val result = repository.preflight(active, domains, draft.challenge); verify(active)
        state = state.copy(preflight = result, preflightAtMillis = System.currentTimeMillis()); failure(result)
    }
    fun submitDraft(expectedOwner: SessionState.Active, expectedDraft: CertificateDraft) {
        if (owner !== expectedOwner || activeSession !== expectedOwner || !expectedOwner.canManageCertificates || state.draft != expectedDraft) return
        work { active ->
            val draft = state.draft ?: return@work
            val body = draft.body() ?: return@work
            if (!draft.selfSigned && (state.preflight as? ApiResult.Success)?.value?.canProceed != true) return@work
            state = state.copy(draftLocked = true)
            writing = true
            val result = repository.submit(active, elevationAnswers, draft.action, null, body)
            writing = false
            if (result is ApiResult.Success) { verify(active); closeAfterSubmit() }
            observe(active, result, writeResult = true)
            state = state.copy(draftLocked = state.pending.any { it.target == null && it.attempted } && (result as? ApiResult.Problem)?.code != "certificate.original_request_pending")
        }
    }
    private fun closeAfterSubmit() { state = state.copy(draft = null, initialDraft = null, draftLocked = false, preflight = null, preflightAtMillis = null) }
    fun action(expectedOwner: SessionState.Active, certificate: ManagedCertificate, action: CertificateAction) {
        if (owner !== expectedOwner || activeSession !== expectedOwner || !expectedOwner.canManageCertificates || state.selectedId != certificate.id ||
            (state.detail as? ApiResult.Success)?.value != certificate) return
        work { active ->
            if (action == CertificateAction.DeployKestrel) {
                val current = repository.certificate(active, certificate.id); verify(active)
                deployment(active, certificate.id)
                val facts = (state.deployments[certificate.id] as? ApiResult.Success)?.value
                if (current !is ApiResult.Success || current.value.usageProblem() != null || facts?.httpsConfigured != true) {
                    failure(current); state = state.copy(problemCode = "certificate.deployment_not_ready"); return@work
                }
            }
            if (action == CertificateAction.Delete && certificate.deletionReview == null) {
                state = state.copy(problemCode = "certificate.removal_changed")
                return@work
            }
            writing = true
            val result = if (action == CertificateAction.Delete)
                repository.delete(active, elevationAnswers, certificate.id, requireNotNull(certificate.deletionReview).revision)
            else repository.submit(active, elevationAnswers, action, certificate.id, JsonBody().apply {
                if (action == CertificateAction.Revoke) bool("confirmed", true)
            })
            writing = false
            observe(active, result, writeResult = true)
        }
    }
    private suspend fun WorkStage.observe(active: SessionState.Active, result: ApiResult<CertificateOperation>, writeResult: Boolean = false) {
        verify(active); failure(result, writeResult)
        if (result is ApiResult.Problem && result.status == 404) state = state.copy(problemCode = "certificate.operation_not_found")
        state = state.copy(operationVerified = result is ApiResult.Success, pending = repository.pending(active))
        if (result is ApiResult.Success) {
            state = state.copy(operation = result.value, operationVerified = true, recoveryOperationId = null)
            receivedOperation = true
            if (result.value.kind == CertificateAction.DeployKestrel) result.value.certificateId?.let { deployment(active, it) }
            if (!result.value.state.active) {
                state = state.copy(list = null, detail = null)
                val list = repository.list(active); verify(active); state = state.copy(list = list); failure(list)
                state.selectedId?.let { detail(active, it) }
            }
        }
    }
    fun recover(id: String, pending: PendingCertificateRequest? = null) = work { active ->
        state = state.copy(operationVerified = false)
        val closesDraft = pending != null && pending.target == null && state.draftLocked
        val result = repository.recover(active, id.trim(), pending, state.operation)
        if (result is ApiResult.Success && closesDraft) { verify(active); closeAfterSubmit() }
        observe(active, result)
    }
    fun retry(expectedOwner: SessionState.Active, pending: PendingCertificateRequest) {
        if (owner !== expectedOwner || activeSession !== expectedOwner || pending !in state.pending ||
            pending !in repository.pending(expectedOwner)) return
        if (pending.operationId != null) { recover(pending.operationId, pending); return }
        if (!expectedOwner.canManageCertificates) return
        val id = pending.target ?: return
        work { active ->
            writing = true
            val result = if (pending.action == CertificateAction.Delete)
                repository.delete(active, elevationAnswers, id, pending.digest)
            else repository.submit(active, elevationAnswers, pending.action, id, JsonBody().apply {
                if (pending.action == CertificateAction.Revoke) bool("confirmed", true)
            })
            writing = false
            observe(active, result, writeResult = true)
        }
    }

    fun dismissOrderEvidence() {
        orderReadGeneration++
        orderOriginal = null
        orderEvidence = null
    }

    fun readOrder(expectedOwner: SessionState.Active, original: CertificateOperation, action: CertificateRecoveryRead) {
        if (owner !== expectedOwner || activeSession !== expectedOwner || !state.operationVerified ||
            state.operation != original || original.state.active || original.kind !in setOf(CertificateAction.Issue, CertificateAction.Renew) ||
            (action == CertificateRecoveryRead.Plan && (!expectedOwner.canManageCertificates || original.certificateId == null ||
                original.kind != CertificateAction.Renew || original.problemCode != "certificate.operation_interrupted"))) return
        dismissOrderEvidence()
        val generation = orderReadGeneration
        work { active ->
            val result = repository.recovery(active, original, action, elevationAnswers)
            verify(active)
            if (generation != orderReadGeneration || state.operation != original) return@work
            failure(result)
            orderOriginal = original
            orderEvidence = (result as? ApiResult.Success)?.value
        }
    }

    fun applyOrderRecovery(expectedOwner: SessionState.Active, plan: CertificateRecoveryEvidence) {
        if (owner !== expectedOwner || activeSession !== expectedOwner || !expectedOwner.canManageCertificates ||
            !state.operationVerified || state.operation != orderOriginal || orderEvidence !== plan ||
            plan.status != "ready" || plan.target != "kestrel" || plan.planToken.isNullOrBlank() || state.busy) return
        dismissOrderEvidence()
        work { active ->
            writing = true
            val result = repository.applyRecovery(active, plan, elevationAnswers)
            verify(active)
            writing = false
            failure(result, writeResult = true)
            state = state.copy(operationVerified = result is ApiResult.Success)
            orderEvidence = (result as? ApiResult.Success)?.value
            if (result is ApiResult.Success) {
                state = state.copy(operation = result.value.operation)
                plan.operation.certificateId?.let { deployment(active, it) }
            }
        }
    }

    fun poll() = work { active ->
        dismissOrderEvidence()
        val current = state.operation ?: return@work
        state = state.copy(operationVerified = false)
        val result = repository.operation(active, current.operationId, current); observe(active, result)
        if (result !is ApiResult.Success && current.kind == CertificateAction.DeployKestrel) current.certificateId?.let { deployment(active, it) }
    }
    fun cancel(review: CertificateCancellation) {
        if (cancellation !== review) return
        dismissCancellation()
        if (owner !== review.owner || activeSession !== review.owner || !review.owner.canManageCertificates || !state.operationVerified || state.uncertain || state.operation != review.operation) return
        work { active ->
            state = state.copy(operationVerified = false)
            writing = true
            val result = repository.cancel(active, review.operation)
            writing = false
            observe(active, result, writeResult = true)
        }
    }
    private fun failure(result: ApiResult<*>, writeResult: Boolean = false) {
        val feedback = certificateFailure(result, writeResult)
        state = state.copy(problemCode = feedback.problemCode, uncertain = feedback.uncertain)
    }
    private class WorkStage { var writing = false; var receivedOperation = false }
    private fun work(block: suspend WorkStage.(SessionState.Active) -> Unit): Job? {
        dismissCancellation()
        val active = activeSession ?: return null
        if (owner !== active) { owner = active; state = CertificatesState(); sessionEpoch++ }
        if (state.busy) return null
        workGeneration++
        uninstallMessage = null
        state = state.copy(busy = true, problemCode = null, uncertain = false, feedbackVersion = ++feedbackSequence)
        return viewModelScope.launch {
            val stage = WorkStage()
            try { verify(active); stage.block(active) }
            catch (cancelled: CancellationException) {
                if (activeSession === active) {
                    failure(ApiResult.Transport(null), stage.writing || state.uncertain)
                    state = state.copy(operationVerified = stage.receivedOperation && state.operationVerified,
                        pending = runCatching { repository.pending(active) }.getOrDefault(state.pending))
                }
                throw cancelled
            }
            catch (_: Exception) { if (activeSession === active) {
                failure(ApiResult.Transport(null), stage.writing || state.uncertain)
                state = state.copy(operationVerified = stage.receivedOperation && state.operationVerified,
                    pending = runCatching { repository.pending(active) }.getOrDefault(state.pending))
            } }
            finally { if (activeSession === active) state = state.copy(busy = false) }
        }
    }
    private fun verify(active: SessionState.Active) { if (activeSession !== active) throw CancellationException("Certificate session changed") }
}
