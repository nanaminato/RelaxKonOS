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

class TunnelRepositoryTest {
    private class Storage : InstallationRequestStorage {
        var bytes: ByteArray? = null; var fail = false
        override fun read() = bytes
        override fun write(bytes: ByteArray) { check(!fail); this.bytes = bytes.copyOf() }
    }
    private val gateway = FakeGateway(); private val session = AuthSession(gateway); private val storage = Storage()
    private val journal = TunnelMutationJournal(storage)
    private val elevations = ElevationRepository(gateway, session, CredentialVault(InMemoryVaultStorage(), FakeVaultCrypto()), app.relaxkonos.mobile.data.UsageMemoryStore(app.relaxkonos.mobile.data.InMemoryUsageMemoryStorage()))
    private val repository = TunnelRepository(gateway, session, elevations, journal)
    private val profile = TunnelWire.profile(TUNNEL_PROFILE_JSON)
    private val request = TunnelProfileRequest("edge", "frps.test", 7000, TunnelAuth.Token, TunnelTls.Default, TunnelRuntimeMode.Managed, null, null)
    private suspend fun signIn(manage: Boolean = true, controller: Boolean = false): SessionState.Active {
        val login = loginSession().let { it.copy(controller = controller, server = it.server.copy(capabilities = setOf(ServerCapabilities.TUNNELS), privilegedOperations = manage)) }
        gateway.onLogin = { _, _, _ -> ApiResult.Success(login) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), "alice", "pw".toCharArray()) {}
        return session.state.value as SessionState.Active
    }
    @Test fun uninstallRequiresCurrentPrivilegedControllerAndNeverJournalsApproval() = runTest {
        val target = TunnelRemovalTarget(profile)
        val review = TunnelUninstallReview(target, "operation", System.currentTimeMillis() + 30000, JsonBody())
        val expired = TunnelUninstallReview(target, "expired", 0, JsonBody())
        var calls = 0
        gateway.onAuthorizeTunnelUninstall = { calls++; ApiResult.Transport(null) }
        assertTrue(repository.issueUninstall(signIn(), review) is ApiResult.Transport)
        assertTrue(repository.issueUninstall(signIn(false, true), review) is ApiResult.Transport)
        val stale = signIn(controller = true)
        val current = signIn(controller = true)
        assertTrue(repository.issueUninstall(stale, review) is ApiResult.Transport)
        assertTrue(repository.issueUninstall(current, expired) is ApiResult.Transport)
        assertEquals(0, calls)
        assertTrue(repository.issueUninstall(current, review) is ApiResult.Transport)
        assertEquals(1, calls)
        assertNull(storage.bytes)
    }

    private fun facts() { gateway.onTunnelProfiles = { ApiResult.Success(listOf(profile)) }; gateway.onTunnelDefinitions = { ApiResult.Success(emptyList()) } }
    @Test fun `list drops credentials and editor reads only the selected revision`() = runTest {
        val owner = signIn()
        val stored = profile.copy(token = "fixture")
        gateway.onTunnelProfiles = { ApiResult.Success(listOf(stored)) }
        gateway.onTunnelDefinitions = { ApiResult.Success(emptyList()) }
        val selected = (repository.facts(owner) as ApiResult.Success).value.profiles.single()
        assertTrue(selected.tokenConfigured)
        assertNull(selected.token)
        gateway.onTunnelProfile = { id -> assertEquals(selected.id, id); ApiResult.Success(stored) }
        assertEquals("fixture", (repository.tokenForEditing(owner, selected) as ApiResult.Success).value)
        for (other in listOf(stored.copy(id = java.util.UUID.randomUUID().toString()), stored.copy(revision = stored.revision + 1))) {
            gateway.onTunnelProfile = { ApiResult.Success(other) }
            assertEquals(409, (repository.tokenForEditing(owner, selected) as ApiResult.Problem).status)
        }
        gateway.onTunnelProfile = { ApiResult.Success(selected) }
        assertTrue(repository.tokenForEditing(owner, selected) is ApiResult.Transport)
        gateway.onTunnelProfile = { signIn(false); ApiResult.Success(stored) }
        assertTrue(runCatching { repository.tokenForEditing(owner, selected) }.exceptionOrNull() is CancellationException)
    }
    @Test fun `unknown creation blocks a second write until explicitly accepting fresh facts`() = runTest {
        val owner = signIn(); var writes = 0
        gateway.onSaveTunnelProfile = { _, _ -> writes++; ApiResult.Transport(null) }
        assertTrue(repository.saveProfile(owner, null, request) is ApiResult.Transport)
        assertEquals("tunnel.observation_pending", (repository.saveProfile(owner, null, request) as ApiResult.Problem).code)
        assertEquals(1, writes); facts(); repository.facts(owner)
        assertEquals(1, journal.pending(owner).size)
        assertTrue(repository.acceptFacts(owner, journal.pending(owner).single()) is ApiResult.Success)
        assertTrue(journal.pending(owner).isEmpty())
    }
    @Test fun `Token is not persisted hashed or inferred successful from configured flag`() = runTest {
        val owner = signIn(); gateway.onTunnelToken = { id, _, revision ->
            assertEquals(profile.id, id)
            assertEquals(profile.revision, revision)
            ApiResult.Transport(null)
        }
        repository.setToken(owner, profile, "private-token-value"); facts()
        assertTrue(repository.facts(owner) is ApiResult.Success)
        val pending = TunnelMutationJournal(storage).pending(owner).single()
        assertEquals(TunnelMutation.SetToken, pending.action)
        assertFalse(storage.bytes!!.decodeToString().contains("private-token-value")); assertEquals(1, journal.pending(owner).size)
    }
    @Test fun `wrong response ID and nonadvancing revision do not clear unknown markers`() = runTest {
        val owner = signIn()
        gateway.onSaveTunnelProfile = { _, _ -> ApiResult.Success(profile.copy(id = TUNNEL_ID)) }
        assertTrue(repository.saveProfile(owner, profile.id, request.copy(expectedRevision = 3)) is ApiResult.Transport)
        assertEquals(1, journal.pending(owner).size); facts(); repository.acceptFacts(owner, journal.pending(owner).single())
        gateway.onSaveTunnelProfile = { _, _ -> ApiResult.Success(profile) }
        assertTrue(repository.saveProfile(owner, profile.id, request.copy(expectedRevision = 3)) is ApiResult.Transport)
        assertEquals(1, journal.pending(owner).size)
    }
    @Test fun `conflict is reported storage failure stops submission and old sessions are rejected`() = runTest {
        val owner = signIn(); gateway.onSaveTunnelProfile = { _, _ -> ApiResult.Problem(409, "tunnel.revision_conflict", null) }
        assertEquals("tunnel.revision_conflict", (repository.saveProfile(owner, profile.id, request) as ApiResult.Problem).code)
        assertTrue(journal.pending(owner).isEmpty()); storage.fail = true; var writes = 0
        gateway.onSaveTunnelProfile = { _, _ -> writes++; ApiResult.Success(profile) }
        assertTrue(runCatching { repository.saveProfile(owner, null, request) }.isFailure); assertEquals(0, writes)
        storage.fail = false; signIn(); assertTrue(runCatching { repository.profiles(owner) }.exceptionOrNull() is CancellationException)
    }
    @Test fun `profile removal confirms exact revision without issuing a stop or replaying an unknown result`() = runTest {
        val owner = signIn()
        facts()
        var attempts = 0
        gateway.onStopTunnelProfile = { error("Deletion must not stop a service") }
        gateway.onRemoveTunnelRecord = { target, confirmed ->
            assertEquals(TunnelRemovalTarget(profile), target)
            assertEquals("tunnels.profiles", confirmed)
            attempts++
            ApiResult.Transport(null)
        }
        assertTrue(repository.deleteProfile(owner, profile.copy(revision = profile.revision + 1)) is ApiResult.Problem)
        assertEquals(0, attempts)
        assertTrue(repository.deleteProfile(owner, profile) is ApiResult.Transport)
        assertTrue(repository.deleteProfile(owner, profile) is ApiResult.Problem)
        assertEquals(1, attempts)
        assertEquals(TunnelMutation.DeleteProfile, journal.pending(owner).single().action)
    }
    @Test fun `readonly session cannot submit Token and wrong download version stays unverified`() = runTest {
        val owner = signIn(false); var writes = 0; gateway.onTunnelToken = { _, _, _ -> writes++; ApiResult.Success(Unit) }
        assertTrue(runCatching { repository.setToken(owner, profile, "token") }.isFailure); assertEquals(0, writes)
        gateway.onTunnelDownload = { ApiResult.Success(TunnelRuntimeDownload("different", "https://example.test/frp")) }
        assertTrue(repository.download(owner, "v0.71.1") is ApiResult.Transport)
    }
}
