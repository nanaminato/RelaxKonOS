package app.relaxkonos.mobile.data

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.StateFlow

/**
 * Short, in-memory activity journal for the home screen.
 *
 * It intentionally holds only successful user-initiated actions and their visible targets. Passwords,
 * tokens, request bodies and server diagnostic text never enter this object. The journal resets with
 * each login: it is a quick handoff between destinations, not an audit-log substitute.
 */
class RecentOperationJournal(private val capacity: Int = DEFAULT_CAPACITY, private val currentLogin: () -> String?) {
    private var owner: String? = null
    private var nextId = 1L
    private var records = MutableStateFlow<List<RecentOperation>>(emptyList())
    private var published = records.asStateFlow()
    private val empty = MutableStateFlow<List<RecentOperation>>(emptyList()).asStateFlow()

    // Clear existing subscribers as well as replacing the stream. A screen that is
    // still leaving the composition must never receive the next account's records.
    @Synchronized
    fun sessionChanged() {
        val active = currentLogin()
        if (active == owner) return
        records.value = emptyList()
        records = MutableStateFlow(emptyList())
        published = records.asStateFlow()
        owner = active
    }

    @Synchronized
    fun entriesFor(loginId: String): StateFlow<List<RecentOperation>> {
        sessionChanged()
        return if (loginId == owner) published else empty
    }

    @Synchronized
    fun record(loginId: String, kind: RecentOperationKind, target: String, atEpochMillis: Long = System.currentTimeMillis()) {
        sessionChanged()
        if (loginId != owner) return
        val entry = RecentOperation(kind, target, atEpochMillis, nextId++)
        records.value = (listOf(entry) + records.value).take(capacity)
    }

    private companion object {
        const val DEFAULT_CAPACITY = 20
    }
}

data class RecentOperation(val kind: RecentOperationKind, val target: String, val atEpochMillis: Long, val id: Long)

enum class RecentOperationKind {
    CreateDirectory,
    Rename,
    Delete,
    Copy,
    Move,
    Upload,
    Download,
    EndProcess,
}
