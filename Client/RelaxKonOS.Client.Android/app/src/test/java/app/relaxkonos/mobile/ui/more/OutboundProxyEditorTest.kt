package app.relaxkonos.mobile.ui.more

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.DockerRepository
import app.relaxkonos.mobile.data.OperationIndex
import app.relaxkonos.mobile.data.OperationIndexStorage
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class OutboundProxyEditorTest {
    @Test fun `identical immediate failures have distinct feedback events`() = runTest {
        val editor = editor()
        gateway.onOutboundProxyStatus = { ApiResult.Transport(null) }
        editor.load(); runCurrent()
        val firstVersion = editor.feedbackVersion
        val firstMessage = editor.message
        editor.dismissMessage()
        editor.load(); runCurrent()
        assertEquals(firstMessage, editor.message)
        assertTrue(editor.feedbackVersion > firstVersion)
        assertFalse(editor.canSubmit)
    }
    @Test fun `cancelled refresh invalidates old host facts until explicit reload`() = runTest {
        val editor = editor()
        gateway.onOutboundProxyStatus = { throw kotlinx.coroutines.CancellationException("cancelled read") }
        editor.load(); runCurrent()
        assertFalse(editor.busy); assertNull(editor.status); assertFalse(editor.canSubmit)
        gateway.onOutboundProxyStatus = { ApiResult.Success(status) }
        editor.refresh(); editor.confirm(null); runCurrent()
        assertTrue(editor.canSubmit)
    }
    @Test fun `cancelled write requires verification and cannot be replayed directly`() = runTest {
        val editor = editor(); var writes = 0
        gateway.onApplyOutboundProxy = { writes++; throw kotlinx.coroutines.CancellationException("cancelled write") }
        editor.clear(); runCurrent(); editor.confirm(null); runCurrent()
        assertEquals(1, writes); assertFalse(editor.busy); assertNull(editor.status)
        assertFalse(editor.canSubmit)
        assertEquals(app.relaxkonos.mobile.R.string.proxy_result_unknown, editor.message?.resId)
        editor.clear(); runCurrent(); editor.confirm(null); runCurrent(); assertEquals(1, writes)
    }
    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)
    private val repository = DockerRepository(gateway, session, OperationIndex(object : OperationIndexStorage {
        override fun read(): ByteArray? = null
        override fun write(bytes: ByteArray) = Unit
    }), app.relaxkonos.mobile.data.testDockerGate())
    private val status get() = OutboundProxyWire.status(PROXY_STATUS)
    private suspend fun TestScope.editor(manage: Boolean = true): OutboundProxyEditor {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let { it.copy(server = it.server.copy(privilegedOperations = manage, capabilities = setOf(ServerCapabilities.DOCKER, ServerCapabilities.PROXY))) }) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), "alice", "pw".toCharArray()) {}
        val owner = session.state.value as SessionState.Active
        gateway.onOutboundProxyStatus = { ApiResult.Success(status) }
        return OutboundProxyEditor(repository, owner, { session.state.value === owner }, this).also { it.load(); runCurrent() }
    }
    @Test fun `cancelled save or clear never submits while approved save uses captured unmasked draft`() = runTest {
        val editor = editor()
        var saves = 0
        var clears = 0
        gateway.onApplyOutboundProxy = { proof ->
            val settings = proof.change.settings
            if (settings == null) clears++ else saves++
            assertEquals("http://secret:pw@host:8080", settings?.httpProxy)
            gateway.onOutboundProxyStatus = { ApiResult.Success(status.copy(settings = requireNotNull(settings))) }
            verified(proof.operationId)
        }
        editor.change { it.copy(httpProxy = "http://secret:pw@host:8080") }
        editor.save(); runCurrent()
        assertEquals(0, saves)
        editor.dismiss()
        editor.clear(); runCurrent()
        editor.dismiss()
        assertEquals(0, clears)
        editor.save(); runCurrent()
        editor.change { it.copy(httpProxy = "unexpected") }
        editor.confirm(null)
        runCurrent()
        assertEquals(1, saves)
        assertFalse(editor.dirty)
    }
    @Test fun `ambiguous write locks mutations until explicit authoritative refresh`() = runTest {
        val editor = editor()
        var submitted: String? = null
        var reads = 0
        gateway.onApplyOutboundProxy = { submitted = it.operationId; ApiResult.Transport("lost response") }
        gateway.onProxyReceipt = { id -> reads++; assertEquals(submitted, id); verified(id) }
        editor.clear(); runCurrent()
        editor.confirm(null)
        runCurrent()
        assertNull(editor.status)
        assertFalse(editor.canSubmit)
        editor.refresh()
        assertEquals(ProxyReview.Refresh, editor.review)
        editor.confirm(null)
        runCurrent()
        assertTrue(editor.canSubmit)
        assertEquals(1, reads)
    }

    private fun verified(id: String) =
        ApiResult.Success(DockerChangeReceipt(id, "verified", DockerOperation(true, "", emptyList(), false)))

    @Test fun withdrawnReviewCannotReopenDialog() = runTest {
        val editor = editor()
        val gate = CompletableDeferred<Unit>()
        gateway.onReviewOutboundProxy = {
            gate.await()
            ApiResult.Success(OutboundProxyReview(java.util.UUID.randomUUID().toString(), "A".repeat(64),
                Long.MAX_VALUE, "B".repeat(64), it))
        }
        editor.save()
        runCurrent()
        assertTrue(editor.busy)
        assertNull(editor.review)
        editor.dismiss()
        gate.complete(Unit)
        runCurrent()
        assertFalse(editor.busy)
        assertNull(editor.review)
    }

    @Test fun `dirty refresh and back preserve draft until discard is accepted`() = runTest {
        val editor = editor()
        editor.change { it.copy(noProxy = "changed") }
        editor.refresh()
        editor.dismiss()
        assertEquals("changed", editor.draft!!.noProxy)
        var left = false
        editor.leave { left = true }
        assertFalse(left)
        editor.dismiss()
        editor.leave { left = true }
        editor.confirm { left = true }
        assertTrue(left)
    }
    @Test fun `owner invalidation prevents writes and old pending results from replacing the page`() = runTest {
        val editor = editor()
        val gate = CompletableDeferred<ApiResult<OutboundProxyStatus>>()
        gateway.onOutboundProxyStatus = { gate.await() }
        editor.load()
        runCurrent()
        session.clearSession()
        gate.complete(ApiResult.Success(status.copy(platform = "old result")))
        runCurrent()
        assertEquals("windows", editor.status!!.platform)
    }
    @Test fun `session switch during confirmation cannot save to either host`() = runTest {
        val editor = editor()
        var submissions = 0
        gateway.onApplyOutboundProxy = { submissions++; verified(it.operationId) }
        editor.save(); runCurrent()
        session.clearSession()
        editor.confirm(null)
        runCurrent()
        assertEquals(0, submissions)
    }

    @Test fun `closing the page drops credential-bearing state and cannot reload`() = runTest {
        val editor = editor()
        editor.save(); runCurrent()
        editor.close()
        assertNull(editor.status)
        assertNull(editor.draft)
        assertNull(editor.review)
        gateway.onOutboundProxyStatus = { error("closed editor must not load") }
        editor.load()
        runCurrent()
        assertNull(editor.draft)
    }
    @Test fun `managed selection discards custom credentials but retains shared consumer scopes`() = runTest {
        val editor = editor(); val before = editor.draft!!
        editor.selectManaged()
        assertEquals(OutboundProxySource.ManagedProxy, editor.draft!!.source)
        assertEquals("", editor.draft!!.httpProxy); assertEquals("", editor.draft!!.httpsProxy)
        assertEquals(before.noProxy, editor.draft!!.noProxy); assertEquals(before.applyToEngine, editor.draft!!.applyToEngine)
        assertEquals(before.applyToRuntimeDownloads, editor.draft!!.applyToRuntimeDownloads)
        var submitted = 0
        gateway.onApplyOutboundProxy = { proof ->
            submitted++
            assertEquals(OutboundProxySource.ManagedProxy, proof.change.settings?.source)
            verified(proof.operationId)
        }
        editor.save(); runCurrent(); assertEquals(0, submitted); editor.confirm(null); runCurrent(); assertEquals(1, submitted)
    }
    @Test fun `opening managed runtime from dirty outbound form requires discarding and opens requested target`() = runTest {
        val editor = editor(); var managerOpened = false; var backOpened = false
        editor.change { it.copy(noProxy = "changed") }; editor.leave { managerOpened = true }
        assertFalse(managerOpened); editor.dismiss(); assertEquals("changed", editor.draft!!.noProxy)
        editor.leave { managerOpened = true }; editor.confirm { backOpened = true }
        assertTrue(managerOpened); assertFalse(backOpened)
    }
    @Test fun `observer can read but cannot change shared outbound settings`() = runTest {
        val editor = editor(manage = false); val before = editor.draft
        editor.selectManaged(); editor.change { it.copy(noProxy = "new") }; editor.save(); runCurrent(); editor.clear(); runCurrent()
        assertEquals(before, editor.draft); assertFalse(editor.canSubmit); assertNull(editor.review)
    }

}
