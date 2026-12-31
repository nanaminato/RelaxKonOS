package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.ProblemCodes
import app.relaxkonos.mobile.core.net.RelaxKonGateway
import app.relaxkonos.mobile.security.CredentialVault
import app.relaxkonos.mobile.security.VaultKind
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CancellableContinuation
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * An administrator credential supplied by the user: the account they chose and the password they
 * entered or unlocked.
 *
 * The account travels with the password because they are one answer. Resolving the account separately
 * would misreport the account as soon as the user edits the prefilled name in the dialog.
 *
 * [password] is a mutable sequence and is zeroed by whoever finishes with it.
 */
class ElevationAnswer(val account: String, val password: CharArray)

/** Asks the user for an administrator answer for one exact capability and target. */
fun interface ElevationAnswerProvider {
    suspend fun answer(owner: SessionState.Active, capability: String, target: String): ElevationAnswer?

    companion object {
        /**
         * The answer for a request nobody made.
         *
         * `null` is the same answer the dialog gives when the user closes it, and the elevation
         * repository turns it into the server's original refusal: nothing is sent, nothing is granted
         * and no stored credential is touched. It exists for calls the user did not ask for a privilege
         * with — an image preview that follows a tap, for instance — so that those can report "this
         * needs authorization" instead of raising a password prompt on their own (design §5.3.8).
         */
        val Declines = ElevationAnswerProvider { _, _, _ -> null }
    }
}

/** Result of one elevation attempt. */
sealed interface ElevationOutcome {
    data class Granted(val expiresAtMillis: Long?) : ElevationOutcome

    /** The user declined the prompt. Nothing was sent and nothing was discarded. */
    data object Cancelled : ElevationOutcome

    /**
     * The server refused. [credentialDiscarded] reports whether a stored administrator password was
     * dropped as a consequence (design §5.8.2: any rejection discards it).
     */
    data class Rejected(val code: String, val credentialDiscarded: Boolean) : ElevationOutcome

    /** No verdict was produced, so the stored credential is kept. */
    data class Transport(val detail: String?) : ElevationOutcome
}

/** What the elevation dialog must display, and what the user must resolve. */
// Object identity distinguishes repeated requests for the same target, including in Compose.
internal class ElevationPrompt(
    val owner: SessionState.Active,
    val capability: String,
    val target: String,
    val savedAdministratorAccount: String?,
)

/**
 * Bridges "the repository needs an administrator password" and "the user is looking at a dialog".
 *
 * A screen renders [request] as a modal dialog; the dialog answers through [supply] or [cancel].
 * Nothing is ever answered automatically, which keeps "no silent elevation" structural rather than
 * conventional (`Shell.Design.md` §5.3.8).
 */
internal class ElevationCoordinator(private val session: AuthSession, scope: CoroutineScope) {
    private val requestFlow = MutableStateFlow<ElevationPrompt?>(null)
    val request: StateFlow<ElevationPrompt?> = requestFlow.asStateFlow()
    val sessionState get() = session.state
    private var pending: CancellableContinuation<ElevationAnswer?>? = null

    init {
        scope.launch(start = CoroutineStart.UNDISPATCHED) {
            session.state.collect {
                val prompt = requestFlow.value ?: return@collect
                if (session.state.value !== prompt.owner) cancel(prompt)
            }
        }
    }

    suspend fun request(
        owner: SessionState.Active, capability: String, target: String, savedAdministratorAccount: String?,
    ): ElevationAnswer? = suspendCancellableCoroutine { waiter ->
        val prompt = ElevationPrompt(owner, capability, target, savedAdministratorAccount)
        var previous: CancellableContinuation<ElevationAnswer?>? = null
        val accepted = synchronized(this) {
            // A second operation cannot take the visible form or its answer.
            if (!waiter.isActive || session.state.value !== owner || requestFlow.value?.owner === owner) {
                false
            } else {
                previous = pending
                pending = waiter
                requestFlow.value = prompt
                true
            }
        }
        if (accepted) {
            waiter.invokeOnCancellation { detach(prompt) }
            previous?.resumeWith(Result.success(null))
        } else {
            waiter.resumeWith(Result.success(null))
        }
    }

    @Synchronized
    private fun detach(prompt: ElevationPrompt): CancellableContinuation<ElevationAnswer?>? {
        if (requestFlow.value !== prompt) return null
        val waiter = pending
        pending = null
        requestFlow.value = null
        return waiter
    }

    fun cancel(prompt: ElevationPrompt) {
        detach(prompt)?.resumeWith(Result.success(null))
    }

    fun supply(prompt: ElevationPrompt, answer: ElevationAnswer) {
        val waiter = detach(prompt)
        if (waiter == null || session.state.value !== prompt.owner) {
            answer.password.fill('\u0000')
            waiter?.resumeWith(Result.success(null))
            return
        }
        // Cancellation can win after resume but before the repository receives the array.
        waiter.resume(answer) { _, unused, _ -> unused?.password?.fill('\u0000') }
    }
}

/**
 * Host elevation.
 *
 * Only the server owns grants. An authorization reply applies to the login and access token
 * which made the request. No authorization state is retained between operations.
 *
 * The repository never invents a password: [ElevationAnswerProvider] is the elevation dialog, so a
 * credential can only exist because the user answered.
 */
class ElevationRepository(
    private val gateway: RelaxKonGateway,
    private val session: AuthSession,
    private val vault: CredentialVault,
    private val usageMemory: UsageMemoryStore,
) {
    /** Local to a single operation. Never retain a token on the repository or in a UI result. */
    private class GrantAttempt(val owner: SessionState.Active) {
        var submittedToken: String? = null
    }

    /** A concurrent refresh invalidates a successful reply without rejecting the credential. */
    private suspend fun <T> GrantAttempt.requestGrant(
        call: suspend (String, String) -> ApiResult<T>,
    ): ApiResult<T>? {
        val result = session.authenticated { url, token ->
            verifyOwner(owner)
            // authenticated can refresh on 401. Only its final attempt owns the reply.
            submittedToken = token
            call(url, token)
        }
        verifyOwner(owner)
        return result.takeUnless { it is ApiResult.Success && submittedToken != session.accessToken }
    }

    /** Requests a non-file host capability for one exact target. */
    suspend fun elevateHost(
        capability: String,
        target: String,
        provider: ElevationAnswerProvider,
        tryAutomatic: Boolean = false,
    ): ElevationOutcome {
        val owner = session.state.value as? SessionState.Active
            ?: return ElevationOutcome.Rejected(ProblemCodes.UNAUTHORIZED, credentialDiscarded = false)
        return elevateHost(GrantAttempt(owner), capability, target, provider, tryAutomatic)
    }

    private suspend fun elevateHost(
        attempt: GrantAttempt,
        capability: String,
        target: String,
        provider: ElevationAnswerProvider,
        tryAutomatic: Boolean,
    ): ElevationOutcome {
        val owner = attempt.owner
        val memory = usageMemory.capture(owner) { session.state.value as? SessionState.Active }
        if (tryAutomatic) {
            val automatic = attempt.requestGrant { url, token ->
                gateway.requestElevation(url, token, capability, target, null, null)
            } ?: return ElevationOutcome.Rejected(ProblemCodes.ELEVATION_REQUIRED, false)
            when (automatic) {
                is ApiResult.Success -> return if (automatic.value.elevated) {
                    ElevationOutcome.Granted(automatic.value.expiresAtMillis)
                } else ElevationOutcome.Rejected(ProblemCodes.ELEVATION_REQUIRED, false)
                is ApiResult.Transport -> return ElevationOutcome.Transport(automatic.detail)
                is ApiResult.Problem -> if (automatic.code != ProblemCodes.ELEVATION_PASSWORD_REQUIRED)
                    return ElevationOutcome.Rejected(automatic.code, false)
            }
        }
        verifyOwner(owner)
        val answer = provider.answer(owner, capability, target) ?: return ElevationOutcome.Cancelled
        val result = try {
            attempt.requestGrant { serverUrl, accessToken ->
                gateway.requestElevation(serverUrl, accessToken, capability, target, answer.password, answer.account)
            } ?: return ElevationOutcome.Rejected(ProblemCodes.ELEVATION_REQUIRED, false)
        } finally {
            answer.password.fill('\u0000')
        }
        verifyOwner(owner)
        return when (result) {
            is ApiResult.Success -> if (result.value.elevated) {
                memory.rememberAdministrator(answer.account)
                ElevationOutcome.Granted(result.value.expiresAtMillis)
            } else {
                ElevationOutcome.Rejected(ProblemCodes.ELEVATION_REQUIRED, credentialDiscarded = false)
            }

            is ApiResult.Problem -> ElevationOutcome.Rejected(
                code = result.code,
                credentialDiscarded = discardStoredCredential(owner.serviceId, answer.account),
            )

            is ApiResult.Transport -> ElevationOutcome.Transport(result.detail)
        }
    }

    /**
     * Runs [call] and, when the server answers `elevation-required`, elevates once and retries the same
     * call exactly once. There is no retry loop: a second `elevation-required` is returned to the
     * caller as-is (design §4.3).
     */
    suspend fun <T> withElevation(
        capability: String,
        target: String,
        provider: ElevationAnswerProvider,
        call: suspend (serverUrl: String, accessToken: String) -> ApiResult<T>,
    ): ApiResult<T> = withGrant(call) { attempt ->
        elevateHost(attempt, capability, target, provider, tryAutomatic = false)
    }

    private suspend fun <T> withGrant(
        call: suspend (String, String) -> ApiResult<T>,
        authorize: suspend (GrantAttempt) -> ElevationOutcome,
    ): ApiResult<T> {
        val owner = session.state.value as? SessionState.Active
            ?: return ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
        val first = session.authenticated { url, token ->
            verifyOwner(owner)
            call(url, token).also { verifyOwner(owner) }
        }
        verifyOwner(owner)
        if (first !is ApiResult.Problem || first.code != ProblemCodes.ELEVATION_REQUIRED) return first

        val attempt = GrantAttempt(owner)
        val outcome = authorize(attempt)
        verifyOwner(owner)
        return when (outcome) {
            is ElevationOutcome.Granted -> session.authenticated { url, token ->
                verifyOwner(owner)
                // A 401 may refresh the login, but it cannot replay this write on a fresh token.
                if (token != attempt.submittedToken) return@authenticated first
                attempt.submittedToken = null
                call(url, token).also { verifyOwner(owner) }
            }.also { verifyOwner(owner) }
            is ElevationOutcome.Rejected -> ApiResult.Problem(403, outcome.code, null)
            is ElevationOutcome.Transport -> ApiResult.Transport(outcome.detail)
            // Declining leaves the operation unfinished; the honest answer is the original refusal.
            ElevationOutcome.Cancelled -> first
        }
    }

    private suspend fun verifyOwner(owner: SessionState.Active) {
        currentCoroutineContext().ensureActive()
        if (session.state.value !== owner) throw CancellationException("Host elevation session changed")
    }

    /** File elevation follows the file-specific entry point rather than the host one. */
    suspend fun elevatePath(
        path: String,
        capability: String,
        relatedPaths: List<String>,
        includeDescendants: Boolean,
        provider: ElevationAnswerProvider,
    ): ElevationOutcome {
        val owner = session.state.value as? SessionState.Active
            ?: return ElevationOutcome.Rejected(ProblemCodes.UNAUTHORIZED, credentialDiscarded = false)
        return elevatePath(GrantAttempt(owner), path, capability, relatedPaths, includeDescendants, provider)
    }

    private suspend fun elevatePath(
        attempt: GrantAttempt,
        path: String,
        capability: String,
        relatedPaths: List<String>,
        includeDescendants: Boolean,
        provider: ElevationAnswerProvider,
    ): ElevationOutcome {
        val owner = attempt.owner
        val memory = usageMemory.capture(owner) { session.state.value as? SessionState.Active }
        verifyOwner(owner)
        val answer = provider.answer(owner, capability, path) ?: return ElevationOutcome.Cancelled
        val result = try {
            attempt.requestGrant { serverUrl, accessToken ->
                gateway.requestFileElevation(
                    serverUrl = serverUrl,
                    accessToken = accessToken,
                    path = path,
                    capability = capability,
                    password = answer.password,
                    relatedPaths = relatedPaths,
                    includeDescendants = includeDescendants,
                    administratorUsername = answer.account,
                )
            } ?: return ElevationOutcome.Rejected(ProblemCodes.ELEVATION_REQUIRED, false)
        } finally {
            answer.password.fill('\u0000')
        }
        verifyOwner(owner)
        return when (result) {
            is ApiResult.Success -> if (result.value.elevated) {
                memory.rememberAdministrator(answer.account)
                ElevationOutcome.Granted(result.value.expiresAtMillis)
            } else {
                ElevationOutcome.Rejected(ProblemCodes.ELEVATION_REQUIRED, credentialDiscarded = false)
            }

            is ApiResult.Problem -> ElevationOutcome.Rejected(
                code = result.code,
                credentialDiscarded = discardStoredCredential(owner.serviceId, answer.account),
            )

            is ApiResult.Transport -> ElevationOutcome.Transport(result.detail)
        }
    }

    /** Wraps one file operation with the single elevation retry. */
    suspend fun <T> withPathElevation(
        path: String,
        capability: String,
        relatedPaths: List<String> = emptyList(),
        includeDescendants: Boolean = false,
        provider: ElevationAnswerProvider,
        call: suspend (serverUrl: String, accessToken: String) -> ApiResult<T>,
    ): ApiResult<T> = withGrant(call) { attempt ->
        elevatePath(attempt, path, capability, relatedPaths, includeDescendants, provider)
    }

    /**
     * Drops one stored administrator password.
     *
     * The rule approved for the mobile client is deliberately blunt: any problem response discards the
     * saved credential, without branching on the error code, so no rejection path can forget to clean
     * up (design §5.8.2). A transport failure or a user cancellation never reaches here.
     */
    private fun discardStoredCredential(serviceId: String, account: String): Boolean {
        if (account.isBlank()) {
            return false
        }
        if (vault.record(VaultKind.Elevation, serviceId, account) == null) {
            return false
        }
        vault.delete(VaultKind.Elevation, serviceId, account)
        return true
    }
}
