package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

data class SmbChangeOutcome(val result: ApiResult<SmbReceipt>, val facts: ApiResult<SmbFacts>,
    val storageFailed: Boolean = false)

class SmbRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val elevations: ElevationRepository, private val journal: SmbMutationJournal) {
    private val mutations = Mutex()
    fun pending(owner: SessionState.Active) = journal.pending(owner.also(::verify))
    suspend fun permissions(owner: SessionState.Active, shareRef: String): ApiResult<SmbPermissionDetails> {
        SmbRoutes.permissions(shareRef)
        val result = call(owner) { url, token -> gateway.smbPermissions(url, token, shareRef) }
        currentCoroutineContext().ensureActive()
        return if (result is ApiResult.Success && result.value.shareRef != shareRef) ApiResult.Transport(null) else result
    }

    suspend fun facts(owner: SessionState.Active): ApiResult<SmbFacts> {
        val caps = call(owner, gateway::smbCapabilities); if (caps !is ApiResult.Success) return failure(caps)
        val status = call(owner, gateway::smbStatus); if (status !is ApiResult.Success) return failure(status)
        val connection = call(owner, gateway::smbConnection); if (connection !is ApiResult.Success) return failure(connection)
        val manageable = caps.value.supported && status.value.state.manageable
        val shares = if (manageable && caps.value.nativeSharesSupported) call(owner, gateway::smbShares) else null
        if (shares != null && shares !is ApiResult.Success) return failure(shares)
        val users = if (manageable && caps.value.sambaCredentialsSupported) call(owner, gateway::smbUsers) else null
        if (users is ApiResult.Problem && users.status < 500) return failure(users)
        verify(owner)
        return ApiResult.Success(SmbFacts(caps.value, status.value, shares?.value?.items, (users as? ApiResult.Success)?.value, connection.value, shares?.value?.outcome, shares?.value?.diskPropertiesCovered == true))
    }
    suspend fun previewPatch(owner: SessionState.Active, snapshot: SmbFacts, patch: SmbPatch): ApiResult<SmbPatchReview> {
        verify(owner)
        require(owner.privilegedOperations && snapshot.capabilities.supported && snapshot.capabilities.configurationValidationSupported && snapshot.status.state.manageable &&
            snapshot.shares?.singleOrNull { it.shareRef == patch.target.shareRef } == patch.target &&
            (!patch.removeDefinition || snapshot.canReviewRemoval(patch.target)))
        return call(owner) { url, token -> gateway.smbPreviewPatch(url, token, patch) }
    }

    suspend fun previewPermissions(owner: SessionState.Active, snapshot: SmbFacts,
        intent: SmbPermissionIntent): ApiResult<SmbPermissionReview> {
        verify(owner)
        require(owner.privilegedOperations && snapshot.canEditPermissions(intent.target))
        return call(owner) { url, token -> gateway.smbPreviewPermissions(url, token, intent) }
    }

    suspend fun previewCreation(owner: SessionState.Active, snapshot: SmbFacts, draft: SmbShareRequest): ApiResult<SmbCreationReview> {
        verify(owner)
        require(owner.privilegedOperations && snapshot.canCreateShare && draft.validCreation)
        val context = call(owner) { url, token -> gateway.smbCreationContext(url, token, draft.name, draft.path) }
        if (context !is ApiResult.Success) return failure(context)
        val intent = SmbCreationIntent(context.value, draft)
        return call(owner) { url, token -> gateway.smbPreviewCreation(url, token, intent) }
    }

    suspend fun applyPatch(owner: SessionState.Active, snapshot: SmbFacts, review: SmbReviewedChange,
        provider: ElevationAnswerProvider, stillConfirmed: () -> Boolean): ApiResult<SmbPatchReceipt> = mutations.withLock {
        verify(owner)
        require(owner.privilegedOperations && snapshot.covers(review) && !snapshot.usersUnavailable &&
            when (review) {
                is SmbCreationReview -> snapshot.canCreateShare && review.intent.draft.validCreation
                is SmbPermissionReview -> snapshot.canEditPermissions(review.target)
                is SmbPatchReview -> snapshot.shares?.singleOrNull { it.shareRef == review.target.shareRef } == review.target
            } &&
            journal.pending(owner).isEmpty())
        val stale = ApiResult.Problem(409, "file-services.smb.facts_changed", null)
        if (!stillConfirmed() || !review.applicable()) return@withLock stale
        when (val elevation = elevations.elevateHost("smbManage", "smb:managed", provider)) {
            is ElevationOutcome.Cancelled -> return@withLock ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
            is ElevationOutcome.Rejected -> return@withLock ApiResult.Problem(403, elevation.code, null)
            is ElevationOutcome.Transport -> return@withLock ApiResult.Transport(elevation.detail)
            is ElevationOutcome.Granted -> Unit
        }
        verify(owner)
        if (!stillConfirmed() || !review.applicable()) return@withLock stale
        val current = when (review) {
            is SmbCreationReview -> call(owner) { url, token -> gateway.smbPreviewCreation(url, token, review.intent) }
            is SmbPatchReview -> previewPatch(owner, snapshot, review.patch)
            is SmbPermissionReview -> previewPermissions(owner, snapshot, review.intent)
        }
        if (current !is ApiResult.Success) return@withLock failure(current)
        if (current.value != review) return@withLock stale
        var sent: PendingSmbMutation? = null
        val result = call(owner) { url, token ->
            currentCoroutineContext().ensureActive()
            // Token refresh must never repeat an ambiguous write.
            if (sent != null) return@call ApiResult.Transport(null)
            if (!stillConfirmed() || !review.applicable()) return@call stale
            val marker = journal.begin(owner, SmbChange(when {
                review is SmbCreationReview -> SmbChangeKind.CreateShare
                review is SmbPermissionReview -> SmbChangeKind.Permissions
                review is SmbPatchReview && review.patch.removeDefinition -> SmbChangeKind.RemoveDefinition
                review is SmbPatchReview && review.target.managed -> SmbChangeKind.PatchOwnedShare
                else -> SmbChangeKind.PatchShare
            }))
            sent = marker
            when (review) {
                is SmbCreationReview -> gateway.smbApplyCreation(url, token, marker.markerId, review)
                is SmbPatchReview -> gateway.smbApplyPatch(url, token, marker.markerId, review)
                is SmbPermissionReview -> gateway.smbApplyPermissions(url, token, marker.markerId, review)
            }
        }
        val marker = sent ?: return@withLock result
        if (result is ApiResult.Problem && (result.status in setOf(404, 409, 428) ||
            result.status == 503 && result.code == "file-services.smb.audit_unavailable")) journal.complete(marker)
        checkReceipt(marker, result)
    }

    suspend fun queryPatch(owner: SessionState.Active, pending: PendingSmbMutation): ApiResult<SmbPatchReceipt> =
        mutations.withLock {
            verify(owner)
            require(owner.privilegedOperations && pending.kind.isReviewed && pending in journal.pending(owner))
            val result = call(owner) { url, token -> gateway.smbPatchOperation(url, token, pending.markerId) }
            currentCoroutineContext().ensureActive()
            checkReceipt(pending, result)
        }

    private fun checkReceipt(marker: PendingSmbMutation, result: ApiResult<SmbPatchReceipt>): ApiResult<SmbPatchReceipt> {
        if (result is ApiResult.Success) {
            if (result.value.id != marker.markerId) return ApiResult.Transport(null)
            if (result.value.committed == true && result.value.resolved &&
                (marker.kind !in setOf(SmbChangeKind.PatchShare, SmbChangeKind.RemoveDefinition)) != (result.value.ledger == "recorded"))
                return ApiResult.Transport(null)
            if (marker.kind == SmbChangeKind.RemoveDefinition && result.value.stage == "configurationOnly")
                return ApiResult.Transport(null)
            if (result.value.resolved) journal.complete(marker)
        }
        return result
    }

    suspend fun change(owner: SessionState.Active, expected: SmbFacts, change: SmbChange, password: CharArray?, provider: ElevationAnswerProvider): SmbChangeOutcome = try {
        mutations.withLock {
            verify(owner); require(owner.privilegedOperations && expected.capabilities.supported && expected.status.state.manageable)
            require(journal.pending(owner).isEmpty()); validate(expected, change, password)
            val before = facts(owner); if (before !is ApiResult.Success) return@withLock SmbChangeOutcome(failure(before), before)
            if (!before.value.sameEvidence(expected)) return@withLock SmbChangeOutcome(ApiResult.Problem(409, "file-services.smb.facts_changed", null), before)
            val pending = journal.begin(owner, change)
            val result = elevations.withElevation("smbManage", "smb:managed", provider) { url, token ->
                verify(owner)
                val latest = facts(owner); if (latest !is ApiResult.Success) return@withElevation failure(latest)
                if (!latest.value.sameEvidence(expected)) return@withElevation ApiResult.Problem(409, "file-services.smb.facts_changed", null)
                gateway.smbChange(url, token, change, password).let {
                    if (it is ApiResult.Problem && it.code == "file-services.smb.elevation_required")
                        ApiResult.Problem(it.status, ProblemCodes.ELEVATION_REQUIRED, it.traceId) else it
                }
            }
            verify(owner)
            // Preserve the host receipt independently of local persistence and the single read-back.
            var storageFailed = false
            if (result is ApiResult.Success) {
                try { journal.receipt(pending, result.value.operationId) }
                catch (_: Exception) { storageFailed = true }
            }
            val current = try { facts(owner) }
            catch (cancelled: CancellationException) {
                currentCoroutineContext().ensureActive()
                verify(owner)
                ApiResult.Transport(null)
            } catch (_: Exception) { verify(owner); ApiResult.Transport(null) }
            val refused = result is ApiResult.Problem && (result.code in setOf(ProblemCodes.ELEVATION_REQUIRED, ProblemCodes.UNAUTHORIZED)
                || result.status == 503 && result.code == "file-services.smb.audit_unavailable")
            val confirmed = result is ApiResult.Success && result.value.succeeded && current is ApiResult.Success &&
                current.value.capabilities.supported && current.value.status.state.manageable && current.value.canConfirm(change.kind)
            if (!storageFailed && (refused || confirmed)) {
                try { journal.complete(pending) }
                catch (_: Exception) { storageFailed = true }
            }
            SmbChangeOutcome(result, current, storageFailed)
        }
    } finally { password?.fill('\u0000') }
    suspend fun acceptFacts(owner: SessionState.Active, pending: PendingSmbMutation): ApiResult<SmbFacts> = mutations.withLock {
        verify(owner); require(!pending.kind.isReviewed && pending in journal.pending(owner))
        facts(owner).also {
            currentCoroutineContext().ensureActive()
            verify(owner)
            if (it is ApiResult.Success && it.value.capabilities.supported && it.value.status.state.manageable && it.value.canConfirm(pending.kind)) journal.complete(pending)
        }
    }
    private fun SmbFacts.canConfirm(kind: SmbChangeKind) = !usersUnavailable && when (kind) {
        SmbChangeKind.CreateShare, SmbChangeKind.Permissions, SmbChangeKind.PatchShare, SmbChangeKind.PatchOwnedShare, SmbChangeKind.RemoveDefinition -> false
        else -> true
    }

    private fun validate(facts: SmbFacts, change: SmbChange, password: CharArray?) {
        require(!facts.usersUnavailable)
        when (change.kind) {
            SmbChangeKind.CreateShare, SmbChangeKind.Permissions, SmbChangeKind.PatchShare, SmbChangeKind.PatchOwnedShare, SmbChangeKind.RemoveDefinition -> error("Use the reviewed patch workflow")
            SmbChangeKind.Start -> require(facts.capabilities.serviceControlSupported && facts.status.state == SmbRuntimeState.Stopped)
            SmbChangeKind.Stop, SmbChangeKind.Restart -> require(facts.capabilities.serviceControlSupported && facts.status.state == SmbRuntimeState.Running)
            SmbChangeKind.EnableUser, SmbChangeKind.DisableUser, SmbChangeKind.Password -> {
                require(facts.capabilities.sambaCredentialsSupported && facts.users?.any { it.username == change.target && it.eligible } == true)
                if (change.kind == SmbChangeKind.Password) require(SmbValidation.password(requireNotNull(password)))
            }
        }
    }
    private suspend fun <T> call(owner: SessionState.Active, request: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        verify(owner); return session.authenticated { url, token -> verify(owner); request(url, token) }.also { verify(owner) }
    }
    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("SMB session changed")
        require(ServerCapabilities.FILE_SERVICES in owner.capabilities)
    }
    private fun <T> failure(result: ApiResult<*>): ApiResult<T> = when (result) { is ApiResult.Problem -> result; is ApiResult.Transport -> result; is ApiResult.Success -> error("Expected failed read") }
}
