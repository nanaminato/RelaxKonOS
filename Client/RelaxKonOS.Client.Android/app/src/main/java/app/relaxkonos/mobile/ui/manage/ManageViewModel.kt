package app.relaxkonos.mobile.ui.manage

import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import app.relaxkonos.mobile.ui.common.*
import androidx.compose.runtime.mutableStateOf
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.net.ProcessPage
import app.relaxkonos.mobile.data.SystemRepository
import app.relaxkonos.mobile.data.ElevationRepository
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import app.relaxkonos.mobile.data.RecentOperationJournal
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.ProcessSort
import app.relaxkonos.mobile.core.net.RemoteProcess
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.manage.processes.refreshedProcessSelection
import app.relaxkonos.mobile.data.RecentOperationKind
import app.relaxkonos.mobile.ui.common.UiMessage
import app.relaxkonos.mobile.ui.common.failureMessage
import kotlinx.coroutines.launch
import kotlinx.coroutines.Job
import app.relaxkonos.mobile.core.auth.SessionState
/**
 * Manage navigation and the independently queried process list.
 *
 * The performance page owns its separate foreground read subscription.
 */
class ManageViewModel(private val session: AuthSession, private val system: SystemRepository,
    private val recentOperations: RecentOperationJournal, private val elevations: ElevationRepository,
    private val elevationAnswers: ElevationAnswerProvider) : ViewModel() {
    suspend fun observeProcesses() {
        try {
            startProcessObserving()
            while (true) {
                kotlinx.coroutines.delay(6000)
                loadProcesses()
            }
        } finally { stopProcessObserving() }
    }

    private var owner by mutableStateOf(session.state.value as? SessionState.Active, androidx.compose.runtime.referentialEqualityPolicy())
    internal val processSessionId: String? get() = owner?.sessionInstanceId
    private var processJob: Job? = null
    private var killJob: Job? = null
    private var processGeneration = 0
    var readingProcesses by mutableStateOf(false)
        private set

    fun resetProcessSearch() {
        if (processesLoading && !readingProcesses) return
        processFilter = ""
        if (appliedFilter != null) searchProcesses()
    }
    private var processObserving = false
    var appliedFilter by mutableStateOf<String?>(null)
        private set
    private var killOwner: SessionState.Active? = null
    var processAdministratorMode by mutableStateOf(false)
        private set
    var killMessage by mutableStateOf<UiMessage?>(null)
        private set
    private fun current(active: SessionState.Active) = owner === active && session.state.value === active

    var processSelected by mutableStateOf<RemoteProcess?>(null)
        private set

    var processItems by mutableStateOf<List<RemoteProcess>>(emptyList())
        private set

    var processSampledAt by mutableStateOf<String?>(null)
        private set
    var processSort by mutableStateOf(ProcessSort.Cpu)
        private set
    var processDescending by mutableStateOf(true)
        private set

    var processTotalCount by mutableStateOf(0)
        private set

    private var unfilteredPage = 1
    internal var unfilteredListKey by mutableStateOf(Any())
        private set

    private fun resetUnfilteredPosition(page: Int = 1) {
        unfilteredPage = page
        unfilteredListKey = Any()
    }

    var processPage by mutableStateOf(1)
        private set
    var failedProcessPage by mutableStateOf<Int?>(null)
        private set

    var processFilter by mutableStateOf("")
        private set

    var processesLoading by mutableStateOf(false)
        private set

    var processReadIssue by mutableStateOf<Int?>(null)
        private set

    var processMessage by mutableStateOf<UiMessage?>(null)
        private set

    var killTarget by mutableStateOf<RemoteProcess?>(null)
        private set

    val metricsAvailable: Boolean get() = (session.state.value as? SessionState.Active)?.capabilities?.contains(ServerCapabilities.METRICS) == true

    val processesAvailable: Boolean get() = (session.state.value as? SessionState.Active)?.capabilities?.contains(ServerCapabilities.PROCESSES) == true

    /**
     * Which content pane the Expanded layout is showing.
     *
     * The Expanded layout renders a domain beside the list instead of pushing a page, so the selection
     * is held here rather than on the navigation stack — that is what keeps the system back key exiting
     * the destination instead of unwinding a list the user can still see (`…V1.Design.md` §4.1).
     */
    var expandedPane by mutableStateOf<String?>(null)
        private set

    init { viewModelScope.launch { session.state.collect { value ->
        val active = value as? SessionState.Active
        if (owner !== active) {
            stopProcessObserving(); killJob?.cancel(); owner = active
            resetUnfilteredPosition()
            processAdministratorMode = false
            processSelected = null; appliedFilter = null; processSampledAt = null; processSort = ProcessSort.Cpu; processDescending = true; processItems = emptyList(); processTotalCount = 0; processPage = 1; processFilter = ""
            processesLoading = false; dismissProcessMessage(); processReadIssue = null
            killTarget = null; killOwner = null; killMessage = null
        }
    } } }

    fun openPane(route: String) {
        expandedPane = route
    }

    fun dismissProcessMessage() {
        failedProcessPage = null
        processMessage = null
    }

    /** Not named `setProcessFilter`: the `processFilter` property already emits that JVM setter. */
    fun updateProcessFilter(value: String) {
        processFilter = value.take(512)
    }

    private val requestedFilter get() = processFilter.trim().ifEmpty { null }
    val canSubmitProcessSearch: Boolean
        get() = !processesLoading || (readingProcesses && requestedFilter != appliedFilter)

    fun searchProcesses() {
        if (!canSubmitProcessSearch) return
        if (readingProcesses) {
            // Invalidate the previous read before cancellation can run its completion handler.
            processGeneration++
            processJob?.cancel()
            readingProcesses = false
            processesLoading = false
        }
        appliedFilter = requestedFilter
        clearProcessQuery(keepPosition = true)
        loadProcesses(if (appliedFilter == null) unfilteredPage else 1)
    }
    fun changeProcessSort(sort: ProcessSort) {
        if (processesLoading) return
        processSort = sort; clearProcessQuery(); loadProcesses(1)
    }
    fun toggleProcessDirection() {
        if (processesLoading) return
        processDescending = !processDescending; clearProcessQuery(); loadProcesses(1)
    }
    private fun clearProcessQuery(keepPosition: Boolean = false) {
        if (!keepPosition) resetUnfilteredPosition()
        dismissProcessMessage()
        processReadIssue = null
        processSelected = null; processItems = emptyList(); processTotalCount = 0; processSampledAt = null; processPage = 1; cancelKill()
    }
    fun startProcessObserving() { processObserving = true; loadProcesses() }
    val canManageProcesses: Boolean get() = owner?.let { it.controller && current(it) } == true

    fun toggleProcessMode() {
        val active = owner ?: return
        if (!active.controller || !current(active) || processesLoading || killJob?.isActive == true) return
        dismissProcessMessage()
        if (processAdministratorMode) {
            processAdministratorMode = false; clearProcessQuery(); loadProcesses(1); return
        }
        processesLoading = true
        processJob = viewModelScope.launch {
            var switched = false
            try {
                val outcome = elevations.elevateHost("ProcessManage", "host/processes",
                    elevationAnswers, tryAutomatic = true)
                if (!current(active)) return@launch
                when (outcome) {
                    is app.relaxkonos.mobile.data.ElevationOutcome.Granted -> {
                        processAdministratorMode = true; clearProcessQuery(); switched = true
                    }
                    is app.relaxkonos.mobile.data.ElevationOutcome.Rejected ->
                        processMessage = ApiResult.Problem(403, outcome.code, null).failureMessage()
                    is app.relaxkonos.mobile.data.ElevationOutcome.Transport ->
                        processMessage = ApiResult.Transport(outcome.detail).failureMessage()
                    app.relaxkonos.mobile.data.ElevationOutcome.Cancelled -> Unit
                }
            } finally { if (current(active)) { processesLoading = false; if (switched) loadProcesses(1) } }
        }
    }
    fun stopProcessObserving() {
        processObserving = false
        processGeneration++; processJob?.cancel(); processJob = null
        readingProcesses = false
        if (killJob?.isActive != true) processesLoading = false
        cancelKill()
    }

    fun loadProcesses(page: Int = processPage) {
        val active = owner ?: return
        if (!current(active) || !processesAvailable || !processObserving || processesLoading) return
        val filter = appliedFilter
        val sort = processSort; val descending = processDescending; val generation = ++processGeneration
        readingProcesses = true
        processesLoading = true; dismissProcessMessage()
        processJob = viewModelScope.launch {
            var requestedPage = page.coerceAtLeast(1)
            try {
                // Keep the displayed snapshot intact until we have read a page that still exists.
                var result: ApiResult<ProcessPage>
                while (true) {
                    result = system.processes(active, requestedPage, PAGE_SIZE, filter, sort, descending, processAdministratorMode)
                    if (!current(active) || generation != processGeneration) return@launch
                    if (result !is ApiResult.Success || result.value.totalCount == 0) break
                    val lastPage = (result.value.totalCount - 1) / PAGE_SIZE + 1
                    if (requestedPage <= lastPage) break
                    requestedPage = lastPage
                }
                when (result) {
                    is ApiResult.Success -> {
                        processReadIssue = null
                        processPage = if (result.value.totalCount == 0) 1 else requestedPage
                        if (filter == null && (unfilteredPage != processPage || result.value.totalCount == 0))
                            resetUnfilteredPosition(processPage)
                        processSampledAt = result.value.sampledAt
                        processItems = result.value.items
                        processSelected = refreshedProcessSelection(processSelected, processItems)
                        if (killTarget != null && refreshedProcessSelection(killTarget, processItems) == null) cancelKill()
                        processTotalCount = result.value.totalCount
                    }
                    else -> {
                        cancelKill()
                        val status = (result as? ApiResult.Problem)?.status
                        val denied = status == 401 || status == 403
                        if (denied) {
                            clearProcessQuery()
                            processAdministratorMode = false
                            killMessage = null
                        }
                        processReadIssue = when {
                            status == 401 -> R.string.server_information_unavailable
                            status == 403 -> R.string.manage_processes_access_denied
                            processItems.isEmpty() -> R.string.manage_processes_read_failed
                            else -> R.string.manage_processes_stale
                        }
                        if (!denied && requestedPage != processPage) failedProcessPage = requestedPage
                        processMessage = result.failureMessage()
                    }
                }
            } finally {
                if (current(active) && generation == processGeneration) {
                    readingProcesses = false
                    processesLoading = false
                }
            }
        }
    }

    val hasNextPage: Boolean get() = processPage * PAGE_SIZE < processTotalCount

    fun selectProcess(process: RemoteProcess?) {
        processSelected = process?.let { target -> processItems.firstOrNull { it.pid == target.pid && it.startTime == target.startTime } }
    }

    fun requestKill(process: RemoteProcess) {
        val active = owner ?: return
        if (active.controller && current(active) && !processesLoading && processReadIssue == null && process.startTime != null && processItems.any { it.pid == process.pid && it.startTime == process.startTime }) {
            killTarget = process; killOwner = active
        }
    }
    fun cancelKill() { killTarget = null; killOwner = null }
    fun dismissKillMessage() { killMessage = null }
    /** The Server terminates only this PID/start-time instance with its actual OS permissions. */
    fun confirmKill() {
        val target = killTarget ?: return; val active = killOwner ?: return; val startTime = target.startTime ?: return
        if (!active.controller || !current(active) || processesLoading || processReadIssue != null || refreshedProcessSelection(target, processItems) == null) { cancelKill(); return }
        cancelKill(); processesLoading = true; killMessage = null
        killJob = viewModelScope.launch {
            var refresh = false
            try {
                val result = system.killProcess(active, target.pid, startTime, processAdministratorMode)
                if (!current(active)) return@launch
                when (result) {
                    is ApiResult.Success -> {
                        val receipt = result.value
                        if (receipt.success) recentOperations.record(active.sessionInstanceId, RecentOperationKind.EndProcess, target.name)
                        else killMessage = UiMessage(when {
                            receipt.requiresElevation -> R.string.manage_processes_host_permission
                            receipt.problemCode == "process.instance_changed" || receipt.problemCode == "process.not_found" -> R.string.manage_processes_instance_changed
                            receipt.problemCode == "process.termination_unverified" -> R.string.manage_processes_kill_unknown
                            else -> R.string.manage_processes_kill_failed
                        }, debugDetail = receipt.problemCode)
                        refresh = true
                    }
                    is ApiResult.Transport -> killMessage = UiMessage(R.string.manage_processes_kill_unknown)
                    is ApiResult.Problem -> killMessage = result.failureMessage()
                }
            } finally { if (current(active)) { processesLoading = false; if (refresh && processObserving) loadProcesses() } }
        }
    }

    private companion object {
        const val PAGE_SIZE = 50
    }
}
