package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.AuthTokens
import app.relaxkonos.mobile.core.net.ElevationGrant
import app.relaxkonos.mobile.core.net.ProblemCodes
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.security.CredentialVault
import app.relaxkonos.mobile.security.FakeVaultCrypto
import app.relaxkonos.mobile.security.InMemoryVaultStorage
import app.relaxkonos.mobile.security.VaultKind
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The elevation rules of `Shell.Design.md` §4.3 and §5.8.2: one grant, one retry, no
 * loop, replies bound to the access token, and a stored administrator password discarded on any server
 * rejection but never on a transport failure or a user cancellation.
 */
class ElevationRepositoryTest {
    @Test fun `administrator process mode never prompts for credentials`() = runTest {
        signIn()
        gateway.onElevation = { _, _, capability, target, password, account ->
            assertEquals("ProcessManage", capability); assertEquals("host/processes", target)
            assertEquals(null, password); assertEquals(null, account)
            ApiResult.Success(ElevationGrant(true, null))
        }
        var prompts = 0
        val result = repository.elevateHost("ProcessManage", "host/processes",
            ElevationAnswerProvider { _, _, _ -> prompts++; null }, tryAutomatic = true)
        assertTrue(result is ElevationOutcome.Granted); assertEquals(0, prompts); assertEquals(1, gateway.elevationCount)
    }

    @Test fun `standard process user is prompted only after password required`() = runTest {
        signIn()
        gateway.onElevation = { _, _, _, _, password, _ ->
            if (password == null) ApiResult.Problem(403, ProblemCodes.ELEVATION_PASSWORD_REQUIRED, null)
            else ApiResult.Success(ElevationGrant(true, null))
        }
        var prompts = 0
        val result = repository.elevateHost("ProcessManage", "host/processes",
            ElevationAnswerProvider { _, _, _ -> prompts++; ElevationAnswer("admin", "secret".toCharArray()) }, tryAutomatic = true)
        assertTrue(result is ElevationOutcome.Granted); assertEquals(1, prompts); assertEquals(2, gateway.elevationCount)
    }
    private val server = "https://relaxkonos.local:5090"
    private val gateway = FakeGateway()
    private val vault = CredentialVault(InMemoryVaultStorage(), FakeVaultCrypto())
    private val session = AuthSession(gateway)
    private val memory = UsageMemoryStore(InMemoryUsageMemoryStorage())
    private val repository = ElevationRepository(gateway, session, vault, memory)

    @Test
    fun `username is remembered only after host or path grant succeeds`() = runTest {
        signIn()
        val owner = session.state.value as SessionState.Active
        val defaults = memory.capture(owner) { session.state.value as? SessionState.Active }
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(elevated = true, expiresAtMillis = null)) }
        repository.elevateHost("write", "host", providerReturning("admin", "secret"))
        assertEquals("admin", defaults.administrator)
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Problem(403, "elevation-password-invalid", null) }
        repository.elevateHost("write", "other", providerReturning("rejected", "wrong"))
        assertEquals("admin", defaults.administrator)
        repository.elevateHost("write", "cancelled", ElevationAnswerProvider.Declines)
        assertEquals("admin", defaults.administrator)
        gateway.onFileElevation = { _, _, _, _, _, _, _, _ -> ApiResult.Success(app.relaxkonos.mobile.core.net.FileElevationGrant(requiresElevation = true, elevated = true, expiresAtMillis = null)) }
        repository.elevatePath("/protected", "read", emptyList(), false, providerReturning("file-admin", "secret"))
        assertEquals("file-admin", defaults.administrator)
    }

    private suspend fun signIn() {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(ServerConnectionIdentityRules.direct(server), "nana", "pw".toCharArray()) {}
    }

    private fun seedElevationCredential(account: String, password: String) {
        vault.seal(
            kind = VaultKind.Elevation,
            serviceId = server,
            account = account,
            password = password.toCharArray(),
            cipher = vault.beginSeal(VaultKind.Elevation),
            fingerprintProtected = true,
            nowEpochMillis = 1_000L,
        )
    }

    private fun providerReturning(account: String, password: String) =
        ElevationAnswerProvider { _, _, _ -> ElevationAnswer(account, password.toCharArray()) }

    @Test
    fun `elevation required retries the same call exactly once after a grant`() = runTest {
        signIn()
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(elevated = true, expiresAtMillis = null)) }
        var attempts = 0

        val result = repository.withElevation<String>(
            capability = "read",
            target = "/etc/shadow",
            provider = providerReturning("admin", "s3cret"),
        ) { _, _ ->
            attempts++
            if (attempts == 1) {
                ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
            } else {
                ApiResult.Success("contents")
            }
        }

        assertTrue(result is ApiResult.Success)
        assertEquals(2, attempts)
        assertEquals(1, gateway.elevationCount)
        assertEquals(listOf("/etc/shadow"), gateway.elevationTargets)
    }

    @Test
    fun `a second elevation-required is returned without another attempt`() = runTest {
        signIn()
        // The server accepted the call but granted nothing, so the retry would fail identically.
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(elevated = false, expiresAtMillis = null)) }
        var attempts = 0

        val result = repository.withElevation<String>(
            capability = "delete",
            target = "/etc/nginx",
            provider = providerReturning("admin", "s3cret"),
        ) { _, _ ->
            attempts++
            ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
        }

        assertTrue(result is ApiResult.Problem)
        assertEquals(ProblemCodes.ELEVATION_REQUIRED, (result as ApiResult.Problem).code)
        assertEquals("the operation must not be retried after a refused elevation", 1, attempts)
        assertEquals(1, gateway.elevationCount)
    }

    @Test
    fun `a cancelled prompt contacts nobody and keeps the stored credential`() = runTest {
        signIn()
        seedElevationCredential("admin", "s3cret")
        val result = repository.withElevation<String>(
            capability = "delete",
            target = "/etc/nginx",
            provider = { _, _, _ -> null },
        ) { _, _ -> ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null) }

        assertTrue(result is ApiResult.Problem)
        assertEquals(0, gateway.elevationCount)
        assertNotNull(vault.record(VaultKind.Elevation, server, "admin"))
    }

    @Test
    fun `any server rejection discards the stored administrator password`() = runTest {
        signIn()
        seedElevationCredential("admin", "s3cret")
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Problem(403, ProblemCodes.ELEVATION_PASSWORD_INVALID, null) }

        val outcome = repository.elevateHost("nativeServiceAction", "1234", providerReturning("admin", "wrong"))

        assertTrue(outcome is ElevationOutcome.Rejected)
        assertTrue((outcome as ElevationOutcome.Rejected).credentialDiscarded)
        assertNull(vault.record(VaultKind.Elevation, server, "admin"))
    }

    @Test
    fun `a rejection that is not about the credential still discards it`() = runTest {
        signIn()
        seedElevationCredential("admin", "s3cret")
        // The rule is deliberately blunt: no rejection path is allowed to skip the cleanup.
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Problem(500, "internal-error", null) }

        val outcome = repository.elevateHost("nativeServiceAction", "1234", providerReturning("admin", "s3cret"))

        assertTrue(outcome is ElevationOutcome.Rejected)
        assertNull(vault.record(VaultKind.Elevation, server, "admin"))
    }

    @Test
    fun `a transport failure keeps the stored administrator password`() = runTest {
        signIn()
        seedElevationCredential("admin", "s3cret")
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Transport("timeout") }

        val outcome = repository.elevateHost("nativeServiceAction", "1234", providerReturning("admin", "s3cret"))

        assertTrue(outcome is ElevationOutcome.Transport)
        assertNotNull(vault.record(VaultKind.Elevation, server, "admin"))
    }

    @Test
    fun `a rejection discards only the account that was tried`() = runTest {
        signIn()
        seedElevationCredential("admin", "s3cret")
        seedElevationCredential("other-admin", "s3cret")
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Problem(403, ProblemCodes.ELEVATION_ACCOUNT_NOT_ADMINISTRATOR, null) }

        repository.elevateHost("nativeServiceAction", "1234", providerReturning("admin", "s3cret"))

        assertNull(vault.record(VaultKind.Elevation, server, "admin"))
        assertNotNull(vault.record(VaultKind.Elevation, server, "other-admin"))
    }

    @Test
    fun `the password is zeroed once the request has been sent`() = runTest {
        signIn()
        val password = "s3cret".toCharArray()
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(elevated = true, expiresAtMillis = null)) }

        repository.elevateHost("nativeServiceAction", "1234", ElevationAnswerProvider { _, _, _ -> ElevationAnswer("admin", password) })

        assertTrue("the submitted password must not survive the call", password.all { it == '\u0000' })
    }

    @Test
    fun `the account the user typed is the one that is submitted`() = runTest {
        signIn()
        seedElevationCredential("stale-admin", "s3cret")
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(elevated = true, expiresAtMillis = null)) }

        repository.elevateHost("nativeServiceAction", "1234", providerReturning("typed-admin", "s3cret"))

        assertEquals(listOf<String?>("typed-admin"), gateway.elevationAccounts)
    }

    @Test
    fun `two protected targets always reach the server with their exact capability and target`() = runTest {
        signIn()
        val seen = mutableListOf<Pair<String, String>>()
        gateway.onElevation = { _, _, capability, target, _, _ ->
            seen += capability to target
            ApiResult.Success(ElevationGrant(true, null))
        }
        val provider = providerReturning("admin", "test")
        repository.elevateHost("read", "/a", provider)
        repository.elevateHost("write", "/b", provider)
        assertEquals(listOf("read" to "/a", "write" to "/b"), seen)
    }

    @Test
    fun `grant endpoint can renew once and accept a reply to its new attempt`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("access-2", "refresh-2", null, null)) }
        gateway.onElevation = { _, token, _, _, _, _ ->
            if (token == "access-2") ApiResult.Success(ElevationGrant(true, null))
            else ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
        }
        var calls = 0
        val result = repository.withElevation("write", "host", providerReturning("admin", "test")) { _, token ->
            calls++
            if (calls == 1) ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
            else ApiResult.Success(token == "access-2")
        }
        assertEquals(true, (result as ApiResult.Success).value)
        assertEquals(2, gateway.elevationCount)
        assertEquals(2, calls)
    }

    @Test
    fun `a 401 on the authorized retry cannot replay a write under a new token`() = runTest {
        signIn()
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("access-2", "refresh-2", null, null)) }
        var calls = 0
        val result = repository.withElevation<Unit>("write", "host", providerReturning("admin", "test")) { _, _ ->
            when (++calls) {
                1 -> ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
                2 -> ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
                else -> ApiResult.Success(Unit)
            }
        }
        assertEquals(2, calls)
        assertEquals(ProblemCodes.ELEVATION_REQUIRED, (result as ApiResult.Problem).code)
        assertEquals(1, gateway.elevationCount)
    }

    private suspend fun rotate() {
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("access-2", "refresh-2", null, null)) }
        assertTrue(session.renew() is ApiResult.Success)
    }

    @Test
    fun `late host grant cannot retry with a different token or change defaults`() = runTest {
        signIn()
        seedElevationCredential("admin", "saved")
        val owner = session.state.value as SessionState.Active
        val defaults = memory.capture(owner) { session.state.value as? SessionState.Active }
        val original = defaults.administrator
        gateway.onElevation = { _, _, _, _, _, _ ->
            rotate()
            ApiResult.Success(ElevationGrant(true, null))
        }
        var attempts = 0
        val result = repository.withElevation<Unit>("write", "host", providerReturning("admin", "test")) { _, _ ->
            attempts++
            ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
        }
        assertEquals(1, attempts)
        assertEquals(ProblemCodes.ELEVATION_REQUIRED, (result as ApiResult.Problem).code)
        assertEquals(original, defaults.administrator)
        assertNotNull(vault.record(VaultKind.Elevation, server, "admin"))
    }

    @Test
    fun `late automatic grant is not carried to the refreshed login token`() = runTest {
        signIn()
        gateway.onElevation = { _, _, _, _, _, _ ->
            rotate()
            ApiResult.Success(ElevationGrant(true, null))
        }
        assertEquals(ElevationOutcome.Rejected(ProblemCodes.ELEVATION_REQUIRED, false),
            repository.elevateHost("write", "host", ElevationAnswerProvider { _, _, _ -> error("Unexpected prompt") },
                tryAutomatic = true))
    }

    @Test
    fun `late file grant cannot retry with a different token`() = runTest {
        signIn()
        gateway.onFileElevation = { _, _, _, _, _, _, _, _ ->
            rotate()
            ApiResult.Success(app.relaxkonos.mobile.core.net.FileElevationGrant(true, true, null))
        }
        var attempts = 0
        val result = repository.withPathElevation<Unit>("/a", "read", provider = providerReturning("admin", "test")) { _, _ ->
            attempts++
            ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
        }
        assertEquals(1, attempts)
        assertEquals(ProblemCodes.ELEVATION_REQUIRED, (result as ApiResult.Problem).code)
    }

    @Test
    fun `file elevation uses the file entry point and the granted path`() = runTest {
        signIn()
        var requestedPath: String? = null
        var requestedCapability: String? = null
        gateway.onFileElevation = { _, _, path, capability, _, _, includeDescendants, _ ->
            requestedPath = path
            requestedCapability = capability
            assertEquals(true, includeDescendants)
            ApiResult.Success(app.relaxkonos.mobile.core.net.FileElevationGrant(requiresElevation = true, elevated = true, expiresAtMillis = null))
        }

        val outcome = repository.elevatePath(
            path = "/etc/nginx",
            capability = "delete",
            relatedPaths = emptyList(),
            includeDescendants = true,
            provider = providerReturning("admin", "s3cret"),
        )

        assertTrue(outcome is ElevationOutcome.Granted)
        assertEquals("/etc/nginx", requestedPath)
        assertEquals("delete", requestedCapability)
    }

    @Test
    fun `path elevation retries the file call once`() = runTest {
        signIn()
        gateway.onFileElevation = { _, _, _, _, _, _, _, _ ->
            ApiResult.Success(app.relaxkonos.mobile.core.net.FileElevationGrant(requiresElevation = true, elevated = true, expiresAtMillis = null))
        }
        var attempts = 0

        val result = repository.withPathElevation<String>(
            path = "/etc/nginx",
            capability = "delete",
            provider = providerReturning("admin", "s3cret"),
        ) { _, _ ->
            attempts++
            if (attempts == 1) {
                ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
            } else {
                ApiResult.Success("gone")
            }
        }

        assertTrue(result is ApiResult.Success)
        assertEquals(2, attempts)
    }
}
