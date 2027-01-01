package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.OutboundProxyChange
import app.relaxkonos.mobile.core.net.OutboundProxyReview
import app.relaxkonos.mobile.core.net.ComposeUninstallGrant
import app.relaxkonos.mobile.core.net.ComposeUninstallReview
import java.time.Instant
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DockerLogs
import app.relaxkonos.mobile.core.net.DockerOperation
import app.relaxkonos.mobile.core.net.DockerStack
import app.relaxkonos.mobile.core.net.DockerStackActionReview
import app.relaxkonos.mobile.core.net.DockerStackOperation
import app.relaxkonos.mobile.core.net.DockerStackOperationDiagnostics
import app.relaxkonos.mobile.core.net.DockerStackPreview
import app.relaxkonos.mobile.core.net.DockerStackService
import app.relaxkonos.mobile.core.net.DockerStatus
import app.relaxkonos.mobile.core.net.RelaxKonGateway
import app.relaxkonos.mobile.core.net.DockerSourceSelection
import app.relaxkonos.mobile.core.net.DockerSourceTarget
import app.relaxkonos.mobile.core.net.DockerSourceReport
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Session-scoped Docker facade. It serializes refresh-token retries and never talks to an Engine directly. */
class DockerRepository(
    private val gateway: RelaxKonGateway,
    private val session: AuthSession,
    private val operationIndex: OperationIndex,
    private val gate: DockerMutationGate,
) {
    private val reads = Mutex()
    suspend fun proxyStatus(owner: SessionState.Active) = read(owner) { url, token -> gateway.outboundProxyStatus(url, token) }
    suspend fun reviewProxy(owner: SessionState.Active, change: OutboundProxyChange) =
        read(owner) { url, token -> gateway.reviewOutboundProxy(url, token, change) }
    suspend fun applyProxy(owner: SessionState.Active, review: OutboundProxyReview) =
        read(owner) { url, token -> gateway.applyOutboundProxy(url, token, review) }
    suspend fun proxyReceipt(owner: SessionState.Active, id: String) =
        read(owner) { url, token -> gateway.outboundProxyReceipt(url, token, id) }
    suspend fun status(owner: SessionState.Active) = read(owner) { url, token -> gateway.dockerStatus(url, token) }
    suspend fun reviewSource(owner: SessionState.Active, target: DockerSourceTarget,
        selection: DockerSourceSelection): ApiResult<DockerSourceReport> {
        if (!owner.controller || !selection.valid()) return ApiResult.Transport(null)
        val ticket = when (val result = read(owner) { url, token ->
            gateway.dockerSelectSource(url, token, target, selection)
        }) {
            is ApiResult.Success -> result.value
            is ApiResult.Problem -> return result
            is ApiResult.Transport -> return result
        }
        currentCoroutineContext().ensureActive()
        return read(owner) { url, token ->
            if (ticket.expiresAt <= System.currentTimeMillis() / 1000) ApiResult.Problem(409, "docker.source_conflict", null)
            else gateway.dockerSourceReview(url, token, target, ticket)
        }
    }

    suspend fun inventory(owner: SessionState.Active) = read(owner) { url, token -> gateway.dockerInventory(url, token) }
    /** The reference list the operator has to see before deciding to release a volume's data. */
    suspend fun volumeDetails(owner: SessionState.Active, name: String) = read(owner) { url, token -> gateway.dockerVolumeDetails(url, token, name) }
    /** Releases a volume's data. The server refuses while a container still references it. */
    suspend fun stacks(owner: SessionState.Active) = read(owner) { url, token -> gateway.dockerStacks(url, token) }
    suspend fun services(owner: SessionState.Active, name: String) = read(owner) { url, token -> gateway.dockerStackServices(url, token, name) }
    suspend fun logs(owner: SessionState.Active, id: String, tail: Int) = read(owner) { url, token -> gateway.dockerContainerLogs(url, token, id, tail) }

    /** Parses a definition without applying it. The answer is what the operator approves. */
    suspend fun previewStack(owner: SessionState.Active, name: String, composeYaml: String): ApiResult<DockerStackPreview> =
        read(owner) { url, token -> gateway.dockerStackPreview(url, token, name, composeYaml) }

    /**
     * Persists a request identity before submission. Authentication retries keep that exact key;
     * a lost receipt is recovered through the read-only lookup, never a fresh deployment.
     */
    suspend fun deployStack(owner: SessionState.Active, name: String, composeYaml: String, definitionVersion: String): ApiResult<DockerStackOperation> {
        return mutate(owner, name, "deploy") { url, token, key -> gateway.dockerStackDeploy(url, token, name, composeYaml, definitionVersion, key) }
    }

    private suspend fun <T> uninstall(owner: SessionState.Active, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        if (!owner.controller || !owner.privilegedOperations || session.state.value !== owner) return ApiResult.Transport(null)
        var sent = false
        return read(owner) { url, token ->
            if (sent) ApiResult.Transport(null) else {
                sent = true
                call(url, token)
            }
        }
    }

    suspend fun reviewUninstall(owner: SessionState.Active, name: String) =
        uninstall(owner) { url, token -> gateway.reviewComposeUninstall(url, token, name) }

    suspend fun issueUninstall(owner: SessionState.Active, review: ComposeUninstallReview) =
        uninstall(owner) { url, token ->
            if (review.localDeadline <= Instant.now()) ApiResult.Transport(null)
            else gateway.authorizeComposeUninstall(url, token, review)
        }

    suspend fun revokeUninstall(owner: SessionState.Active, grant: ComposeUninstallGrant) =
        uninstall(owner) { url, token -> gateway.revokeComposeUninstall(url, token, grant) }

    suspend fun reviewAction(owner: SessionState.Active, name: String, action: String) =
        read(owner) { url, token -> gateway.dockerStackActionReview(url, token, name, action) }

    suspend fun stackAction(owner: SessionState.Active, review: DockerStackActionReview): ApiResult<DockerStackOperation> =
        mutate(owner, review.projectName, review.action) { url, token, key -> gateway.dockerStackAction(url, token, review, key) }

    suspend fun stackOperations(owner: SessionState.Active, name: String, limit: Int = 20): ApiResult<List<DockerStackOperation>> =
        read(owner) { url, token -> gateway.dockerStackOperations(url, token, name, limit).let {
            if (it is ApiResult.Success && it.value.any { operation -> operation.projectName != name }) ApiResult.Transport(null) else it
        } }

    suspend fun stackOperation(owner: SessionState.Active, project: String, operationId: String): ApiResult<DockerStackOperation> =
        read(owner) { url, token -> checked(gateway.dockerStackOperation(url, token, operationId)) {
            it.operationId == operationId && it.projectName == project
        } }

    suspend fun stackOperationDiagnostics(owner: SessionState.Active, operationId: String): ApiResult<DockerStackOperationDiagnostics> =
        read(owner) { url, token -> gateway.dockerStackOperationDiagnostics(url, token, operationId) }

    suspend fun cancelStackOperation(owner: SessionState.Active, project: String, operationId: String): ApiResult<DockerStackOperation> {
        val key = UUID.nameUUIDFromBytes("cancel:${owner.serviceId}:${owner.userId}:${owner.workspaceId}:$operationId".toByteArray(Charsets.UTF_8)).toString()
        return read(owner) { url, token -> checked(gateway.dockerStackOperationCancel(url, token, operationId, key)) {
            it.operationId == operationId && it.projectName == project
        } }
    }

    private fun checked(result: ApiResult<DockerStackOperation>, matches: (DockerStackOperation) -> Boolean): ApiResult<DockerStackOperation> =
        if (result is ApiResult.Success && !matches(result.value)) ApiResult.Transport(null) else result

    fun pendingRequests(owner: SessionState.Active) = gate.compose.pending(owner)

    suspend fun recoverRequest(owner: SessionState.Active, record: PendingDockerCompose): ApiResult<DockerStackOperation> = gate.mutex.withLock {
        require(record in gate.compose.pending(owner))
        val result = read(owner) { url, token ->
            gateway.dockerStackOperationByRequest(url, token, record.requestKey).also {
                if (it is ApiResult.Success) require(it.value.projectName == record.project && it.value.kind.wire == record.action)
            }
        }
        if (result is ApiResult.Success) {
            operationIndex.record(owner, OperationDomain.Compose, result.value.projectName, result.value.operationId)
            gate.compose.complete(record)
        }
        result
    }

    private suspend fun mutate(owner: SessionState.Active, project: String, action: String, call: suspend (String, String, String) -> ApiResult<DockerStackOperation>): ApiResult<DockerStackOperation> = gate.mutex.withLock {
        if (session.state.value !== owner) throw CancellationException("Docker session changed")
        val allowed = gate.check(owner)
        when (allowed) {
            is ApiResult.Problem -> allowed
            is ApiResult.Transport -> allowed
            is ApiResult.Success -> {
                var pending: PendingDockerCompose? = null
                val result = read(owner) { url, token ->
                    val record = pending ?: gate.compose.begin(owner, project, action).also { pending = it }
                    checked(call(url, token, record.requestKey)) { it.projectName == project && it.kind.wire == action }
                }
                pending?.let { record ->
                    if (result is ApiResult.Success) {
                        operationIndex.record(owner, OperationDomain.Compose, result.value.projectName, result.value.operationId)
                        gate.compose.complete(record)
                    } else if (result is ApiResult.Problem && result.status in 400..499 && result.code.startsWith("docker.stack_")) {
                        gate.compose.complete(record)
                    }
                }
                result
            }
        }
    }
    private suspend fun <T> read(owner: SessionState.Active, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> = reads.withLock {
        fun verifyOwner() { if (session.state.value !== owner) throw CancellationException("Docker session changed") }
        verifyOwner()
        val result = session.authenticated { url, token -> verifyOwner(); call(url, token) }
        verifyOwner()
        val operation = (result as? ApiResult.Success)?.value as? DockerStackOperation
        if (operation != null) runCatching {
            operationIndex.record(owner, OperationDomain.Compose, operation.projectName, operation.operationId)
        }
        result
    }
}
