package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class WebServerRepositoryTest {
    private class Storage : InstallationRequestStorage {
        var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }
    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)
    private val storage = Storage()
    private val journal = WebServerRequestJournal(storage)
    private val index = OperationIndex(object : OperationIndexStorage {
        var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    })
    private val repository = WebServerRepository(gateway, session,
        ElevationRepository(gateway, session, CredentialVault(InMemoryVaultStorage(), FakeVaultCrypto()), app.relaxkonos.mobile.data.UsageMemoryStore(app.relaxkonos.mobile.data.InMemoryUsageMemoryStorage())), index, journal)
    private val server = WebPublishingWire.servers(WEB_SERVER).single()
    private val operation = WebPublishingWire.operation(WEB_OPERATION)
    private suspend fun signIn(): SessionState.Active {
        gateway.onWebStatus = { ApiResult.Success(WebServerStatus(it, "running", "")) }
        val login = loginSession().let { it.copy(server = it.server.copy(capabilities = setOf(ServerCapabilities.WEB_SERVER), privilegedOperations = true)) }
        gateway.onLogin = { _, _, _ -> ApiResult.Success(login) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), "alice", "pw".toCharArray()) {}
        return session.state.value as SessionState.Active
    }
    @Test fun `observer reads the list but cannot trigger a configuration test`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession(capabilities = setOf(ServerCapabilities.WEB_SERVER))
            .copy(controller = false)) }
        gateway.onWebServers = { ApiResult.Success(listOf(server)) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), "alice", "pw".toCharArray()) {}
        val observer = session.state.value as SessionState.Active
        val publishing = WebPublishingRepository(gateway, session, ElevationRepository(gateway, session,
            CredentialVault(InMemoryVaultStorage(), FakeVaultCrypto()), UsageMemoryStore(InMemoryUsageMemoryStorage())))
        assertEquals(server, (repository.list(observer) as ApiResult.Success).value.single())
        assertEquals(ApiResult.Problem(403, "webserver.forbidden", null), publishing.configTest(observer, server.id))
    }
    @Test fun `retention is controller scoped and revokes late replies without revealing them`() = runTest {
        suspend fun connect(controller: Boolean, platform: String = "windows"): SessionState.Active {
            val login = loginSession(capabilities = setOf(ServerCapabilities.WEB_SERVER)).let {
                it.copy(controller = controller, server = it.server.copy(platform = platform, privilegedOperations = true))
            }
            gateway.onLogin = { _, _, _ -> ApiResult.Success(login) }
            session.login(ServerConnectionIdentityRules.direct("https://example.test"), "alice", "pw".toCharArray()) {}
            return session.state.value as SessionState.Active
        }
        assertFalse(repository.canUseRetention(connect(true, "unknown")))
        val linux = connect(true, "linux")
        assertTrue(repository.canUseRetention(linux))
        assertEquals("--nginx-retention-authorization",
            app.relaxkonos.mobile.ui.manage.websites.RetentionSession(linux, repository, this).uninstallOption)
        val observer = connect(false)
        assertFalse(repository.canUseRetention(linux))
        assertFalse(repository.canUseRetention(observer))
        val owner = connect(true)
        assertTrue(repository.canUseRetention(owner))
        val retention = app.relaxkonos.mobile.ui.manage.websites.RetentionSession(owner, repository, this)
        assertEquals("-NginxRetentionAuthorization", retention.uninstallOption)
        val original = "uplan-" + "1".repeat(32)
        val target = RetainedNginx(java.util.UUID.randomUUID().toString(), "A".repeat(64), 2, 3, 10,
            NginxRecovery(original, "B".repeat(64), false))
        val expires = java.time.Instant.now().plusSeconds(150)
        val review = NginxRetentionReview(target, "uplan-" + "2".repeat(32), expires, "{}")
        val issued = NginxRetentionGrant(review, "fixture", expires)
        val ready = kotlinx.coroutines.CompletableDeferred<Unit>()
        var revoked = 0
        gateway.onRetainedNginx = { ApiResult.Success(listOf(target)) }
        gateway.onReviewRetainedNginx = { assertSame(target, it); ApiResult.Success(review) }
        gateway.onAuthorizeRetainedNginx = { assertSame(review, it); ready.await(); ApiResult.Success(issued) }
        gateway.onRevokeRetainedNginx = { assertSame(issued, it); revoked++; ApiResult.Success(Unit) }
        gateway.onRetainedNginxReceipt = {
            assertEquals(original, it)
            ApiResult.Success(NginxRemovalReceipt(it, target.id, target.revision))
        }
        retention.load()
        testScheduler.runCurrent()
        retention.select(retention.rows.single())
        testScheduler.runCurrent()
        retention.authorize(requireNotNull(retention.review))
        testScheduler.runCurrent()
        retention.dismiss()
        ready.complete(Unit)
        testScheduler.runCurrent()
        assertNull(retention.grant)
        assertEquals(1, revoked)
        retention.select(target)
        testScheduler.runCurrent()
        retention.authorize(requireNotNull(retention.review))
        testScheduler.runCurrent()
        assertSame(issued, retention.grant)
        retention.dismiss()
        testScheduler.runCurrent()
        assertEquals(2, revoked)
        retention.checkReceipt()
        testScheduler.runCurrent()
        assertEquals(original, retention.receipt?.plan)
        assertNull(storage.bytes)
        connect(true)
        assertFalse(retention.allowed)
    }

    @Test fun `new operations require matching live state before dispatch`() = runTest {
        val owner = signIn()
        gateway.onWebLifecycle = { _, _, _ -> error("Unexpected submission") }
        for (action in listOf(WebServerAction.Start, WebServerAction.Stop, WebServerAction.Restart, WebServerAction.Reload)) {
            val expected = if (action == WebServerAction.Start) "stopped" else "running"
            for (status in listOf(WebServerStatus(server.id, if (expected == "running") "stopped" else "running", ""),
                WebServerStatus("other", expected, ""), null)) {
                gateway.onWebStatus = { if (status == null) ApiResult.Transport(null) else ApiResult.Success(status) }
                val result = repository.lifecycle(owner, server, action, ElevationAnswerProvider.Declines)
                assertEquals("webserver.runtime_unverified", (result as ApiResult.Problem).code)
                assertTrue(journal.pending(owner).isEmpty())
            }
        }
    }

    @Test fun `status change during elevation prevents authorized dispatch`() = runTest {
        val owner = signIn()
        var calls = 0
        gateway.onWebLifecycle = { _, _, _ ->
            calls++
            ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
        }
        gateway.onElevation = { _, _, _, _, _, _ ->
            gateway.onWebStatus = { ApiResult.Success(WebServerStatus(it, "stopped", "")) }
            ApiResult.Success(ElevationGrant(true, null))
        }
        val result = repository.lifecycle(owner, server, WebServerAction.Reload,
            ElevationAnswerProvider { _, _, _ -> ElevationAnswer("admin", "secret".toCharArray()) })
        assertEquals("webserver.runtime_unverified", (result as ApiResult.Problem).code)
        assertEquals(1, calls)
        assertTrue(journal.pending(owner).isEmpty())
    }

    @Test fun `unknown request persists original key and replay queries facts first`() = runTest {
        val owner = signIn()
        var facts = false
        val keys = mutableListOf<String>()
        gateway.onWebLifecycle = { _, _, key -> keys += key; ApiResult.Transport(null) }
        repository.lifecycle(owner, server, WebServerAction.Reload, ElevationAnswerProvider.Declines)
        val pending = WebServerRequestJournal(storage).pending(owner).single()
        assertTrue(pending.attempted)
        gateway.onWebStatus = { error("Original request may have changed the state") }
        gateway.onWebServers = { facts = true; ApiResult.Success(listOf(server)) }
        gateway.onWebLifecycle = { _, _, key -> assertTrue(facts); keys += key; ApiResult.Success(operation) }
        assertTrue(repository.resume(owner, pending, ElevationAnswerProvider.Declines) is ApiResult.Success)
        assertEquals(listOf(pending.key, pending.key), keys)
        assertTrue(journal.pending(owner).isEmpty())
        assertEquals(OperationDomain.WebServer, index.forOwner(owner).single().domain)
    }
    @Test fun `mismatched response never becomes the original operation`() = runTest {
        val owner = signIn()
        gateway.onWebLifecycle = { _, _, _ -> ApiResult.Success(operation.copy(instanceId = "other")) }
        assertTrue(repository.lifecycle(owner, server, WebServerAction.Reload, ElevationAnswerProvider.Declines) is ApiResult.Transport)
        assertTrue(index.forOwner(owner).isEmpty())
        assertEquals(1, journal.pending(owner).size)
    }
    @Test fun `owner change cancels before another network call`() = runTest {
        val owner = signIn()
        signIn()
        assertTrue(runCatching { repository.list(owner) }.exceptionOrNull() is CancellationException)
    }
    @Test fun `definitive initial preflight refusal releases pending intent`() = runTest {
        val owner = signIn()
        gateway.onWebLifecycle = { _, _, _ -> ApiResult.Problem(400, "webserver.lifecycle_action_invalid", null) }
        assertTrue(repository.lifecycle(owner, server, WebServerAction.Reload, ElevationAnswerProvider.Declines) is ApiResult.Problem)
        assertTrue(journal.pending(owner).isEmpty())
    }
    @Test fun `initial not found releases request but ambiguous replay keeps evidence`() = runTest {
        val owner = signIn()
        gateway.onWebLifecycle = { _, _, _ -> ApiResult.Problem(404, "", null) }
        repository.lifecycle(owner, server, WebServerAction.Reload, ElevationAnswerProvider.Declines)
        assertTrue(journal.pending(owner).isEmpty())
        gateway.onWebLifecycle = { _, _, _ -> ApiResult.Transport(null) }
        repository.lifecycle(owner, server, WebServerAction.Reload, ElevationAnswerProvider.Declines)
        val pending = journal.pending(owner).single()
        gateway.onWebServers = { ApiResult.Success(listOf(server)) }
        gateway.onWebLifecycle = { _, _, _ -> ApiResult.Problem(404, "", null) }
        repository.resume(owner, pending, ElevationAnswerProvider.Declines)
        assertEquals(pending, journal.pending(owner).single())
    }
    @Test fun `explicit integration fact acceptance clears only selected local recovery record`() = runTest {
        val owner = signIn()
        val integration = journal.begin(owner, server.id, "integrate")
        journal.update(integration.copy(attempted = true))
        val unresolved = journal.pending(owner).single()
        val other = journal.begin(owner, "another-instance", "reload")
        assertTrue(runCatching { repository.acceptIntegrationFacts(owner, other) }.isFailure)
        repository.acceptIntegrationFacts(owner, unresolved)
        assertEquals(listOf(other), journal.pending(owner))
        assertTrue(index.forOwner(owner).isEmpty())
    }
    @Test fun `refresh original operation observes completion without replay and releases known pending record`() = runTest {
        val owner = signIn()
        val pending = journal.begin(owner, server.id, "reload")
        journal.update(pending.copy(attempted = true, operationId = operation.operationId))
        var calls = 0
        gateway.onWebOperation = { id ->
            assertEquals(operation.operationId, id)
            calls++
            ApiResult.Success(operation.copy(state = if (calls == 1) WebServerOperationState.Running else WebServerOperationState.Succeeded))
        }
        gateway.onWebLifecycle = { _, _, _ -> error("A state refresh must not replay the mutation") }
        val initial = (repository.operation(owner, operation.operationId) as ApiResult.Success).value
        val refreshed = (repository.operation(owner, initial.operationId) as ApiResult.Success).value
        assertTrue(initial.state.active)
        assertFalse(refreshed.state.active)
        assertTrue(journal.pending(owner).isEmpty())
        assertEquals(2, calls)
    }
    @Test fun `verified managed instance supersedes orphan integration without replay or inventing success`() = runTest {
        val owner = signIn()
        val pending = journal.begin(owner, server.id, "integrate")
        journal.update(pending.copy(attempted = true))
        gateway.onWebLifecycle = { _, _, _ -> error("Reconciliation must be local and read-only") }
        assertEquals(1, repository.reconcileIntegrationIntents(owner, listOf(server), mapOf(server.id to WebServerConfigTest(true, "")), true, false))
        assertTrue(journal.pending(owner).isEmpty())
        assertTrue(index.forOwner(owner).isEmpty())
        gateway.onWebLifecycle = { _, _, _ -> ApiResult.Success(operation) }
        assertTrue(repository.lifecycle(owner, server, WebServerAction.Reload, ElevationAnswerProvider.Declines) is ApiResult.Success)
    }
    @Test fun `unverified active invalid or different instance never clears orphan intent`() = runTest {
        val owner = signIn()
        val pending = journal.begin(owner, server.id, "integrate")
        journal.update(pending.copy(attempted = true))
        val valid = mapOf(server.id to WebServerConfigTest(true, ""))
        assertEquals(0, repository.reconcileIntegrationIntents(owner, listOf(server), valid, false, false))
        assertEquals(0, repository.reconcileIntegrationIntents(owner, listOf(server), valid, true, true))
        assertEquals(0, repository.reconcileIntegrationIntents(owner, listOf(server), emptyMap(), true, false))
        assertEquals(0, repository.reconcileIntegrationIntents(owner, listOf(server), mapOf(server.id to WebServerConfigTest(false, "invalid")), true, false))
        assertEquals(0, repository.reconcileIntegrationIntents(owner, listOf(server.copy(id = "other")), valid, true, false))
        assertEquals(1, journal.pending(owner).size)
    }
    @Test fun `lifecycle and known operation intents require original operation recovery`() = runTest {
        val owner = signIn()
        val lifecycle = journal.begin(owner, server.id, "reload")
        val another = journal.begin(owner, "another", "integrate")
        journal.update(another.copy(attempted = true, operationId = operation.operationId))
        val instances = listOf(server, server.copy(id = "another"))
        val valid = instances.associate { it.id to WebServerConfigTest(true, "") }
        assertEquals(0, repository.reconcileIntegrationIntents(owner, instances, valid, true, false))
        assertEquals(2, journal.pending(owner).size)
        assertTrue(lifecycle in journal.pending(owner))
    }
    @Test fun `different action cannot replace unresolved original key`() = runTest {
        val owner = signIn()
        val pending = journal.begin(owner, server.id, "reload")
        assertTrue(runCatching { journal.begin(owner, server.id, "stop") }.isFailure)
        assertEquals(pending.key, WebServerRequestJournal(storage).pending(owner).single().key)
    }
}
