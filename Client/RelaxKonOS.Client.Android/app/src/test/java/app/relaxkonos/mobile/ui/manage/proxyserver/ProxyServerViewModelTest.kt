package app.relaxkonos.mobile.ui.manage.proxyserver

import androidx.lifecycle.ViewModelStore
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.*
import org.junit.*
import org.junit.Assert.*
import kotlin.coroutines.Continuation
import kotlin.coroutines.resume
import kotlin.coroutines.suspendCoroutine

@OptIn(ExperimentalCoroutinesApi::class)
class ProxyServerViewModelTest {
    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)
    private val index = OperationIndex(object : OperationIndexStorage {
        var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    })
    private val repository = ProxyServerRepository(gateway, session, index)
    private val store = ViewModelStore()
    private lateinit var model: ProxyServerViewModel
    private val a = "11111111-1111-1111-1111-111111111111"
    private val b = "22222222-2222-2222-2222-222222222222"
    private val uri = listOf(ProxyServerExportOption("uri", true, null))
    private val json = listOf(ProxyServerExportOption("sing-box", true, null))
    private val principal = ProxyServerPrincipal(a, "Team", null, 0, "A".repeat(64))
    private val snapshot = ProxyServerSnapshot(ProxyServerConfiguration(1, emptyList(), null), listOf(principal),
        listOf(a, b).map { ProxyServerCredential(it, "principal", it, emptyList(), true, null, true, "A".repeat(64), 0) }, emptyList(),
        ProxyServerStatus(true, true, true, false, "1", null, true, "", false, null),
        ProxyServerCapabilities(true, "linux", "amd64", "1", emptyList(), false, false, true, true, true, true), 1, null)
    @Before fun setup() {
        Dispatchers.setMain(StandardTestDispatcher())
        model = ProxyServerViewModel(session, repository, index); store.put("proxy-server", model)
        gateway.onProxyServerSnapshot = { ApiResult.Success(snapshot) }
        gateway.onProxyServerExportFormats = { ApiResult.Success(uri) }
    }
    @After fun cleanup() { store.clear(); Dispatchers.resetMain() }
    private suspend fun TestScope.start() {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let {
            it.copy(server = it.server.copy(capabilities = setOf(ServerCapabilities.PROXY_SERVER), privilegedOperations = true))
        }) }
        session.login(ServerConnectionIdentityRules.direct("https://proxy-server-review.invalid"), "review", "synthetic".toCharArray()) {}
        runCurrent(); model.refresh(); advanceUntilIdle()
    }
    @Test fun revokedSubscriptionRemovalNeedsTheCurrentSessionAndRevision() = runTest {
        val row = ProxyServerSubscription(b, a, listOf("uri"), 1, null, true, "A".repeat(64))
        gateway.onProxyServerSnapshot = { ApiResult.Success(snapshot.copy(subscriptions = listOf(row))) }
        start()
        val owner = session.state.value as SessionState.Active
        var calls = 0
        gateway.onProxyServerDeleteSubscription = { id, request, _ ->
            assertEquals(row.id, id)
            assertEquals(row.removalRevision, request.expectedRevision)
            calls++
            ApiResult.Problem(409, "proxy_server.subscription_changed", "trace")
        }
        model.manageSubscription(owner.copy(), row)
        model.manageSubscription(owner, row.copy(removalRevision = "B".repeat(64)))
        model.manageSubscription(owner, row.copy(revoked = false))
        advanceUntilIdle()
        assertEquals(0, calls)
        assertEquals("proxy_server.subscription_changed", model.state.problemCode)
        model.manageSubscription(owner, row)
        advanceUntilIdle()
        assertEquals(1, calls)
    }
    @Test fun stalePrincipalConfirmationCannotDelete() = runTest {
        start()
        val owner = session.state.value as SessionState.Active
        val principal = snapshot.principals.single()
        var calls = 0
        gateway.onProxyServerDeletePrincipal = { _, _, _ ->
            calls++
            ApiResult.Problem(409, "proxy_server.principal_changed", "trace")
        }
        model.deletePrincipal(owner, principal.copy(removalRevision = "B".repeat(64)))
        advanceUntilIdle()
        assertEquals(0, calls)
        assertEquals("proxy_server.principal_changed", model.state.problemCode)
        model.deletePrincipal(owner, principal)
        advanceUntilIdle()
        assertEquals(1, calls)
    }
    @Test fun staleCredentialConfirmationCannotDelete() = runTest {
        start()
        val owner = session.state.value as SessionState.Active
        val credential = snapshot.credentials.first()
        var calls = 0
        gateway.onProxyServerDeleteCredential = { _, _, _ ->
            calls++
            ApiResult.Problem(409, "proxy_server.credential_changed", "trace")
        }
        model.deleteCredential(owner, credential.copy(removalRevision = "B".repeat(64)))
        advanceUntilIdle()
        assertEquals(0, calls)
        assertEquals("proxy_server.credential_changed", model.state.problemCode)
        model.deleteCredential(owner, credential)
        advanceUntilIdle()
        assertEquals(1, calls)
    }

    @Test fun emptyRetirementDismissalAndLostResponseNeverResubmit() = runTest {
        var empty = snapshot.copy(principals = emptyList(), credentials = emptyList(), publishedRevision = null)
        gateway.onProxyServerSnapshot = { ApiResult.Success(empty) }
        start()
        val owner = session.state.value as SessionState.Active
        val review = InboundRetirementReview("uplan-" + "a".repeat(32), 1, 2, java.time.Instant.now().plusSeconds(90), "{}")
        var submissions = 0
        var reads = 0
        gateway.onReviewRetirement = { assertEquals(1L, it); ApiResult.Success(review) }
        gateway.onConfirmRetirement = {
            assertSame(review, it)
            submissions++
            empty = empty.copy(configuration = empty.configuration.copy(revision = 2))
            ApiResult.Transport(null)
        }
        gateway.onRetirementReceipt = { assertSame(review, it); reads++; ApiResult.Success(Unit) }
        model.reviewRetirement(owner); runCurrent()
        assertSame(review, model.retirementReview)
        model.clearSensitiveOutputs(); runCurrent()
        model.confirmRetirement(review); runCurrent()
        assertEquals(0, submissions)
        assertNull(model.retirementReview)
        model.reviewRetirement(owner); runCurrent()
        model.confirmRetirement(review); runCurrent()
        assertEquals(1, submissions)
        assertEquals(1, reads)
        assertEquals(2L, model.state.facts?.configuration?.revision)
        assertFalse(model.showRetirement)
        assertNull(model.retirementReview)
    }

    @Test fun ledgerUninstallRejectsRevisionDriftAndRevokesOnDismissal() = runTest {
        gateway.onProxyServerSnapshot = { ApiResult.Success(snapshot.copy(
            principals = emptyList(), credentials = emptyList(), publishedRevision = null)) }
        start()
        val owner = session.state.value as SessionState.Active
        val target = InboundLedgerTarget(1)
        val expiry = java.time.Instant.now().plusSeconds(90)
        val review = InboundUninstallReview(target, "uplan-" + "a".repeat(32), expiry, "{}", retainedReceipts = 2)
        val issued = InboundUninstallGrant(review, "inr-synthetic", expiry)
        var revoked = 0
        gateway.onReviewInbound = { assertSame(target, it); ApiResult.Success(review) }
        gateway.onAuthorizeInbound = { assertSame(review, it); ApiResult.Success(issued) }
        gateway.onRevokeInbound = { assertSame(issued, it); revoked++; ApiResult.Success(Unit) }
        model.reviewUninstall(owner, InboundLedgerTarget(2)); runCurrent()
        assertNull(model.uninstallReview)
        model.reviewUninstall(owner, target); runCurrent()
        assertSame(review, model.uninstallReview)
        model.confirmUninstall(review); runCurrent()
        assertSame(issued, model.uninstallGrant)
        model.clearSensitiveOutputs(); runCurrent()
        assertNull(model.uninstallGrant)
        assertEquals(1, revoked)
    }

    @Test fun draftConsentRemainsBoundToSelectionAndDismissalRevokes() = runTest {
        val inbound = ProxyServerInbound(b, "Draft", ProxyServerProtocol.Trojan, "127.0.0.1", 24443, "example.com",
            443, "example.com", a, "", 443, "/proxy", false)
        val target = InboundDraftTarget(inbound, 2)
        gateway.onProxyServerSnapshot = { ApiResult.Success(snapshot.copy(configuration = ProxyServerConfiguration(2, listOf(inbound), null))) }
        start()
        val owner = session.state.value as SessionState.Active
        val expiry = java.time.Instant.now().plusSeconds(90)
        val review = InboundUninstallReview(target, "uplan-" + "a".repeat(32), expiry, "{}")
        val issued = InboundUninstallGrant(review, "ind-synthetic", expiry)
        var revoked = 0
        gateway.onReviewInbound = { assertSame(target, it); ApiResult.Success(review) }
        gateway.onAuthorizeInbound = { assertSame(review, it); ApiResult.Success(issued) }
        gateway.onRevokeInbound = { assertSame(issued, it); revoked++; ApiResult.Success(Unit) }
        model.reviewUninstall(owner, target.copy(revision = 1)); runCurrent()
        assertNull(model.uninstallReview)
        model.reviewUninstall(owner, target); runCurrent()
        assertSame(review, model.uninstallReview)
        model.confirmUninstall(review); runCurrent()
        assertSame(issued, model.uninstallGrant)
        model.clearSensitiveOutputs(); runCurrent()
        assertNull(model.uninstallGrant)
        assertEquals(1, revoked)
    }

    @Test fun subscriptionConsentRemainsBoundToSelectionAndDismissalRevokes() = runTest {
        val subscription = ProxyServerSubscription(b, a, listOf("uri"), 1, null, true, "A".repeat(64))
        gateway.onProxyServerSnapshot = { ApiResult.Success(snapshot.copy(subscriptions = listOf(subscription))) }
        start()
        val owner = session.state.value as SessionState.Active
        val expiry = java.time.Instant.now().plusSeconds(90)
        val review = InboundUninstallReview(subscription, "uplan-" + "a".repeat(32), expiry, "{}")
        val issued = InboundUninstallGrant(review, "ins-synthetic", expiry)
        var revoked = 0
        gateway.onReviewInbound = { assertSame(subscription, it); ApiResult.Success(review) }
        gateway.onAuthorizeInbound = { assertSame(review, it); ApiResult.Success(issued) }
        gateway.onRevokeInbound = { assertSame(issued, it); revoked++; ApiResult.Success(Unit) }
        model.reviewUninstall(owner, subscription.copy(credentialId = b)); runCurrent()
        assertNull(model.uninstallReview)
        model.reviewUninstall(owner, subscription); runCurrent()
        assertSame(review, model.uninstallReview)
        model.confirmUninstall(review); runCurrent()
        assertSame(issued, model.uninstallGrant)
        model.clearSensitiveOutputs(); runCurrent()
        assertNull(model.uninstallGrant)
        assertEquals(1, revoked)
    }

    @Test fun principalConsentRemainsBoundToSelectionAndDismissalRevokes() = runTest {
        start()
        val owner = session.state.value as SessionState.Active
        val expiry = java.time.Instant.now().plusSeconds(90)
        val review = InboundUninstallReview(principal, "uplan-" + "a".repeat(32), expiry, "{}")
        val issued = InboundUninstallGrant(review, "inp-synthetic", expiry)
        var revoked = 0
        gateway.onReviewInbound = { assertSame(principal, it); ApiResult.Success(review) }
        gateway.onAuthorizeInbound = { assertSame(review, it); ApiResult.Success(issued) }
        gateway.onRevokeInbound = { assertSame(issued, it); revoked++; ApiResult.Success(Unit) }
        model.reviewUninstall(owner, principal.copy(userId = "other")); runCurrent()
        assertNull(model.uninstallReview)
        model.reviewUninstall(owner, principal); runCurrent()
        assertSame(review, model.uninstallReview)
        model.confirmUninstall(review); runCurrent()
        assertSame(issued, model.uninstallGrant)
        model.clearSensitiveOutputs(); runCurrent()
        assertNull(model.uninstallGrant)
        assertEquals(1, revoked)
    }

    @Test fun lateGrantAfterPauseIsRevokedWithoutDisclosure() = runTest {
        val item = snapshot.credentials.first().copy(enabled = false, applied = false)
        gateway.onProxyServerSnapshot = { ApiResult.Success(snapshot.copy(credentials = listOf(item))) }
        start()
        val owner = session.state.value as SessionState.Active
        val expiry = java.time.Instant.now().plusSeconds(90)
        val review = InboundUninstallReview(item, "uplan-" + "a".repeat(32), expiry, "{}")
        val issued = InboundUninstallGrant(review, "inc-synthetic", expiry)
        var revoked = 0
        val pending = kotlinx.coroutines.CompletableDeferred<ApiResult<InboundUninstallGrant>>()
        gateway.onReviewInbound = { ApiResult.Success(review) }
        gateway.onAuthorizeInbound = { pending.await() }
        gateway.onRevokeInbound = { assertSame(issued, it); revoked++; ApiResult.Success(Unit) }
        model.reviewUninstall(owner, item); runCurrent()
        assertSame(review, model.uninstallReview)
        model.confirmUninstall(review); runCurrent()
        model.clearSensitiveOutputs()
        pending.complete(ApiResult.Success(issued)); runCurrent()
        assertNull(model.uninstallGrant); assertEquals(1, revoked)
        assertFalse(model.state.busy)

        model.reviewUninstall(owner, item); runCurrent()
        model.confirmUninstall(review); runCurrent()
        assertSame(issued, model.uninstallGrant)
        model.dismissUninstall(); runCurrent()
        assertNull(model.uninstallGrant); assertEquals(2, revoked)
        model.reviewUninstall(owner, item); runCurrent()
        model.dismissUninstall(); runCurrent()
        assertNull(model.uninstallReview); assertEquals(2, revoked)
    }

    @Test fun signedOutHandoffCannotUseAReplacementLogin() = runTest {
        val item = snapshot.credentials.first().copy(enabled = false, applied = false)
        gateway.onProxyServerSnapshot = { ApiResult.Success(snapshot.copy(credentials = listOf(item))) }
        start()
        val owner = session.state.value as SessionState.Active
        val review = InboundUninstallReview(item, "uplan-" + "a".repeat(32), java.time.Instant.now().plusSeconds(100), "{}")
        var authorizations = 0
        gateway.onReviewInbound = { ApiResult.Success(review) }
        gateway.onAuthorizeInbound = { authorizations++; ApiResult.Transport(null) }
        model.reviewUninstall(owner, item); runCurrent()
        assertSame(review, model.uninstallReview)
        session.clearSession(); runCurrent()
        assertNull(model.uninstallReview)
        start(); model.confirmUninstall(review); runCurrent()
        model.reviewUninstall(owner, item); runCurrent()
        assertNull(model.uninstallReview)
        assertEquals(0, authorizations)
    }

    private fun select(id: String) { model.selectCredential(id); model.loadExportFormats(id) }

    @Test fun `late format response cannot replace another credential options`() = runTest {
        start(); lateinit var old: Continuation<ApiResult<List<ProxyServerExportOption>>>
        val calls = mutableListOf<String>()
        gateway.onProxyServerExportFormats = { id -> calls += id; if (id == a) suspendCoroutine<ApiResult<List<ProxyServerExportOption>>> { old = it } else ApiResult.Success(json) }
        select(a); runCurrent(); select(b); runCurrent()
        old.resume(ApiResult.Success(uri)); advanceUntilIdle()
        assertEquals(listOf(a, b), calls); assertEquals(b, model.selectedCredentialId)
        assertEquals(json, model.state.exportOptions); assertFalse(model.state.exporting)
    }
    @Test fun `clear during export prevents late secret from returning`() = runTest {
        start(); select(a); advanceUntilIdle()
        lateinit var reply: Continuation<ApiResult<ProxyServerExport>>
        gateway.onProxyServerExport = { _, _ -> suspendCoroutine { reply = it } }
        model.export(session.state.value as SessionState.Active, model.disclosureVersion, "uri"); runCurrent(); assertTrue(model.state.busy)
        model.clearExport(); reply.resume(ApiResult.Success(ProxyServerExport("uri", "synthetic-secret", null)))
        advanceUntilIdle(); assertNull(model.state.export); assertFalse(model.state.busy)
    }
    @Test fun `selecting another credential withdraws in-flight secret`() = runTest {
        start(); select(a); advanceUntilIdle()
        lateinit var reply: Continuation<ApiResult<ProxyServerExport>>
        gateway.onProxyServerExport = { _, _ -> suspendCoroutine { reply = it } }
        model.export(session.state.value as SessionState.Active, model.disclosureVersion, "uri"); runCurrent(); select(b); runCurrent()
        reply.resume(ApiResult.Success(ProxyServerExport("uri", "synthetic-secret-for-a", null)))
        advanceUntilIdle(); assertNull(model.state.export); assertEquals(b, model.selectedCredentialId)
    }
    @Test fun `clearing issued token during submission prevents late redisclosure`() = runTest {
        start(); lateinit var reply: Continuation<ApiResult<ProxyServerSubscriptionIssued>>
        gateway.onProxyServerIssueSubscription = { _, _ -> suspendCoroutine { reply = it } }
        model.issueSubscription(session.state.value as SessionState.Active, model.disclosureVersion, a, listOf("uri"), null); runCurrent(); assertTrue(model.state.busy)
        model.clearIssued()
        val subscription = ProxyServerSubscription("33333333-3333-3333-3333-333333333333", a, listOf("uri"), 1, null, false, "")
        reply.resume(ApiResult.Success(ProxyServerSubscriptionIssued(subscription, "synthetic-once-token", emptyList())))
        advanceUntilIdle(); assertNull(model.state.issued); assertFalse(model.state.busy)
    }
    @Test fun `unexpected format failure releases loading and exposes a safe failure`() = runTest {
        start(); gateway.onProxyServerExportFormats = { error("private format detail") }
        select(a); advanceUntilIdle()
        assertFalse(model.state.exporting); assertTrue(model.state.uncertain); assertTrue(model.state.exportOptions.isEmpty())
    }
    @Test fun `leaving the section prevents late export and requires reselection`() = runTest {
        start(); select(a); advanceUntilIdle()
        lateinit var reply: Continuation<ApiResult<ProxyServerExport>>
        gateway.onProxyServerExport = { _, _ -> suspendCoroutine { reply = it } }
        model.export(session.state.value as SessionState.Active, model.disclosureVersion, "uri"); runCurrent()
        model.clearSensitiveOutputs()
        reply.resume(ApiResult.Success(ProxyServerExport("uri", "synthetic-late", null)))
        advanceUntilIdle()
        assertNull(model.state.export); assertNull(model.selectedCredentialId)
        assertTrue(model.state.exportOptions.isEmpty()); assertFalse(model.state.exporting)
    }
    @Test fun `old subscription callback cannot issue after a disclosure boundary`() = runTest {
        start(); val owner = session.state.value as SessionState.Active
        val version = model.disclosureVersion
        var calls = 0
        gateway.onProxyServerIssueSubscription = { _, _ -> calls++; ApiResult.Transport(null) }
        model.clearSensitiveOutputs()
        model.issueSubscription(owner, version, a, listOf("uri"), null)
        advanceUntilIdle(); assertEquals(0, calls); assertNull(model.state.issued)
    }
    @Test fun `current export is displayed and explicit clear removes it`() = runTest {
        start(); select(a); advanceUntilIdle()
        gateway.onProxyServerExport = { _, _ -> ApiResult.Success(ProxyServerExport("uri", "synthetic-current", null)) }
        model.export(session.state.value as SessionState.Active, model.disclosureVersion, "uri")
        advanceUntilIdle(); assertEquals("synthetic-current", model.state.export?.content)
        model.clearExport(); assertNull(model.state.export)
    }

}
