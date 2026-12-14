package app.relaxkonos.mobile.data

import org.junit.Assert.assertEquals
import org.junit.Test

class RecentOperationJournalTest {
    @Test
    fun `new records are first and journal retains only its capacity`() {
        val journal = RecentOperationJournal(capacity = 2) { "active" }

        journal.record("active", RecentOperationKind.Upload, "first", 1)
        journal.record("active", RecentOperationKind.Copy, "second", 2)
        journal.record("active", RecentOperationKind.Delete, "third", 3)

        assertEquals(
            listOf(
                RecentOperation(RecentOperationKind.Delete, "third", 3, 3),
                RecentOperation(RecentOperationKind.Copy, "second", 2, 2),
            ),
            journal.entriesFor("active").value,
        )
    }

    @Test fun oldObserversAndLateWritesCannotCrossLogins() {
        var login: String? = "first"
        val journal = RecentOperationJournal { login }
        val previous = journal.entriesFor("first")
        journal.record("first", RecentOperationKind.Upload, "private", 1)
        assertEquals(1, previous.value.size)
        login = "second"
        val current = journal.entriesFor("second")
        journal.record("second", RecentOperationKind.Rename, "new", 2)
        journal.record("first", RecentOperationKind.Download, "late", 3)
        assertEquals(emptyList<RecentOperation>(), previous.value)
        assertEquals(listOf("new"), current.value.map { it.target })
        login = null
        journal.sessionChanged()
        assertEquals(emptyList<RecentOperation>(), current.value)
    }
}
