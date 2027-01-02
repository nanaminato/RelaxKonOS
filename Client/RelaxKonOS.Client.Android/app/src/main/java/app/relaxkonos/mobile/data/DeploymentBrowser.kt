package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import java.util.UUID

data class PendingCatalogRemoval(val id: String, val plan: String)

data class DeploymentBrowserState(
    val pendingRemoval: PendingCatalogRemoval? = null,
    val removalOutcome: Boolean? = null,
    val owner: SessionState.Active? = null,
    val loading: Boolean = false,
    val applications: ApiResult<List<DeploymentApplication>>? = null,
    val runtime: ApiResult<DeploymentRuntime>? = null,
    val templates: ApiResult<List<DeploymentTemplate>>? = null,
    val catalog: ApiResult<List<CatalogTemplate>>? = null,
    val checkedAtMillis: Long? = null,
    val selectedId: String? = null,
    val detailLoading: Boolean = false,
    val detail: ApiResult<DeploymentSnapshot>? = null,
    val detailCheckedAtMillis: Long? = null,
    val logsLoading: Boolean = false,
    val logs: ApiResult<DeploymentLog>? = null,
    val loadedLogTail: Int? = null,
    val submitting: Boolean = false,
    val submission: ApiResult<DeploymentOperation>? = null,
    val definitionSubmission: ApiResult<DeploymentApplication>? = null,
    val imageTags: ApiResult<DeploymentImageTags>? = null,
    val imageTagsLoading: Boolean = false,
    val imageTagsRepository: String? = null,
    val operationDiagnostics: ApiResult<DeploymentOperationDiagnostics>? = null,
    val stagedArchive: ApiResult<DeploymentArchive>? = null,
    val archiveStaging: Boolean = false,
    val pendingControl: PendingDeploymentControl? = null,
    val pendingControls: List<PendingDeploymentControl> = emptyList(),
    val controlStorageUnavailable: Boolean = false,
    val submissionVersion: Long = 0,
) {
    val controlBlocked get() = pendingControl != null || controlStorageUnavailable ||
        (pendingRemoval != null && pendingRemoval.id == selectedId)
}

/** A session-scoped, read-only browser. Failed refreshes discard old runtime claims. */
class DeploymentBrowser(
    private val repository: DeploymentRepository,
    private val session: AuthSession,
    private val scope: CoroutineScope,
) {
    private val mutableState = MutableStateFlow(DeploymentBrowserState())
    val state = mutableState.asStateFlow()
    private var listJob: Job? = null
    private var detailJob: Job? = null
    private var logsJob: Job? = null
    private var operationJob: Job? = null
    private var imageTagsJob: Job? = null
    private var archiveJob: Job? = null
    private var listGeneration = 0
    private var detailGeneration = 0
    private var logsGeneration = 0
    private var archiveGeneration = 0

    init {
        scope.launch {
            session.state.collect { value ->
                listJob?.cancel()
                detailJob?.cancel()
                logsJob?.cancel()
                operationJob?.cancel()
                imageTagsJob?.cancel()
                archiveJob?.cancel()
                listGeneration++
                detailGeneration++
                mutableState.value = DeploymentBrowserState(owner = value as? SessionState.Active)
                refresh()
            }
        }
    }

    fun refresh() {
        if (mutableState.value.submitting) return
        val owner = mutableState.value.owner ?: return
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        syncControlPending(owner)
        listJob?.cancel()
        val generation = ++listGeneration
        mutableState.update { it.copy(loading = true, applications = null, runtime = null, templates = null, catalog = null, checkedAtMillis = null) }
        listJob = scope.launch {
            try {
                val runtime = if (ServerCapabilities.DOCKER in owner.capabilities) repository.runtime(owner) else null
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(runtime = runtime) }
                val templates = repository.templates(owner)
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(templates = templates) }
                val catalog = repository.catalog(owner)
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(catalog = catalog) }
                val applications = repository.applications(owner)
                if (current(owner) && generation == listGeneration) mutableState.update {
                    it.copy(applications = applications, checkedAtMillis = if (applications is ApiResult.Success) System.currentTimeMillis() else null)
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(loading = false) }
            }
        }
        mutableState.value.selectedId?.let(::select)
    }

    fun select(id: String?) {
        if (mutableState.value.submitting) return
        val owner = mutableState.value.owner ?: return
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        detailJob?.cancel()
        logsJob?.cancel()
        operationJob?.cancel()
        val generation = ++detailGeneration
        logsGeneration++
        mutableState.update { it.copy(selectedId = id, detail = null, detailLoading = id != null, detailCheckedAtMillis = null, logsLoading = false, logs = null, loadedLogTail = null) }
        syncControlPending(owner)
        if (id == null) return
        detailJob = scope.launch {
            try {
                val result = repository.snapshot(owner, id)
                if (current(owner) && generation == detailGeneration) mutableState.update {
                    it.copy(detail = result, detailCheckedAtMillis = if (result is ApiResult.Success) System.currentTimeMillis() else null)
                }
            } finally {
                if (current(owner) && generation == detailGeneration) mutableState.update { it.copy(detailLoading = false) }
            }
        }
    }

    /** Logs are opt-in: opening a deployment details page must not transfer container output. */
    fun loadLogs(tail: Int = INITIAL_LOG_TAIL) {
        if (mutableState.value.logsLoading) return
        val owner = mutableState.value.owner ?: return
        val applicationId = mutableState.value.selectedId ?: return
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        val application = (mutableState.value.detail as? ApiResult.Success)?.value?.application
            ?.takeIf { it.id == applicationId } ?: return
        val boundedTail = tail.coerceIn(1, MAXIMUM_LOG_TAIL)
        logsJob?.cancel()
        val generation = ++logsGeneration
        mutableState.update { it.copy(logsLoading = true, logs = it.logs?.takeUnless { result -> result is ApiResult.Success }) }
        logsJob = scope.launch {
            try {
                val logs = try { repository.logs(owner, applicationId, boundedTail) }
                    catch (cancelled: CancellationException) { throw cancelled }
                    catch (_: Exception) { ApiResult.Transport(null) }
                if (current(owner) && generation == logsGeneration && mutableState.value.selectedId == applicationId) {
                    mutableState.update {
                        val current = (it.detail as? ApiResult.Success)?.value?.application
                        val checked = if (logs is ApiResult.Success && (current == null ||
                            !logs.value.matches(application, boundedTail) || !logs.value.matches(current, boundedTail)))
                            ApiResult.Transport(null) else logs
                        it.copy(logs = checked, loadedLogTail = boundedTail)
                    }
                }
            } finally {
                if (current(owner) && generation == logsGeneration && mutableState.value.selectedId == applicationId) {
                    mutableState.update { it.copy(logsLoading = false) }
                }
            }
        }
    }

    /** Retries the failed tail, rather than silently shrinking an expanded request to 20 lines. */
    fun retryLogs() {
        val state = mutableState.value
        if (state.logs !is ApiResult.Problem && state.logs !is ApiResult.Transport) return
        loadLogs(state.loadedLogTail ?: INITIAL_LOG_TAIL)
    }

    /** A larger tail replaces the previous snapshot, keeping it ordered and current rather than appending duplicates. */
    fun loadMoreLogs() {
        val currentTail = mutableState.value.loadedLogTail ?: return
        val logs = (mutableState.value.logs as? ApiResult.Success)?.value ?: return
        if (!logs.truncated || currentTail >= MAXIMUM_LOG_TAIL) return
        loadLogs((currentTail * LOG_TAIL_GROWTH).coerceAtMost(MAXIMUM_LOG_TAIL))
    }

    /** Creates the same application definition fields as the desktop wizard, then queues its image revision. */
    fun createImage(definition: ImageDeploymentDefinition, source: DeploymentRevisionSource) {
        if (mutableState.value.submitting) return
        val owner = mutableState.value.owner ?: return
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        listJob?.cancel()
        val generation = ++listGeneration
        mutableState.update { it.copy(submitting = true, submission = null, definitionSubmission = null, operationDiagnostics = null) }
        listJob = scope.launch {
            try {
                val result = repository.createAndDeployImage(
                    owner = owner,
                    definition = definition,
                    source = source,
                    definitionKey = UUID.randomUUID().toString(),
                    deploymentKey = UUID.randomUUID().toString(),
                )
                if (current(owner) && generation == listGeneration) {
                    mutableState.update {
                        it.copy(
                            submitting = false,
                            submission = result,
                            selectedId = (result as? ApiResult.Success)?.value?.applicationId ?: it.selectedId,
                        )
                    }
                    if (result is ApiResult.Success) {
                        refresh()
                        observeOperation(owner, result.value)
                    }
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    fun lookupImageTags(repositoryName: String) {
        val owner = mutableState.value.owner ?: return
        if (repositoryName.isBlank()) return
        imageTagsJob?.cancel()
        mutableState.update { it.copy(imageTags = null, imageTagsLoading = true, imageTagsRepository = repositoryName) }
        imageTagsJob = scope.launch {
            try {
                val result = repository.imageTags(owner, repositoryName)
                if (current(owner)) mutableState.update { it.copy(imageTags = result) }
            } finally {
                if (current(owner)) mutableState.update { it.copy(imageTagsLoading = false) }
            }
        }
    }

    fun createDefinition(image: ImageDeploymentDefinition? = null, archive: ArchiveDeploymentDefinition? = null) {
        if (mutableState.value.submitting) return
        val owner = mutableState.value.owner ?: return
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities || (image == null) == (archive == null)) return
        listJob?.cancel()
        val generation = ++listGeneration
        mutableState.update { it.copy(submitting = true, submission = null, definitionSubmission = null, operationDiagnostics = null) }
        listJob = scope.launch {
            try {
                val key = UUID.randomUUID().toString()
                val result = if (image != null) repository.createImageDefinition(owner, image, key)
                    else repository.createArchiveDefinition(owner, archive!!, key)
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, definitionSubmission = result,
                        selectedId = (result as? ApiResult.Success)?.value?.id ?: it.selectedId) }
                    if (result is ApiResult.Success) refresh()
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    fun clearStagedArchive() {
        archiveJob?.cancel()
        archiveGeneration++
        mutableState.update { it.copy(stagedArchive = null, archiveStaging = false) }
    }

    fun stageArchive(archive: PickedDocument) = stage { owner -> repository.stageArchive(owner, archive) }

    fun stageServerArchive(path: String) = stage { owner -> repository.stageServerArchive(owner, path) }

    fun archiveUnavailable() {
        mutableState.update { it.copy(archiveStaging = false, stagedArchive = ApiResult.Transport("Selected deployment archive cannot be read.")) }
    }

    private fun stage(load: suspend (SessionState.Active) -> ApiResult<DeploymentArchive>) {
        val owner = mutableState.value.owner ?: return
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        archiveJob?.cancel()
        val generation = ++archiveGeneration
        mutableState.update { it.copy(archiveStaging = true, stagedArchive = null) }
        archiveJob = scope.launch {
            try {
                val result = load(owner)
                if (current(owner) && generation == archiveGeneration) mutableState.update { it.copy(stagedArchive = result) }
            } finally {
                if (current(owner) && generation == archiveGeneration) mutableState.update { it.copy(archiveStaging = false) }
            }
        }
    }

    fun createArchive(definition: ArchiveDeploymentDefinition, archiveReferenceId: String) {
        if (mutableState.value.submitting) return
        val owner = mutableState.value.owner ?: return
        val staged = (mutableState.value.stagedArchive as? ApiResult.Success)?.value ?: return
        if (staged.referenceId != archiveReferenceId || ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        listJob?.cancel()
        val generation = ++listGeneration
        mutableState.update { it.copy(submitting = true, submission = null, definitionSubmission = null, operationDiagnostics = null) }
        listJob = scope.launch {
            try {
                val result = repository.createAndDeployArchive(
                    owner, definition, archiveReferenceId, UUID.randomUUID().toString(), UUID.randomUUID().toString(),
                )
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, submission = result,
                        selectedId = (result as? ApiResult.Success)?.value?.applicationId ?: it.selectedId) }
                    if (result is ApiResult.Success) { refresh(); observeOperation(owner, result.value) }
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    suspend fun previewCatalogTopology(owner: SessionState.Active, template: CatalogTemplate, hostPort: Int): ApiResult<CatalogTopology> {
        val runtime = (mutableState.value.runtime as? ApiResult.Success)?.value
        if (!current(owner) || !template.requiresTopology || hostPort !in 1..65535 ||
            !template.compatibility(owner.capabilities, runtime).canInstall) return ApiResult.Transport(null)
        return repository.previewCatalogTopology(owner, template, hostPort)
    }

    /** Installs the exact server catalogue version. Field values live only in this request path. */
    fun installCatalog(owner: SessionState.Active, template: CatalogTemplate, name: String, hostPort: Int,
        fields: List<CatalogFieldValue>, topology: CatalogTopology?) {
        if (mutableState.value.submitting) return
        val runtime = (mutableState.value.runtime as? ApiResult.Success)?.value
        if (!current(owner) || !template.compatibility(owner.capabilities, runtime).canInstall ||
            (template.requiresTopology && topology?.matches(template, hostPort) != true)) return
        listJob?.cancel()
        val generation = ++listGeneration
        mutableState.update { it.copy(submitting = true, submission = null) }
        listJob = scope.launch {
            try {
                val result = repository.installCatalog(owner, template, name, hostPort, fields, UUID.randomUUID().toString())
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, submission = result, selectedId = (result as? ApiResult.Success)?.value?.applicationId ?: it.selectedId) }
                    if (result is ApiResult.Success) { refresh(); observeOperation(owner, result.value) }
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    fun revisionAccepted(operation: DeploymentOperation) {
        if (mutableState.value.submitting) return
        val owner = mutableState.value.owner ?: return
        if (!current(owner) || mutableState.value.selectedId != operation.applicationId) return
        mutableState.update { it.copy(submission = ApiResult.Success(operation)) }
        refresh()
        observeOperation(owner, operation)
    }

    private fun retained(owner: SessionState.Active, id: String, revision: String): DeploymentApplication? {
        val state = mutableState.value
        val snapshot = (state.detail as? ApiResult.Success)?.value ?: return null
        if (!current(owner) || !owner.controller || ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities ||
            state.selectedId != id || state.submitting || state.controlBlocked || state.pendingRemoval != null ||
            state.detailLoading || snapshot.activeOperation != null || snapshot.revisions.singleOrNull { it.isCurrent }?.id != revision)
            return null
        return snapshot.application.takeIf { it.id == id && it.desiredState == "retained" && it.catalogTemplateId != null }
    }

    internal fun canManageVolumes(owner: SessionState.Active) = current(owner) && owner.controller &&
        !state.value.submitting && state.value.pendingControls.isEmpty() && !state.value.controlStorageUnavailable

    internal suspend fun retainedVolumes(owner: SessionState.Active) = repository.retainedVolumes(owner)
    internal suspend fun reviewVolume(owner: SessionState.Active, row: RetainedVolume) = repository.reviewVolume(owner, row)
    internal suspend fun removeVolume(owner: SessionState.Active, review: VolumeReview, foreground: () -> Boolean) =
        repository.removeVolume(owner, review) { foreground() && canManageVolumes(owner) }

    suspend fun reviewRemoval(owner: SessionState.Active, id: String, revision: String, uninstall: Boolean = false): CatalogRemovalReview? {
        val app = retained(owner, id, revision) ?: return null
        return try {
            val result = repository.reviewRemoval(owner, id, uninstall)
            (result as? ApiResult.Success)?.value?.takeIf {
                retained(owner, id, revision) === app && it.applicationId == id && it.name == app.name &&
                    it.revisionId == revision && it.valid()
            }
        } catch (cancel: CancellationException) { throw cancel }
        catch (_: Exception) { null }
    }

    fun currentUninstall(owner: SessionState.Active, review: CatalogRemovalReview) =
        retained(owner, review.applicationId, review.revisionId)?.name == review.name && review.valid()

    suspend fun authorizeUninstall(owner: SessionState.Active, review: CatalogRemovalReview, foreground: () -> Boolean) =
        repository.authorizeCatalogUninstall(owner, review) { foreground() && currentUninstall(owner, review) }

    suspend fun revokeUninstall(owner: SessionState.Active, grant: CatalogUninstallGrant) =
        repository.revokeCatalogUninstall(owner, grant.authorizationId)

    fun removeRetained(owner: SessionState.Active, review: CatalogRemovalReview, foreground: () -> Boolean) {
        val app = retained(owner, review.applicationId, review.revisionId) ?: return
        if (!foreground() || !review.valid() || app.name != review.name) return
        val pending = PendingCatalogRemoval(app.id, review.planId)
        mutableState.update { it.copy(submitting = true, pendingRemoval = pending, removalOutcome = null) }
        scope.launch {
            try {
                val result = repository.removeRetained(owner, review) {
                    current(owner) && foreground() && mutableState.value.selectedId == app.id
                }
                if (!current(owner)) return@launch
                if (result is ApiResult.Problem && result.status in setOf(400, 403, 409)) {
                    mutableState.update { it.copy(pendingRemoval = null, removalOutcome = false) }
                    return@launch
                }
                val receipt = if (result is ApiResult.Transport) repository.removalReceipt(owner, app.id, pending.plan)
                    else result
                acceptRemoval(owner, pending, receipt)
            } catch (cancel: CancellationException) { throw cancel }
            catch (_: Exception) { /* Leave the plan available for a receipt query. */ }
            finally { if (current(owner)) mutableState.update { it.copy(submitting = false) } }
        }
    }

    fun checkRemoval() {
        val owner = mutableState.value.owner ?: return
        val pending = mutableState.value.pendingRemoval ?: return
        if (!current(owner) || !owner.controller || mutableState.value.submitting) return
        mutableState.update { it.copy(submitting = true) }
        scope.launch {
            try { acceptRemoval(owner, pending, repository.removalReceipt(owner, pending.id, pending.plan)) }
            catch (cancel: CancellationException) { throw cancel }
            catch (_: Exception) { /* No second apply on an uncertain response. */ }
            finally { if (current(owner)) mutableState.update { it.copy(submitting = false) } }
        }
    }

    private fun acceptRemoval(owner: SessionState.Active, pending: PendingCatalogRemoval, result: ApiResult<CatalogRemovalReceipt>) {
        if (!current(owner) || mutableState.value.pendingRemoval != pending ||
            (result as? ApiResult.Success)?.value != CatalogRemovalReceipt(pending.id, pending.plan)) return
        mutableState.update { it.copy(submitting = false, pendingRemoval = null, removalOutcome = true) }
        if (mutableState.value.selectedId == pending.id) select(null)
        refresh()
    }

    fun dismissRemovalOutcome() { mutableState.update { it.copy(removalOutcome = null) } }

    fun reinstallCatalog(owner: SessionState.Active, reviewed: DeploymentApplication, revisionId: String) {
        val applicationId = reviewed.id
        val state = mutableState.value
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        val snapshot = (state.detail as? ApiResult.Success)?.value ?: return
        if (!current(owner) || state.submitting || state.controlBlocked || state.selectedId != applicationId ||
            snapshot.application != reviewed || snapshot.application.desiredState != "retained" ||
            snapshot.application.catalogTemplateId == null || snapshot.activeOperation != null ||
            snapshot.revisions.none { it.id == revisionId && it.isCurrent }) return
        submitControl(owner) { repository.reinstallCatalog(owner, applicationId, revisionId, reviewed.updatedAt, UUID.randomUUID().toString()) }
    }

    fun lifecycle(reviewed: DeploymentApplication, action: DeploymentLifecycleAction) {
        val state = mutableState.value
        if (state.submitting || state.controlBlocked) return
        val owner = state.owner ?: return
        val snapshot = (state.detail as? ApiResult.Success)?.value ?: return
        if (snapshot.application != reviewed || reviewed.id != state.selectedId || snapshot.activeOperation != null) return
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        submitControl(owner) { repository.lifecycle(owner, reviewed.id, action, reviewed.updatedAt, UUID.randomUUID().toString()) }
    }

    private fun submitControl(owner: SessionState.Active, send: suspend () -> ApiResult<DeploymentOperation>) {
        listJob?.cancel()
        val generation = ++listGeneration
        beginControl()
        listJob = scope.launch {
            try {
                val result = send()
                if (current(owner)) syncControlPending(owner)
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, submission = result) }
                    if (result is ApiResult.Success) {
                        refresh()
                        observeOperation(owner, result.value)
                    }
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    /** Reuses a server-recorded immutable revision; the server retains volume data independently. */
    fun rollback(reviewed: DeploymentApplication, revision: DeploymentRevision) {
        if (mutableState.value.submitting || mutableState.value.controlBlocked) return
        val owner = mutableState.value.owner ?: return
        val applicationId = mutableState.value.selectedId ?: return
        if (revision.isCurrent || ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        val snapshot = (mutableState.value.detail as? ApiResult.Success)?.value ?: return
        if (snapshot.application != reviewed || reviewed.id != applicationId || snapshot.activeOperation != null || revision !in snapshot.revisions) return
        listJob?.cancel()
        val generation = ++listGeneration
        beginControl()
        listJob = scope.launch {
            try {
                val result = repository.rollback(owner, applicationId, revision.id, reviewed.updatedAt, UUID.randomUUID().toString())
                if (current(owner)) syncControlPending(owner)
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, submission = result) }
                    if (result is ApiResult.Success) {
                        refresh()
                        observeOperation(owner, result.value)
                    }
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    fun delete(reviewed: DeploymentApplication) {
        val state = mutableState.value
        if (state.submitting || state.controlBlocked) return
        val owner = state.owner ?: return
        val snapshot = (state.detail as? ApiResult.Success)?.value ?: return
        if (snapshot.application != reviewed || reviewed.id != state.selectedId || snapshot.activeOperation != null) return
        val applicationId = reviewed.id
        if (ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        listJob?.cancel()
        val generation = ++listGeneration
        beginControl()
        listJob = scope.launch {
            try {
                val result = repository.delete(owner, applicationId, reviewed.updatedAt, UUID.randomUUID().toString())
                if (current(owner)) syncControlPending(owner)
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, submission = result, selectedId = if (result is ApiResult.Success) null else it.selectedId) }
                    if (result is ApiResult.Success) refresh()
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    fun cancel(operation: DeploymentOperation) {
        if (mutableState.value.submitting || mutableState.value.controlBlocked) return
        val owner = mutableState.value.owner ?: return
        if (!operation.cancellable || mutableState.value.selectedId != operation.applicationId || ServerCapabilities.APPLICATION_DEPLOYMENTS !in owner.capabilities) return
        listJob?.cancel()
        val generation = ++listGeneration
        beginControl()
        listJob = scope.launch {
            try {
                val result = repository.cancel(owner, operation.applicationId, operation.operationId, UUID.randomUUID().toString())
                if (current(owner)) syncControlPending(owner)
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, submission = result) }
                    if (result is ApiResult.Success) {
                        refresh()
                        observeOperation(owner, result.value)
                    }
                }
            } finally {
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    fun retryControl() {
        val owner = mutableState.value.owner ?: return
        val pending = mutableState.value.pendingControl ?: return
        if (mutableState.value.submitting || pending.applicationId != mutableState.value.selectedId) return
        listJob?.cancel()
        val generation = ++listGeneration
        mutableState.update { it.copy(loading = false, submitting = true, submission = null, submissionVersion = it.submissionVersion + 1) }
        listJob = scope.launch {
            try {
                val result = repository.retryControl(owner, pending.applicationId)
                if (current(owner) && generation == listGeneration) {
                    mutableState.update { it.copy(submitting = false, submission = result,
                        selectedId = if (result is ApiResult.Success && pending.kind == DeploymentControlKind.Delete) null else it.selectedId) }
                    if (result is ApiResult.Success) {
                        syncControlPending(owner)
                        refresh()
                        observeOperation(owner, result.value)
                    }
                }
            } finally {
                if (current(owner)) syncControlPending(owner)
                if (current(owner) && generation == listGeneration) mutableState.update { it.copy(submitting = false) }
            }
        }
    }

    private fun beginControl() {
        mutableState.update { it.copy(loading = false, submitting = true, submission = null, submissionVersion = it.submissionVersion + 1) }
    }

    private fun syncControlPending(owner: SessionState.Active) {
        val selected = mutableState.value.selectedId
        val pending = runCatching { repository.pendingControls(owner) }
        mutableState.update { it.copy(pendingControl = pending.getOrNull()?.singleOrNull { request -> request.applicationId == selected },
            pendingControls = pending.getOrDefault(emptyList()), controlStorageUnavailable = pending.isFailure) }
    }

    /** Polls the durable record only while the server still reports this operation as active. */
    private fun observeOperation(owner: SessionState.Active, operation: DeploymentOperation) {
        operationJob?.cancel()
        operationJob = scope.launch {
            while (isActive && current(owner) && mutableState.value.selectedId == operation.applicationId) {
                delay(OPERATION_POLL_MILLIS)
                val diagnostics = repository.operationDiagnostics(owner, operation.operationId)
                if (current(owner) && mutableState.value.selectedId == operation.applicationId && diagnostics is ApiResult.Success) {
                    mutableState.update { it.copy(operationDiagnostics = diagnostics) }
                }
                val generation = ++detailGeneration
                val snapshot = repository.snapshot(owner, operation.applicationId)
                if (!current(owner) || generation != detailGeneration || mutableState.value.selectedId != operation.applicationId) break
                if (snapshot is ApiResult.Success) {
                    mutableState.update {
                        val stale = (it.logs as? ApiResult.Success)?.value?.matches(snapshot.value.application, MAXIMUM_LOG_TAIL) == false
                        it.copy(detail = snapshot, detailCheckedAtMillis = System.currentTimeMillis(),
                            logs = if (stale) null else it.logs, loadedLogTail = if (stale) null else it.loadedLogTail)
                    }
                    val currentOperation = snapshot.value.activeOperation?.takeIf { it.operationId == operation.operationId }
                        ?: snapshot.value.operations.firstOrNull { it.operationId == operation.operationId }
                    if (currentOperation == null || currentOperation.state !in ACTIVE_OPERATION_STATES) break
                } else {
                    // A failed poll leaves the last authoritative state visible; manual refresh can retry.
                    break
                }
            }
        }
    }

    private fun current(owner: SessionState.Active): Boolean = session.state.value === owner && mutableState.value.owner === owner

    private companion object {
        const val OPERATION_POLL_MILLIS = 1_500L
        const val INITIAL_LOG_TAIL = 20
        const val MAXIMUM_LOG_TAIL = 1_000
        const val LOG_TAIL_GROWTH = 5
        val ACTIVE_OPERATION_STATES = setOf("queued", "running")
    }
}
