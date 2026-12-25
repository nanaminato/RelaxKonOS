package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.withLock

data class DockerControlOutcome(val result: ApiResult<Unit>, val facts: ApiResult<DockerControlFacts>, val storageFailed: Boolean = false)

class DockerControlRepository(private val gateway: RelaxKonGateway, private val session: AuthSession, private val journal: DockerControlJournal, private val gate: DockerMutationGate) {
    fun pending(owner: SessionState.Active) = journal.pending(owner.also(::verify))
    suspend fun facts(owner: SessionState.Active): ApiResult<DockerControlFacts> {
        val status = read(owner, gateway::dockerStatus); if (status !is ApiResult.Success) return failure(status)
        val mirrors = read(owner, gateway::dockerMirrors); if (mirrors !is ApiResult.Success) return failure(mirrors)
        return ApiResult.Success(DockerControlFacts(status.value, mirrors.value))
    }
    suspend fun review(owner: SessionState.Active, action: DockerEngineAction): ApiResult<DockerEngineReview> {
        require(owner.privilegedOperations)
        return read(owner) { url, token -> gateway.dockerEngineReview(url, token, action) }
    }

    suspend fun change(owner: SessionState.Active, expected: DockerControlFacts, change: DockerControlChange): DockerControlOutcome = gate.mutex.withLock {
        verify(owner)
        val allowed = gate.check(owner); if (allowed !is ApiResult.Success) return@withLock DockerControlOutcome(failure(allowed), ApiResult.Transport(null))
        validate(expected, change)
        val before = facts(owner); if (before !is ApiResult.Success) return@withLock DockerControlOutcome(failure(before), before)
        if (before.value != expected) return@withLock DockerControlOutcome(ApiResult.Problem(409, "docker.control.facts_changed", null), before)
        var marker: PendingDockerControl? = null
        var savedMirror: DockerImageMirror? = null
        fun ApiResult<DockerImageMirror>.acknowledge(): ApiResult<Unit> = when (this) {
            is ApiResult.Success -> {
                val matchingId = if (change.kind == DockerControlKind.MirrorCreate)
                    expected.mirrors.none { it.id == value.id } else value.id == change.target
                if (value.default || !matchingId || !requireNotNull(change.mirror).matches(value))
                    ApiResult.Transport("Mismatched mirror result")
                else {
                    savedMirror = value
                    ApiResult.Success(Unit)
                }
            }
            else -> failure(this)
        }
        val result = session.authenticated { url, token ->
            verify(owner)
            // A refresh-token retry must reread the approved facts before resending a rejected request.
            val latest = facts(owner); if (latest !is ApiResult.Success) return@authenticated failure<Unit>(latest)
            if (latest.value != expected) return@authenticated ApiResult.Problem(409, "docker.control.facts_changed", null)
            currentCoroutineContext().ensureActive()
            verify(owner)
            if (change.engine != null && change.review?.current() != true)
                return@authenticated ApiResult.Problem(409, "docker.control.facts_changed", null)
            if (marker == null) marker = journal.begin(owner, change)
            val action = change.engine
            if (action != null) {
                val review = requireNotNull(change.review)
                val response = gateway.dockerEngineApply(url, token, review)
                if (response !is ApiResult.Success) return@authenticated failure<Unit>(response)
                val receipt = response.value
                if (receipt.operationId != review.operationId) ApiResult.Transport(null)
                else if (receipt.phase == "verified" && receipt.operation.success) ApiResult.Success(Unit)
                else ApiResult.Problem(409, receipt.operation.problemCode, null)
            } else when (change.kind) {
                DockerControlKind.MirrorCreate -> gateway.dockerCreateMirror(url, token, requireNotNull(change.mirror)).acknowledge()
                DockerControlKind.MirrorUpdate -> gateway.dockerUpdateMirror(url, token, requireNotNull(change.target), requireNotNull(change.mirror)).acknowledge()
                DockerControlKind.MirrorDelete -> gateway.dockerDeleteMirror(url, token, requireNotNull(change.target))
                DockerControlKind.MirrorSelect -> gateway.dockerSelectMirror(url, token, change.target.takeUnless { it == DockerImageMirror.DEFAULT_ID })
                else -> error("Unexpected Docker change")
            }
        }
        verify(owner)
        val verifiedFacts = try { facts(owner) }
        catch (cancelled: CancellationException) {
            currentCoroutineContext().ensureActive()
            verify(owner)
            ApiResult.Transport(null)
        } catch (_: Exception) { verify(owner); ApiResult.Transport(null) }
        currentCoroutineContext().ensureActive()
        verify(owner)
        val storageFailed = if (result is ApiResult.Success && verifiedFacts is ApiResult.Success &&
            verifiedFacts.value.reflects(change, savedMirror)) {
            try { journal.complete(requireNotNull(marker)); false } catch (_: Exception) { true }
        } else false
        // Keep the write receipt separate from the one follow-up read and local marker cleanup.
        DockerControlOutcome(result, verifiedFacts, storageFailed)
    }
    suspend fun acceptFacts(owner: SessionState.Active, marker: PendingDockerControl): ApiResult<DockerControlFacts> = gate.mutex.withLock {
        verify(owner); require(marker in journal.pending(owner))
        if (DockerControlChange(marker.kind).engine != null) {
            val result = read(owner) { url, token -> gateway.dockerEngineReceipt(url, token, marker.markerId) }
            if (result is ApiResult.Success) {
                if (result.value.operationId != marker.markerId || result.value.phase !in setOf("verified", "refused"))
                    return@withLock ApiResult.Problem(409, "docker.control.unverified", null)
            } else if (result !is ApiResult.Problem || result.status != 404) return@withLock failure(result)
        }
        facts(owner).also { if (it is ApiResult.Success) journal.complete(marker) }
    }
    private fun validate(facts: DockerControlFacts, change: DockerControlChange) {
        val action = change.engine
        if (action != null) {
            require(change.review?.action == action && change.target == null && change.mirror == null)
            if (action != DockerEngineAction.Start) require(facts.status.available)
        } else when (change.kind) {
            DockerControlKind.MirrorCreate -> require(DockerMirrorValidation.valid(requireNotNull(change.mirror)))
            DockerControlKind.MirrorUpdate, DockerControlKind.MirrorDelete -> {
                require(facts.mirrors.any { it.id == change.target && !it.default })
                if (change.kind == DockerControlKind.MirrorUpdate) require(DockerMirrorValidation.valid(requireNotNull(change.mirror)))
            }
            DockerControlKind.MirrorSelect -> require(facts.mirrors.any { it.id == change.target })
            else -> error("Unexpected Docker change")
        }
    }
    private suspend fun <T> read(owner: SessionState.Active, request: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        verify(owner); return session.authenticated { url, token -> verify(owner); request(url, token) }.also { verify(owner) }
    }
    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("Docker control session changed")
        require(ServerCapabilities.DOCKER in owner.capabilities)
    }
    private fun DockerMirrorRequest.matches(saved: DockerImageMirror): Boolean {
        val candidate = endpoint.trim().let { if ("://" in it) it else "https://$it" }
        val uri = java.net.URI(candidate)
        val authority = uri.host.lowercase() + if (uri.port == -1 || uri.port == 443) "" else ":${uri.port}"
        return saved.name == name.trim() && saved.endpoint == authority
    }

    private fun DockerControlFacts.reflects(change: DockerControlChange, saved: DockerImageMirror?) = when (change.kind) {
        DockerControlKind.MirrorCreate, DockerControlKind.MirrorUpdate -> saved != null && saved in mirrors
        DockerControlKind.MirrorDelete -> mirrors.none { it.id == change.target }
        DockerControlKind.MirrorSelect -> mirrors.singleOrNull { it.selected }?.id == change.target
        DockerControlKind.EngineStart, DockerControlKind.EngineRestart -> status.available
        DockerControlKind.EngineStop -> !status.available && status.problemCode == "docker.unavailable"
    }

    private fun <T> failure(result: ApiResult<*>): ApiResult<T> = when (result) {
        is ApiResult.Problem -> result; is ApiResult.Transport -> result; is ApiResult.Success -> error("Expected failed result")
    }
}
