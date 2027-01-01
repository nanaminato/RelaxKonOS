package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import java.security.MessageDigest
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Keep this exact intent for explicit retries; the journal can recover its key after process death. */
class InstallationSubmission internal constructor(
    internal val owner: SessionState.Active, val kind: InstallationKind, val request: InstallationRequest,
    internal val pending: PendingInstallationRequest,
)

class InstallationRepository(
    private val gateway: RelaxKonGateway,
    private val session: AuthSession,
    private val elevations: ElevationRepository,
    private val index: OperationIndex,
    private val journal: InstallationRequestJournal,
) {
    private val mutations = Mutex()

    fun prepare(owner: SessionState.Active, kind: InstallationKind, request: InstallationRequest): InstallationSubmission {
        verify(owner)
        require(request.confirmed)
        require(owner.privilegedOperations && request.service.capability in owner.capabilities)
        val digest = MessageDigest.getInstance("SHA-256").digest(InstallationWire.request(request, kind).toByteArray())
            .joinToString("") { "%02x".format(it) }
        val frozenKey = when (request) {
            is ManagedRuntimeInstallationRequest -> request.key
            is ComponentFrozenInstallationRequest -> org.json.JSONObject(request.planRequestJson).getString("idempotencyKey").also { require(it.isNotBlank() && it.length <= 128) }
            else -> ""
        }
        return InstallationSubmission(owner, kind, request, journal.begin(owner, request.service, kind, digest, frozenKey))
    }

    fun pending(owner: SessionState.Active): List<PendingInstallationRequest> { verify(owner); return journal.pending(owner) }

    /** No transport retry. Reinvocation is an explicit retry with the original key and options. */
    suspend fun submit(intent: InstallationSubmission, provider: ElevationAnswerProvider): ApiResult<InstallationOperation> = mutations.withLock {
        val owner = intent.owner
        verify(owner)
        val saved = journal.pending(owner).singleOrNull {
            it.service == intent.request.service && it.kind == intent.kind &&
                it.key == intent.pending.key && it.fingerprint == intent.pending.fingerprint
        } ?: return@withLock ApiResult.Transport(null)
        NginxDiagnostics.event("install.submit service=${intent.request.service} kind=${intent.kind} attempted=${saved.attempted} knownId=${saved.operationId}")
        if (saved.operationId != null) return@withLock recoverLinked(owner, saved)
        if (saved.attempted) {
            // Query facts before any explicit replay. An active operation is not proof of this key's ownership.
            when (val active = active(owner, intent.request.service)) {
                is ApiResult.Problem -> return@withLock active
                is ApiResult.Transport -> return@withLock active
                is ApiResult.Success -> Unit
            }
        }
        if (saved !in journal.pending(owner)) return@withLock ApiResult.Transport(null)
        val attempted = saved.copy(attempted = true)
        journal.update(attempted)
        val guardedProvider = ElevationAnswerProvider { _, capability, target ->
            verify(owner)
            val answer = provider.answer(owner, capability, target)
            if (session.state.value !== owner) {
                answer?.password?.fill('\u0000')
                verify(owner)
            }
            answer
        }
        val result = elevations.withElevation(intent.request.service.elevation, intent.request.service.elevationTarget, guardedProvider) { url, token ->
            verify(owner)
            gateway.startInstallation(url, token, intent.kind, intent.request, intent.pending.key)
        }
        NginxDiagnostics.event("install.response ${NginxDiagnostics.result(result)} operation=${(result as? ApiResult.Success)?.value?.operationId} state=${(result as? ApiResult.Success)?.value?.state}")
        verify(owner)
        when (result) {
            is ApiResult.Success -> {
                if (result.value.service != intent.request.service || result.value.kind != intent.kind ||
                    attempted !in journal.pending(owner) || !matchesLocalIdentity(owner, result.value))
                    return@withLock ApiResult.Transport("Installation response does not match the request.")
                // Persist the ID before dropping the unresolved request. Failed index writes retain recovery evidence.
                val linked = attempted.copy(operationId = result.value.operationId)
                journal.update(linked)
                record(owner, result.value)
                journal.complete(linked)
            }
            is ApiResult.Problem -> {
                // Only a never-ambiguous explicit preflight refusal proves nothing was queued.
                if (!saved.attempted && result.status in setOf(400, 401, 403)) journal.complete(attempted)
            }
            is ApiResult.Transport -> Unit
        }
        result
    }

    suspend fun runtimeRecovery(owner: SessionState.Active, action: String, body: JsonBody,
        provider: ElevationAnswerProvider): ApiResult<String> {
        require(action in setOf("retry", "stop", "close", "compensate"))
        return runtimeWrite(owner, "${ManagedRuntimeRoutes.RECOVERY}/$action", body, provider)
    }
    suspend fun singBoxRecovery(owner: SessionState.Active, action: String, body: JsonBody, provider: ElevationAnswerProvider): ApiResult<String> {
        require(action in setOf("retry", "stop", "close"))
        return runtimeWrite(owner, "${ManagedRuntimeRoutes.recovery("sing-box")}/$action", body, provider, InstallationService.SingBox)
    }
    suspend fun prepareRuntimeResources(owner: SessionState.Active, provider: ElevationAnswerProvider) =
        runtimeWrite(owner, ManagedRuntimeRoutes.RESOURCES, JsonBody(), provider)

    private suspend fun runtimeWrite(owner: SessionState.Active, route: String, body: JsonBody,
        provider: ElevationAnswerProvider, service: InstallationService = InstallationService.Mihomo): ApiResult<String> = mutations.withLock {
        verify(owner)
        require(owner.privilegedOperations && service.capability in owner.capabilities)
        val key = UUID.randomUUID().toString()
        val result = elevations.withElevation(service.elevation, service.elevationTarget, ElevationAnswerProvider { _, capability, target ->
            verify(owner)
            val answer = provider.answer(owner, capability, target)
            if (session.state.value !== owner) { answer?.password?.fill('\u0000'); verify(owner) }
            answer
        }) { url, token ->
            verify(owner)
            gateway.managedRuntime(url, token, "POST", route, body, key)
        }
        verify(owner)
        result
    }

    private suspend fun lookupOperation(owner: SessionState.Active, id: String): ApiResult<InstallationOperation> {
        val canonical = InstallationRoutes.operationId(id)
        val result = read(owner) { url, token -> gateway.installation(url, token, canonical) }
        return if (result is ApiResult.Success &&
            (result.value.operationId != canonical || !matchesLocalIdentity(owner, result.value))) ApiResult.Transport(null) else result
    }

    private fun matchesLocalIdentity(owner: SessionState.Active, operation: InstallationOperation): Boolean {
        val resource = index.resourceFor(owner, OperationDomain.Installation, operation.operationId)
        if (resource != null && resource != operation.service.name) return false
        return journal.pending(owner).none {
            it.operationId == operation.operationId && (it.service != operation.service || it.kind != operation.kind)
        }
    }

    private suspend fun recoverLinked(owner: SessionState.Active, pending: PendingInstallationRequest): ApiResult<InstallationOperation> {
        val result = lookupOperation(owner, requireNotNull(pending.operationId))
        if (result is ApiResult.Success) {
            if (result.value.service != pending.service || result.value.kind != pending.kind ||
                pending !in journal.pending(owner)) return ApiResult.Transport(null)
            record(owner, result.value)
            verify(owner)
            journal.complete(pending)
        }
        return result
    }

    private fun retainObservation(owner: SessionState.Active, operation: InstallationOperation) {
        record(owner, operation)
        // Discovery resolves only a request already linked to this exact service and action.
        journal.pending(owner).filter {
            it.operationId == operation.operationId && it.service == operation.service && it.kind == operation.kind
        }.forEach { verify(owner); journal.complete(it) }
    }

    /** A persisted reference carries a service. A live page also knows the original action. */
    suspend fun operation(owner: SessionState.Active, id: String, service: InstallationService,
        kind: InstallationKind?): ApiResult<InstallationOperation> {
        val result = lookupOperation(owner, id)
        if (result is ApiResult.Success) {
            if (result.value.service != service || kind != null && result.value.kind != kind)
                return ApiResult.Transport(null)
            retainObservation(owner, result.value)
        }
        return result
    }

    /** Validate the caller's service and action scope before publishing or resolving a receipt. */
    suspend fun recoverById(owner: SessionState.Active, id: String, expectedService: InstallationService?,
        expectedKinds: Set<InstallationKind>): ApiResult<InstallationOperation> {
        val kinds = expectedKinds.toSet()
        require(kinds.isNotEmpty())
        return mutations.withLock {
            val result = lookupOperation(owner, id)
            if (result is ApiResult.Success) {
                if (expectedService != null && result.value.service != expectedService || result.value.kind !in kinds)
                    return@withLock ApiResult.Transport(null)
                retainObservation(owner, result.value)
                verify(owner)
                index.reveal(owner, OperationDomain.Installation, result.value.operationId)
            }
            result
        }
    }

    /** Only explicit identification of the unchanged original request can resolve an unknown request key. */
    suspend fun identifyOriginal(owner: SessionState.Active, pending: PendingInstallationRequest, id: String,
        expectedKinds: Set<InstallationKind>): ApiResult<InstallationOperation> {
        val kinds = expectedKinds.toSet()
        require(kinds.isNotEmpty())
        return mutations.withLock {
            verify(owner); require(pending in journal.pending(owner))
            if (pending.kind !in kinds) return@withLock ApiResult.Transport(null)
            val result = lookupOperation(owner, id)
            if (result is ApiResult.Success) {
                if (result.value.service != pending.service || result.value.kind != pending.kind ||
                    (pending.operationId != null && pending.operationId != result.value.operationId) || pending !in journal.pending(owner))
                    return@withLock ApiResult.Transport(null)
                record(owner, result.value)
                verify(owner)
                index.reveal(owner, OperationDomain.Installation, result.value.operationId)
                journal.complete(pending)
            }
            result
        }
    }

    suspend fun active(owner: SessionState.Active, service: InstallationService,
        previous: InstallationOperation? = null): ApiResult<InstallationOperation?> {
        return read(owner) { url, token -> gateway.activeInstallation(url, token, service) }.let { result ->
            if (result is ApiResult.Success && result.value != null) {
                if (result.value.service != service || !result.value.state.active ||
                    previous != null && previous.operationId == result.value.operationId && previous.kind != result.value.kind ||
                    !matchesLocalIdentity(owner, result.value)) return ApiResult.Transport("Invalid active installation response.")
                record(owner, result.value)
            }
            result
        }
    }

    /** Explicitly stop tracking an unresolved request without replaying it or asserting its outcome. */
    suspend fun acceptCurrentFacts(owner: SessionState.Active, pending: PendingInstallationRequest): ApiResult<Unit> = mutations.withLock {
        verify(owner); require(pending in journal.pending(owner))
        when (val current = active(owner, pending.service)) {
            is ApiResult.Problem -> current
            is ApiResult.Transport -> current
            is ApiResult.Success -> if (current.value != null) ApiResult.Problem(409, InstallationProblemCodes.RESOURCE_CONFLICT, null)
                else { journal.complete(pending); ApiResult.Success(Unit) }
        }
    }

    /** The returned operation may still be running. Callers must query it until a real terminal state. */
    suspend fun cancel(owner: SessionState.Active, reviewed: InstallationOperation): ApiResult<InstallationOperation> = mutations.withLock {
        verify(owner)
        if (!owner.privilegedOperations || reviewed.service.capability !in owner.capabilities ||
            !reviewed.state.active || !reviewed.cancellable || !matchesLocalIdentity(owner, reviewed))
            return@withLock ApiResult.Transport(null)
        val operationId = InstallationRoutes.operationId(reviewed.operationId)
        val key = UUID.nameUUIDFromBytes("installation-cancel:${owner.serviceId}:${owner.userId}:${owner.workspaceId}:$operationId".toByteArray(Charsets.UTF_8)).toString()
        read(owner) { url, token -> gateway.cancelInstallation(url, token, operationId, key) }.let { result ->
            if (result is ApiResult.Success) {
                if (result.value.operationId != operationId || result.value.service != reviewed.service ||
                    result.value.kind != reviewed.kind || !matchesLocalIdentity(owner, result.value))
                    return@withLock ApiResult.Transport(null)
                record(owner, result.value)
            }
            result
        }
    }

    suspend fun fileReference(owner: SessionState.Active, service: InstallationService, path: String): ApiResult<InstallationFileReference> {
        require(service.acceptsPackage && path.isNotBlank())
        return read(owner) { url, token -> gateway.installationFileReference(url, token, service, path) }
    }

    /** PickedDocument reopens its stream for the single authorized 401 retry. No full package in memory. */
    suspend fun upload(owner: SessionState.Active, service: InstallationService, document: PickedDocument,
        onProgress: ((Long) -> Unit)? = null): ApiResult<InstallationFileReference> {
        require(service.acceptsPackage)
        return read(owner) { url, token -> gateway.uploadInstallationPackage(url, token, service,
            document.displayName, document.length, { verify(owner); document.open() },
            { written -> verify(owner); onProgress?.invoke(written) }) }
    }

    /** A known ID always takes precedence; otherwise only active discovery is possible on this API. */
    suspend fun recover(owner: SessionState.Active, pending: PendingInstallationRequest): ApiResult<InstallationOperation?> =
        mutations.withLock {
            verify(owner)
            require(pending.serviceId == owner.serviceId && pending.userId == owner.userId && pending.workspaceId == owner.workspaceId)
            if (pending !in journal.pending(owner)) return@withLock ApiResult.Transport(null)
            if (pending.operationId == null) active(owner, pending.service) else recoverLinked(owner, pending)
        }

    private suspend fun <T> read(owner: SessionState.Active, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        verify(owner)
        val result = session.authenticated { url, token -> verify(owner); call(url, token) }
        currentCoroutineContext().ensureActive()
        verify(owner)
        return result
    }
    private fun record(owner: SessionState.Active, operation: InstallationOperation) {
        verify(owner)
        index.record(owner, OperationDomain.Installation, operation.service.name, operation.operationId)
    }
    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("Installation session changed")
    }
}
