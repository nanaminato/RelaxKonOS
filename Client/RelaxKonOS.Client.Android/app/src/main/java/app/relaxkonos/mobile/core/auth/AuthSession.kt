package app.relaxkonos.mobile.core.auth

import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.AuthTokens
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.core.net.LoginSession
import app.relaxkonos.mobile.core.net.ProblemCodes
import app.relaxkonos.mobile.core.net.RelaxKonGateway
import app.relaxkonos.mobile.core.net.isSessionExpired
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentity
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import androidx.fragment.app.FragmentActivity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** What the shell is currently showing. */
sealed interface SessionState {
    data object SignedOut : SessionState

    data object Authenticating : SessionState

    data class Active(
        val serviceId: String,
        val effectiveBaseUrl: String,
        val userName: String,
        val workspaceName: String,
        val capabilities: Set<String>,
        val serverPlatform: String,
        /**
         * Whether this identity may run ordinary operations on the host, as the login response stated
         * it. Screens read it to say so up front; the server still refuses on its own.
         */
        val executionEligibility: ExecutionEligibility,
        val privilegedOperations: Boolean = false,
        val userId: String,
        val workspaceId: String,
        val deviceId: String,
        /** Distinguishes new logins even when StateFlow conflates their intermediate Authenticating state. */
        val sessionInstanceId: String = java.util.UUID.randomUUID().toString(),
        val controller: Boolean = false,
    ) : SessionState
}

/**
 * Access and refresh tokens held in memory only.
 *
 * The design keeps refresh tokens out of storage on every platform (`Product.Design.md`
 * §5.1), which also means a process death simply requires the user to log in again — with the vault
 * that is one fingerprint.
 */
class TokenStore {
    @Volatile
    private var tokens: AuthTokens? = null

    internal fun snapshot(): AuthTokens? = tokens

    val accessToken: String? get() = tokens?.accessToken

    val refreshToken: String? get() = tokens?.refreshToken

    fun update(value: AuthTokens?) {
        tokens = value
    }

    fun clear() {
        tokens = null
    }
}

/**
 * Owns the authentication state machine described in `Shell.Design.md` §4.2:
 *
 * - a 401 triggers exactly one silent refresh followed by exactly one retry;
 * - a refresh the server explicitly rejects clears the session but never the saved credentials;
 * - a transport failure changes nothing at all.
 */
class AuthSession(
    private val gateway: RelaxKonGateway,
    private val tokenStore: TokenStore = TokenStore(),
    private val ownerDevices: OwnerDeviceAuthenticationService? = null,
) {
    private val stateFlow = MutableStateFlow<SessionState>(SessionState.SignedOut)
    private val refreshMutex = Mutex()

    val state: StateFlow<SessionState> = stateFlow.asStateFlow()

    /** Stable identity of the active or most recent session. Used for profiles and credential AAD. */
    var serviceId: String? = null
        private set

    /** Current HTTP address. A managed tunnel may replace this without changing [serviceId]. */
    var effectiveBaseUrl: String? = null
        private set

    private var connectionIdentity: ServerConnectionIdentity? = null

    val accessToken: String? get() = tokenStore.accessToken

    /**
     * Authenticates with the server, runs [afterSuccessfulLogin] while the sign-in UI is still
     * present, then exposes the authenticated shell.
     *
     * Saving a biometric-protected password invokes an Android system prompt. If the active session
     * were published first, Compose would remove the login screen before that prompt could be shown.
     * Keeping this sequencing in the session state machine makes the prompt deterministic instead of
     * relying on a ViewModel that happens to outlive a composable.
     */
    suspend fun login(
        connection: ServerConnectionIdentity,
        identifier: String,
        password: CharArray,
        afterSuccessfulLogin: suspend () -> Unit,
    ): ApiResult<LoginSession> = authenticate(connection, afterSuccessfulLogin) {
        gateway.login(connection.effectiveBaseUrl, identifier, password)
    }

    /** Signs in through an enrolled Android owner-device key instead of an OS account password. */
    suspend fun loginWithOwnerDevice(
        connection: ServerConnectionIdentity,
        activity: FragmentActivity,
    ): ApiResult<LoginSession> {
        val devices = ownerDevices ?: return ApiResult.Transport("Owner-device authentication is unavailable.")
        return authenticate(connection, {}) { devices.signIn(connection, activity) }
    }

    // Login attempts need an identity before Active exists. Never hold this monitor across I/O or UI.
    private var generation = Any()

    private fun changed() = ApiResult.Transport("The session changed during the operation.")

    private suspend fun authenticate(
        connection: ServerConnectionIdentity,
        afterSuccessfulLogin: suspend () -> Unit,
        signIn: suspend () -> ApiResult<LoginSession>,
    ): ApiResult<LoginSession> {
        val attempt = Any()
        synchronized(this) {
            generation = attempt
            tokenStore.clear()
            stateFlow.value = SessionState.Authenticating
        }
        try {
            val result = signIn()
            currentCoroutineContext().ensureActive()
            if (synchronized(this) { generation !== attempt }) return changed()
            if (result is ApiResult.Success) {
                // Credential storage is auxiliary. Preserve a successful login on local I/O failure.
                try {
                    afterSuccessfulLogin()
                } catch (error: CancellationException) {
                    throw error
                } catch (error: Exception) {
                    currentCoroutineContext().ensureActive()
                    synchronized(this) {
                        if (generation === attempt) adopt(connection, result.value)
                    }
                    throw error
                }
                currentCoroutineContext().ensureActive()
                synchronized(this) {
                    if (generation !== attempt) return changed()
                    adopt(connection, result.value)
                }
            }
            return result
        } finally {
            synchronized(this) {
                if (generation === attempt && stateFlow.value === SessionState.Authenticating) clearSession()
            }
        }
    }

    private class Request(val owner: Any, val url: String, val tokens: AuthTokens)

    @Synchronized
    private fun request(): Request? {
        val active = stateFlow.value as? SessionState.Active ?: return null
        return Request(generation, active.effectiveBaseUrl, tokenStore.snapshot() ?: return null)
    }

    /** Refresh only the current login. Waiting callers can reuse a rotation within this login. */
    suspend fun renew(expectedAccessToken: String? = accessToken): ApiResult<AuthTokens> {
        val current = request() ?: return changed()
        if (current.tokens.accessToken != expectedAccessToken) return changed()
        return renew(current)
    }

    private suspend fun renew(original: Request): ApiResult<AuthTokens> = refreshMutex.withLock {
        val held = request()?.takeIf { it.owner === original.owner } ?: return@withLock changed()
        if (held.tokens !== original.tokens) return@withLock ApiResult.Success(held.tokens)
        val result = gateway.refresh(held.url, held.tokens.refreshToken)
        synchronized(this) {
            if (generation !== held.owner || tokenStore.snapshot() !== held.tokens) return@withLock changed()
            when (result) {
                is ApiResult.Success -> tokenStore.update(result.value)
                is ApiResult.Problem -> clearSession()
                is ApiResult.Transport -> Unit
            }
            result
        }
    }

    /** Hub handshakes must not start with a token that is about to expire. */
    suspend fun connectionToken(): ApiResult<String> {
        val current = request() ?: return ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
        val held = current.tokens
        val expiresAt = held.accessTokenExpiresAtMillis
        if (expiresAt == null || expiresAt > System.currentTimeMillis() + 30_000) return ApiResult.Success(held.accessToken)
        return when (val renewed = renew(current)) {
            is ApiResult.Success -> ApiResult.Success(renewed.value.accessToken)
            is ApiResult.Problem -> renewed
            is ApiResult.Transport -> renewed
        }
    }

    /**
     * Runs [call] with the current access token, applying the single-retry rule.
     *
     * The token identifies the actual attempt, including after a refresh. A new `jti` invalidates
     * host grants from the previous attempt (design §4.3).
     */
    suspend fun <T> authenticated(call: suspend (serverUrl: String, accessToken: String) -> ApiResult<T>): ApiResult<T> {
        val original = request() ?: return if (effectiveBaseUrl == null)
            ApiResult.Transport("No server has been selected.")
        else ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)

        val first = call(original.url, original.tokens.accessToken)
        if (synchronized(this) { generation !== original.owner }) return changed()
        if (first !is ApiResult.Problem || !first.isSessionExpired()) return first
        return when (val renewed = renew(original)) {
            is ApiResult.Success -> {
                // A verified tunnel may have rebound in this login. A replacement login cannot inherit the retry.
                val retry = request()?.takeIf { it.owner === original.owner } ?: return changed()
                val result = call(retry.url, retry.tokens.accessToken)
                if (synchronized(this) { generation === original.owner }) result else changed()
            }
            is ApiResult.Problem -> ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, renewed.traceId)
            is ApiResult.Transport -> renewed
        }
    }

    /** Revoke the original refresh token. A newer login retains its own tokens and workspace. */
    suspend fun logout() {
        val original = synchronized(this) {
            request() ?: run {
                clearSession()
                return
            }
        }
        try {
            gateway.logout(original.url, original.tokens.accessToken, original.tokens.refreshToken)
        } finally {
            synchronized(this) {
                if (generation === original.owner) clearSession()
            }
        }
    }

    /** Drops the session without touching the server, e.g. after a rejected refresh. */
    @Synchronized
    fun clearSession() {
        generation = Any()
        tokenStore.clear()
        stateFlow.value = SessionState.SignedOut
    }

    /** Updates only the transport address after a verified tunnel rebind. */
    @Synchronized
    fun updateConnection(connection: ServerConnectionIdentity) {
        val previous = connectionIdentity ?: throw IllegalStateException("No server has been selected.")
        require(ServerConnectionIdentityRules.preservesIdentity(previous, connection)) {
            "A transport rebind must not change the service identity."
        }
        connectionIdentity = connection
        effectiveBaseUrl = connection.effectiveBaseUrl
        val active = stateFlow.value as? SessionState.Active
        if (active != null) stateFlow.value = active.copy(effectiveBaseUrl = connection.effectiveBaseUrl)
    }

    private fun adopt(connection: ServerConnectionIdentity, session: LoginSession) {
        connectionIdentity = connection
        serviceId = connection.serviceId
        effectiveBaseUrl = connection.effectiveBaseUrl
        tokenStore.update(session.tokens)
        stateFlow.value = SessionState.Active(
            serviceId = connection.serviceId,
            effectiveBaseUrl = connection.effectiveBaseUrl,
            userName = session.userName,
            workspaceName = session.workspaceName,
            userId = session.userId,
            deviceId = session.deviceId,
            workspaceId = session.workspaceId,
            capabilities = session.server.capabilities,
            serverPlatform = session.server.platform,
            executionEligibility = session.executionEligibility,
            privilegedOperations = session.server.privilegedOperations,
            controller = session.controller,
        )
    }
}
