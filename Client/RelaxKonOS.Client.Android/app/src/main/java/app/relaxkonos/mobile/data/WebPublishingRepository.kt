package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.BootstrapRecovery
import app.relaxkonos.mobile.core.net.WebsitePublishRequest
import app.relaxkonos.mobile.core.net.WebsitePublicationOperation
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.RelaxKonGateway
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Session-scoped facade for AD05 diagnostics and confirmed publication intent. */
class WebPublishingRepository(
    private val gateway: RelaxKonGateway,
    private val session: AuthSession,
    private val elevations: ElevationRepository,
    private val operationIndex: OperationIndex? = null,
) {
    private val reads = Mutex()

    suspend fun servers(owner: SessionState.Active) = read(owner) { url, token -> gateway.webServers(url, token) }
    suspend fun status(owner: SessionState.Active, id: String) = read(owner) { url, token -> gateway.webServerStatus(url, token, id) }
    suspend fun configTest(owner: SessionState.Active, id: String): ApiResult<app.relaxkonos.mobile.core.net.WebServerConfigTest> {
        var sent = false
        return read(owner) { url, token ->
            when {
                !owner.controller -> ApiResult.Problem(403, "webserver.forbidden", null)
                sent -> ApiResult.Transport(null)
                else -> {
                    sent = true
                    gateway.webServerConfigTest(url, token, id)
                }
            }
        }
    }
    suspend fun sites(owner: SessionState.Active, id: String) = read(owner) { url, token ->
        when (val result = gateway.webServerPublications(url, token, id)) {
            is ApiResult.Success -> ApiResult.Success(result.value.records)
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    suspend fun certificates(owner: SessionState.Active) = read(owner) { url, token -> gateway.certificates(url, token) }
    suspend fun history(owner: SessionState.Active, applicationId: String) =
        read(owner) { url, token -> gateway.websitePublicationHistory(url, token, applicationId) }
    suspend fun operation(owner: SessionState.Active, operationId: String) =
        read(owner) { url, token ->
            val result = gateway.websitePublication(url, token, operationId)
            if (result is ApiResult.Success && result.value.operationId != operationId) {
                ApiResult.Transport(null)
            } else result
        }

    suspend fun recoverBootstrap(owner: SessionState.Active, original: WebsitePublicationOperation, action: BootstrapRecovery,
        provider: ElevationAnswerProvider): ApiResult<WebsitePublicationOperation> {
        if (session.state.value !== owner) throw CancellationException("Website publication session changed")
        val result = elevations.withElevation("nginxConfigurationWrite", original.webServerId, provider) { url, token ->
            if (session.state.value !== owner) throw CancellationException("Website publication session changed")
            gateway.recoverWebsiteBootstrap(url, token, original.operationId, action)
        }
        if (session.state.value !== owner) throw CancellationException("Website publication session changed")
        if (result is ApiResult.Success) {
            if (result.value.operationId != original.operationId || result.value.applicationId != original.applicationId ||
                result.value.webServerId != original.webServerId) return ApiResult.Transport(null)
            remember(owner, result.value)
        }
        return result
    }

    suspend fun publish(owner: SessionState.Active, request: WebsitePublishRequest, idempotencyKey: String, provider: ElevationAnswerProvider): ApiResult<WebsitePublicationOperation> {
        require(request.confirmed) { "Website publication must be confirmed." }
        require(UUID.fromString(idempotencyKey).toString() == idempotencyKey)
        fun verifyOwner() { if (session.state.value !== owner) throw CancellationException("Website publication session changed") }
        verifyOwner()
        val guarded = ElevationAnswerProvider { _, capability, target ->
            verifyOwner()
            val answer = provider.answer(owner, capability, target)
            if (session.state.value !== owner) { answer?.password?.fill('\u0000'); verifyOwner() }
            answer
        }
        suspend fun submit() = elevations.withElevation("nginxConfigurationWrite", request.webServerId, guarded) { url, token ->
            verifyOwner()
            gateway.publishWebsite(url, token, request, idempotencyKey)
        }
        val initial = submit()
        val result = if (request.certificateId == null && initial is ApiResult.Problem && initial.code == "website.certificate_elevation_required") {
            when (val outcome = elevations.elevateHost("certificateIssue", "certificates/issue", guarded)) {
                is ElevationOutcome.Granted -> submit()
                is ElevationOutcome.Rejected -> ApiResult.Problem(403, outcome.code, null)
                is ElevationOutcome.Transport -> ApiResult.Transport(outcome.detail)
                ElevationOutcome.Cancelled -> initial
            }
        } else initial
        verifyOwner()
        if (result is ApiResult.Success && (result.value.applicationId != request.applicationId || result.value.webServerId != request.webServerId ||
                result.value.domain != request.domain.trim().trimEnd('.').lowercase())) return ApiResult.Transport(null)
        return result
    }
    fun remember(owner: SessionState.Active, operation: WebsitePublicationOperation) {
        if (session.state.value !== owner) throw CancellationException("Website publication session changed")
        operationIndex?.record(owner, OperationDomain.Website, operation.applicationId, operation.operationId)
    }

    private suspend fun <T> read(owner: SessionState.Active, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> = reads.withLock {
        fun verifyOwner() { if (session.state.value !== owner) throw CancellationException("Web publishing session changed") }
        verifyOwner()
        val result = session.authenticated { url, token -> verifyOwner(); call(url, token) }
        verifyOwner()
        val operation = (result as? ApiResult.Success)?.value as? WebsitePublicationOperation
        if (operation != null) runCatching {
            operationIndex?.record(owner, OperationDomain.Website, operation.applicationId, operation.operationId)
        }
        result
    }
}
