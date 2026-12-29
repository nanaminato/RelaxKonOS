package app.relaxkonos.mobile.ui.manage.docker


import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import app.relaxkonos.mobile.ui.common.*
import java.io.InputStream
import androidx.compose.runtime.mutableStateOf
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.DockerRepository
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ComposeUninstallGrant
import app.relaxkonos.mobile.core.net.ComposeUninstallReview
import java.time.Instant
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.withTimeoutOrNull
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DockerInventory
import app.relaxkonos.mobile.core.net.DockerSourceSelection
import app.relaxkonos.mobile.core.net.DockerSourceReport
import app.relaxkonos.mobile.core.net.DockerLogs
import app.relaxkonos.mobile.core.net.DockerStack
import app.relaxkonos.mobile.core.net.DockerStackActionReview
import app.relaxkonos.mobile.core.net.DockerStackOperation
import app.relaxkonos.mobile.core.net.DockerStackOperationDiagnostics
import app.relaxkonos.mobile.core.net.DockerStackOperationState
import app.relaxkonos.mobile.core.net.DockerStackPreview
import app.relaxkonos.mobile.core.net.DockerStackService
import app.relaxkonos.mobile.core.net.DockerStatus
import app.relaxkonos.mobile.core.net.DockerVolumeDetails
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.common.StatusTone
import app.relaxkonos.mobile.ui.common.UiMessage
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.Job
import app.relaxkonos.mobile.data.PendingDockerCompose

data class StackDiagnostics(
    val projectName: String,
    val operationId: String,
    val output: DockerStackOperationDiagnostics?,
)

data class DockerScreenState(
    val owner: SessionState.Active? = null,
    val loading: Boolean = false,
    val busy: Boolean = false,
    val status: ApiResult<DockerStatus>? = null,
    val inventory: ApiResult<DockerInventory>? = null,
    val stacks: ApiResult<List<DockerStack>>? = null,
    val selectedStack: DockerStack? = null,
    val actionReview: DockerStackActionReview? = null,
    val services: ApiResult<List<DockerStackService>>? = null,
    val operations: ApiResult<List<DockerStackOperation>>? = null,
    /** Bounded output of the step behind the most recent operation outcome. */
    val diagnostics: StackDiagnostics? = null,
    val logs: Pair<String, DockerLogs>? = null,
    val volume: Pair<String, DockerVolumeDetails>? = null,
    /** What the server's Compose parser resolved for the current draft. Null until a preview runs. */
    val preview: DockerStackPreview? = null,
    val message: UiMessage? = null,
    val pendingRequests: List<PendingDockerCompose> = emptyList(),
    val pendingUnreadable: Boolean = false,
    val recoveredOperation: DockerStackOperation? = null,
)

class DockerViewModel(private val session: AuthSession, private val repository: DockerRepository) : ViewModel() {
    var state by mutableStateOf(DockerScreenState(owner = (session.state.value as? SessionState.Active)))
        private set
    private var approvedYaml: String? = null
    private var draftGeneration = 0L
    private var refreshJob: Job? = null
    private var refreshGeneration = 0
    private var importGeneration = 0
    private var importJob: Job? = null
    fun cancelImport() { importGeneration++; importJob?.cancel() }
    private var selectionGeneration = 0
    private var selectionJob: Job? = null
    private var trackingGeneration = 0
    private var trackingJob: Job? = null
    private var trackingResumed by mutableStateOf(true)
    private var logsGeneration = 0
    private var logsJob: Job? = null
    private var logsTarget: String? = null
    private fun clearLogs() { logsGeneration++; logsJob?.cancel(); logsTarget = null; state = state.copy(logs = null) }
    private var trackedOperation: Pair<SessionState.Active, DockerStackOperation>? = null
    private fun stopTracking() { trackingGeneration++; trackingJob?.cancel() }
    fun setTrackingActive(active: Boolean) {
        if (trackingResumed == active) return
        trackingResumed = active
        if (!active) { dismissUninstall(); dismissAction(); stopTracking() }
        else trackedOperation?.let { (owner, operation) ->
            if (session.state.value === owner) track(owner, operation)
        }
    }
    val canSubmit: Boolean get() = state.owner?.privilegedOperations == true && session.state.value === state.owner &&
        handoff == null && !state.busy && !state.pendingUnreadable && state.pendingRequests.isEmpty()

    private class Handoff {
        var decision = CompletableDeferred<Boolean>()
        val closed = CompletableDeferred<Unit>()
    }
    private var handoff by mutableStateOf<Handoff?>(null)
    var uninstallReview by mutableStateOf<ComposeUninstallReview?>(null)
        private set
    var uninstallGrants by mutableStateOf<List<ComposeUninstallGrant>?>(null)
        private set
    val canAuthorizeSource get() = canSubmit && !state.loading && state.owner?.controller == true &&
        trackingResumed && handoff == null

    fun dismissUninstall() {
        uninstallReview = null
        uninstallGrants = null
        handoff?.closed?.complete(Unit)
        handoff?.decision?.complete(false)
    }

    fun confirmUninstall(review: ComposeUninstallReview) {
        if (uninstallReview !== review) return
        uninstallReview = null
        handoff?.decision?.complete(true)
    }

    internal fun uninstallProjects(input: String): List<String> {
        if (input.length !in 1..1023) return emptyList()
        val names = input.split(',').map { it.trim() }
        val pattern = Regex("[a-z0-9][a-z0-9_-]{0,62}")
        return if (names.size <= 16 && names.all(pattern::matches) && names.distinct().size == names.size)
            names else emptyList()
    }

    fun reviewUninstall(input: String) {
        val owner = state.owner ?: return
        val names = uninstallProjects(input)
        if (!canAuthorizeSource || names.isEmpty()) return
        val flow = Handoff()
        handoff = flow
        state = state.copy(message = null)
        var deadline = Instant.MAX
        fun current() = handoff === flow && !flow.closed.isCompleted && trackingResumed &&
            session.state.value === owner && !state.loading && !state.busy && Instant.now() < deadline
        viewModelScope.launch {
            var message: Int? = R.string.docker_uninstall_failed
            val reviews = mutableListOf<ComposeUninstallReview>()
            val issued = mutableListOf<ComposeUninstallGrant>()
            try {
                for (name in names) {
                    if (!current()) return@launch
                    val review = (repository.reviewUninstall(owner, name) as? ApiResult.Success)?.value ?: return@launch
                    deadline = minOf(deadline, review.localDeadline)
                    if (!current() || review.project != name || reviews.any { it.plan == review.plan }) return@launch
                    flow.decision = CompletableDeferred()
                    uninstallReview = review
                    val confirmed = withTimeoutOrNull(deadline.toEpochMilli() - System.currentTimeMillis()) {
                        flow.decision.await()
                    } ?: return@launch
                    if (!confirmed) { message = null; return@launch }
                    reviews += review
                }
                for (review in reviews) {
                    if (!current()) return@launch
                    message = R.string.docker_uninstall_uncertain
                    val grant = (repository.issueUninstall(owner, review) as? ApiResult.Success)?.value ?: return@launch
                    if (grant.review !== review || issued.any { it.id == grant.id }) return@launch
                    issued += grant
                    deadline = minOf(deadline, grant.expiry)
                    if (!current()) return@launch
                }
                uninstallGrants = issued.toList()
                withTimeoutOrNull(deadline.toEpochMilli() - System.currentTimeMillis()) { flow.closed.await() }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                // Surface only the phase. Transport details might contain credentials.
            } finally {
                uninstallReview = null
                uninstallGrants = null
                if (issued.isNotEmpty()) {
                    val revoked = withContext(NonCancellable) {
                        withTimeoutOrNull(8000) {
                            issued.map { grant ->
                                async { runCatching { repository.revokeUninstall(owner, grant) }.getOrNull() is ApiResult.Success }
                            }.awaitAll().all { it }
                        } == true
                    }
                    if (!revoked) message = R.string.docker_uninstall_uncertain
                    else if (issued.size == names.size) message = R.string.docker_uninstall_closed
                }
                handoff = null
                if (session.state.value === owner) message?.let {
                    val tone = when (it) {
                        R.string.docker_uninstall_closed -> StatusTone.Success
                        R.string.docker_uninstall_uncertain -> StatusTone.Warning
                        else -> StatusTone.Danger
                    }
                    state = state.copy(message = UiMessage(it, tone = tone))
                }
            }
        }
    }

    private fun syncPending(owner: SessionState.Active) {
        if (session.state.value !== owner) return
        try { state = state.copy(pendingRequests = repository.pendingRequests(owner), pendingUnreadable = false) }
        catch (_: Exception) { state = state.copy(pendingUnreadable = true) }
    }

    fun recover(record: PendingDockerCompose) {
        val owner = state.owner ?: return
        if (state.busy || record !in state.pendingRequests) return
        state = state.copy(busy = true, message = null)
        viewModelScope.launch {
            try {
                val result = repository.recoverRequest(owner, record)
                if (session.state.value !== owner) return@launch
                syncPending(owner)
                if (result is ApiResult.Success) {
                    state = state.copy(recoveredOperation = result.value, selectedStack = DockerStack(result.value.projectName, "", "", ""),
                        operations = ApiResult.Success(listOf(result.value)), message = operationMessage(result.value))
                    if (result.value.state.active) track(owner, result.value)
                } else state = state.copy(message = UiMessage(R.string.docker_stack_lookup_unresolved))
            } catch (cancelled: CancellationException) {
                if (session.state.value === owner) state = state.copy(message = UiMessage(R.string.docker_stack_lookup_unresolved))
                throw cancelled
            } catch (_: Exception) {
                if (session.state.value === owner) state = state.copy(message = UiMessage(R.string.docker_stack_lookup_unresolved))
            } finally {
                if (session.state.value === owner) { syncPending(owner); state = state.copy(busy = false) }
            }
        }
    }

    private suspend fun guardedWrite(owner: SessionState.Active, block: suspend () -> Unit) {
        try { block() }
        catch (cancelled: CancellationException) {
            if (session.state.value === owner) { syncPending(owner); state = state.copy(message = writeFailure(R.string.error_connectivity)) }
            throw cancelled
        } catch (_: Exception) {
            if (session.state.value === owner) { syncPending(owner); state = state.copy(message = writeFailure(R.string.error_generic)) }
        } finally {
            if (session.state.value === owner) { syncPending(owner); state = state.copy(busy = false) }
        }
    }
    private fun writeFailure(fallback: Int) = UiMessage(if (state.pendingUnreadable || state.pendingRequests.isNotEmpty()) R.string.docker_stack_result_unknown else fallback)

    init {
        viewModelScope.launch {
            session.state.collect {
                dismissUninstall()
                refreshGeneration++
                refreshJob?.cancel()
                selectionGeneration++
                selectionJob?.cancel()
                stopTracking()
                trackedOperation = null
                clearLogs()
                cancelImport()
                draftGeneration++
                approvedYaml = null
                state = DockerScreenState(owner = (session.state.value as? SessionState.Active))
                state.owner?.let(::syncPending)
                refresh()
            }
        }
    }

    fun refresh() = refresh(preserveMessage = false)

    private fun refresh(preserveMessage: Boolean) {
        val owner = (session.state.value as? SessionState.Active) ?: return
        syncPending(owner)
        if (ServerCapabilities.DOCKER !in owner.capabilities || state.loading) return
        dismissAction()
        dismissUninstall()
        val generation = ++refreshGeneration
        state = state.copy(owner = owner, loading = true, message = if (preserveMessage) state.message else null)
        refreshJob = viewModelScope.launch {
            fun current() = session.state.value === owner && refreshGeneration == generation
            suspend fun <T> read(action: suspend () -> ApiResult<T>): ApiResult<T> {
                if (!current()) throw CancellationException("Docker refresh superseded")
                return try { action() }
                catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { ApiResult.Transport(null) }
            }
            try {
            val status = read { repository.status(owner) }
            val inventory = read { repository.inventory(owner) }
            val stacks = read { repository.stacks(owner) }
            if (current()) state = state.copy(
                loading = false, status = status, inventory = inventory, stacks = stacks,
                message = state.message ?: if (listOf(status, inventory, stacks).any { it is ApiResult.Transport })
                    UiMessage(R.string.error_connectivity) else null,
            )
            } catch (cancelled: CancellationException) {
                if (current()) state = state.copy(status = ApiResult.Transport(null), inventory = ApiResult.Transport(null),
                    stacks = ApiResult.Transport(null), message = state.message ?: UiMessage(R.string.error_connectivity))
                throw cancelled
            } finally { if (current()) state = state.copy(loading = false) }
        }
    }

    suspend fun reviewSource(project: DockerInventory.Project, selection: DockerSourceSelection): ApiResult<DockerSourceReport> {
        val owner = state.owner ?: throw CancellationException()
        val target = project.sourceTarget ?: throw CancellationException()
        fun current() = trackingResumed && !state.loading && state.owner === owner && session.state.value === owner &&
            owner.controller && (state.inventory as? ApiResult.Success)?.value?.projects?.any { it === project } == true
        if (!current()) throw CancellationException()
        val result = repository.reviewSource(owner, target, selection)
        if (!current()) throw CancellationException()
        return result
    }

    fun selectStack(stack: DockerStack) {
        val owner = state.owner ?: return
        if (session.state.value !== owner) return
        dismissAction()
        val generation = ++selectionGeneration
        selectionJob?.cancel()
        stopTracking()
        trackedOperation = null
        clearLogs()
        state = state.copy(selectedStack = stack, services = null, operations = null, diagnostics = null, logs = null)
        selectionJob = viewModelScope.launch {
            fun current() = session.state.value === owner && selectionGeneration == generation
            try {
            val services = repository.services(owner, stack.name)
            if (!current()) return@launch
            val operations = repository.stackOperations(owner, stack.name)
            if (current()) {
                state = state.copy(services = services, operations = operations)
                // An operation started elsewhere (another phone, or before this device reconnected) is
                // still running; keep reading the durable record rather than showing a stale snapshot.
                val active = (operations as? ApiResult.Success)?.value?.firstOrNull { it.state.active }
                if (active != null) track(owner, active)
            }
            } catch (cancelled: CancellationException) {
                if (current()) state = state.copy(services = ApiResult.Transport(null), operations = ApiResult.Transport(null), message = UiMessage(R.string.error_connectivity))
                throw cancelled
            } catch (_: Exception) {
                if (current()) state = state.copy(services = ApiResult.Transport(null), operations = ApiResult.Transport(null), message = UiMessage(R.string.error_generic))
            }
        }
    }

    fun preview(name: String, yaml: String) {
        val owner = state.owner ?: return
        if (state.busy || name.isBlank() || yaml.isBlank()) { state = state.copy(message = UiMessage(R.string.docker_stack_required)); return }
        val generation = ++draftGeneration
        approvedYaml = null
        state = state.copy(busy = true, message = null, preview = null)
        viewModelScope.launch {
            try {
            val result = repository.previewStack(owner, name.trim(), yaml)
            if ((session.state.value as? SessionState.Active) !== owner) return@launch
            if (generation != draftGeneration) return@launch
            if (result is ApiResult.Success) {
                require(result.value.projectName == name.trim() && result.value.definitionVersion.isNotBlank())
                approvedYaml = yaml
            }
            state = state.copy(busy = false, preview = (result as? ApiResult.Success)?.value,
                message = when (result) {
                    is ApiResult.Success -> UiMessage(R.string.docker_stack_preview_ready, listOf(result.value.services.size, result.value.volumes.size, result.value.networks.size), tone = StatusTone.Success)
                    // A refusal is reported as the server's verdict. The screen never rewrites a
                    // rejected definition into something else, and it never claims a cause it did
                    // not verify.
                    else -> result.dockerFailure()
                })
            } catch (cancelled: CancellationException) {
                if (session.state.value === owner) state = state.copy(preview = null, message = UiMessage(R.string.error_connectivity))
                throw cancelled
            } catch (_: Exception) {
                if (session.state.value === owner) state = state.copy(preview = null, message = UiMessage(R.string.error_generic))
            } finally {
                if (session.state.value === owner) state = state.copy(busy = false)
            }
        }
    }

    fun clearPreview() {
        draftGeneration++
        approvedYaml = null
        state = state.copy(preview = null, message = state.message?.takeUnless { it.resId == R.string.docker_stack_preview_ready })
    }

    /** The submit button consumes only a snapshot that was shown for this draft. */
    fun deploy(name: String, yaml: String, onSubmitted: () -> Unit) {
        val owner = state.owner ?: return
        syncPending(owner)
        if (!canSubmit || state.busy || session.state.value !== owner) return
        val reviewed = state.preview
        if (reviewed == null || name.trim() != reviewed.projectName || approvedYaml != yaml) {
            preview(name, yaml)
            return
        }
        clearPreview()
        state = state.copy(busy = true, message = null)
        viewModelScope.launch {
            guardedWrite(owner) {
            val submitted = repository.deployStack(owner, name.trim(), yaml, reviewed.definitionVersion)
            if (session.state.value !== owner) return@guardedWrite
            syncPending(owner)
            state = state.copy(busy = false)
            when (submitted) {
                is ApiResult.Success -> {
                    state = state.copy(message = UiMessage(R.string.docker_stack_submitted, tone = StatusTone.Success))
                    onSubmitted()
                    track(owner, submitted.value)
                }
                else -> state = state.copy(message = if (state.pendingRequests.isNotEmpty() || state.pendingUnreadable) writeFailure(R.string.error_connectivity) else submitted.dockerFailure())
            }
            }
        }
    }

    private var reviewGeneration = 0L

    fun dismissAction() {
        reviewGeneration++
        if (state.actionReview != null) state = state.copy(actionReview = null)
    }

    fun reviewAction(stack: DockerStack, action: String) = reviewProject(stack.name, action)

    fun reviewDiscard(project: String) = reviewProject(project, "discard")

    private fun reviewProject(project: String, action: String) {
        val owner = state.owner ?: return
        syncPending(owner)
        if (!trackingResumed || !canSubmit || state.loading || state.actionReview != null) return
        if (action !in setOf("start", "stop", "restart", "delete", "discard") ||
            !project.matches(Regex("[a-z0-9][a-z0-9_-]{0,62}"))) {
            state = state.copy(message = UiMessage(R.string.error_generic))
            return
        }
        val generation = ++reviewGeneration
        state = state.copy(busy = true, message = null)
        viewModelScope.launch {
            try {
                val result = repository.reviewAction(owner, project, action)
                if (generation != reviewGeneration || session.state.value !== owner || !trackingResumed) return@launch
                state = when (result) {
                    is ApiResult.Success -> if (result.value.projectName == project && result.value.action == action)
                        state.copy(actionReview = result.value) else state.copy(message = UiMessage(R.string.error_generic))
                    else -> state.copy(message = result.dockerFailure())
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                if (generation == reviewGeneration && session.state.value === owner)
                    state = state.copy(message = UiMessage(R.string.error_connectivity))
            } finally {
                if (session.state.value === owner) state = state.copy(busy = false)
            }
        }
    }

    fun confirmAction(review: DockerStackActionReview) {
        if (!trackingResumed || state.actionReview !== review) return
        dismissAction()
        val owner = state.owner ?: return
        syncPending(owner)
        if (!canSubmit) return
        if (state.busy) return
        state = state.copy(busy = true, message = null)
        viewModelScope.launch {
            guardedWrite(owner) {
            val result = repository.stackAction(owner, review)
            if (session.state.value !== owner) return@guardedWrite
            syncPending(owner)
            state = state.copy(busy = false)
            when (result) {
                is ApiResult.Success -> { state = state.copy(message = UiMessage(R.string.docker_stack_submitted, tone = StatusTone.Success)); track(owner, result.value) }
                else -> state = state.copy(message = if (state.pendingRequests.isNotEmpty() || state.pendingUnreadable) writeFailure(R.string.error_connectivity) else result.dockerFailure())
            }
            }
        }
    }

    fun cancelOperation(operationId: String) {
        val owner = state.owner ?: return
        val operation = (state.operations as? ApiResult.Success)?.value?.firstOrNull { it.operationId == operationId } ?: return
        viewModelScope.launch {
            val result = repository.cancelStackOperation(owner, operation.projectName, operationId)
            if ((session.state.value as? SessionState.Active) !== owner) return@launch
            state = state.copy(message = when (result) {
                is ApiResult.Success -> UiMessage(R.string.docker_stack_cancel_requested, tone = StatusTone.Neutral)
                else -> result.dockerFailure()
            })
        }
    }

    fun loadLogs(id: String) {
        val owner = state.owner ?: return
        if (session.state.value !== owner) return
        if (logsTarget == id) { clearLogs(); return }
        clearLogs()
        logsTarget = id
        val generation = logsGeneration
        logsJob = viewModelScope.launch {
            fun current() = session.state.value === owner && logsGeneration == generation
            try {
                val result = repository.logs(owner, id, 200)
                if (!current()) return@launch
                if (result is ApiResult.Success) state = state.copy(logs = id to result.value)
                else { logsTarget = null; state = state.copy(message = result.dockerFailure()) }
            } catch (cancelled: CancellationException) {
                if (current()) { logsTarget = null; state = state.copy(message = UiMessage(R.string.error_connectivity)) }
                throw cancelled
            } catch (_: Exception) {
                if (current()) { logsTarget = null; state = state.copy(message = UiMessage(R.string.error_generic)) }
            }
        }
    }

    /** Reads the reference list behind a volume. Deleting an in-use volume is refused by the server. */
    fun loadVolume(name: String) {
        val owner = state.owner ?: return
        viewModelScope.launch {
            val result = repository.volumeDetails(owner, name)
            if ((session.state.value as? SessionState.Active) !== owner) return@launch
            if (state.volume?.first == name) state = state.copy(volume = null)
            else if (result is ApiResult.Success) state = state.copy(volume = name to result.value)
            else state = state.copy(message = result.dockerFailure())
        }
    }

    fun importCompose(owner: SessionState.Active, openDocument: () -> InputStream?, onImported: (String) -> Unit): Job? {
        if (session.state.value !== owner) return null
        cancelImport()
        val generation = importGeneration
        importJob = viewModelScope.launch {
            fun current() = session.state.value === owner && generation == importGeneration
            try {
                val source = withContext(Dispatchers.IO) {
                    openDocument()?.use(::readComposeDocument)
                        ?: error("unreadable document")
                }
                if (current()) onImported(source)
            } catch (cancellation: CancellationException) {
                throw cancellation
            } catch (error: Exception) {
                if (current()) state = state.copy(message = UiMessage(
                    if (error is ComposeDocumentTooLargeException) R.string.docker_import_too_large else R.string.docker_import_failed))
            }
        }
        return importJob
    }

    fun dismissMessage() { state = state.copy(message = null) }

    /**
     * Follows a durable operation until the server reports a terminal state. The record, not this
     * loop, is the authority: if the window closes the operation keeps running on the server and its
     * result is still readable from the project's operation list.
     */
    private fun track(owner: SessionState.Active, operation: DockerStackOperation) {
        stopTracking()
        trackedOperation = owner to operation
        if (!trackingResumed) return
        val generation = trackingGeneration
        trackingJob = viewModelScope.launch {
            fun valid() = session.state.value === owner && trackingGeneration == generation
            try {
            var current = operation
            var elapsed = 0
            while (current.state.active && elapsed < POLL_LIMIT_SECONDS) {
                delay(POLL_INTERVAL_MILLIS)
                if (!valid()) return@launch
                elapsed += POLL_INTERVAL_SECONDS
                val next = repository.stackOperation(owner, current.projectName, current.operationId)
                if (!valid()) return@launch
                if (next is ApiResult.Success) current = next.value else break
                trackedOperation = owner to current
            }
            if (!valid()) return@launch
            // Auxiliary reads cannot change an outcome already reported by the server.
            suspend fun <T> readDetail(read: suspend () -> ApiResult<T>): ApiResult<T> = try {
                read()
            } catch (_: Exception) {
                currentCoroutineContext().ensureActive()
                ApiResult.Transport(null)
            }
            val diagnostics = readDetail { repository.stackOperationDiagnostics(owner, current.operationId) }
            if (!valid()) return@launch
            state = state.copy(
                diagnostics = StackDiagnostics(current.projectName, current.operationId, (diagnostics as? ApiResult.Success)?.value),
                message = operationMessage(current),
                recoveredOperation = if (state.recoveredOperation?.operationId == current.operationId) current else state.recoveredOperation)
            if (state.selectedStack?.name == current.projectName) {
                val services = readDetail { repository.services(owner, current.projectName) }
                if (!valid()) return@launch
                val operations = readDetail { repository.stackOperations(owner, current.projectName) }
                if (valid() && state.selectedStack?.name == current.projectName)
                    state = state.copy(services = services, operations = operations)
            }
            if (valid()) refresh(preserveMessage = true)
            if (valid()) trackedOperation = null
            } catch (cancelled: CancellationException) {
                if (valid()) state = state.copy(message = UiMessage(R.string.error_connectivity))
                throw cancelled
            } catch (_: Exception) {
                if (valid()) state = state.copy(message = UiMessage(R.string.error_generic))
            }
        }
    }

    /**
     * The outcome sentence. A partial failure and an interrupted operation are reported as results
     * that need a decision, never as a plain failure and never as a success.
     */
    private fun operationMessage(operation: DockerStackOperation): UiMessage = when (operation.state) {
        DockerStackOperationState.SUCCEEDED -> UiMessage(R.string.docker_stack_operation_succeeded, listOf(operation.projectName), tone = StatusTone.Success)
        DockerStackOperationState.PARTIAL_FAILED -> UiMessage(R.string.docker_stack_operation_partial, listOf(operation.projectName), tone = StatusTone.Warning)
        DockerStackOperationState.INTERRUPTED -> UiMessage(R.string.docker_stack_operation_interrupted, listOf(operation.projectName), tone = StatusTone.Warning)
        DockerStackOperationState.CANCELLED -> UiMessage(R.string.docker_stack_operation_cancelled, listOf(operation.projectName), tone = StatusTone.Neutral)
        DockerStackOperationState.FAILED -> UiMessage(R.string.docker_stack_operation_failed, listOf(operation.projectName))
        else -> UiMessage(R.string.docker_stack_operation_pending, listOf(operation.projectName), tone = StatusTone.Info)
    }

    private companion object {
        const val POLL_INTERVAL_MILLIS = 1_000L
        const val POLL_INTERVAL_SECONDS = 1
        /** Five minutes of polling. Past that the phone stops watching, but the record still exists. */
        const val POLL_LIMIT_SECONDS = 300
    }
}

// A destructive action awaiting confirmation. The question itself is resolved inside the dialog:
// the click handlers that raise it are not composable contexts.
