package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.net.subscriptionFixture
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import kotlinx.coroutines.yield
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class ProxyRepositoryTest {
    private class Storage : InstallationRequestStorage { var bytes: ByteArray? = null; override fun read() = bytes; override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() } }
    private val gateway = FakeGateway(); private val session = AuthSession(gateway); private val storage = Storage()
    private val journal = ProxyRequestJournal(storage)
    private val index = OperationIndex(object : OperationIndexStorage { var bytes: ByteArray? = null; override fun read() = bytes; override fun write(bytes: ByteArray) { this.bytes = bytes } })
    private val repository = ProxyRepository(gateway, session, index, journal)
    private val id = "11111111-1111-1111-1111-111111111111"
    private suspend fun signIn(account: String = "alice", manage: Boolean = true, controller: Boolean = true): SessionState.Active {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession(userName = account).let { it.copy( controller = controller, server = it.server.copy(capabilities = setOf(ServerCapabilities.PROXY), privilegedOperations = manage)) }) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), account, "pw".toCharArray()) {}
        return session.state.value as SessionState.Active
    }
    @Test fun `cancelled adoption does not clear marker after late successful read`() = runTest {
        val owner = signIn(); facts()
        val pending = journal.begin(owner, null, null, ProxyWrite.Profile)
        lateinit var reply: kotlin.coroutines.Continuation<ApiResult<List<ProxySubscription>>>
        val delayedGateway = object : RelaxKonGateway by gateway {
            override suspend fun proxySubscriptions(serverUrl: String, accessToken: String): ApiResult<List<ProxySubscription>> =
                kotlin.coroutines.suspendCoroutine { reply = it }
        }
        val delayedRepository = ProxyRepository(delayedGateway, session, index, journal)
        val adoption = launch { delayedRepository.acceptFacts(owner, pending) }
        yield(); adoption.cancel()
        reply.resumeWith(Result.success(ApiResult.Success(emptyList())))
        adoption.join()
        assertEquals(listOf(pending), repository.pending(owner))
    }
    @Test fun profileRemovalRequiresExactRevisionAndNeverReplays() = runTest {
        val owner = signIn()
        facts()
        val profile = ProxyProfile(id, "Draft", "mihomo", false, 2)
        val plan = ProfileRemovalReview("uplan-" + "d".repeat(32), id, profile.name, 2, "2099-01-01T00:00:00Z", "private-proof")
        val receipt = ProfileRemovalReceipt(plan.planId, id, 2, 1000)
        gateway.onProfileRemovalReview = { ApiResult.Success(plan) }
        assertTrue(repository.reviewProfileRemoval(owner, profile.copy(revision = 1)) is ApiResult.Transport)
        assertEquals(plan, (repository.reviewProfileRemoval(owner, profile) as ApiResult.Success).value)
        var writes = 0
        gateway.onRemoveProfile = { writes++; ApiResult.Transport(null) }
        gateway.onProfileRemovalReceipt = { assertEquals(plan.planId, it); ApiResult.Success(receipt) }
        assertEquals(receipt, (repository.removeProfile(owner, plan) as ApiResult.Success).value)
        assertTrue(repository.pending(owner).isEmpty())
        gateway.onProfileRemovalReceipt = { ApiResult.Success(receipt.copy(revision = 1)) }
        assertTrue(repository.removeProfile(owner, plan) is ApiResult.Transport)
        val pending = ProxyRequestJournal(storage).pending(owner).single()
        assertEquals(plan.planId, pending.key)
        assertEquals(ProxyWrite.RemoveProfile, pending.write)
        assertFalse(storage.bytes!!.decodeToString().contains("private-proof"))
        assertTrue(runCatching { repository.resume(owner, pending) }.isFailure)
        assertEquals(2, writes)
    }

    @Test fun removalReconcilesOnlyExactReceiptAndNeverPersistsProof() = runTest {
        val owner = signIn()
        facts()
        val target = SubscriptionTarget(id, "22222222-2222-2222-2222-222222222222", true)
        val plan = SubscriptionRemovalReview("uplan-" + "a".repeat(32), target, "2099-01-01T00:00:00Z", "private-proof")
        val receipt = SubscriptionRemovalReceipt(plan.planId, target, 1000)
        var writes = 0
        gateway.onRemovalReview = { ApiResult.Success(plan) }
        assertTrue(repository.reviewRemoval(owner, target.copy(missing = false)) is ApiResult.Transport)
        assertEquals(plan, (repository.reviewRemoval(owner, target) as ApiResult.Success).value)
        gateway.onRemoveSubscription = { writes++; ApiResult.Transport(null) }
        gateway.onRemovalReceipt = { ApiResult.Success(receipt.copy(target = target.copy(missing = false))) }
        assertTrue(repository.remove(owner, plan) is ApiResult.Transport)
        val pending = ProxyRequestJournal(storage).pending(owner).single()
        assertEquals(plan.planId, pending.key)
        assertFalse(storage.bytes!!.decodeToString().contains("private-proof"))
        assertTrue(runCatching { repository.resume(owner, pending) }.isFailure)
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Transport)
        assertEquals(pending, repository.pending(owner).single())
        gateway.onOrphans = { ApiResult.Success(listOf(target)) }
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success)
        gateway.onRemovalReceipt = { assertEquals(plan.planId, it); ApiResult.Success(receipt) }
        assertTrue(repository.remove(owner, plan) is ApiResult.Success)
        assertEquals(2, writes)
        assertTrue(repository.pending(owner).isEmpty())
        val observer = signIn(controller = false)
        assertTrue(runCatching { repository.remove(observer, plan) }.isFailure)
        assertTrue(runCatching { repository.orphans(observer) }.isFailure)
        assertEquals(2, writes)
    }

    private fun facts() {
        gateway.onProxyOverview = { ApiResult.Success(ProxyOverview(ProxyRuntime("managed", ProxyRuntimeState.Running, "1", null, true, ""), null, false, true, "healthy", "", true, true, false, "linux", false, ProxySystemProxyCapabilities(true, false, true, false))) }
        gateway.onProxyProfiles = { ApiResult.Success(emptyList()) }; gateway.onProxySubscriptions = { ApiResult.Success(emptyList()) }
    }
    @Test fun `lost queue response replays exact key only explicitly and accepted ID survives read failure`() = runTest {
        val owner = signIn(); val keys = mutableListOf<String>(); facts()
        gateway.onProxyQueue = { _, _, key -> keys += key; ApiResult.Transport(null) }
        assertTrue(repository.queue(owner, ProxyAction.Start) is ApiResult.Transport)
        val pending = ProxyRequestJournal(storage).pending(owner).single()
        assertTrue(runCatching { repository.queue(owner, ProxyAction.Start) }.isFailure); assertEquals(1, keys.size)
        gateway.onProxyQueue = { action, target, key -> assertEquals(ProxyAction.Start, action); assertNull(target); keys += key; ApiResult.Success(id) }
        gateway.onProxyOperation = { ApiResult.Transport(null) }
        assertTrue(repository.resume(owner, pending) is ApiResult.Transport)
        assertEquals(listOf(pending.key, pending.key), keys); assertTrue(journal.pending(owner).isEmpty())
        assertEquals(id, index.forOwner(owner).single().operationId)
    }
    @Test fun observerCannotTransferOrCreatePendingRestore() = runTest {
        val owner = signIn(controller = false)
        facts()
        var calls = 0
        gateway.onBackupSubscription = { calls++; ApiResult.Transport(null) }
        gateway.onRestoreSubscription = { calls++; ApiResult.Transport(null) }
        val request = SubscriptionRestore(subscriptionFixture(), "https://example.test/new")
        assertFalse(repository.canTransfer(owner))
        assertTrue(runCatching { repository.backup(owner, id) }.exceptionOrNull() is IllegalArgumentException)
        assertTrue(runCatching { repository.restore(owner, request) }.exceptionOrNull() is IllegalArgumentException)
        assertEquals(0, calls)
        assertTrue(journal.pending(owner).isEmpty())
        val active = signIn()
        assertTrue(repository.canTransfer(active))
        assertFalse(repository.canTransfer(owner))
    }

    @Test fun restoreAuditFailureRespectsCommitBoundary() = runTest {
        val owner = signIn(); facts()
        val request = SubscriptionRestore(subscriptionFixture(), "https://example.test/secret")
        val refused = ApiResult.Problem(503, "proxy.subscription_audit_unavailable", null)
        gateway.onRestoreSubscription = { refused }
        assertEquals(refused, repository.restore(owner, request))
        assertTrue(journal.pending(owner).isEmpty())
        val committed = ApiResult.Problem(503, "proxy.subscription_restore_audit_incomplete", null)
        gateway.onRestoreSubscription = { committed }
        assertEquals(committed, repository.restore(owner, request))
        assertEquals(ProxyWrite.Restore, journal.pending(owner).single().write)
        assertTrue(runCatching { repository.restore(owner, request) }.isFailure)
        assertFalse(storage.bytes!!.decodeToString().contains("secret"))
    }
    @Test fun restoreRefreshKeepsOneUnresolvedWrite() = runTest {
        val owner = signIn(); facts()
        var attempts = 0
        var refreshes = 0
        gateway.onRefresh = { _, _ -> refreshes++; ApiResult.Success(AuthTokens("new", "new-refresh", null, null)) }
        gateway.onRestoreSubscription = { attempts++; ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null) }
        val request = SubscriptionRestore(subscriptionFixture(), "https://example.test/new")
        assertTrue(repository.restore(owner, request) is ApiResult.Transport)
        assertEquals(1, attempts)
        assertEquals(1, refreshes)
        assertEquals(ProxyWrite.Restore, journal.pending(owner).single().write)
    }

    @Test fun subscriptionBackupAndLostRestore() = runTest {
        val owner = signIn(); facts()
        gateway.onBackupSubscription = { ApiResult.Success(byteArrayOf(1, 2)) }
        assertTrue(repository.backup(owner, id) is ApiResult.Success)
        gateway.onBackupSubscription = { ApiResult.Success(ByteArray(SubscriptionBackupLimit + 1)) }
        assertTrue(repository.backup(owner, id) is ApiResult.Transport)
        var attempts = 0
        gateway.onRestoreSubscription = { attempts++; ApiResult.Transport(null) }
        val request = SubscriptionRestore(subscriptionFixture(), "https://example.test/secret-token")
        assertFalse(request.toString().contains("secret"))
        assertTrue(repository.restore(owner, request) is ApiResult.Transport)
        val pending = journal.pending(owner).single()
        assertEquals(ProxyWrite.Restore, pending.write)
        assertNull(pending.action)
        assertFalse(storage.bytes!!.decodeToString().contains("secret"))
        assertFalse(storage.bytes!!.decodeToString().contains("c2VjcmV0"))
        assertTrue(runCatching { repository.restore(owner, request) }.isFailure)
        assertEquals(1, attempts)
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success)
    }
    @Test fun `lost subscription import stores no URL and reading facts does not silently resolve marker`() = runTest {
        val owner = signIn(); facts(); gateway.onImportProxySubscription = { ApiResult.Transport(null) }
        assertTrue(repository.import(owner, ProxyImportRequest("https://example.test/private-secret", "private-name", ProxyDownloadRoute.Direct)) is ApiResult.Transport)
        assertFalse(storage.bytes!!.decodeToString().contains("private-"))
        repository.profiles(owner); assertEquals(1, journal.pending(owner).size)
        assertTrue(repository.acceptFacts(owner, journal.pending(owner).single()) is ApiResult.Success); assertTrue(journal.pending(owner).isEmpty())
    }
    @Test fun `disconnected import preflight never sends a write or creates a blocking marker`() = runTest {
        val owner = signIn()
        gateway.onProxyOverview = { ApiResult.Transport(null) }
        gateway.onImportProxySubscription = { error("Import must not be sent after a failed connectivity check") }
        assertTrue(repository.import(owner, ProxyImportRequest("https://example.test/sub", null, ProxyDownloadRoute.Direct)) is ApiResult.Transport)
        assertTrue(repository.pending(owner).isEmpty())
        facts()
        gateway.onImportProxySubscription = { ApiResult.Transport(null) }
        repository.import(owner, ProxyImportRequest("https://example.test/sub", null, ProxyDownloadRoute.Direct))
        assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `stale response and observer mutation cannot cross session boundary`() = runTest {
        val owner = signIn(); gateway.onProxyOverview = { signIn("bob"); ApiResult.Transport(null) }
        assertTrue(runCatching { repository.overview(owner) }.exceptionOrNull() is CancellationException)
        assertTrue(repository.pending(session.state.value as SessionState.Active).isEmpty())
        val observer = signIn(manage = false)
        assertTrue(runCatching { repository.queue(observer, ProxyAction.Start) }.isFailure); assertTrue(journal.pending(observer).isEmpty())
    }
    @Test fun `malformed journal prevents unsafe replacement and wrong operation ID cannot enter index`() = runTest {
        val owner = signIn(); storage.bytes = byteArrayOf(1, 2, 3)
        assertTrue(runCatching { repository.queue(owner, ProxyAction.Start) }.isFailure)
        storage.bytes = null; gateway.onProxyOperation = { ApiResult.Success(ProxyOperation("22222222-2222-2222-2222-222222222222", "lifecycle.start", ProxyOperationState.Succeeded, "completed", "")) }
        assertTrue(repository.operation(owner, id) is ApiResult.Transport); assertTrue(index.forOwner(owner).isEmpty())
    }
    @Test fun `emergency recovery preserves unresolved writes and replays even when overview is unavailable`() = runTest {
        val owner = signIn(); facts(); gateway.onImportProxySubscription = { ApiResult.Transport(null) }
        repository.import(owner, ProxyImportRequest("https://example.test/secret", null, ProxyDownloadRoute.Direct))
        val original = journal.pending(owner).single(); val keys = mutableListOf<String>()
        gateway.onProxyQueue = { action, _, key -> assertEquals(ProxyAction.EmergencyDisableTun, action); keys += key; ApiResult.Transport(null) }
        assertTrue(repository.queue(owner, ProxyAction.EmergencyDisableTun) is ApiResult.Transport)
        val emergency = journal.pending(owner).single { it.action == ProxyAction.EmergencyDisableTun }
        assertTrue(runCatching { repository.queue(owner, ProxyAction.EmergencyDisableTun) }.isFailure)
        gateway.onProxyOverview = { error("Emergency replay must not depend on a healthy overview") }
        gateway.onProxyQueue = { _, _, key -> keys += key; ApiResult.Success(id) }
        gateway.onProxyOperation = { ApiResult.Success(ProxyOperation(id, ProxyAction.EmergencyDisableTun.kind, ProxyOperationState.Succeeded, "completed", "")) }
        assertTrue(repository.resume(owner, emergency) is ApiResult.Success)
        assertEquals(listOf(emergency.key, emergency.key), keys); assertEquals(listOf(original), journal.pending(owner))
    }
    @Test fun `selection marker cannot clear until controller facts are available`() = runTest {
        val owner = signIn(); facts(); val pending = journal.begin(owner, null, null, ProxyWrite.Selection)
        gateway.onProxyGroups = { ApiResult.Transport(null) }
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Transport); assertEquals(1, journal.pending(owner).size)
        gateway.onProxyGroups = { ApiResult.Success(emptyList()) }
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success); assertTrue(journal.pending(owner).isEmpty())
    }
    @Test fun `DNS success cannot clear a routing marker while routing remains unknown`() = runTest {
        val owner = signIn(); facts(); val pending = journal.begin(owner, null, null, ProxyWrite.Routing)
        val observed = ProxyControllerConfiguration(ProxyRoutingMode.Rule, "proxy.controller_response_invalid", ProxyDns(true, false, "fake-ip", ""))
        gateway.onProxyControllerConfiguration = { ApiResult.Success(observed) }
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Transport)
        assertEquals(listOf(pending), repository.pending(owner))
        gateway.onProxyControllerConfiguration = { ApiResult.Success(observed.copy(routingProblemCode = "")) }
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success)
        assertTrue(repository.pending(owner).isEmpty())
    }
}
