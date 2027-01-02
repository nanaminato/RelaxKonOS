package app.relaxkonos.mobile.core.auth

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.AuthTokens
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.core.net.ExecutionEligibilityReasons
import app.relaxkonos.mobile.core.net.LoginSession
import app.relaxkonos.mobile.core.net.ProblemCodes
import app.relaxkonos.mobile.core.net.ServerDescriptor
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.async
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.runCurrent
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * The authentication state machine of `Shell.Design.md` §4.2: a 401 refreshes exactly
 * once and retries exactly once, a refresh the server rejects clears the session, and a transport
 * failure changes nothing.
 */
class AuthSessionTest {
    @OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
    @Test fun `same account relogin remains observable when authenticating is conflated`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        val observed = mutableListOf<SessionState.Active>()
        backgroundScope.launch { session.state.collect { if (it is SessionState.Active) observed.add(it) } }
        runCurrent()
        session.login(direct(), "review", "test".toCharArray()) {}
        runCurrent()
        session.login(direct(), "review", "test".toCharArray()) {}
        runCurrent()
        assertEquals(2, observed.size)
        assertTrue(observed[0].sessionInstanceId != observed[1].sessionInstanceId)
        assertEquals(observed[1].sessionInstanceId, observed[1].copy(effectiveBaseUrl = "https://changed.invalid").sessionInstanceId)
    }
    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)
    private val server = "https://relaxkonos.local:5090"

    private fun direct(url: String = server) = ServerConnectionIdentityRules.direct(url)

    @Test
    fun `terminal handshake renews a token near expiry before using it`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().copy(
            tokens = AuthTokens("old", "refresh-1", System.currentTimeMillis() + 5_000, null),
        )) }
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("fresh", "refresh-2", null, null)) }
        session.login(direct(), "nana", "pw".toCharArray()) {}

        assertEquals(ApiResult.Success("fresh"), session.connectionToken())
        assertEquals(1, gateway.refreshCount)
    }

    @Test
    fun `valid connection token is used without refreshing`() = runTest {
        signIn()
        assertEquals(ApiResult.Success("access-1"), session.connectionToken())
        assertEquals(0, gateway.refreshCount)
    }

    @Test
    fun `concurrent REST and terminal expiry share one rotated token pair`() = runTest {
        signIn()
        val refreshStarted = CompletableDeferred<Unit>()
        val finishRefresh = CompletableDeferred<Unit>()
        gateway.onRefresh = { _, token ->
            assertEquals("refresh-1", token)
            refreshStarted.complete(Unit)
            finishRefresh.await()
            ApiResult.Success(AuthTokens("access-2", "refresh-2", null, null))
        }
        val first = async { session.renew("access-1") }
        refreshStarted.await()
        val second = async { session.renew("access-1") }
        finishRefresh.complete(Unit)
        assertEquals(first.await(), second.await())
        assertEquals(1, gateway.refreshCount)
        assertEquals("access-2", session.accessToken)
    }

    @Test
    fun `late refresh response cannot revive a signed out session`() = runTest {
        signIn()
        val started = CompletableDeferred<Unit>()
        val finished = CompletableDeferred<Unit>()
        gateway.onRefresh = { _, _ ->
            started.complete(Unit)
            finished.await()
            ApiResult.Success(AuthTokens("late", "late-refresh", null, null))
        }
        val renewal = async { session.renew() }
        started.await()
        session.clearSession()
        finished.complete(Unit)
        assertTrue(renewal.await() is ApiResult.Transport)
        assertEquals(SessionState.SignedOut, session.state.value)
        assertNull(session.accessToken)
    }

    private suspend fun signIn(accessToken: String = "access-1", refreshToken: String = "refresh-1") {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession(accessToken, refreshToken)) }
        session.login(direct(), "nana", "pw".toCharArray()) {}
    }

    @Test
    fun `a successful login activates the session`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession(capabilities = setOf("server.files", "server.metrics"))) }

        val result = session.login(direct(), "nana", "pw".toCharArray()) {}

        assertTrue(result is ApiResult.Success)
        val state = session.state.value
        assertTrue(state is SessionState.Active)
        state as SessionState.Active
        assertEquals("studio", state.workspaceName)
        assertEquals("nana", state.userName)
        assertEquals("linux", state.serverPlatform)
        assertEquals(setOf("server.files", "server.metrics"), state.capabilities)
        assertEquals(server, session.serviceId)
        assertEquals(server, session.effectiveBaseUrl)
        assertEquals("access-1", session.accessToken)
    }

    @Test
    fun `the login eligibility reaches the active session instead of a default`() = runTest {
        // The home screen reads this off the session, so what lands there has to be the server's
        // answer: an identity the server refused that still looks usable is the whole bug.
        gateway.onLogin = { _, _, _ ->
            ApiResult.Success(
                LoginSession(
                    userName = "root",
                    workspaceName = "studio",
                    server = ServerDescriptor(platform = "linux", capabilities = setOf("server.files")),
                    tokens = AuthTokens(
                        accessToken = "access-1",
                        refreshToken = "refresh-1",
                        accessTokenExpiresAtMillis = null,
                        refreshTokenExpiresAtMillis = null,
                    ),
                    executionEligibility = ExecutionEligibility(
                        available = false,
                        reason = ExecutionEligibilityReasons.RESERVED_IDENTITY,
                        privilegedFilesAvailable = true,
                    ),
                 userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"),
            )
        }

        val result = session.login(direct(), "root", "pw".toCharArray()) {}

        assertTrue(result is ApiResult.Success)
        val state = session.state.value
        assertTrue(state is SessionState.Active)
        state as SessionState.Active
        assertFalse(state.executionEligibility.available)
        assertTrue(state.executionEligibility.privilegedFilesAvailable)
        assertEquals(ExecutionEligibilityReasons.RESERVED_IDENTITY, state.executionEligibility.reason)
    }

    @Test
    fun `a session the server said nothing about reads as usable`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }

        session.login(direct(), "nana", "pw".toCharArray()) {}

        val state = session.state.value as SessionState.Active
        assertTrue(state.executionEligibility.available)
        assertNull(state.executionEligibility.reason)
    }

    @Test
    fun `post-login credential work finishes before the shell becomes active`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        var stateDuringCredentialSave: SessionState? = null

        val result = session.login(direct(), "nana", "pw".toCharArray()) {
            stateDuringCredentialSave = session.state.value
        }

        assertTrue(result is ApiResult.Success)
        assertEquals(SessionState.Authenticating, stateDuringCredentialSave)
        assertTrue(session.state.value is SessionState.Active)
    }

    @Test
    fun `a failed post-login credential step still activates the server session`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }

        val failure = runCatching {
            session.login(direct(), "nana", "pw".toCharArray()) {
                error("The local profile storage failed.")
            }
        }.exceptionOrNull()

        assertTrue(failure is IllegalStateException)
        assertTrue(session.state.value is SessionState.Active)
        assertEquals("access-1", session.accessToken)
    }

    @Test
    fun `a cancelled post-login step does not revive a session`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }

        val failure = runCatching {
            session.login(direct(), "nana", "pw".toCharArray()) {
                throw CancellationException("The sign-in screen left composition.")
            }
        }.exceptionOrNull()

        assertTrue(failure is CancellationException)
        assertEquals(SessionState.SignedOut, session.state.value)
        assertNull(session.accessToken)
    }

    @Test
    fun `the server address is normalised before it is stored`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }

        session.login(direct("  https://host:5090/  "), "nana", "pw".toCharArray()) {}

        assertEquals("https://host:5090", session.serviceId)
        assertEquals("https://host:5090", session.effectiveBaseUrl)
    }

    @Test
    fun `a rejected login leaves the session signed out`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Problem(401, ProblemCodes.INVALID_CREDENTIAL, null) }

        val result = session.login(direct(), "nana", "pw".toCharArray()) {}

        assertTrue(result is ApiResult.Problem)
        assertEquals(SessionState.SignedOut, session.state.value)
        assertNull(session.accessToken)
    }

    @Test
    fun `a transport failure at login is not treated as a rejected credential`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Transport("timeout") }

        val result = session.login(direct(), "nana", "pw".toCharArray()) {}

        assertTrue(result is ApiResult.Transport)
        assertEquals(SessionState.SignedOut, session.state.value)
    }

    /**
     * The only thing that may touch a stored credential after a sign-in attempt is the step that runs
     * when the server accepted it. A rejected sign-in must therefore never reach that step
     * (`LoginCredentials.Design.md` §7.3).
     */
    @Test
    fun `a failed sign-in never runs the post-login credential step`() = runTest {
        var credentialStepRan = false
        gateway.onLogin = { _, _, _ -> ApiResult.Problem(401, ProblemCodes.INVALID_CREDENTIAL, null) }

        session.login(direct(), "nana", "pw".toCharArray()) { credentialStepRan = true }

        assertFalse(credentialStepRan)
    }

    @Test
    fun `a transport failure never runs the post-login credential step`() = runTest {
        var credentialStepRan = false
        gateway.onLogin = { _, _, _ -> ApiResult.Transport("timeout") }

        session.login(direct(), "nana", "pw".toCharArray()) { credentialStepRan = true }

        assertFalse(credentialStepRan)
    }

    @Test
    fun `a 401 triggers exactly one refresh followed by one retry`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("access-2", "refresh-2", null, null)) }
        val tokensSeen = mutableListOf<String>()

        val result = session.authenticated { _, token ->
            tokensSeen += token
            if (token == "access-1") {
                ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
            } else {
                ApiResult.Success("ok")
            }
        }

        assertTrue(result is ApiResult.Success)
        assertEquals(listOf("access-1", "access-2"), tokensSeen)
        assertEquals(1, gateway.refreshCount)
        assertEquals("access-2", session.accessToken)
        assertTrue(session.state.value is SessionState.Active)
    }

    @Test
    fun `a successful call never refreshes`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ -> error("refresh must not be called") }

        val result = session.authenticated { _, _ -> ApiResult.Success("ok") }

        assertTrue(result is ApiResult.Success)
        assertEquals(0, gateway.refreshCount)
    }

    @Test
    fun `a repeated 401 does not cause a second refresh`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("access-2", "refresh-2", null, null)) }
        var calls = 0

        val result = session.authenticated<String> { _, _ ->
            calls++
            ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
        }

        assertTrue(result is ApiResult.Problem)
        assertEquals(2, calls)
        assertEquals(1, gateway.refreshCount)
    }

    @Test
    fun `a refresh the server rejects clears the session`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ -> ApiResult.Problem(401, "refresh-token-invalid", null) }

        val result = session.authenticated<String> { _, _ -> ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null) }

        assertTrue(result is ApiResult.Problem)
        assertEquals(SessionState.SignedOut, session.state.value)
        assertNull(session.accessToken)
        // The address survives so the next sign-in can pre-fill it.
        assertEquals(server, session.serviceId)
    }

    @Test
    fun `a transport failure while refreshing changes nothing`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ -> ApiResult.Transport("timeout") }

        val result = session.authenticated<String> { _, _ -> ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null) }

        assertTrue(result is ApiResult.Transport)
        assertTrue(session.state.value is SessionState.Active)
        assertEquals("access-1", session.accessToken)
    }

    @Test
    fun `a call without a selected server never reaches the gateway`() = runTest {
        gateway.onListDirectory = { _, _, _ -> error("the gateway must not be called") }

        val result = session.authenticated<String> { _, _ -> error("the call must not run") }

        assertTrue(result is ApiResult.Transport)
    }

    @Test
    fun `a call without an access token reports an expired session`() = runTest {
        signIn()
        session.clearSession()

        val result = session.authenticated<String> { _, _ -> error("the call must not run") }

        assertTrue(result is ApiResult.Problem)
        assertEquals(401, (result as ApiResult.Problem).status)
    }

    @Test
    fun `logout revokes the refresh token and clears the session`() = runTest {
        signIn()
        var revoked: Pair<String, String>? = null
        gateway.onLogout = { _, accessToken, refreshToken ->
            revoked = accessToken to refreshToken
            ApiResult.Success(Unit)
        }

        session.logout()

        assertEquals("access-1" to "refresh-1", revoked)
        assertEquals(1, gateway.logoutCount)
        assertEquals(SessionState.SignedOut, session.state.value)
        assertNull(session.accessToken)
    }

    @Test
    fun `logout without a session does not call the gateway`() = runTest {
        gateway.onLogout = { _, _, _ -> error("logout must not be called") }

        session.logout()

        assertEquals(0, gateway.logoutCount)
        assertEquals(SessionState.SignedOut, session.state.value)
    }

    @Test
    fun `failed remote revocation still clears local tokens for switching login`() = runTest {
        signIn()
        gateway.onLogout = { _, _, _ -> throw IllegalStateException("offline") }
        try {
            session.logout()
        } catch (_: IllegalStateException) {
            // The caller may proceed to the next login even when revocation could not complete.
        }
        assertEquals(SessionState.SignedOut, session.state.value)
        assertNull(session.accessToken)
    }

    @Test
    fun `switching replaces the server account tokens and capabilities`() = runTest {
        signIn()
        gateway.onLogout = { _, _, _ -> ApiResult.Success(Unit) }
        session.logout()
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().copy(
            userName = "other", tokens = AuthTokens("other-access", "other-refresh", null, null),
            server = ServerDescriptor("windows", setOf("files")),
        )) }
        session.login(direct("https://other:5090"), "other", "pw".toCharArray()) {}
        val active = session.state.value as SessionState.Active
        assertEquals("https://other:5090", active.serviceId)
        assertEquals("other", active.userName)
        assertEquals(setOf("files"), active.capabilities)
        assertEquals("other-access", session.accessToken)
        assertEquals(1, gateway.logoutCount)
    }

    @Test
    fun `managed tunnel rebind changes request address without changing service identity`() = runTest {
        val installationId = "rki-0123456789abcdef0123456789abcdef"
        val first = ServerConnectionIdentityRules.managedTunnel(installationId, "http://127.0.0.1:51000")
        val rebound = ServerConnectionIdentityRules.managedTunnel(installationId, "http://127.0.0.1:52345")
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(first, "nana", "pw".toCharArray()) {}

        session.updateConnection(rebound)
        var requestUrl: String? = null
        session.authenticated { url, _ ->
            requestUrl = url
            ApiResult.Success(Unit)
        }

        assertEquals(installationId, session.serviceId)
        assertEquals("http://127.0.0.1:52345", session.effectiveBaseUrl)
        assertEquals("http://127.0.0.1:52345", requestUrl)
        val active = session.state.value as SessionState.Active
        assertEquals(installationId, active.serviceId)
        assertEquals("http://127.0.0.1:52345", active.effectiveBaseUrl)
    }

    @Test
    fun `managed tunnel rebind refuses another installation identity`() = runTest {
        val first = ServerConnectionIdentityRules.managedTunnel(
            "rki-0123456789abcdef0123456789abcdef",
            "http://127.0.0.1:51000",
        )
        val another = ServerConnectionIdentityRules.managedTunnel(
            "rki-fedcba9876543210fedcba9876543210",
            "http://127.0.0.1:52345",
        )
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(first, "nana", "pw".toCharArray()) {}

        val failure = runCatching { session.updateConnection(another) }.exceptionOrNull()

        assertTrue(failure is IllegalArgumentException)
        assertEquals(first.serviceId, session.serviceId)
        assertEquals(first.effectiveBaseUrl, session.effectiveBaseUrl)
    }

    @Test fun `a delayed unauthorized request is never retried on a different server`() = runTest {
        signIn()
        val seen = mutableListOf<String>()
        val result = session.authenticated<Unit> { url, _ ->
            seen += url
            if (seen.size == 1) {
                gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession("new", "other")) }
                session.login(direct("https://other.example"), "nana", "pw".toCharArray()) {}
                ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
            } else ApiResult.Success(Unit)
        }
        assertEquals(1, seen.size)
        assertTrue(result is ApiResult.Transport)
        assertEquals("new", session.accessToken)
        assertEquals(0, gateway.refreshCount)
    }

    @Test fun `same account sign in discards a previous successful response even with identical tokens`() = runTest {
        signIn()
        val result = session.authenticated { _, _ ->
            signIn()
            ApiResult.Success("previous workspace")
        }
        assertTrue(result is ApiResult.Transport)
        assertTrue(session.state.value is SessionState.Active)
    }

    @Test fun `refresh completing after another login cannot clear the replacement session`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ ->
            signIn("replacement", "refresh-1")
            ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
        }
        assertTrue(session.renew() is ApiResult.Transport)
        assertEquals("replacement", session.accessToken)
    }

    @Test fun `a delayed logout cannot clear a newer login`() = runTest {
        signIn()
        gateway.onLogout = { _, _, _ ->
            signIn("new", "other")
            ApiResult.Success(Unit)
        }
        session.logout()
        assertEquals("new", session.accessToken)
    }

    @Test fun `post login completion cannot restore an older login`() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession("old", "old-refresh")) }
        val result = session.login(direct(), "nana", "pw".toCharArray()) {
            signIn("new", "other")
        }
        assertEquals("new", session.accessToken)
        assertTrue(result is ApiResult.Transport)
    }

    @Test fun `clearing a pending login prevents its credential callback and adoption`() = runTest {
        gateway.onLogin = { _, _, _ ->
            session.clearSession()
            ApiResult.Success(loginSession())
        }
        var saved = false
        val result = session.login(direct(), "nana", "pw".toCharArray()) { saved = true }
        assertFalse(saved)
        assertTrue(result is ApiResult.Transport)
        assertNull(session.accessToken)
        assertEquals(SessionState.SignedOut, session.state.value)
    }

    @Test fun `verified tunnel rebind carries one retry in the same login`() = runTest {
        val installation = "rki-0123456789abcdef0123456789abcdef"
        val first = ServerConnectionIdentityRules.managedTunnel(installation, "http://127.0.0.1:51000")
        val rebound = ServerConnectionIdentityRules.managedTunnel(installation, "http://127.0.0.1:52345")
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(first, "nana", "pw".toCharArray()) {}
        gateway.onRefresh = { _, _ ->
            session.updateConnection(rebound)
            ApiResult.Success(AuthTokens("access-2", "refresh-2", null, null))
        }
        val seen = mutableListOf<String>()
        val result = session.authenticated { url, token ->
            seen += url
            if (seen.size == 1) ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
            else ApiResult.Success(token)
        }
        assertEquals(listOf(first.effectiveBaseUrl, rebound.effectiveBaseUrl), seen)
        assertEquals(ApiResult.Success("access-2"), result)
        assertEquals(1, gateway.refreshCount)
    }

    @Test fun `a login change while the retry is in flight discards its response`() = runTest {
        signIn()
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("renewed", "refresh-2", null, null)) }
        val result = session.authenticated { _, token ->
            if (token == "renewed") {
                signIn("new", "fresh")
                ApiResult.Success("old response")
            } else ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
        }
        assertTrue(result is ApiResult.Transport)
        assertEquals("new", session.accessToken)
        assertEquals(1, gateway.refreshCount)
    }

    @Test fun `waiting refresh cannot borrow the new login token pair`() = runTest {
        signIn()
        val started = CompletableDeferred<Unit>()
        val release = CompletableDeferred<Unit>()
        gateway.onRefresh = { _, _ ->
            started.complete(Unit)
            release.await()
            ApiResult.Success(AuthTokens("old", "late", null, null))
        }
        val first = async { session.renew() }
        started.await()
        val waiting = async(start = kotlinx.coroutines.CoroutineStart.UNDISPATCHED) { session.renew() }
        signIn("new", "fresh")
        release.complete(Unit)
        assertTrue(first.await() is ApiResult.Transport)
        assertTrue(waiting.await() is ApiResult.Transport)
        assertEquals("new", session.accessToken)
        assertEquals(1, gateway.refreshCount)
    }
}
