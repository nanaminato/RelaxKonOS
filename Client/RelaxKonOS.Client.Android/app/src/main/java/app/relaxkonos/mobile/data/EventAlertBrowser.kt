package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

class AlertReview internal constructor(val baseline: OperationalAlert, val action: AlertMutation)

/** A cursor belongs to one immutable query. Read observation never replays an alert action. */
data class EventAlertBrowserState(
    val owner: SessionState.Active? = null, val active: Boolean = false, val eventsMode: Boolean = false,
    val alertQuery: AlertQuery = AlertQuery(), val eventQuery: EventQuery = EventQuery(),
    val loading: Boolean = false, val alerts: List<OperationalAlert> = emptyList(), val events: List<OperationalEvent> = emptyList(),
    val nextCursor: String? = null, val pagesLoaded: Int = 0, val readResult: ApiResult<*>? = null, val summary: EventAlertSummary? = null,
    val selectedId: String? = null, val detailLoading: Boolean = false, val detail: ApiResult<OperationalAlertDetail>? = null,
    val actionBusy: Boolean = false, val actionResult: ApiResult<OperationalAlertDetail>? = null, val unknown: Boolean = false,
    val checkedAtMillis: Long? = null,
    val confirmation: AlertReview? = null,
    val detailFeedbackVersion: Long = 0,
    val nextPageFailed: Boolean = false,
) {
    val autoRefreshPaused: Boolean get() = pagesLoaded > 1 || nextPageFailed
    val atLimit: Boolean get() = (if (eventsMode) events.size else alerts.size) >= 500
}

class EventAlertBrowser(private val repository: EventAlertRepository, private val scope: CoroutineScope) {
    private val mutableState = MutableStateFlow(EventAlertBrowserState())
    val state = mutableState.asStateFlow()
    private var generation = 0
    private var selection = 0
    private var actionVersion = 0
    private var detailFeedbackSequence = 0L
    private var pageJob: Job? = null
    private var detailJob: Job? = null
    private var pollJob: Job? = null
    private var actionJob: Job? = null

    fun activate(owner: SessionState.Active) {
        // Attaching a lifecycle observer can deliver ON_RESUME during the initial composition.
        if (current(owner) && pollJob?.isActive == true) return
        if (mutableState.value.owner !== owner) {
            stop(); mutableState.value = EventAlertBrowserState(owner = owner, active = true)
        } else mutableState.update { it.copy(active = true) }
        refresh()
        pollJob?.cancel()
        pollJob = scope.launch {
            while (isActive && current(owner)) {
                delay(15_000)
                if (!mutableState.value.loading && !mutableState.value.actionBusy && mutableState.value.confirmation == null && !mutableState.value.autoRefreshPaused) refresh()
            }
        }
    }
    fun stop() {
        generation++; selection++; actionVersion++
        pageJob?.cancel(); detailJob?.cancel(); pollJob?.cancel(); actionJob?.cancel()
        mutableState.update { it.copy(confirmation = null, active = false, loading = false, detailLoading = false, actionBusy = false, alerts = emptyList(), events = emptyList(), detail = null, summary = null, readResult = null, nextPageFailed = false, nextCursor = null, pagesLoaded = 0, checkedAtMillis = null) }
    }
    fun filters(eventsMode: Boolean, alertQuery: AlertQuery, eventQuery: EventQuery) {
        val before = mutableState.value
        if (before.actionBusy) return
        if (before.eventsMode == eventsMode && before.alertQuery == alertQuery && before.eventQuery == eventQuery) return
        generation++; selection++; pageJob?.cancel(); detailJob?.cancel()
        mutableState.update { it.copy(confirmation = null, eventsMode = eventsMode, summary = null, alertQuery = alertQuery, eventQuery = eventQuery,
            alerts = emptyList(), events = emptyList(), nextCursor = null, pagesLoaded = 0, checkedAtMillis = null,
            nextPageFailed = false, readResult = null, selectedId = null, detailLoading = false, detail = null, actionResult = null, unknown = false) }
        refresh()
    }
    fun refresh() = load(more = false)
    fun more() = load(more = true)
    private fun clearIfDenied(result: ApiResult<*>): Boolean {
        if (result !is ApiResult.Problem || result.status != 401 && result.status != 403) return false
        selection++
        detailJob?.cancel()
        mutableState.update { EventAlertBrowserState(owner = it.owner, active = it.active, eventsMode = it.eventsMode,
            alertQuery = it.alertQuery, eventQuery = it.eventQuery, readResult = result) }
        return true
    }
    private fun load(more: Boolean) {
        val before = mutableState.value; val owner = before.owner ?: return
        if (!current(owner) || before.actionBusy || more && (before.loading || before.nextCursor == null || before.atLimit)) return
        pageJob?.cancel()
        val revision = ++generation
        val cursor = if (more) before.nextCursor else null
        mutableState.update { it.copy(confirmation = null, loading = true, readResult = null, nextPageFailed = false) }
        pageJob = scope.launch {
            try {
                if (before.eventsMode) {
                    val result = repository.events(owner, cursor, before.eventQuery)
                    if (!current(owner) || generation != revision || clearIfDenied(result)) return@launch
                    mutableState.update { state -> if (result is ApiResult.Success) state.copy(summary = result.value.summary, events =
                        ((if (more) state.events else emptyList()) + result.value.items).associateBy { it.id }.values.take(500),
                        pagesLoaded = if (more) state.pagesLoaded + 1 else 1, nextCursor = result.value.nextCursor.takeUnless { it == cursor && cursor != null }, readResult = result, checkedAtMillis = System.currentTimeMillis())
                        else state.copy(readResult = result, nextPageFailed = more) }
                } else {
                    val result = repository.page(owner, cursor, before.alertQuery)
                    if (!current(owner) || generation != revision || clearIfDenied(result)) return@launch
                    mutableState.update { state -> if (result is ApiResult.Success) state.copy(summary = result.value.summary, alerts =
                        ((if (more) state.alerts else emptyList()) + result.value.items).associateBy { it.id }.values.take(500),
                        pagesLoaded = if (more) state.pagesLoaded + 1 else 1, nextCursor = result.value.nextCursor.takeUnless { it == cursor && cursor != null }, readResult = result, checkedAtMillis = System.currentTimeMillis())
                        else state.copy(readResult = result, nextPageFailed = more) }
                    val selected = mutableState.value.selectedId
                    if (selected != null && result is ApiResult.Success) {
                        if (result.value.items.any { it.id == selected && it.targetKind == "none" }) {
                            selection++
                            detailJob?.cancel()
                            mutableState.update { it.copy(selectedId = null, detail = null, detailLoading = false,
                                confirmation = null, actionResult = null, unknown = false) }
                        } else select(selected)
                    }
                }
            } finally { if (current(owner) && generation == revision) mutableState.update { it.copy(loading = false) } }
        }
    }
    fun select(id: String) {
        val owner = mutableState.value.owner ?: return
        if (!current(owner) || mutableState.value.actionBusy ||
            mutableState.value.alerts.any { it.id == id && it.targetKind == "none" }) return
        detailJob?.cancel(); val version = ++selection
        mutableState.update { it.copy(confirmation = null, selectedId = id, detailLoading = true, detail = null, actionResult = null, unknown = repository.hasUnknown(owner, id)) }
        detailJob = scope.launch {
            try {
                val result = repository.detail(owner, id)
                if (current(owner) && selection == version) mutableState.update { it.copy(detail = result, detailFeedbackVersion = ++detailFeedbackSequence) }
            } finally { if (current(owner) && selection == version) mutableState.update { it.copy(detailLoading = false) } }
        }
    }
    fun reconcile() {
        val owner = mutableState.value.owner ?: return; val id = mutableState.value.selectedId ?: return
        if (!current(owner) || mutableState.value.actionBusy) return
        detailJob?.cancel(); val version = ++selection
        mutableState.update { it.copy(confirmation = null, detailLoading = true) }
        detailJob = scope.launch {
            try {
                val result = repository.reconcile(owner, id)
                if (current(owner) && selection == version) {
                    val previouslyUnknown = mutableState.value.unknown
                    mutableState.update { it.copy(detail = result, detailFeedbackVersion = ++detailFeedbackSequence,
                        unknown = repository.hasUnknown(owner, id), actionResult = null) }
                    if (previouslyUnknown && !mutableState.value.unknown) refresh()
                }
            } finally { if (current(owner) && selection == version) mutableState.update { it.copy(detailLoading = false) } }
        }
    }
    fun requestMutation(baseline: OperationalAlert, action: AlertMutation) {
        val state = mutableState.value
        val owner = state.owner ?: return
        if (!current(owner) || state.loading || state.detailLoading || state.actionBusy || state.unknown ||
            state.selectedId != baseline.id || (state.detail as? ApiResult.Success)?.value?.alert != baseline ||
            !canMutateAlert(baseline, action)) return
        mutableState.update { it.copy(confirmation = AlertReview(baseline, action)) }
    }
    fun dismissMutation() { mutableState.update { it.copy(confirmation = null) } }
    fun mutate(review: AlertReview, reason: String?, expiry: Long?) {
        val state = mutableState.value
        val owner = state.owner ?: return
        val baseline = review.baseline; val action = review.action
        if (!current(owner) || state.confirmation !== review || state.selectedId != baseline.id || state.actionBusy ||
            state.loading || state.detailLoading || state.unknown ||
            (state.detail as? ApiResult.Success)?.value?.alert != baseline) return
        mutableState.update { it.copy(confirmation = null) }
        detailJob?.cancel(); pageJob?.cancel(); generation++; selection++
        val actionRevision = ++actionVersion
        mutableState.update { it.copy(actionBusy = true, actionResult = null, loading = false, detailLoading = false) }
        actionJob = scope.launch {
            try {
                val result = repository.mutate(owner, baseline, action, reason, expiry)
                if (!current(owner) || actionVersion != actionRevision || mutableState.value.selectedId != baseline.id) return@launch
                // An acknowledged row may disappear from the active filter. Never splice
                // a receipt into a page whose counts still describe the previous version.
                mutableState.update { state -> state.copy(actionResult = result.result, unknown = result.mayHaveApplied,
                    actionBusy = false, detail = if (result.result is ApiResult.Success) result.result else state.detail) }
                if (result.result is ApiResult.Success || result.result is ApiResult.Problem &&
                    result.result.code == "event-alerts.version_conflict") refresh()
            } finally { if (current(owner) && actionVersion == actionRevision) mutableState.update { it.copy(actionBusy = false) } }
        }
    }
    private fun current(owner: SessionState.Active): Boolean = mutableState.value.owner === owner && mutableState.value.active
}
