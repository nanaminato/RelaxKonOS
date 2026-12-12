package app.relaxkonos.mobile.ui.manage.monitor

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.SystemRepository
import kotlinx.coroutines.*
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.selects.onTimeout
import kotlinx.coroutines.selects.select

internal enum class PerformancePhase { Idle, Connecting, Live, Snapshot, Failed }
internal data class PerformanceState(
    val phase: PerformancePhase = PerformancePhase.Idle,
    val info: PerformanceInfo? = null,
    val snapshot: PerformanceSnapshot? = null,
    val history: List<PerformanceSnapshot> = emptyList(),
    val addresses: List<NetworkAddress> = emptyList(),
    val problem: ApiResult<Nothing>? = null,
    val accessDenied: Boolean = false,
)
internal fun interface PerformanceConnectionFactory {
    fun create(url: String, token: String, snapshot: (PerformanceSnapshot) -> Unit, closed: () -> Unit): PerformanceConnection
}

/** A foreground-only read observer. Each transport gets a fresh sequence baseline, including a server restart. */
@OptIn(ExperimentalCoroutinesApi::class)
internal class PerformanceObserver(private val auth: AuthSession, private val repository: SystemRepository,
    private val scope: CoroutineScope,
    private val factory: PerformanceConnectionFactory = PerformanceConnectionFactory { url, token, snapshot, closed ->
        ServerPerformanceConnection(url, token, snapshot, closed)
    }) {
    private val mutable = MutableStateFlow(PerformanceState())
    val state = mutable.asStateFlow()
    @Volatile private var generation = 0
    @Volatile private var transport: PerformanceConnection? = null
    private var job: Job? = null
    private var owner: SessionState.Active? = null

    fun observe(active: SessionState.Active) {
        if (owner === active && job?.isActive == true) return
        stop(); owner = active
        if (auth.state.value !== active) return
        val version = generation
        fun current() = version == generation && auth.state.value === active
        fun guard() { if (!current()) throw CancellationException("Performance owner changed") }
        mutable.value = PerformanceState(PerformancePhase.Connecting)
        job = scope.launch {
            for (wait in listOf(0L, 1_000L, 2_000L, 5_000L)) {
                delay(wait); guard()
                mutable.update { it.copy(phase = PerformancePhase.Connecting) }
                var connection: PerformanceConnection? = null
                var closed = CompletableDeferred<Unit>()
                var events = Channel<PerformanceSnapshot>(Channel.CONFLATED)
                try {
                    val token = auth.connectionToken(); guard()
                    if (token !is ApiResult.Success) {
                        if (token is ApiResult.Problem) { stopWithProblem(token); return@launch }
                        error("Performance authentication unavailable")
                    }
                    val subscribed = auth.authenticated { url, accessToken ->
                        guard(); require(url == active.effectiveBaseUrl)
                        val attemptEvents = Channel<PerformanceSnapshot>(Channel.CONFLATED)
                        val attemptClosed = CompletableDeferred<Unit>()
                        events.close(); events = attemptEvents; closed = attemptClosed
                        var callback: PerformanceConnection? = null
                        val candidate = factory.create(url, accessToken,
                            { value -> if (callback != null && current() && transport === callback) attemptEvents.trySend(value) },
                            { if (callback != null && current() && transport === callback) attemptClosed.complete(Unit) })
                        callback = candidate; connection = candidate; transport = candidate
                        try {
                            candidate.connect(); guard(); candidate.subscribe(); guard()
                            ApiResult.Success(Unit)
                        } catch (cancelled: CancellationException) { throw cancelled }
                        catch (error: Exception) {
                            if (transport === candidate) transport = null
                            connection = null; dispose(candidate); terminalConnectionFailure(error)
                        }
                    }
                    guard()
                    if (subscribed is ApiResult.Problem && subscribed.status < 500) {
                        stopWithProblem(subscribed); return@launch
                    }
                    if (subscribed !is ApiResult.Success) error("Performance stream unavailable")
                    // The new subscription may be a new Server process. Never compare its sequence to the old connection.
                    mutable.value = PerformanceState(PerformancePhase.Connecting)
                    if (!readFacts(active, ::guard, reset = true)) return@launch
                    var receivedSinceCheck = false
                    while (current()) {
                        val event = select<StreamEvent> {
                            events.onReceiveCatching { result -> result.getOrNull()?.let { StreamEvent.Sample(it) } ?: StreamEvent.Closed }
                            closed.onAwait { StreamEvent.Closed }
                            onTimeout(5_000) {
                                if (!receivedSinceCheck) StreamEvent.Closed else { receivedSinceCheck = false; StreamEvent.Check }
                            }
                        }
                        if (event === StreamEvent.Closed) break
                        if (event === StreamEvent.Check) continue
                        val value = (event as StreamEvent.Sample).value
                        guard()
                        val last = mutable.value.snapshot
                        if (last == null || (value.sequence > last.sequence && value.sampleTime >= last.sampleTime)) {
                            receivedSinceCheck = true
                            mutable.update { it.copy(phase = PerformancePhase.Live, snapshot = value,
                                history = mergePerformanceHistory(it.history, listOf(value))) }
                        }
                    }
                } catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { /* Bounded retries only reopen the read subscription. */ }
                finally {
                    events.close(); val old = connection; if (transport === old) transport = null; dispose(old)
                }
                guard()
                mutable.update { it.copy(phase = PerformancePhase.Connecting) }
                if (!readFacts(active, ::guard, reset = false, fallback = true)) return@launch
            }
            // A failed stream remains useful as explicitly labelled, foreground-only REST snapshots.
            while (current()) {
                delay(5_000); guard()
                if (!readFacts(active, ::guard, reset = false, fallback = true, full = mutable.value.info == null)) return@launch
            }
        }
    }

    fun retry(active: SessionState.Active) { stop(); observe(active) }
    fun dismissProblem() { mutable.update { it.copy(problem = null) } }
    fun stop() {
        generation++; job?.cancel(); job = null; owner = null; transport = null
        mutable.value = PerformanceState()
    }
    private fun stopWithProblem(problem: ApiResult.Problem) {
        mutable.value = if (problem.status == 401 || problem.status == 403)
            PerformanceState(PerformancePhase.Failed, problem = problem, accessDenied = true)
        else mutable.value.copy(phase = PerformancePhase.Failed, problem = problem)
    }

    private fun denied(result: ApiResult<*>): Boolean {
        if (result !is ApiResult.Problem || (result.status != 401 && result.status != 403)) return false
        stopWithProblem(result)
        return true
    }

    private suspend fun readFacts(active: SessionState.Active, guard: () -> Unit, reset: Boolean,
        fallback: Boolean = false, full: Boolean = true): Boolean {
        var problem: ApiResult<Nothing>? = null
        if (full) {
            val info = repository.performanceInfo(active); guard()
            if (denied(info)) return false
            if (info is ApiResult.Success) mutable.update { it.copy(info = info.value) } else problem = failure(info)
            val addresses = repository.networkAddresses(active); guard()
            if (addresses is ApiResult.Success) mutable.update { it.copy(addresses = addresses.value) }
            else {
                if (addresses is ApiResult.Problem && addresses.status == 401) {
                    stopWithProblem(addresses)
                    return false
                }
                if (addresses is ApiResult.Problem && addresses.status == 403) mutable.update { it.copy(addresses = emptyList()) }
                if (problem == null) problem = failure(addresses)
            }
        }
        val snapshot = repository.performance(active); guard()
        if (denied(snapshot)) return false
        val history = repository.performanceHistory(active); guard()
        if (denied(history)) return false
        if (snapshot !is ApiResult.Success) problem = failure(snapshot)
        else if (history !is ApiResult.Success && problem == null) problem = failure(history)
        val previous = mutable.value.snapshot
        val restarted = snapshot is ApiResult.Success && previous != null && (snapshot.value.sequence < previous.sequence ||
            snapshot.value.sequence == previous.sequence && snapshot.value.sampleTime != previous.sampleTime)
        val samples = mergePerformanceHistory(if (reset || restarted) emptyList() else mutable.value.history,
            (if (history is ApiResult.Success) history.value else emptyList()) + (if (snapshot is ApiResult.Success) listOf(snapshot.value) else emptyList()))
        mutable.update { it.copy(
            info = if (restarted && !full) null else it.info,
            addresses = if (restarted && !full) emptyList() else it.addresses,
            phase = if (fallback) { if (snapshot is ApiResult.Success) PerformancePhase.Snapshot else PerformancePhase.Failed } else PerformancePhase.Connecting,
            snapshot = samples.lastOrNull() ?: it.snapshot,
            history = samples,
            problem = problem,
        ) }
        return true
    }
    private suspend fun dispose(connection: PerformanceConnection?) {
        withContext(NonCancellable) { try { connection?.disconnect() } catch (_: Exception) { } }
    }
    private fun failure(value: ApiResult<*>): ApiResult<Nothing>? = when (value) {
        is ApiResult.Problem -> value
        is ApiResult.Transport -> value
        is ApiResult.Success -> null
    }
    private sealed interface StreamEvent {
        data class Sample(val value: PerformanceSnapshot) : StreamEvent
        data object Check : StreamEvent
        data object Closed : StreamEvent
    }
}

private val PerformanceSnapshot.sampleTime: Long get() = IsoInstant.requireEpochMillis(timestamp)

/** Server timestamps define a real 60-second window. Missing seconds remain gaps, never invented points. */
internal fun mergePerformanceHistory(existing: List<PerformanceSnapshot>, incoming: List<PerformanceSnapshot>): List<PerformanceSnapshot> {
    val samples = mutableListOf<PerformanceSnapshot>()
    var latest = Long.MIN_VALUE
    // Backfill may fill gaps, but cannot move a previously accepted point or displace its successor.
    val backfill = incoming.filter { sample ->
        if (existing.isEmpty() || sample.sequence > existing.last().sequence) return@filter true
        val index = existing.binarySearchBy(sample.sequence) { it.sequence }
        if (index >= 0) sample.sampleTime == existing[index].sampleTime
        else sample.sampleTime <= existing[-index - 1].sampleTime
    }
    for (sample in (existing + backfill).sortedBy { it.sequence }) {
        val time = sample.sampleTime
        if (time < latest) continue
        if (samples.lastOrNull()?.sequence == sample.sequence) samples.removeAt(samples.lastIndex)
        samples.add(sample)
        latest = time
    }
    if (samples.isEmpty()) return emptyList()
    return samples.takeLast(60).dropWhile { it.sampleTime < latest - 60_000 }
}
