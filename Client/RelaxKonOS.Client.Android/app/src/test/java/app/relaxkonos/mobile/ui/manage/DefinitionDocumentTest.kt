package app.relaxkonos.mobile.ui.manage

import java.io.ByteArrayOutputStream
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DefinitionDocumentTest {
    private class Output : ByteArrayOutputStream() {
        var closed = false
        override fun close() { closed = true; super.close() }
    }

    @Test fun staleLoginDoesNotOpenOrTruncateDocument() = runTest {
        val output = Output()
        try {
            useDefinitionDocument({ false }, { output }) { it.write(1) }
            fail("Stale login wrote a definition")
        } catch (_: CancellationException) { }
        assertFalse(output.closed)
        assertEquals(0, output.size())
    }

    @Test fun loginChangeWhileOpeningClosesStreamWithoutWriting() = runTest {
        val output = Output()
        var active = true
        try {
            useDefinitionDocument({ active }, { active = false; output }) { it.write(1) }
            fail("Late stream accepted")
        } catch (_: CancellationException) { }
        assertTrue(output.closed)
        assertEquals(0, output.size())
    }

    @Test fun leavingDuringProviderOpenDoesNotStartTransfer() = runTest {
        val output = Output()
        val result = async {
            val task = currentCoroutineContext()[Job]!!
            useDefinitionDocument({ true }, { task.cancel(); output }) { it.write(1) }
        }
        result.join()
        assertTrue(result.isCancelled)
        assertTrue(output.closed)
        assertEquals(0, output.size())
    }

    @Test fun lateReadDoesNotReachConfirmation() = runTest {
        var active = true
        try {
            useDefinitionDocument({ active }, { byteArrayOf(42).inputStream() }) {
                it.readBytes().also { active = false }
            }
            fail("Subscription or deployment bytes escaped the old login")
        } catch (_: CancellationException) { }
    }

    @Test fun liveLoginTransfersExactBytesAndClosesStream() = runTest {
        val output = Output()
        val data = byteArrayOf(0, -1, 7)
        useDefinitionDocument({ true }, { output }) { it.write(data) }
        assertTrue(output.closed)
        assertArrayEquals(data, useDefinitionDocument({ true }, { output.toByteArray().inputStream() }) { it.readBytes() })
    }
}
