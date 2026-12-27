package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import java.security.MessageDigest
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Persist the signed operation identity before sending. A retry only reads the receipt and current disk facts. */
class WebSiteRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val elevations: ElevationRepository, private val journal: WebSiteMutationJournal) {
    private val mutations = Mutex()
    fun pending(owner: SessionState.Active): List<PendingSiteMutation> { verify(owner); return journal.pending(owner) }
    suspend fun sites(owner: SessionState.Active, serverId: String): ApiResult<NginxPublicationRecords> {
        verify(owner)
        val result = session.authenticated { url, token -> verify(owner); gateway.webServerPublications(url, token, serverId) }
        verify(owner)
        if (result is ApiResult.Success && (result.value.records.any { it.serverId != serverId } || result.value.records.map { it.id }.distinct().size != result.value.records.size)) return ApiResult.Transport(null)
        return result
    }
    suspend fun preview(owner: SessionState.Active, intent: PublicationIntent): ApiResult<PublicationReview> {
        verifyManage(owner)
        val result = session.authenticated { url, token -> verifyManage(owner); gateway.previewPublication(url, token, intent) }
        verifyManage(owner)
        if (result is ApiResult.Success && (result.value.intent != intent || !result.value.current())) return ApiResult.Transport(null)
        return result
    }
    suspend fun save(owner: SessionState.Active, review: PublicationReview, provider: ElevationAnswerProvider): ApiResult<WebServerSite> {
        requireNotNull(review.intent.definition)
        return when (val result = submit(owner, review, provider)) {
            is ApiResult.Success -> result.value?.let { ApiResult.Success(it) } ?: ApiResult.Transport(null)
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    suspend fun delete(owner: SessionState.Active, review: PublicationReview, provider: ElevationAnswerProvider): ApiResult<Unit> {
        requireNotNull(review.intent.withdrawn)
        return when (val result = submit(owner, review, provider)) {
            is ApiResult.Success -> ApiResult.Success(Unit)
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    private fun conflict() = ApiResult.Problem(409, "webserver.site_changed", null)
    private suspend fun submit(owner: SessionState.Active, review: PublicationReview,
        provider: ElevationAnswerProvider): ApiResult<WebServerSite?> = mutations.withLock {
        val intent = review.intent
        verifyManage(owner)
        if (!review.current()) return@withLock conflict()
        val withdrawn = intent.withdrawn
        val bytes = intent.definition?.body()?.toByteArray() ?: "delete:${intent.id}:${withdrawn?.updatedAt}".toByteArray()
        val pending = journal.begin(PendingSiteMutation(owner.serviceId, owner.userName, owner.workspaceId, review.operationId,
            intent.instance, intent.id, withdrawn != null, digest(bytes), withdrawn?.updatedAt ?: intent.definition?.expectedUpdatedAt))
        if (pending.attempted) return@withLock recover(owner, pending)
        val result = elevations.withElevation("nginxConfigurationWrite", intent.instance, provider) { url, token ->
            verifyManage(owner); gateway.commitPublication(url, token, review)
        }
        verify(owner)
        if (result is ApiResult.Success && matches(pending, result.value)) {
            journal.complete(pending)
            return@withLock result
        }
        if (result is ApiResult.Problem && isPreflightRefusal(result)) {
            journal.complete(pending)
            return@withLock result
        }
        val recovered = recover(owner, pending)
        if (recovered is ApiResult.Success) recovered else if (result is ApiResult.Problem) result else ApiResult.Transport(null)
    }
    private fun matches(pending: PendingSiteMutation, site: WebServerSite?) =
        if (pending.delete) site == null else site != null && site.serverId == pending.serverId &&
            site.id == pending.siteId && site.updatedAt != pending.expectedUpdatedAt

    private suspend fun recover(owner: SessionState.Active, pending: PendingSiteMutation): ApiResult<WebServerSite?> {
        val result = session.authenticated { url, token ->
            verify(owner); gateway.publicationReceipt(url, token, pending.serverId, pending.operationId)
        }
        verify(owner)
        if (result is ApiResult.Transport) return result
        if (result !is ApiResult.Success || result.value.operationId != pending.operationId ||
            result.value.outcome != "committed" || result.value.withdrawn != pending.delete) return conflict()
        val facts = sites(owner, pending.serverId)
        if (facts !is ApiResult.Success || facts.value.revision == null || facts.value.pendingOperationId != null) return conflict()
        val current = facts.value.records.singleOrNull { it.id == pending.siteId }
        if (!matches(pending, current) || current?.updatedAt != result.value.updatedAt) return conflict()
        journal.complete(pending)
        return ApiResult.Success(current)
    }

    suspend fun acknowledge(owner: SessionState.Active, instance: String, operationId: String, revision: String,
        provider: ElevationAnswerProvider): ApiResult<NginxPublicationRecords> = mutations.withLock {
        verifyManage(owner)
        val result = elevations.withElevation("nginxConfigurationWrite", instance, provider) { url, token ->
            verifyManage(owner); gateway.acknowledgePublication(url, token, instance, operationId, revision)
        }
        verify(owner)
        when (result) {
            is ApiResult.Problem -> return@withLock result
            is ApiResult.Transport -> return@withLock result
            is ApiResult.Success -> if (result.value.operationId != operationId || result.value.outcome != "acknowledged")
                return@withLock conflict()
        }
        val facts = sites(owner, instance)
        if (facts is ApiResult.Success) {
            if (facts.value.pendingOperationId != null || facts.value.revision != revision) return@withLock conflict()
            journal.pending(owner).singleOrNull { it.serverId == instance && it.operationId == operationId }?.let(journal::complete)
        }
        facts
    }
    /** Explicitly accepts a fresh observation; this makes no claim about which request caused it. */
    suspend fun acceptFacts(owner: SessionState.Active, pending: PendingSiteMutation): ApiResult<NginxPublicationRecords> = mutations.withLock {
        verify(owner); require(pending in journal.pending(owner))
        val result = sites(owner, pending.serverId)
        if (result is ApiResult.Success) {
            if (result.value.revision == null || result.value.pendingOperationId != null) return@withLock ApiResult.Problem(409, "webserver.site_changed", null)
            journal.complete(pending)
        }
        result
    }
    private fun isPreflightRefusal(result: ApiResult.Problem): Boolean = result.status in setOf(401, 403, 409) ||
        result.code in setOf("webserver.site_name_invalid", "webserver.site_server_name_required", "webserver.site_port_invalid",
            "webserver.site_server_name_invalid", "webserver.site_certificate_required", "webserver.site_certificate_not_usable", "webserver.site_certificate_domain_mismatch", "webserver.site_certificate_file_invalid",
            "webserver.site_root_invalid", "webserver.site_route_path_invalid", "webserver.site_upstream_invalid",
            "webserver.site_content_required", "webserver.site_https_redirect_invalid")
    private fun digest(bytes: ByteArray) = MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
    private fun verifyManage(owner: SessionState.Active) { verify(owner); require(owner.privilegedOperations && ServerCapabilities.WEB_SERVER in owner.capabilities) }
    private fun verify(owner: SessionState.Active) { if (session.state.value !== owner) throw CancellationException("Web site session changed") }
}
