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
    val uninstallReview: BackupRemovalReview? = null,
    val grant: BackupUninstallGrant? = null,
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
)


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
    fun reviewRemoval(id: String) = review(id, false)
    fun reviewUninstall(id: String) = review(id, true)

    private fun review(id: String, uninstall: Boolean) {
        if (!idle() || state.review != null || state.lookup != null) return
        val list = (state.manifests as? ApiResult.Success)?.value ?: return
        if (list.none { it.backupId == id && it.applicationId == applicationId && it.state.equals("verified", true) }) return
        preflightJob?.cancel()
        state = state.copy(removing = true, removalResult = null, selectedBackupId = null, preflight = null, handoff = null)
        val request = scope.launch {
            val result = readSafely {
                if (uninstall) backups.reviewUninstall(owner, applicationId, id)
                else backups.reviewRemoval(owner, applicationId, id)
            }
            if (!canRemove) return@launch
            state = if (uninstall) {
                val selected = (result as? ApiResult.Success)?.value
                if (selected != null && selected.backupId == id && selected.applicationId == applicationId && valid(selected.expiresAt))
                    state.copy(removing = false, uninstallReview = selected)
                else state.copy(removing = false, handoff = BackupHandoffResult.Failed)
            } else when (result) {
                is ApiResult.Success -> state.copy(removing = false, review = result.value)
                is ApiResult.Problem -> state.copy(removing = false, removalResult = result)
                is ApiResult.Transport -> state.copy(removing = false, removalResult = result)
            }
        }
        if (uninstall) uninstallReviewJob = request
    }

    private fun valid(expiry: String) = runCatching { Instant.parse(expiry).isAfter(Instant.now()) }.getOrDefault(false)

    fun dismissUninstall() {
        val reviewing = uninstallReviewJob?.isActive == true
        uninstallReviewJob?.cancel()
        state = state.copy(uninstallReview = null, grant = null, removing = state.removing && !reviewing)
        handoffJob?.cancel()
    }

    fun confirmUninstall(review: BackupRemovalReview) {
        if (!canRemove || state.removing || state.uninstallReview !== review) return
        if (!valid(review.expiresAt)) {
            state = state.copy(uninstallReview = null, handoff = BackupHandoffResult.Failed)
            return
        }
        state = state.copy(uninstallReview = null, removing = true)
        handoffJob = scope.launch(start = CoroutineStart.UNDISPATCHED) {
            var issued: BackupUninstallGrant? = null
            var outcome = BackupHandoffResult.Uncertain
            try {
                // Finish a dispatched request even if the window closes, so a late reply can be revoked.
                withContext(NonCancellable) {
                    val result = withTimeoutOrNull(40_000) { readSafely { backups.authorizeUninstall(owner, review) } }
                    issued = (result as? ApiResult.Success)?.value
                    if (result is ApiResult.Problem && result.status in 400..499) outcome = BackupHandoffResult.Failed
                }
                ensureActive()
                val grant = issued ?: return@launch
                if (!canRemove || !valid(grant.expiresAt)) return@launch
                state = state.copy(grant = grant)
                val remaining = java.time.Duration.between(Instant.now(), Instant.parse(grant.expiresAt)).toMillis()
                withTimeoutOrNull(remaining.coerceAtMost(120_000)) { session.state.first { it !== owner } }
            } finally {
                state = state.copy(grant = null)
                withContext(NonCancellable) {
                    val grant = issued
                    if (grant != null && session.state.value === owner) {
                        val response = runCatching {
                            withTimeout(8_000) { backups.revokeUninstall(owner, grant.authorizationId) }
                        }.getOrNull()
                        if (response is ApiResult.Success) outcome = BackupHandoffResult.Revoked
                    }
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
            val result = try { withContext(ioDispatcher) { backups.preflight(owner, backupId) } }
                catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { ApiResult.Transport(null) }
            if (current && state.selectedBackupId == backupId) state = state.copy(preflight = result)
        }
    }
}
