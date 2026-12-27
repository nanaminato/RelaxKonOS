package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.launch
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.yield
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class FirewallRepositoryTest {
    private class Storage : InstallationRequestStorage {
        var bytes: ByteArray? = null
        var failWrites = false
        override fun read() = bytes
        override fun write(bytes: ByteArray) { check(!failWrites); this.bytes = bytes.copyOf() }
    }
    private val gateway = FakeGateway(); private val session = AuthSession(gateway); private val storage = Storage()
    private val journal = FirewallMutationJournal(storage)
    private val elevations = ElevationRepository(gateway, session, CredentialVault(InMemoryVaultStorage(), FakeVaultCrypto()), app.relaxkonos.mobile.data.UsageMemoryStore(app.relaxkonos.mobile.data.InMemoryUsageMemoryStorage()))
    private val repository = FirewallRepository(gateway, session, elevations, journal)
    private val status = FirewallPolicy("A".repeat(64), true, listOf(FirewallProfile("ufw", true, "deny", "allow")))
    private val facts = FirewallFacts(status, FirewallRules(emptyList(), "A".repeat(64), "complete", true))
    private val change = FirewallChange(FirewallChangeKind.Enabled, enabled = false)
    private suspend fun signIn(manage: Boolean = true, account: String = "alice"): SessionState.Active {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let { it.copy(userName = account, server = it.server.copy(capabilities = setOf(ServerCapabilities.FIREWALL), privilegedOperations = manage)) }) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), account, "pw".toCharArray()) {}
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onFirewallPolicy = { ApiResult.Success(status) }; gateway.onFirewallRules = { ApiResult.Success(facts.snapshot) }
        return session.state.value as SessionState.Active
    }
    @Test fun `lost mutation persists no secrets forbids replay and facts need explicit adoption`() = runTest {
        val owner = signIn(); var calls = 0
        gateway.onChangeFirewall = { _ -> calls++; ApiResult.Transport(null) }
        assertTrue(repository.change(owner, facts, change, ElevationAnswerProvider.Declines).result is ApiResult.Transport)
        assertFalse(storage.bytes!!.decodeToString().contains("password"))
        repository.facts(owner); val pending = FirewallMutationJournal(storage).pending(owner).single()
        assertTrue(runCatching { repository.change(owner, facts, change, ElevationAnswerProvider.Declines) }.isFailure)
        assertEquals(1, calls)
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `cancelled adoption cannot clear marker after non cooperative read returns`() = runTest {
        val owner = signIn()
        val pending = journal.begin(owner, change.kind, change.number)
        lateinit var reply: kotlin.coroutines.Continuation<ApiResult<FirewallRules>>
        gateway.onFirewallRules = { kotlin.coroutines.suspendCoroutine { reply = it } }
        val adoption = launch { repository.acceptFacts(owner, pending) }
        yield()
        adoption.cancel()
        reply.resumeWith(Result.success(ApiResult.Success(facts.snapshot)))
        adoption.join()
        assertEquals(listOf(pending), repository.pending(owner))
    }
    @Test fun `changed rule numbering or policy refuses mutation before authorization`() = runTest {
        val owner = signIn(); gateway.onFirewallPolicy = { ApiResult.Success(status.copy(profiles = listOf(status.profiles.single().copy(enabled = false)))) }
        val result = repository.change(owner, facts, change, ElevationAnswerProvider.Declines).result
        assertEquals("firewall.facts_changed", (result as ApiResult.Problem).code)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `restored receipt closes recovery without claiming a successful change`() = runTest {
        val owner = signIn()
        val pending = journal.begin(owner, change.kind, null)
        gateway.firewallReceiptResult = FirewallResult(false, "firewall.unverified")
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Problem)
        assertEquals(listOf(pending), repository.pending(owner))
        gateway.firewallReceiptResult = FirewallResult(false, "firewall.restored")
        val result = repository.acceptFacts(owner, pending)
        assertEquals("firewall.restored", (result as ApiResult.Problem).code)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `blocked review never asks for elevation or dispatches`() = runTest {
        val owner = signIn()
        gateway.firewallBlockers = listOf("managementPath")
        val result = repository.change(owner, facts, change, ElevationAnswerProvider.Declines)
        assertEquals("firewall.review_blocked", (result.result as ApiResult.Problem).code)
        assertEquals(0, gateway.elevationCount)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `bound elevation is completed before a single submission`() = runTest {
        val owner = signIn(); val admin = "admin-secret".toCharArray(); var count = 0
        gateway.onChangeFirewall = { submitted ->
            assertEquals(change, submitted); count++
            ApiResult.Success(FirewallResult(true, ""))
        }
        gateway.onElevation = { _, _, capability, target, password, account ->
            assertEquals("firewallSetEnabled", capability); assertTrue(Regex("firewall:enabled:[0-9A-F]{64}").matches(target))
            if (password == null) ApiResult.Problem(403, ProblemCodes.ELEVATION_PASSWORD_REQUIRED, null)
            else {
                assertEquals("alice", account); assertEquals("admin-secret", String(password))
                ApiResult.Success(ElevationGrant(true, null))
            }
        }
        assertTrue(repository.change(owner, facts, change, ElevationAnswerProvider { _, _ -> ElevationAnswer("alice", admin) }).result is ApiResult.Success)
        assertEquals(1, count); assertTrue(admin.all { it == '\u0000' }); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `snapshot is reread after elevation prompt before numbered writes`() = runTest {
        val owner = signIn(); var calls = 0
        gateway.onChangeFirewall = { _ -> calls++; ApiResult.Success(FirewallResult(false, "firewall.elevation_required")) }
        gateway.onElevation = { _, _, _, _, _, _ -> gateway.onFirewallPolicy = { ApiResult.Success(status.copy(profiles = listOf(status.profiles.single().copy(enabled = false)))) }; ApiResult.Success(ElevationGrant(true, null)) }
        val result = repository.change(owner, facts, change, ElevationAnswerProvider { _, _ -> ElevationAnswer("alice", "pw".toCharArray()) }).result
        assertEquals("firewall.facts_changed", (result as ApiResult.Problem).code); assertEquals(0, calls)
    }
    @Test fun `unavailable backend does not invent empty verified rules and observers cannot mutate`() = runTest {
        val owner = signIn(); gateway.onFirewallPolicy = { ApiResult.Success(FirewallPolicy(null, false, emptyList())) }
        gateway.onFirewallRules = { error("Unavailable backend cannot read rules") }
        assertFalse((repository.facts(owner) as ApiResult.Success).value.policy.isAvailable)
        val observer = signIn(manage = false)
        assertTrue(runCatching { repository.change(observer, facts, change, ElevationAnswerProvider.Declines) }.isFailure)
        assertTrue(repository.pending(observer).isEmpty())
    }
    @Test fun `corrupt journal and switched sessions cannot discard unknown original changes`() = runTest {
        val owner = signIn(); storage.bytes = byteArrayOf(1, 2)
        assertTrue(runCatching { repository.change(owner, facts, change, ElevationAnswerProvider.Declines) }.isFailure)
        storage.bytes = null; signIn(account = "bob")
        assertTrue(runCatching { repository.facts(owner) }.exceptionOrNull() is CancellationException)
    }
    @Test fun `cancelling a waiting mutation cannot replay an uncertain change`() = runTest {
        val owner = signIn(); val prompt = CompletableDeferred<Unit>(); val neverAnswered = CompletableDeferred<ElevationAnswer?>()
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Problem(403, ProblemCodes.ELEVATION_PASSWORD_REQUIRED, null) }
        val first = launch { repository.change(owner, facts, change, ElevationAnswerProvider { _, _ -> prompt.complete(Unit); neverAnswered.await() }) }
        prompt.await()
        val waiting = launch { repository.change(owner, facts, change, ElevationAnswerProvider.Declines) }
        yield(); waiting.cancelAndJoin()
        first.cancelAndJoin()
        assertEquals(0, repository.pending(owner).size)
    }
    @Test fun `success receipt survives failed post-write verification and retains original marker`() = runTest {
        val owner = signIn(); var writes = 0
        gateway.onChangeFirewall = { writes++; gateway.onFirewallPolicy = { error("private verification failure") }; ApiResult.Success(FirewallResult(true, "")) }
        val outcome = repository.change(owner, facts, change, ElevationAnswerProvider.Declines)
        assertEquals(ApiResult.Success(FirewallResult(true, "")), outcome.result)
        assertEquals(ApiResult.Transport(null), outcome.facts)
        assertEquals(1, repository.pending(owner).size)
        assertEquals(1, writes)
    }
    @Test fun `cancelled verification preserves known receipt while active and never replays`() = runTest {
        val owner = signIn(); var writes = 0
        gateway.onChangeFirewall = { writes++; gateway.onFirewallPolicy = { throw CancellationException("private cancelled verification") }; ApiResult.Success(FirewallResult(true, "")) }
        val outcome = repository.change(owner, facts, change, ElevationAnswerProvider.Declines)
        assertEquals(ApiResult.Success(FirewallResult(true, "")), outcome.result)
        assertEquals(ApiResult.Transport(null), outcome.facts)
        assertEquals(1, repository.pending(owner).size)
        assertEquals(1, writes)
    }
    @Test fun `known receipt and verified facts survive local marker cleanup failure`() = runTest {
        val owner = signIn()
        gateway.onChangeFirewall = { storage.failWrites = true; ApiResult.Success(FirewallResult(true, "")) }
        val outcome = repository.change(owner, facts, change, ElevationAnswerProvider.Declines)
        assertEquals(ApiResult.Success(FirewallResult(true, "")), outcome.result)
        assertEquals(ApiResult.Success(facts), outcome.facts)
        assertTrue(outcome.storageFailed)
        assertEquals(1, repository.pending(owner).size)
    }

}
