package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import java.security.MessageDigest
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

internal val SessionState.Active.canManageCertificates: Boolean
    get() = controller && privilegedOperations && ServerCapabilities.CERTIFICATES in capabilities

class CertificateRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val index: OperationIndex, private val journal: CertificateRequestJournal, private val elevations: ElevationRepository) {
    private val mutations = Mutex()
    fun pending(owner: SessionState.Active): List<PendingCertificateRequest> { verify(owner); return journal.pending(owner) }
    suspend fun list(owner: SessionState.Active) = read(owner) { url, token -> gateway.certificates(url, token) }
    suspend fun certificate(owner: SessionState.Active, id: String): ApiResult<ManagedCertificate> =
        read(owner) { url, token -> gateway.certificate(url, token, id) }.let { result ->
            if (result is ApiResult.Success && result.value.id != InstallationRoutes.canonicalId(id)) ApiResult.Transport(null) else result
        }
    suspend fun kestrel(owner: SessionState.Active, id: String): ApiResult<KestrelCertificateDeployment> =
        read(owner) { url, token -> gateway.kestrelCertificateDeployment(url, token, id) }.let { result ->
            if (result is ApiResult.Success && result.value.certificateId != InstallationRoutes.canonicalId(id)) ApiResult.Transport(null) else result
        }
    suspend fun preflight(owner: SessionState.Active, domains: List<String>, challenge: CertificateChallenge) =
        read(owner) { url, token ->
            require(owner.canManageCertificates)
            gateway.certificatePreflight(url, token, domains, challenge)
        }

    suspend fun reviewUninstall(owner: SessionState.Active, certificate: ManagedCertificate) =
        read(owner) { url, token ->
            require(owner.canManageCertificates && certificate.deletionReview != null)
            gateway.reviewCertificateUninstall(url, token, certificate)
        }

    suspend fun authorizeUninstall(owner: SessionState.Active, provider: ElevationAnswerProvider,
        review: CertificateUninstallReview, current: () -> Boolean): ApiResult<CertificateUninstallGrant> = mutations.withLock {
        verify(owner)
        require(owner.canManageCertificates)
        val id = InstallationRoutes.canonicalId(review.certificate.id)
        val revision = requireNotNull(review.certificate.deletionReview).revision
        val target = "certificates/$id/uninstall/${review.plan}/$revision"
        elevations.withElevation("certificateDelete", target, provider) { url, token ->
            verify(owner)
            if (current() && java.time.Instant.now() < review.localDeadline)
                gateway.authorizeCertificateUninstall(url, token, review)
            else ApiResult.Transport(null)
        }.also { verify(owner) }
    }

    suspend fun revokeUninstall(owner: SessionState.Active, grant: CertificateUninstallGrant) =
        read(owner) { url, token ->
            require(owner.canManageCertificates)
            gateway.revokeCertificateUninstall(url, token, grant)
        }

    suspend fun submit(owner: SessionState.Active, provider: ElevationAnswerProvider, action: CertificateAction,
        target: String?, body: JsonBody): ApiResult<CertificateOperation> {
        require(action != CertificateAction.Delete)
        val digest = MessageDigest.getInstance("SHA-256").digest(body.toByteArray()).joinToString("") { "%02x".format(it) }
        return send(owner, provider, action, target, body, digest)
    }

    // Deletion has one variable field. Its digest must survive a lost response even after the record is gone.
    suspend fun delete(owner: SessionState.Active, provider: ElevationAnswerProvider, target: String,
        revision: String): ApiResult<CertificateOperation> {
        require(revision.matches(Regex("[0-9A-F]{64}")))
        return send(owner, provider, CertificateAction.Delete, target,
            JsonBody().bool("confirmed", true).string("expectedRevision", revision), revision)
    }

    private suspend fun send(owner: SessionState.Active, provider: ElevationAnswerProvider, action: CertificateAction,
        target: String?, body: JsonBody, digest: String): ApiResult<CertificateOperation> = mutations.withLock {
        verify(owner); require(owner.canManageCertificates)
        val id = target?.let(InstallationRoutes::canonicalId)
        require((id == null) == (action in setOf(CertificateAction.Issue, CertificateAction.SelfSigned)))
        val pending = try { journal.begin(owner, id, action, digest) }
        catch (_: CertificateOriginalRequestPending) { return@withLock ApiResult.Problem(409, "certificate.original_request_pending", null) }
        if (pending.operationId != null) return@withLock operation(owner, pending.operationId)
        if (pending.attempted) {
            // Explicit retry refreshes facts first. Facts alone never prove which request caused a change.
            val facts = list(owner)
            if (facts !is ApiResult.Success) return@withLock when (facts) { is ApiResult.Problem -> facts; is ApiResult.Transport -> facts; else -> error("Unreachable") }
        }
        if (pending.attempted && action == CertificateAction.DeployKestrel) {
            val facts = kestrel(owner, requireNotNull(id))
            if (facts !is ApiResult.Success) return@withLock when (facts) { is ApiResult.Problem -> facts; is ApiResult.Transport -> facts; else -> error("Unreachable") }
        }
        journal.update(pending.copy(attempted = true))
        val mutation: suspend (String, String) -> ApiResult<CertificateOperation> = { url, token ->
            verify(owner); gateway.certificateMutation(url, token, action, id, body, pending.key)
        }
        val capability = when (action) {
            CertificateAction.Issue -> "certificateIssue"
            CertificateAction.SelfSigned -> "certificateCreateSelfSigned"
            CertificateAction.DeployKestrel -> "certificateReplaceServerHttps"
            CertificateAction.Renew -> "certificateRenew"
            CertificateAction.Revoke -> "certificateRevoke"
            CertificateAction.Delete -> "certificateDelete"
        }
        val target = when (action) {
            CertificateAction.Issue -> "certificates/issue"
            CertificateAction.SelfSigned -> "certificates/self-signed"
            CertificateAction.Delete -> "certificates/${requireNotNull(id)}/delete/$digest"
            else -> "certificates/${InstallationRoutes.canonicalId(requireNotNull(id))}/${if (action == CertificateAction.DeployKestrel) "server-https" else action.kind}"
        }
        val result = elevations.withElevation(capability, target, provider, mutation).also { verify(owner) }
        if (result is ApiResult.Success) {
            if (result.value.kind != action || result.value.certificateId == null || (id != null && result.value.certificateId != id)) return@withLock ApiResult.Transport(null)
            journal.update(pending.copy(operationId = result.value.operationId, attempted = true))
            record(owner, result.value)
            journal.complete(pending)
        } else if (result is ApiResult.Problem && !pending.attempted && result.status in setOf(400, 401, 403, 409)) journal.complete(pending)
        result
    }
    suspend fun recovery(owner: SessionState.Active, original: CertificateOperation, action: CertificateRecoveryRead,
        provider: ElevationAnswerProvider): ApiResult<CertificateRecoveryEvidence> {
        val result = if (action == CertificateRecoveryRead.Plan) {
            withRecoveryElevation(owner, original, provider) { url, token ->
                gateway.certificateRecovery(url, token, original.operationId, action)
            }
        } else read(owner) { url, token -> gateway.certificateRecovery(url, token, original.operationId, action) }
        return verifyRecovery(original, result)
    }

    suspend fun applyRecovery(owner: SessionState.Active, plan: CertificateRecoveryEvidence,
        provider: ElevationAnswerProvider): ApiResult<CertificateRecoveryEvidence> = mutations.withLock {
        val token = plan.planToken?.takeIf { it.isNotBlank() && plan.status == "ready" } ?: return@withLock ApiResult.Transport(null)
        val result = withRecoveryElevation(owner, plan.operation, provider) { url, accessToken ->
            gateway.applyCertificateRecovery(url, accessToken, plan.operation.operationId, token)
        }
        verifyRecovery(plan.operation, result)
    }

    private suspend fun withRecoveryElevation(owner: SessionState.Active, original: CertificateOperation,
        provider: ElevationAnswerProvider, call: suspend (String, String) -> ApiResult<CertificateRecoveryEvidence>): ApiResult<CertificateRecoveryEvidence> {
        verify(owner)
        require(owner.canManageCertificates)
        val target = "certificates/${requireNotNull(original.certificateId)}/server-https"
        return elevations.withElevation("certificateReplaceServerHttps", target, provider) { url, token ->
            verify(owner)
            call(url, token)
        }.also { verify(owner) }
    }

    private fun verifyRecovery(original: CertificateOperation, result: ApiResult<CertificateRecoveryEvidence>): ApiResult<CertificateRecoveryEvidence> {
        if (result is ApiResult.Success) {
            val receipt = result.value.operation
            if (receipt.operationId != original.operationId || receipt.certificateId != original.certificateId ||
                receipt.kind != original.kind) return ApiResult.Transport(null)
        }
        return result
    }

    private fun CertificateOperation.matches(original: CertificateOperation) =
        operationId == original.operationId && certificateId != null &&
            certificateId == original.certificateId && kind == original.kind

    private fun CertificateOperation.matches(request: PendingCertificateRequest) =
        (request.operationId == null || operationId == request.operationId) && kind == request.action &&
            (request.target == null || certificateId == request.target)

    suspend fun operation(owner: SessionState.Active, id: String, original: CertificateOperation? = null) =
        lookup(owner, id, original, null)

    private suspend fun lookup(owner: SessionState.Active, id: String, original: CertificateOperation?,
        pending: PendingCertificateRequest?): ApiResult<CertificateOperation> {
        val result = read(owner) { url, token -> gateway.certificateOperation(url, token, id) }
        if (result is ApiResult.Success) {
            val receipt = result.value
            val known = journal.pending(owner).filter { it.operationId == receipt.operationId }
            if (receipt.operationId != InstallationRoutes.canonicalId(id) || receipt.certificateId == null ||
                (original != null && !receipt.matches(original)) || (pending != null && !receipt.matches(pending)) ||
                known.any { !receipt.matches(it) } || !matchesIndex(owner, receipt)) return ApiResult.Transport(null)
            record(owner, receipt)
            known.forEach(journal::complete)
        }
        return result
    }

    private fun matchesIndex(owner: SessionState.Active, operation: CertificateOperation): Boolean {
        val indexed = index.resourceFor(owner, OperationDomain.Certificate, operation.operationId)
        return indexed == null || indexed == operation.certificateId
    }

    suspend fun recover(owner: SessionState.Active, id: String, pending: PendingCertificateRequest? = null,
        current: CertificateOperation? = null): ApiResult<CertificateOperation> = mutations.withLock {
        verify(owner)
        if (pending != null) require(pending in journal.pending(owner))
        val original = current?.takeIf { it.operationId == InstallationRoutes.canonicalId(id) }
        val result = lookup(owner, id, original, pending)
        if (result is ApiResult.Success) {
            if (pending != null && pending.operationId == null) journal.complete(pending)
            index.reveal(owner, OperationDomain.Certificate, result.value.operationId)
        }
        result
    }

    suspend fun cancel(owner: SessionState.Active, original: CertificateOperation): ApiResult<CertificateOperation> = mutations.withLock {
        verify(owner)
        if (!owner.canManageCertificates || !original.state.active || original.certificateId == null || !matchesIndex(owner, original))
            return@withLock ApiResult.Transport(null)
        val result = read(owner) { url, token -> gateway.cancelCertificateOperation(url, token, original.operationId) }
        if (result is ApiResult.Success) {
            if (!result.value.matches(original)) return@withLock ApiResult.Transport(null)
            record(owner, result.value)
        }
        result
    }
    private fun record(owner: SessionState.Active, operation: CertificateOperation) {
        verify(owner); index.record(owner, OperationDomain.Certificate, requireNotNull(operation.certificateId), operation.operationId)
    }
    private suspend fun <T> read(owner: SessionState.Active, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        verify(owner); require(ServerCapabilities.CERTIFICATES in owner.capabilities)
        return session.authenticated { url, token -> verify(owner); call(url, token) }.also { verify(owner) }
    }
    private fun verify(owner: SessionState.Active) { if (session.state.value !== owner) throw CancellationException("Certificate session changed") }
}
