package app.relaxkonos.mobile.ui.manage.tunnels

import app.relaxkonos.mobile.core.auth.AuthSession
import android.net.Uri
import androidx.compose.runtime.*
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

internal data class TunnelsState(val busy: Boolean = false, val facts: ApiResult<TunnelFacts>? = null, val runtime: ApiResult<TunnelRuntime>? = null,
    val selectedId: String? = null, val profileDraft: TunnelProfileDraft? = null, val initialProfile: TunnelProfileDraft? = null,
    val definitionDraft: TunnelDefinitionDraft? = null, val initialDefinition: TunnelDefinitionDraft? = null,
    val detected: ApiResult<TunnelRuntime>? = null,
    val logs: ApiResult<List<TunnelLog>>? = null, val logsAtMillis: Long? = null, val action: ApiResult<TunnelResult>? = null,
    val pending: List<PendingTunnelMutation> = emptyList(), val installation: InstallationOperation? = null, val installationVerified: Boolean = false,
    val installationReadGeneration: Long = 0,
    val pendingInstallation: Boolean = false,
    val frps: ApiResult<ManagedFrps>? = null, val frpsAtMillis: Long? = null, val frpsDraft: ManagedFrpsDraft? = null,
    val initialFrps: ManagedFrpsDraft? = null, val frpsAction: ApiResult<TunnelResult>? = null,
    val frpsLogs: ApiResult<List<TunnelLog>>? = null, val frpsAudit: ApiResult<List<TunnelAudit>>? = null, val frpsDiagnosticsAtMillis: Long? = null,
    val handoffResult: TunnelHandoffResult? = null,
    val problemCode: String? = null, val uncertain: Boolean = false, val editorVersion: Long = 0)
internal class TunnelInstallationCancellation(val owner: SessionState.Active, val operation: InstallationOperation)
internal class TunnelsViewModel(private val session: AuthSession, private val tunnels: TunnelRepository,
    private val installations: InstallationRepository, private val operationIndex: OperationIndex,
    private val elevationAnswers: ElevationAnswerProvider, private val uploadDocuments: UploadDocumentOpener) : ViewModel() {
    var installationCancellation by mutableStateOf<TunnelInstallationCancellation?>(null); private set
    fun dismissInstallationCancellation() { installationCancellation = null }
    fun requestInstallationCancellation(active: SessionState.Active, operation: InstallationOperation) {
        if (activeSession === active && owner === active && active.privilegedOperations && !state.busy &&
            state.installationVerified && state.installation == operation && operation.state.active && operation.cancellable)
            installationCancellation = TunnelInstallationCancellation(active, operation)
    }
    suspend fun observeConnection(canObserve: () -> Boolean) {
        val active = activeSession ?: return
        val id = state.selectedId ?: return
        val request = workGeneration
        val facts = (state.facts as? ApiResult.Success)?.value
        if (installationCancellation == null && state.selectedId != null && !state.busy && !state.editorOpen && !state.uncertain && state.problemCode == null && facts?.definitions?.any {
                it.profileId == state.selectedId && it.state in setOf(TunnelConnectionState.Starting, TunnelConnectionState.Connected)
            } == true) {
            kotlinx.coroutines.delay(3000)
            if (canObserve() && installationCancellation == null && activeSession === active && owner === active && state.selectedId == id && request == workGeneration &&
                !state.busy && !state.editorOpen && !state.uncertain && state.problemCode == null) observe()
        }
    }

    suspend fun observeInstallation(canObserve: () -> Boolean) {
        val active = activeSession ?: return
        val id = state.installation?.operationId ?: return
        val request = workGeneration
        if (state.installationVerified && state.installation?.state?.active == true && !state.busy && !state.editorOpen && !state.uncertain && state.problemCode == null) {
            kotlinx.coroutines.delay(1500)
            if (canObserve() && installationCancellation == null && activeSession === active && owner === active && request == workGeneration &&
                state.installationVerified && state.installation?.let { it.operationId == id && it.state.active } == true &&
                !state.busy && !state.editorOpen && !state.uncertain && state.problemCode == null) pollInstall()
        }
    }

    private val activeSession get() = session.state.value as? SessionState.Active
    private var owner: SessionState.Active? = null
    private var workGeneration = 0L
    private var editorSequence = 0L
    var state by mutableStateOf(TunnelsState())
        private set
    var sessionEpoch by mutableIntStateOf(0)
        private set
    var handoff by mutableStateOf<TunnelUninstall?>(null)
        private set
    init { viewModelScope.launch { session.state.collect { next ->
        if (next !== owner) { handoff?.close(); dismissInstallationCancellation(); owner = next as? SessionState.Active; state = TunnelsState(); sessionEpoch++ }
    } } }
    fun refresh() = work { active ->
        state = state.copy(installationVerified = false)
        load(active)
        if (active.privilegedOperations) {
            val result = installations.active(active, InstallationService.Frp, state.installation); verify(active)
            if (result is ApiResult.Success && result.value != null) state = state.copy(installation = result.value, installationVerified = true)
            else if (result !is ApiResult.Success) { state = state.copy(installationVerified = false); failure(result) }
            else {
                val id = state.installation?.operationId ?: operationIndex.forOwner(active).firstOrNull {
                    it.domain == OperationDomain.Installation && it.resourceId == InstallationService.Frp.name
                }?.operationId
                if (id != null) installationResult(active, installations.operation(active, id, InstallationService.Frp, state.installation?.kind))
            }
        }
    }
    fun observe() = work { active -> load(active) }
    private suspend fun load(active: SessionState.Active) {
        // A cancelled refresh must not leave an earlier successful snapshot writable.
        state = state.copy(facts = null, runtime = null, frps = null, frpsAtMillis = null)
        val facts = tunnels.facts(active); verify(active)
        val runtime = tunnels.runtime(active); verify(active)
        val frps = tunnels.frps(active); verify(active)
        state = state.withReadResults(facts, runtime, frps, System.currentTimeMillis()).copy(pending = tunnels.pending(active),
            pendingInstallation = installations.pending(active).any { it.service == InstallationService.Frp })
    }
    fun select(id: String?) { if (!state.busy) state = state.copy(selectedId = id, logs = null, logsAtMillis = null, action = null) }
    fun profileIsCurrent(expected: TunnelProfileDraft?) = owner != null && activeSession === owner && expected != null && state.profileDraft === expected
    fun definitionIsCurrent(expected: TunnelDefinitionDraft?) = owner != null && activeSession === owner && expected != null && state.definitionDraft === expected
    fun editProfile(profile: TunnelProfile? = null) { if (activeSession === owner && owner != null && !state.busy && !state.editorOpen && state.pending.isEmpty()) {
        val draft = profile?.let(TunnelProfileDraft::from) ?: TunnelProfileDraft()
        state = state.copy(profileDraft = draft, initialProfile = draft, detected = null, editorVersion = ++editorSequence)
    } }
    fun updateProfile(expected: TunnelProfileDraft, draft: TunnelProfileDraft) { if (profileIsCurrent(expected) && !state.busy && state.pending.isEmpty()) state = state.copy(profileDraft = draft, detected = null) }
    fun closeProfile(expected: TunnelProfileDraft) { if (profileIsCurrent(expected) && !state.busy) state = state.copy(profileDraft = null, initialProfile = null, detected = null) }
    fun editDefinition(profileId: String, definition: TunnelDefinition? = null) { if (activeSession === owner && owner != null && !state.busy && !state.editorOpen && state.pending.isEmpty()) {
        val draft = definition?.let(TunnelDefinitionDraft::from) ?: TunnelDefinitionDraft(profileId = profileId)
        state = state.copy(definitionDraft = draft, initialDefinition = draft, editorVersion = ++editorSequence)
    } }
    fun updateDefinition(expected: TunnelDefinitionDraft, draft: TunnelDefinitionDraft) { if (definitionIsCurrent(expected) && !state.busy && state.pending.isEmpty()) state = state.copy(definitionDraft = draft) }
    fun closeDefinition(expected: TunnelDefinitionDraft) { if (definitionIsCurrent(expected) && !state.busy) state = state.copy(definitionDraft = null, initialDefinition = null) }
    fun saveProfile(expected: TunnelProfileDraft) {
        if (!profileIsCurrent(expected) || state.busy || state.pending.isNotEmpty()) return
        val request = expected.request() ?: return
        work { active ->
        if (!profileIsCurrent(expected)) return@work
        val result = tunnels.saveProfile(active, expected.id, request); verify(active); failure(result)
        state = state.copy(pending = tunnels.pending(active))
        if (result is ApiResult.Success) { state = state.copy(profileDraft = null, initialProfile = null, selectedId = result.value.id); load(active) }
    } }
    fun saveDefinition(expected: TunnelDefinitionDraft) {
        if (!definitionIsCurrent(expected) || state.busy || state.pending.isNotEmpty()) return
        val request = expected.request() ?: return
        val profiles = (state.facts as? ApiResult.Success)?.value?.profiles.orEmpty()
        if (profiles.none { it.id == expected.profileId }) return
        work { active ->
        if (!definitionIsCurrent(expected)) return@work
        val result = tunnels.saveDefinition(active, expected.id, request); verify(active); failure(result)
        state = state.copy(pending = tunnels.pending(active))
        if (result is ApiResult.Success) { state = state.copy(definitionDraft = null, initialDefinition = null); load(active) }
    } }
    fun reloadProfile(expected: TunnelProfileDraft) {
        if (profileIsCurrent(expected) && !state.busy && state.pending.isEmpty()) reloadDraft(expected, null)
    }
    fun reloadDefinition(expected: TunnelDefinitionDraft) {
        if (definitionIsCurrent(expected) && !state.busy && state.pending.isEmpty()) reloadDraft(null, expected)
    }
    private fun reloadDraft(profile: TunnelProfileDraft?, definition: TunnelDefinitionDraft?) = work { active ->
        if (!profileIsCurrent(profile) && !definitionIsCurrent(definition)) return@work
        load(active)
        if (state.pending.isNotEmpty()) return@work
        val facts = (state.facts as? ApiResult.Success)?.value ?: return@work
        if (profileIsCurrent(profile)) profile?.id?.let { id -> facts.profiles.firstOrNull { it.id == id }?.let { current -> val draft = TunnelProfileDraft.from(current); state = state.copy(profileDraft = draft, initialProfile = draft, editorVersion = ++editorSequence) } }
        if (definitionIsCurrent(definition)) definition?.id?.let { id -> facts.definitions.firstOrNull { it.id == id }?.let { current -> val draft = TunnelDefinitionDraft.from(current); state = state.copy(definitionDraft = draft, initialDefinition = draft, editorVersion = ++editorSequence) } }
    }
    fun prepareUninstall(profile: TunnelProfile, definition: TunnelDefinition? = null) {
        val facts = (state.facts as? ApiResult.Success)?.value ?: return
        fun valid() = currentProfile(profile) && owner?.controller == true && !state.editorOpen &&
            !state.pendingInstallation && state.installation?.state?.active != true &&
            (state.facts as? ApiResult.Success)?.value === facts && facts.canUninstall(profile, definition)
        if (state.busy || state.uncertain || !valid()) return
        val target = definition?.let(::TunnelRemovalTarget) ?: TunnelRemovalTarget(profile)
        work { active ->
            val current = TunnelUninstall(active.sessionInstanceId, definition?.name ?: profile.name)
            handoff = current
            try {
                val review = (tunnels.reviewUninstall(active, target) as? ApiResult.Success)?.value
                val outcome = if (review == null) TunnelHandoffResult.ReviewFailed
                    else current.run(review, ::valid, { tunnels.issueUninstall(active, review) }, { tunnels.revokeUninstall(active, it) })
                verify(active)
                state = state.copy(handoffResult = outcome, uncertain = outcome == TunnelHandoffResult.Unknown)
            } finally {
                current.close()
                if (handoff === current) handoff = null
            }
        }
    }

    fun deleteProfile(profile: TunnelProfile) {
        if (!currentProfile(profile) || state.busy ||
            (state.facts as? ApiResult.Success)?.value?.definitions?.none { it.profileId == profile.id } != true) return
        mutation(removedProfile = profile.id) { active -> tunnels.deleteProfile(active, profile) }
    }

    fun deleteDefinition(definition: TunnelDefinition) {
        val facts = (state.facts as? ApiResult.Success)?.value ?: return
        val profile = facts.profiles.singleOrNull { it.id == definition.profileId } ?: return
        if (!currentProfile(profile) || state.busy || facts.definitions.none { it === definition }) return
        mutation { active -> tunnels.deleteDefinition(active, definition) }
    }
    private fun currentProfile(profile: TunnelProfile) = activeSession === owner && owner?.privilegedOperations == true &&
        state.selectedId == profile.id && state.pending.isEmpty() &&
        (state.facts as? ApiResult.Success)?.value?.profiles?.any { it === profile } == true

    fun editToken(profile: TunnelProfile, show: (String) -> Unit) {
        if (!currentProfile(profile)) return
        work { active ->
            val result = tunnels.tokenForEditing(active, profile)
            verify(active)
            if (currentProfile(profile)) {
                if (result is ApiResult.Success) show(result.value) else failure(result)
            }
        }
    }
    fun setToken(profile: TunnelProfile, token: String) {
        if (currentProfile(profile)) mutation { active -> tunnels.setToken(active, profile, token) }
    }
    private fun mutation(removedProfile: String? = null, call: suspend (SessionState.Active) -> ApiResult<Unit>) = work { active ->
        val result = call(active)
        verify(active)
        failure(result)
        if (result is ApiResult.Success && removedProfile != null && state.selectedId == removedProfile) {
            state = state.copy(selectedId = null, logs = null, logsAtMillis = null, action = null)
        }
        state = state.copy(pending = tunnels.pending(active))
        if (result is ApiResult.Success) load(active)
    }
    fun lifecycle(profile: TunnelProfile, apply: Boolean) = work { active ->
        val result = tunnels.lifecycle(active, profile.id, apply, elevationAnswers); verify(active); failure(result)
        load(active); state = state.copy(action = result)
        if (result is ApiResult.Success && !result.value.succeeded) state = state.copy(problemCode = result.value.problemCode)
    }
    fun accept(pending: PendingTunnelMutation) = work { active ->
        if (pending.action.frps) {
            val result = tunnels.acceptFrpsFacts(active, pending); verify(active); failure(result)
            state = state.copy(frps = result, frpsAtMillis = System.currentTimeMillis(), pending = tunnels.pending(active))
            if (result is ApiResult.Success) { state = state.copy(frpsDraft = null, initialFrps = null) }
        } else {
            val result = tunnels.acceptFacts(active, pending); verify(active); failure(result)
            state = state.copy(facts = result, pending = tunnels.pending(active))
            if (result is ApiResult.Success) state = state.copy(profileDraft = null, initialProfile = null, definitionDraft = null, initialDefinition = null)
        }
    }
    fun observeFrps() = work { active ->
        state = state.copy(frps = null, frpsAtMillis = null)
        val result = tunnels.frps(active); verify(active)
        state = state.copy(frps = result, frpsAtMillis = System.currentTimeMillis(), pending = tunnels.pending(active)); failure(result)
    }
    fun editFrps() {
        if (state.busy || state.editorOpen || state.pending.isNotEmpty() || owner !== activeSession ||
            owner?.privilegedOperations != true) return
        val current = (state.frps as? ApiResult.Success)?.value ?: return
        work { active -> loadFrpsEditor(active, current.revision) }
    }
    private suspend fun loadFrpsEditor(active: SessionState.Active, revision: Long) {
        val result = tunnels.frpsEditing(active, revision)
        val editing = (result as? ApiResult.Success)?.value
        try {
            verify(active)
            failure(result)
            if (editing == null || state.pending.isNotEmpty()) return
            val draft = ManagedFrpsDraft.from(editing.configuration)
            state = state.copy(frpsDraft = draft, initialFrps = draft)
        } finally { editing?.token?.fill('\u0000') }
    }
    fun updateFrps(draft: ManagedFrpsDraft) { if (!state.busy && state.pending.isEmpty()) state = state.copy(frpsDraft = draft) }
    fun closeFrps() { if (!state.busy) { state = state.copy(frpsDraft = null, initialFrps = null) } }
    fun reloadFrpsDraft() = work { active ->
        val result = tunnels.frps(active); verify(active); failure(result)
        state = state.copy(frps = result, frpsAtMillis = System.currentTimeMillis())
        if (result is ApiResult.Success && state.pending.isEmpty() && state.frpsDraft != null)
            loadFrpsEditor(active, result.value.revision)
    }
    fun saveFrps(token: CharArray, password: CharArray) {
        val submittedOwner = activeSession; val draft = state.frpsDraft
        if (submittedOwner == null || state.busy || draft == null) { token.fill('\u0000'); password.fill('\u0000'); return }
        work { active ->
            try {
                if (active !== submittedOwner || state.frpsDraft != draft) return@work
                val request = draft.request(token, password) ?: return@work
                val result = tunnels.saveFrps(active, request); verify(active); failure(result)
                state = state.copy(pending = tunnels.pending(active))
                if (result is ApiResult.Success) state = state.copy(frps = result, frpsAtMillis = System.currentTimeMillis(), frpsDraft = null, initialFrps = null)
            } finally { token.fill('\u0000'); password.fill('\u0000') }
        }
    }
    fun lifecycleFrps(action: TunnelMutation) = work { active ->
        val result = tunnels.frpsLifecycle(active, action, elevationAnswers); verify(active); failure(result)
        val current = tunnels.frps(active); verify(active)
        state = state.copy(frpsAction = result, frps = current, frpsAtMillis = System.currentTimeMillis(), pending = tunnels.pending(active))
        if (result is ApiResult.Success && !result.value.succeeded) state = state.copy(problemCode = result.value.problemCode)
    }
    fun diagnosticsFrps() = work { active ->
        val logs = tunnels.frpsLogs(active); verify(active)
        val audit = tunnels.frpsAudit(active); verify(active)
        state = state.copy(frpsLogs = logs, frpsAudit = audit, frpsDiagnosticsAtMillis = System.currentTimeMillis())
        failure(if (logs !is ApiResult.Success) logs else audit)
    }
    fun detect(expected: TunnelProfileDraft) {
        if (!profileIsCurrent(expected) || state.busy || state.pending.isNotEmpty() || expected.mode != TunnelRuntimeMode.External || !TunnelInputs.absolutePath(expected.path.trim())) return
        work { active -> if (!profileIsCurrent(expected)) return@work; val result = tunnels.detect(active, expected.path.trim()); verify(active); state = state.copy(detected = result); failure(result) }
    }
    fun logs(profileId: String) = work { active -> val result = tunnels.logs(active, profileId); verify(active); state = state.copy(logs = result, logsAtMillis = System.currentTimeMillis()); failure(result) }
    fun recoverInstall(id: String, identified: Boolean) = work { active ->
        val pending = installations.pending(active).firstOrNull { it.service == InstallationService.Frp }
        if (pending != null && !identified) return@work
        val kinds = setOf(InstallationKind.Install, InstallationKind.Upgrade, InstallationKind.Repair, InstallationKind.Uninstall)
        val result = if (pending == null) installations.recoverById(active, id.trim(), InstallationService.Frp, kinds) else installations.identifyOriginal(active, pending, id.trim(), kinds)
        installationResult(active, result)
        
    }
    fun pollInstall() = work { active ->
        val id = state.installation?.operationId ?: return@work
        state = state.copy(installationVerified = false, uncertain = true)
        installationResult(active, installations.operation(active, id, InstallationService.Frp, state.installation?.kind))
    }
    fun cancelInstall(review: TunnelInstallationCancellation) {
        if (installationCancellation !== review) return
        dismissInstallationCancellation()
        if (activeSession !== review.owner || owner !== review.owner || !state.installationVerified || state.installation != review.operation) return
        work { active ->
            state = state.copy(installationVerified = false, uncertain = true)
            installationResult(active, installations.cancel(active, review.operation))
        }
    }
    private suspend fun installationResult(active: SessionState.Active, result: ApiResult<InstallationOperation>) {
        verify(active); failure(result)
        if (result is ApiResult.Success && result.value.service == InstallationService.Frp) {
            state = state.copy(installation = result.value, installationVerified = true, installationReadGeneration = state.installationReadGeneration + 1,
                pendingInstallation = installations.pending(active).any { it.service == InstallationService.Frp })
            if (!result.value.state.active) load(active)
        } else state = state.copy(installationVerified = false, uncertain = true)
    }
    private fun failure(result: ApiResult<*>) { state = state.copy(problemCode = (result as? ApiResult.Problem)?.code, uncertain = result is ApiResult.Transport) }
    private fun work(block: suspend (SessionState.Active) -> Unit) {
        dismissInstallationCancellation()
        val active = activeSession ?: return
        if (owner !== active) { owner = active; state = TunnelsState(); sessionEpoch++ }
        if (state.busy) return
        workGeneration++
        state = state.copy(busy = true, problemCode = null, uncertain = false, handoffResult = null)
        viewModelScope.launch {
            try { verify(active); block(active) }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { if (activeSession === active) state = state.copy(uncertain = true, installationVerified = false, pending = runCatching { tunnels.pending(active) }.getOrDefault(state.pending),
                pendingInstallation = runCatching { installations.pending(active).any { it.service == InstallationService.Frp } }.getOrDefault(state.pendingInstallation)) }
            finally { if (activeSession === active) state = state.copy(busy = false) }
        }
    }
    private fun verify(active: SessionState.Active) { if (activeSession !== active) throw CancellationException("Tunnel session changed") }
}
