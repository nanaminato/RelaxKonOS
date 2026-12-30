package app.relaxkonos.mobile.ui.manage.smb

import androidx.compose.runtime.*
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import kotlinx.coroutines.*

internal data class SmbState(val owner: SessionState.Active? = null, val busy: Boolean = false, val facts: SmbFacts? = null,
    val pending: List<PendingSmbMutation> = emptyList(), val installation: InstallationOperation? = null, val installationVerified: Boolean = false,
    val patchReceipt: SmbPatchReceipt? = null,
    val pendingInstallation: Boolean = false, val receipt: SmbReceipt? = null, val problem: String? = null, val checkedAtMillis: Long? = null, val saved: Int = 0, val feedbackVersion: Long = 0)
internal class SmbChangeReview(val owner: SessionState.Active, val confirmation: SmbConfirmation)
internal class SmbInstallationCancellation(val owner: SessionState.Active, val operation: InstallationOperation)
internal class SmbViewModel(private val session: AuthSession, private val smb: SmbRepository,
    private val installations: InstallationRepository, private val operationIndex: OperationIndex,
    private val elevationAnswers: ElevationAnswerProvider) : ViewModel() {
    private var interactionActive = false
    var interactionVersion by mutableStateOf(0L); private set
    fun setInteractionActive(active: Boolean) {
        if (!active && interactionActive) interactionVersion++
        interactionActive = active
        if (!active) withdrawConfirmation()
    }
    var changeReview by mutableStateOf<SmbChangeReview?>(null); private set
    var installationCancellation by mutableStateOf<SmbInstallationCancellation?>(null); private set
    fun dismissInstallationCancellation(expected: SmbInstallationCancellation) {
        if (installationCancellation === expected && state.owner === expected.owner && session.state.value === expected.owner && !state.busy) {
            installationCancellation = null
        }
    }
    fun withdrawInstallationCancellation() { installationCancellation = null }
    fun requestInstallationCancellation(owner: SessionState.Active, operation: InstallationOperation) {
        if (session.state.value === owner && state.owner === owner && owner.privilegedOperations && !state.busy &&
            state.installationVerified && state.installation == operation && operation.state.active && operation.cancellable)
            installationCancellation = SmbInstallationCancellation(owner, operation)
    }
    fun dismissConfirmation(expected: SmbChangeReview) {
        if (changeReview === expected && state.owner === expected.owner && session.state.value === expected.owner && !state.busy) {
            changeReview = null
        }
    }
    fun withdrawConfirmation() { changeReview = null }
    fun requestChange(version: Long, owner: SessionState.Active, expected: SmbFacts, change: SmbChange) {
        if (!interactionActive || version != interactionVersion || session.state.value !== owner || state.owner !== owner || !owner.privilegedOperations || state.busy ||
            state.facts != expected || state.pending.isNotEmpty() || state.pendingInstallation ||
            state.installation?.state?.active == true || state.installation != null && !state.installationVerified ||
            !expected.capabilities.supported || !expected.status.state.manageable) return
        if (change.kind.isReviewed) return
        changeReview = SmbChangeReview(owner, SmbConfirmation(expected, change))
    }
    suspend fun observeInstallation(canObserve: () -> Boolean) {
        val owner = state.owner ?: return
        val id = state.installation?.operationId ?: return
        val request = generation
        fun eligible() = canObserve() && installationCancellation == null && session.state.value === owner && state.owner === owner &&
            state.installationVerified && state.installation?.let { it.operationId == id && it.state.active } == true && !state.busy
        if (eligible()) {
            kotlinx.coroutines.delay(1500)
            if (eligible() && generation == request) pollInstall()
        }
    }

    private var job: Job? = null
    private var generation = 0
    private var intent: InstallationSubmission? = null
    var state by mutableStateOf(SmbState()); private set
    init { viewModelScope.launch { session.state.collect { next ->
        if (next !== state.owner) { withdrawConfirmation(); withdrawInstallationCancellation(); job?.cancel(); generation++; intent = null; state = SmbState(owner = next as? SessionState.Active) }
    } } }
    fun stop() { setInteractionActive(false); withdrawInstallationCancellation(); job?.cancel(); generation++; state = state.copy(busy = false, facts = null, installationVerified = false) }
    suspend fun permissions(owner: SessionState.Active, facts: SmbFacts, share: SmbShare): SmbPermissionDetails? {
        val request = generation
        val interaction = interactionVersion
        fun current() = interactionActive && interactionVersion == interaction && generation == request && !state.busy &&
            state.owner === owner && state.facts === facts && facts.capabilities.sharePermissionReadSupported && facts.shares?.any { it === share } == true
        if (!current()) return null
        val result = smb.permissions(owner, share.shareRef)
        return (result as? ApiResult.Success)?.value?.takeIf { current() }
    }

    fun refresh() = work { owner ->
        load(owner)
        if (owner.privilegedOperations) {
            val known = installations.pending(owner).firstOrNull { it.service == InstallationService.Smb && it.operationId != null }
            if (known != null) {
                val result = installations.recover(owner, known); verify(owner)
                if (result is ApiResult.Success && result.value != null) installResult(owner, ApiResult.Success(result.value))
                else state = state.copy(installationVerified = false)
                return@work
            }
            val active = installations.active(owner, InstallationService.Smb, state.installation); verify(owner)
            if (active is ApiResult.Success && active.value != null) installResult(owner, ApiResult.Success(active.value))
            else if (active is ApiResult.Success) {
                val id = state.installation?.operationId ?: operationIndex.forOwner(owner).firstOrNull { it.domain == OperationDomain.Installation && it.resourceId == InstallationService.Smb.name }?.operationId
                if (id != null) installResult(owner, installations.operation(owner, id, InstallationService.Smb, state.installation?.kind))
            } else state = state.copy(installationVerified = false)
        }
    }
    suspend fun previewPatch(owner: SessionState.Active, facts: SmbFacts, patch: SmbPatch): SmbPatchReview? {
        val version = interactionVersion
        val request = generation
        fun current() = interactionActive && interactionVersion == version && request == generation &&
            state.owner === owner && state.facts === facts && !state.busy && state.pending.isEmpty()
        if (!current()) return null
        val result = smb.previewPatch(owner, facts, patch)
        return (result as? ApiResult.Success)?.value?.takeIf { current() && it.patch == patch }
    }

    suspend fun previewCreation(owner: SessionState.Active, facts: SmbFacts, draft: SmbShareRequest): SmbCreationReview? {
        val version = interactionVersion
        val request = generation
        fun current() = interactionActive && interactionVersion == version && request == generation &&
            state.owner === owner && session.state.value === owner && state.facts === facts && !state.busy &&
            state.pending.isEmpty() && facts.canCreateShare && draft.validCreation
        if (!current()) return null
        val result = smb.previewCreation(owner, facts, draft)
        return (result as? ApiResult.Success)?.value?.takeIf { current() && it.intent.draft == draft }
    }

    suspend fun previewPermissions(owner: SessionState.Active, facts: SmbFacts, intent: SmbPermissionIntent): SmbPermissionReview? {
        val version = interactionVersion
        val request = generation
        fun current() = interactionActive && interactionVersion == version && request == generation &&
            state.owner === owner && state.facts === facts && !state.busy && state.pending.isEmpty() &&
            facts.canEditPermissions(intent.target)
        if (!current()) return null
        val result = smb.previewPermissions(owner, facts, intent)
        return (result as? ApiResult.Success)?.value?.takeIf { current() && it.intent == intent }
    }

    fun submitPatch(version: Long, owner: SessionState.Active, facts: SmbFacts, review: SmbReviewedChange,
        selected: () -> Boolean) {
        fun current() = interactionActive && version == interactionVersion && state.owner === owner &&
            session.state.value === owner && state.facts === facts && state.pending.isEmpty() &&
            !state.pendingInstallation && (state.installation == null ||
                state.installationVerified && state.installation?.state?.active == false) && selected()
        if (state.busy || !current() || !review.applicable() || !facts.covers(review)) return
        work {
            state = state.copy(patchReceipt = null)
            val result = smb.applyPatch(owner, facts, review, elevationAnswers, ::current)
            verify(owner)
            if ((review is SmbPermissionReview || review is SmbCreationReview) && (result is ApiResult.Success || smb.pending(owner).isNotEmpty()))
                state = state.copy(saved = state.saved + 1)
            finishPatch(owner, result)
        }
    }

    private suspend fun finishPatch(owner: SessionState.Active, result: ApiResult<SmbPatchReceipt>) {
        verify(owner)
        state = state.copy(patchReceipt = (result as? ApiResult.Success)?.value)
        load(owner)
        resultProblem(result)?.let { state = state.copy(problem = it) }
    }

    fun accept(version: Long, owner: SessionState.Active, pending: PendingSmbMutation) {
        if (!interactionActive || version != interactionVersion || state.owner !== owner || session.state.value !== owner ||
            state.pending.none { it === pending }) return
        work { currentOwner ->
            if (pending.kind.isReviewed) {
                finishPatch(currentOwner, smb.queryPatch(currentOwner, pending))
                return@work
            }
            val result = smb.acceptFacts(currentOwner, pending); verify(currentOwner)
            showFacts(currentOwner, result)
        }
    }
    fun change(review: SmbChangeReview, password: CharArray? = null) {
        if (!interactionActive || changeReview !== review) { password?.fill('\u0000'); return }
        withdrawConfirmation()
        if (state.busy || session.state.value !== review.owner || state.owner !== review.owner ||
            state.facts != review.confirmation.expected || ServerCapabilities.FILE_SERVICES !in review.owner.capabilities) { password?.fill('\u0000'); return }
        val expected = review.confirmation.expected; val change = review.confirmation.change
        state = state.copy(receipt = null)
        work { owner ->
            try {
                val outcome = smb.change(owner, expected, change, password, elevationAnswers); verify(owner)
                val result = outcome.result
                val problem = resultProblem(result)
                val success = result is ApiResult.Success && result.value.succeeded
                // A known receipt closes the submitted draft before local recovery reads can fail.
                state = state.copy(receipt = (result as? ApiResult.Success)?.value, saved = state.saved + if (success) 1 else 0)
                showFacts(owner, outcome.facts)
                val verificationFailed = outcome.facts !is ApiResult.Success || !outcome.facts.value.capabilities.supported ||
                    !outcome.facts.value.status.state.manageable
                state = state.copy(problem = when {
                    outcome.storageFailed -> "file-services.smb.recovery_storage_failed"
                    problem != null -> problem
                    success && verificationFailed -> "file-services.smb.refresh_failed"
                    else -> state.problem
                })
            } finally { password?.fill('\u0000') }
        }
        job?.invokeOnCompletion { password?.fill('\u0000') }
    }
    fun pollInstall() = work { owner -> state.installation?.let { installResult(owner, installations.operation(owner, it.operationId, InstallationService.Smb, it.kind)) } }
    fun cancelInstall(review: SmbInstallationCancellation) {
        if (installationCancellation !== review) return
        withdrawInstallationCancellation()
        if (session.state.value !== review.owner || state.owner !== review.owner || !state.installationVerified ||
            state.installation != review.operation || !review.operation.state.active || !review.operation.cancellable) return
        work { owner -> installResult(owner, installations.cancel(owner, review.operation)) }
    }
    fun recoverInstall(id: String, identified: Boolean) = work { owner ->
        val pending = installations.pending(owner).firstOrNull { it.service == InstallationService.Smb }
        if (pending != null && !identified) return@work
        val result = if (pending == null) installations.recoverById(owner, id.trim(), InstallationService.Smb, setOf(InstallationKind.Install)) else installations.identifyOriginal(owner, pending, id.trim(), setOf(InstallationKind.Install))
        installResult(owner, result)
        if (result is ApiResult.Success && result.value.service == InstallationService.Smb && result.value.kind == InstallationKind.Install) intent = null
    }
    private suspend fun installResult(owner: SessionState.Active, result: ApiResult<InstallationOperation>) {
        verify(owner)
        if (result is ApiResult.Success && result.value.service == InstallationService.Smb && result.value.kind == InstallationKind.Install) {
            val operationProblem = result.value.problemCode?.takeIf(String::isNotBlank)
            state = state.copy(installation = result.value, installationVerified = true, problem = operationProblem)
            try {
                state = state.copy(pendingInstallation = installations.pending(owner).any { it.service == InstallationService.Smb })
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) {
                state = state.copy(facts = null, pendingInstallation = true, problem = "file-services.smb.recovery_storage_failed")
                return
            }
            if (!result.value.state.active) {
                val facts = try { smb.facts(owner) }
                catch (cancelled: CancellationException) {
                    currentCoroutineContext().ensureActive()
                    verify(owner)
                    ApiResult.Transport(null)
                } catch (_: Exception) { verify(owner); ApiResult.Transport(null) }
                verify(owner)
                showFacts(owner, facts)
                state = state.copy(problem = when {
                    state.problem == "file-services.smb.recovery_storage_failed" -> state.problem
                    facts !is ApiResult.Success -> "file-services.smb.installation_refresh_failed"
                    else -> operationProblem ?: state.problem
                })
            }
        } else state = state.copy(installationVerified = false, problem = resultProblem(result) ?: "file-services.smb.unverified")
    }

    private suspend fun load(owner: SessionState.Active) {
        val result = smb.facts(owner); verify(owner)
        showFacts(owner, result)
    }
    private fun showFacts(owner: SessionState.Active, result: ApiResult<SmbFacts>) {
        val pending: List<PendingSmbMutation>
        val pendingInstallation: Boolean
        try {
            pending = smb.pending(owner)
            pendingInstallation = installations.pending(owner).any { it.service == InstallationService.Smb }
        } catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) {
            state = state.copy(facts = null, checkedAtMillis = null, problem = "file-services.smb.recovery_storage_failed")
            return
        }
        state = state.copy(facts = (result as? ApiResult.Success)?.value, problem = resultProblem(result) ?: (result as? ApiResult.Success)?.value?.status?.healthProblemCode,
            checkedAtMillis = System.currentTimeMillis(), pending = pending, pendingInstallation = pendingInstallation)
    }
    private fun resultProblem(result: ApiResult<*>): String? = when (result) {
        is ApiResult.Problem -> result.code; is ApiResult.Transport -> "file-services.smb.unverified"
        is ApiResult.Success -> (result.value as? SmbReceipt)?.problemCode?.takeIf(String::isNotBlank)
    }
    private fun work(block: suspend (SessionState.Active) -> Unit) {
        withdrawConfirmation()
        withdrawInstallationCancellation()
        val owner = state.owner ?: return
        if (state.busy || ServerCapabilities.FILE_SERVICES !in owner.capabilities) return
        val request = ++generation; state = state.copy(busy = true, problem = null, feedbackVersion = state.feedbackVersion + 1)
        job = viewModelScope.launch {
            try { verify(owner); block(owner) }
            catch (cancelled: CancellationException) {
                if (current(owner, request)) state = state.copy(facts = null, installationVerified = false,
                    problem = "file-services.smb.unverified")
                throw cancelled
            }
            catch (_: Exception) { if (current(owner, request)) state = state.copy(facts = null, installationVerified = false, problem = "file-services.smb.unverified") }
            finally { if (current(owner, request)) state = state.copy(busy = false,
                pending = runCatching { smb.pending(owner) }.getOrDefault(state.pending),
                pendingInstallation = runCatching { installations.pending(owner).any { it.service == InstallationService.Smb } }.getOrDefault(state.pendingInstallation)) }
        }
    }
    private fun current(owner: SessionState.Active, request: Int) = state.owner === owner && session.state.value === owner && generation == request
    private suspend fun verify(owner: SessionState.Active) { currentCoroutineContext().ensureActive(); if (state.owner !== owner || session.state.value !== owner) throw CancellationException("SMB session changed") }
}
