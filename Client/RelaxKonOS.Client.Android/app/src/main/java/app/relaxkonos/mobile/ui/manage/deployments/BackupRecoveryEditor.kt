package app.relaxkonos.mobile.ui.manage.deployments

import androidx.compose.runtime.*
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.data.BackupRecoveryRepository
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.first
import java.time.Instant

internal enum class BackupHandoffResult { Failed, Uncertain, Revoked }

internal data class BackupRecoveryViewState(
    val loading: Boolean = false,
    val removing: Boolean = false,
    val review: BackupRemovalReview? = null,
    val uninstallReviews: List<BackupRemovalReview> = emptyList(),
    val reviewIndex: Int = 0,
    val grants: List<BackupUninstallGrant> = emptyList(),
    val handoff: BackupHandoffResult? = null,
    val removalResult: ApiResult<BackupRemovalReceipt>? = null,
    val lookup: Pair<String, String>? = null,
    val manifests: ApiResult<List<BackupManifest>>? = null,
    val reconciliation: ApiResult<BackupManifest?>? = null,
    val preflight: ApiResult<BackupPreflight>? = null,
    val selectedBackupId: String? = null,
    val creating: Boolean = false,
    val creation: ApiResult<BackupManifest>? = null,
    val pendingRequest: Boolean = false,
) {
    val uninstallReview get() = uninstallReviews.getOrNull(reviewIndex)
}


/** Owns backup reads, reconciliation and writes for one application and exact session owner. */
internal class BackupRecoveryEditor(
    private val session: AuthSession,
    private val backups: BackupRecoveryRepository,
    private val owner: SessionState.Active,
    private val applicationId: String,
    parentScope: CoroutineScope,
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
) {
    private val job = SupervisorJob(parentScope.coroutineContext[Job])
    private val scope = CoroutineScope(parentScope.coroutineContext + job)
    private var preflightJob: Job? = null
    private var handoffJob: Job? = null
    private var uninstallReviewJob: Job? = null
    private val current get() = job.isActive && session.state.value === owner
    var state by mutableStateOf(BackupRecoveryViewState())
        private set
    var creationFeedbackVersion by mutableLongStateOf(0L)
        private set
    var preflightFeedbackVersion by mutableLongStateOf(0L)
        private set

    fun close() {
        dismissUninstall()
        state = state.copy(review = null)
        job.cancel()
    }

    fun load() {
        if (!current || state.loading || state.creating || state.removing || state.review != null || state.uninstallReview != null) return
        preflightJob?.cancel()
        state = BackupRecoveryViewState(loading = true, lookup = state.lookup, removalResult = state.removalResult,
            pendingRequest = backups.hasPendingDefinitionBackup(owner, applicationId))
        scope.launch {
            val result = readSafely { backups.manifests(owner, applicationId) }
            if (!current) return@launch
            state = state.copy(manifests = result)
            val reconciled = readSafely { backups.reconcileDefinitionBackup(owner, applicationId) }
            if (current) {
                val manifest = (reconciled as? ApiResult.Success)?.value
                val merged = if (result is ApiResult.Success && manifest != null)
                    ApiResult.Success((listOf(manifest) + result.value).distinctBy { it.backupId }) else result
                state = state.copy(loading = false, manifests = merged, reconciliation = reconciled,
                    pendingRequest = backups.hasPendingDefinitionBackup(owner, applicationId))
            }
        }
    }

    private suspend fun <T> readSafely(read: suspend () -> ApiResult<T>): ApiResult<T> =
        try { withContext(ioDispatcher) { read() } }
        catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) { ApiResult.Transport(null) }

    fun create() {
        if (!current || state.loading || state.creating || state.removing || state.review != null || state.uninstallReview != null) return
        creationFeedbackVersion++
        state = state.copy(creating = true, creation = null)
        scope.launch {
            try {
                val result = withContext(ioDispatcher) { backups.createDefinitionBackup(owner, applicationId) }
                if (current) {
                    val manifests = state.manifests
                    val merged = if (result is ApiResult.Success && manifests is ApiResult.Success)
                        ApiResult.Success((listOf(result.value) + manifests.value).distinctBy { it.backupId }) else manifests
                    state = state.copy(creating = false, creation = result, manifests = merged,
                        reconciliation = if (result is ApiResult.Success) null else state.reconciliation,
                        pendingRequest = backups.hasPendingDefinitionBackup(owner, applicationId))
                }
            } catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { if (current) state = state.copy(creating = false, creation = ApiResult.Transport(null),
                pendingRequest = backups.hasPendingDefinitionBackup(owner, applicationId)) }
        }
    }

    val canRemove get() = current && backups.canTransfer(owner)

    private fun idle() = canRemove && !state.loading && !state.creating && !state.removing && state.uninstallReview == null
    private fun beginReview(ids: List<String>): Boolean {
        if (!idle() || state.review != null || state.lookup != null || ids.size !in 1..16 || ids.distinct().size != ids.size)
            return false
        val list = (state.manifests as? ApiResult.Success)?.value ?: return false
        for (id in ids) {
            val manifest = list.singleOrNull { it.backupId == id } ?: return false
            if (manifest.applicationId != applicationId || !manifest.state.equals("verified", true)) return false
        }
        preflightJob?.cancel()
        state = state.copy(removing = true, removalResult = null, selectedBackupId = null, preflight = null, handoff = null)
        return true
    }

    fun reviewRemoval(id: String) {
        if (!beginReview(listOf(id))) return
        scope.launch {
            val result = readSafely { backups.reviewRemoval(owner, applicationId, id) }
            if (!canRemove) return@launch
            state = when (result) {
                is ApiResult.Success -> state.copy(removing = false, review = result.value)
                is ApiResult.Problem -> state.copy(removing = false, removalResult = result)
                is ApiResult.Transport -> state.copy(removing = false, removalResult = result)
            }
        }
    }

    fun reviewUninstall(selection: List<String>) {
        val ids = selection.toList()
        if (!beginReview(ids)) return
        uninstallReviewJob = scope.launch {
            val reviews = mutableListOf<BackupRemovalReview>()
            for (id in ids) {
                val result = readSafely { backups.reviewUninstall(owner, applicationId, id) }
                ensureActive()
                if (!canRemove) return@launch
                val selected = (result as? ApiResult.Success)?.value
                if (selected == null || selected.backupId != id || selected.applicationId != applicationId ||
                    !valid(selected.expiresAt) || reviews.any { it.planId == selected.planId || !valid(it.expiresAt) }) {
                    state = state.copy(removing = false, handoff = BackupHandoffResult.Failed)
                    return@launch
                }
                reviews.add(selected)
            }
            state = state.copy(removing = false, uninstallReviews = reviews.toList(), reviewIndex = 0)
        }
    }

    private fun valid(expiry: String) = runCatching { Instant.parse(expiry).isAfter(Instant.now()) }.getOrDefault(false)

    fun dismissUninstall() {
        val reviewing = uninstallReviewJob?.isActive == true
        uninstallReviewJob?.cancel()
        state = state.copy(uninstallReviews = emptyList(), reviewIndex = 0, grants = emptyList(),
            removing = state.removing && !reviewing)
        handoffJob?.cancel()
    }

    fun confirmUninstall(review: BackupRemovalReview) {
        if (!canRemove || state.removing || state.uninstallReview !== review) return
        val reviews = state.uninstallReviews
        if (reviews.any { !valid(it.expiresAt) }) {
            state = state.copy(uninstallReviews = emptyList(), reviewIndex = 0, handoff = BackupHandoffResult.Failed)
            return
        }
        if (state.reviewIndex < reviews.lastIndex) {
            state = state.copy(reviewIndex = state.reviewIndex + 1)
            return
        }
        state = state.copy(uninstallReviews = emptyList(), reviewIndex = 0, removing = true)
        handoffJob = scope.launch(start = CoroutineStart.UNDISPATCHED) {
            val issued = mutableListOf<BackupUninstallGrant>()
            var outcome = BackupHandoffResult.Failed
            try {
                for (item in reviews) {
                    ensureActive()
                    if (!canRemove || reviews.any { !valid(it.expiresAt) } || issued.any { !valid(it.expiresAt) }) return@launch
                    // Capture late replies for revocation even if the screen closes during this request.
                    outcome = BackupHandoffResult.Uncertain
                    withContext(NonCancellable) {
                        val result = withTimeoutOrNull(40_000) { readSafely { backups.authorizeUninstall(owner, item) } }
                        val grant = (result as? ApiResult.Success)?.value
                        if (grant != null && grant.backupId == item.backupId && grant.planId == item.planId) {
                            issued.add(grant)
                            outcome = BackupHandoffResult.Failed
                        } else if (result is ApiResult.Problem && result.status in 400..499) {
                            outcome = BackupHandoffResult.Failed
                        }
                    }
                    if (issued.lastOrNull()?.backupId != item.backupId) return@launch
                }
                ensureActive()
                if (!canRemove || issued.any { !valid(it.expiresAt) }) return@launch
                val expiry = issued.minOf { Instant.parse(it.expiresAt) }
                val remaining = java.time.Duration.between(Instant.now(), expiry).toMillis()
                if (remaining <= 0) return@launch
                state = state.copy(grants = issued.toList())
                withTimeoutOrNull(remaining.coerceAtMost(120_000)) { session.state.first { it !== owner } }
            } finally {
                state = state.copy(grants = emptyList())
                withContext(NonCancellable) {
                    val revoked = issued.map { grant -> async {
                        session.state.value === owner && runCatching {
                            withTimeout(8_000) { backups.revokeUninstall(owner, grant.authorizationId) }
                        }.getOrNull() is ApiResult.Success
                    } }.awaitAll()
                    if (revoked.any { !it }) outcome = BackupHandoffResult.Uncertain
                    else if (issued.size == reviews.size) outcome = BackupHandoffResult.Revoked
                    if (current) state = state.copy(removing = false, handoff = outcome)
                }
            }
        }
    }

    fun dismissRemoval() { state = state.copy(review = null) }

    fun confirmRemoval(expected: BackupRemovalReview) {
        if (!idle() || expected !== state.review || expected.applicationId != applicationId) return
        val id = expected.backupId
        state = state.copy(review = null, removing = true, lookup = id to expected.planId)
        scope.launch {
            val applied = readSafely { backups.applyRemoval(owner, expected) }
            if (!canRemove) return@launch
            if (applied is ApiResult.Problem) {
                state = state.copy(removing = false, removalResult = applied, lookup = null)
            } else if (applied is ApiResult.Transport) {
                checkReceipt(id, expected.planId)
            } else finish(applied)
        }
    }

    fun refreshReceipt() {
        if (!idle()) return
        val (id, plan) = state.lookup ?: return
        state = state.copy(removing = true)
        scope.launch { checkReceipt(id, plan) }
    }

    private suspend fun checkReceipt(id: String, plan: String) {
        val result = readSafely { backups.removalReceipt(owner, applicationId, id, plan) }
        if (canRemove) finish(result)
    }

    private fun finish(result: ApiResult<BackupRemovalReceipt>) {
        val receipt = (result as? ApiResult.Success)?.value
        val list = (state.manifests as? ApiResult.Success)?.value
        state = state.copy(removing = false, removalResult = result,
            lookup = if (receipt?.cleanupPending == false) null else state.lookup,
            manifests = if (receipt == null || list == null) state.manifests else
                ApiResult.Success(list.filterNot { it.backupId == receipt.backupId }))
    }

    fun select(backupId: String) {
        if (!current || state.loading || state.creating || state.removing || state.review != null || state.uninstallReview != null) return
        preflightJob?.cancel()
        preflightFeedbackVersion++
        state = state.copy(selectedBackupId = backupId, preflight = null)
        preflightJob = scope.launch {
            val result = try { withContext(ioDispatcher) { backups.preflight(owner, applicationId, backupId) } }
                catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { ApiResult.Transport(null) }
            if (current && state.selectedBackupId == backupId) state = state.copy(preflight = result)
        }
    }
}
