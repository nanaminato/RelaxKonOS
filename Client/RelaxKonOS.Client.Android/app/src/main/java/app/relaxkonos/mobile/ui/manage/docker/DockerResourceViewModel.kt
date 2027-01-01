package app.relaxkonos.mobile.ui.manage.docker

import app.relaxkonos.mobile.core.auth.AuthSession
import androidx.compose.runtime.*
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope

import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import kotlinx.coroutines.*

internal data class DockerResourceState(val owner: SessionState.Active? = null, val busy: Boolean = false,
    val facts: DockerResourceFacts? = null, val target: DockerResourceTarget? = null, val stats: DockerContainerStats? = null,
    val logs: DockerLogs? = null, val result: DockerOperation? = null, val pending: List<PendingDockerResource> = emptyList(),
    val unresolved: List<DockerResolutionTarget>? = null, val resolution: DockerResolutionReview? = null,
    val accepted: String? = null, val blocked: String? = null, val problem: String? = null, val saved: Int = 0, val feedbackVersion: Long = 0)
internal class ResourceConfirmation(val owner: SessionState.Active, val facts: DockerResourceFacts,
    val target: DockerResourceTarget?, val change: DockerResourceChange)
internal class DockerResourceViewModel(private val session: AuthSession, private val resources: DockerResourceRepository, private val gate: DockerMutationGate) : ViewModel() {
    private var reviewGeneration = 0
    var confirmation by mutableStateOf<ResourceConfirmation?>(null); private set
    // Bind a picker to a single rendered snapshot, even if a later selection has the same image ID.
    fun archiveCurrent(snapshot: DockerResourceState) = state === snapshot && session.state.value === snapshot.owner &&
        snapshot.owner?.privilegedOperations == true && snapshot.facts?.status?.available == true &&
        !snapshot.busy && snapshot.pending.isEmpty() && snapshot.blocked == null && confirmation == null

    suspend fun exportSelected(snapshot: DockerResourceState): DockerImageArchive? {
        if (!archiveCurrent(snapshot)) return null
        val id = snapshot.target?.takeIf { it.kind == DockerResourceKind.Images }?.id ?: return null
        if (snapshot.facts?.images?.none { it.id == id } != false) return null
        val result = resources.export(requireNotNull(snapshot.owner), id)
        if (archiveCurrent(snapshot) && denied(result)) return null
        return (result as? ApiResult.Success)?.value?.takeIf { archiveCurrent(snapshot) && it.imageId == id }
    }

    fun reviewBuild(snapshot: DockerResourceState, context: DockerBuildContext) {
        if (archiveCurrent(snapshot)) requestChange(requireNotNull(snapshot.owner), requireNotNull(snapshot.facts), null,
            DockerResourceChange(DockerResourceAction.BuildImage, build = context))
    }

    fun reviewArchive(snapshot: DockerResourceState, archive: DockerImageArchive) {
        if (archiveCurrent(snapshot)) requestChange(requireNotNull(snapshot.owner), requireNotNull(snapshot.facts), null,
            DockerResourceChange(DockerResourceAction.ImportImage, archive = archive))
    }
    fun dismissConfirmation(review: ResourceConfirmation) {
        if (confirmation === review) confirmation = null
    }
    fun withdrawReview(owner: SessionState.Active?) {
        if (state.owner === owner) { reviewGeneration++; confirmation = null; state = state.copy(resolution = null) }
    }
    fun updateForce(review: ResourceConfirmation, force: Boolean) {
        if (confirmation !== review || review.change.action !in setOf(DockerResourceAction.DeleteContainer, DockerResourceAction.Stop)) return
        requestChange(review.owner, review.facts, review.target, review.change.copy(force = force, review = null))
    }
    fun requestChange(owner: SessionState.Active, facts: DockerResourceFacts, target: DockerResourceTarget?, change: DockerResourceChange) {
        if (session.state.value !== owner || state.owner !== owner || !owner.privilegedOperations || state.busy ||
            state.facts !== facts || !facts.status.available || state.pending.isNotEmpty() || state.blocked != null ||
            change.target != null && (target == null || target !== state.target)) return
        if (change.action == DockerResourceAction.DeleteContainer &&
                target?.container?.state == "running" && !change.force) {
            confirmation = ResourceConfirmation(owner, facts, target, change)
            return
        }
        val selected = state.target
        val version = ++reviewGeneration
        work {
            val result = resources.review(owner, target, change)
            verify(owner)
            if (version != reviewGeneration || state.target !== selected || state.facts !== facts) return@work
            if (denied(result)) return@work
            if (result is ApiResult.Success && result.value.matches(change))
                confirmation = ResourceConfirmation(owner, facts, target, change.copy(review = result.value))
            else state = state.copy(problem = problem(result) ?: "docker.resources.facts_changed")
        }
    }
    suspend fun observeStats(canObserve: () -> Boolean) {
        val owner = state.owner ?: return
        val id = state.target?.id ?: return
        var observedGeneration = generation
        fun eligible() = canObserve() && confirmation == null && state.resolution == null && state.owner === owner && session.state.value === owner && state.problem == null &&
            state.target?.let { it.id == id && it.container?.state == "running" } == true
        while (eligible()) {
            if (state.busy) {
                val pending = job ?: return
                pending.join()
                observedGeneration = generation
                continue
            }
            delay(3000)
            if (!eligible()) return
            if (state.busy || generation != observedGeneration) {
                observedGeneration = generation
                continue
            }
            pollStats()
            if (generation == observedGeneration) return
            val pending = job ?: return
            pending.join()
            observedGeneration = generation
        }
    }


    private var job: Job? = null
    private var generation = 0
    // Equal catalog bytes may come from a new authorization and a new selection.
    var state by mutableStateOf(DockerResourceState(), referentialEqualityPolicy()); private set
    init { viewModelScope.launch { session.state.collect { next ->
        if (next !== state.owner) { confirmation = null; job?.cancel(); generation++; state = DockerResourceState(owner = next as? SessionState.Active) }
    } } }
    fun stop() { confirmation = null; job?.cancel(); generation++; state = DockerResourceState(owner = state.owner) }
    fun refresh() = work { owner -> load(owner); state = state.copy(target = null, stats = null, logs = null, unresolved = null, accepted = null) }
    fun select(kind: DockerResourceKind, id: String) = work { owner ->
        state = state.copy(target = null, stats = null, logs = null, result = null)
        val result = resources.target(owner, kind, id); verify(owner)
        if (denied(result)) return@work
        state = state.copy(target = (result as? ApiResult.Success)?.value, problem = problem(result))
        if (kind == DockerResourceKind.Containers && result is ApiResult.Success) readStats(owner, id)
    }
    fun pollStats() = work { owner -> state.target?.container?.let { readStats(owner, state.target!!.id) } }
    fun logs() = work { owner ->
        val target = state.target?.takeIf { it.kind == DockerResourceKind.Containers } ?: return@work
        val result = resources.logs(owner, target.id); verify(owner)
        if (denied(result)) return@work
        state = state.copy(logs = (result as? ApiResult.Success)?.value, problem = problem(result))
    }
    fun change(review: ResourceConfirmation) {
        if (confirmation !== review || review.change.review == null) return
        confirmation = null
        if (session.state.value !== review.owner || state.owner !== review.owner || state.facts !== review.facts ||
            review.target != null && state.target !== review.target) return
        state = state.copy(result = null)
        work { owner ->
            val outcome = resources.change(owner, review.facts, review.target, review.change); verify(owner)
            val result = outcome.result
            if (denied(result)) return@work
            val success = result is ApiResult.Success && result.value.success
            state = state.copy(target = null, stats = null, logs = null, result = (result as? ApiResult.Success)?.value,
                saved = state.saved + if (success) 1 else 0)
            showFacts(owner, outcome.facts)
            state = state.copy(problem = when {
                outcome.storageFailed -> "docker.control.recovery_storage_failed"
                problem(result) != null -> problem(result)
                success && (outcome.facts !is ApiResult.Success || !outcome.facts.value.status.available) -> "docker.control.refresh_failed"
                else -> state.problem
            })
        }
    }
    fun findResolutions() = work { owner ->
        if (!owner.privilegedOperations) return@work
        state = state.copy(unresolved = null, accepted = null)
        val result = resources.pendingResolutions(owner)
        verify(owner)
        if (denied(result)) return@work
        state = state.copy(unresolved = (result as? ApiResult.Success)?.value, problem = problem(result))
    }

    fun reviewResolution(target: DockerResolutionTarget) {
        if (target !in state.unresolved.orEmpty() || state.busy) return
        val version = ++reviewGeneration
        work { owner ->
            if (!owner.privilegedOperations) return@work
            val result = resources.reviewResolution(owner, target)
            verify(owner)
            if (denied(result)) return@work
            if (version == reviewGeneration)
                state = state.copy(resolution = (result as? ApiResult.Success)?.value, problem = problem(result))
        }
    }

    fun acceptResolution(review: DockerResolutionReview) {
        if (state.busy || state.resolution !== review || session.state.value !== state.owner ||
            state.owner?.privilegedOperations != true) return
        work { owner ->
            val result = resources.acceptResolution(owner, review)
            verify(owner)
            val accepted = result is ApiResult.Success && result.value.status.available
            showFacts(owner, result)
            state = state.copy(target = null, stats = null, logs = null,
                unresolved = if (accepted) state.unresolved?.minus(review.target) else null,
                accepted = review.target.operationId.takeIf { accepted },
                problem = problem(result) ?: if (!accepted) "docker.control.unverified" else state.problem)
        }
    }

    fun accept(marker: PendingDockerResource) = work { owner ->
        val result = resources.acceptFacts(owner, marker); verify(owner); showFacts(owner, result)
        state = state.copy(target = null, stats = null, logs = null, problem = problem(result) ?: state.problem)
    }
    private suspend fun readStats(owner: SessionState.Active, id: String) {
        val result = resources.stats(owner, id); verify(owner)
        if (denied(result)) return
        state = state.copy(stats = (result as? ApiResult.Success)?.value, problem = problem(result))
    }
    private suspend fun load(owner: SessionState.Active) {
        val result = resources.facts(owner); verify(owner)
        showFacts(owner, result)
    }
    private suspend fun showFacts(owner: SessionState.Active, result: ApiResult<DockerResourceFacts>) {
        if (denied(result)) return
        val gateResult = try { if (owner.privilegedOperations) gate.check(owner) else ApiResult.Success(Unit) }
        catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) { ApiResult.Transport(null) }
        verify(owner)
        val pending = try { resources.pending(owner) }
        catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) {
            state = state.copy(facts = null, blocked = "docker.control.recovery_storage_failed", problem = "docker.control.recovery_storage_failed")
            return
        }
        state = state.copy(facts = (result as? ApiResult.Success)?.value, pending = pending,
            blocked = problem(gateResult), problem = problem(result))
    }
    // A rejected resource read cannot leave earlier details or an actionable review visible.
    // The durable operation journal is independent and is re-read by work's finally block.
    private fun denied(result: ApiResult<*>): Boolean {
        if (result !is ApiResult.Problem || (result.status != 401 && result.status != 403)) return false
        reviewGeneration++
        confirmation = null
        state = DockerResourceState(owner = state.owner, busy = state.busy, pending = state.pending,
            feedbackVersion = state.feedbackVersion, problem = result.code)
        return true
    }

    private fun problem(result: ApiResult<*>): String? = when (result) {
        is ApiResult.Problem -> result.code; is ApiResult.Transport -> "docker.control.unverified"; is ApiResult.Success -> null
    }
    private fun work(block: suspend (SessionState.Active) -> Unit) {
        confirmation = null
        val owner = state.owner ?: return
        if (state.busy || ServerCapabilities.DOCKER !in owner.capabilities) return
        val request = ++generation; state = state.copy(busy = true, resolution = null, problem = null, feedbackVersion = state.feedbackVersion + 1)
        job = viewModelScope.launch {
            try { block(owner) }
            catch (cancelled: CancellationException) {
                if (current(owner, request)) state = state.copy(facts = null, target = null, stats = null, logs = null,
                    problem = "docker.control.unverified")
                throw cancelled
            }
            catch (_: Exception) { if (current(owner, request)) state = state.copy(facts = null, target = null, stats = null, logs = null, problem = "docker.control.unverified") }
            finally { if (current(owner, request)) state = state.copy(busy = false,
                pending = runCatching { resources.pending(owner) }.getOrDefault(state.pending)) }
        }
    }
    private fun current(owner: SessionState.Active, request: Int) = state.owner === owner && session.state.value === owner && generation == request
    private suspend fun verify(owner: SessionState.Active) {
        currentCoroutineContext().ensureActive()
        if (state.owner !== owner || session.state.value !== owner) throw CancellationException("Docker resource session changed")
    }
}
