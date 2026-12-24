package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.*
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.time.Instant

/** A challenge can only be consumed by an explicit browser handoff in the current authenticated session. */
class TailscaleLoginRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val elevations: ElevationRepository, private val references: TailscaleOperationReferences,
    private val now: () -> Instant = Instant::now) {
    private val changes = Mutex()
    private val reviews = TailscaleReviewSession()
    fun records(owner: SessionState.Active): List<TailscaleReference> { verify(owner); return references.read(owner) }
    suspend fun prepare(owner: SessionState.Active, provider: ElevationAnswerProvider): ApiResult<TailscalePlan> = changes.withLock {
        verify(owner)
        require(owner.privilegedOperations && records(owner).none { it.phase != TailscaleReferencePhase.Known })
        reviews.clear()
        when (val result = elevated(owner,provider) { url,token -> gateway.readTailscaleReview(url,token) { verify(owner) } }) {
            is ApiResult.Success -> reviews.prepare(owner,result.value,"login",null,now) { request ->
                elevated(owner,provider) { url,token -> gateway.prepareTailscaleLogin(url,token,request) }
            }
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    suspend fun execute(owner: SessionState.Active, plan: TailscalePlan, confirmed: Boolean,
        provider: ElevationAnswerProvider): ApiResult<TailscaleLoginOperation> = changes.withLock {
        verify(owner)
        require(owner.privilegedOperations && confirmed && plan.expiresAt > now())
        require(records(owner).none { it.phase != TailscaleReferencePhase.Known || it.operationId == plan.operationId })
        reviews.consume(owner,plan)
        references.remember(owner,plan.operationId,TailscaleReferencePhase.Executing)
        currentCoroutineContext().ensureActive()
        verify(owner)
        val result = elevated(owner,provider) { url,token ->
            if (plan.expiresAt <= now()) ApiResult.Problem(409,"tailscale.plan_expired",null)
            else gateway.executeTailscaleLogin(url,token,plan)
        }
        if (result is ApiResult.Success) {
            accept(owner,plan.operationId,result.value)
        } else if (result.refusedBeforeTailscaleDispatch()) references.discardRejected(owner,plan.operationId)
        result
    }
    suspend fun read(owner: SessionState.Active, id: String, provider: ElevationAnswerProvider = ElevationAnswerProvider.Declines): ApiResult<TailscaleLoginOperation> = changes.withLock {
        require(records(owner).any { it.operationId == id })
        val result = elevated(owner,provider) { url,token -> gateway.tailscaleLoginOperation(url,token,id) }
        currentCoroutineContext().ensureActive(); verify(owner)
        if (result is ApiResult.Success) accept(owner,id,result.value)
        result
    }
    suspend fun handoff(owner: SessionState.Active, operation: TailscaleLoginOperation, provider: ElevationAnswerProvider,
        open: suspend (String) -> Boolean): ApiResult<Boolean> = changes.withLock {
        verify(owner)
        require(operation.state == TailscaleLoginState.Issued && !operation.closed)
        require(records(owner).any { it.operationId == operation.operationId && it.phase != TailscaleReferencePhase.Closing })
        when (val result = elevated(owner,provider) { url,token -> gateway.tailscaleLoginChallenge(url,token,operation.operationId) }) {
            is ApiResult.Success -> {
                val challenge = result.value
                check(challenge.operationId == operation.operationId
                    && challenge.expiresAt > now() && TailscaleLoginWire.officialUrl(challenge.authenticationUrl))
                currentCoroutineContext().ensureActive(); verify(owner)
                ApiResult.Success(open(challenge.authenticationUrl))
            }
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    suspend fun recovery(owner: SessionState.Active, operation: TailscaleLoginOperation,
        provider: ElevationAnswerProvider): ApiResult<TailscaleRecovery> = changes.withLock {
        verify(owner); require(!operation.closed && operation.state in recoverable && records(owner).any { it.operationId == operation.operationId })
        elevated(owner,provider) { url,token -> gateway.tailscaleLoginRecovery(url,token,operation.operationId) }.also { result ->
            if (result is ApiResult.Success) {
                check(result.value.operationId == operation.operationId)
                check(result.value.login == true)
                check(!result.value.canClose || result.value.expiresAt != null && result.value.expiresAt > now())
                reviews.recovery(owner,result.value)
            }
        }
    }
    suspend fun close(owner: SessionState.Active, preview: TailscaleRecovery, confirmed: Boolean,
        provider: ElevationAnswerProvider): ApiResult<TailscaleLoginOperation> = changes.withLock {
        verify(owner); require(owner.privilegedOperations && confirmed && preview.canClose && preview.reviewId != null && preview.expiresAt != null && preview.expiresAt > now())
        require(records(owner).any { it.operationId == preview.operationId })
        reviews.consume(owner,preview)
        references.mark(owner,preview.operationId,TailscaleReferencePhase.Closing)
        currentCoroutineContext().ensureActive(); verify(owner)
        val result = elevated(owner,provider) { url,token ->
            if (preview.expiresAt <= now()) ApiResult.Problem(409,"tailscale.plan_expired",null)
            else gateway.closeTailscaleLogin(url,token,preview.operationId,preview.reviewId)
        }
        if (result is ApiResult.Success) {
            check(result.value.closed)
            accept(owner,preview.operationId,result.value)
        }
        result
    }
    private fun accept(owner: SessionState.Active, id: String, operation: TailscaleLoginOperation) {
        verify(owner); check(operation.operationId == id)
        check(!operation.closed || operation.state in recoverable)
        val reference = records(owner).single { it.operationId == id }
        val resolved = operation.closed || reference.phase != TailscaleReferencePhase.Closing
            && operation.state in setOf(TailscaleLoginState.Completed,TailscaleLoginState.Rejected)
        if (resolved) references.mark(owner,id,TailscaleReferencePhase.Known)
        else if (reference.phase == TailscaleReferencePhase.Known) references.mark(owner,id,TailscaleReferencePhase.Executing)
    }
    private suspend fun <T> elevated(owner: SessionState.Active, provider: ElevationAnswerProvider, action: suspend (String,String) -> ApiResult<T>): ApiResult<T> {
        verify(owner)
        return elevations.withElevation("hostNetworkChange","host/tailscale",provider) { url,token ->
            verify(owner)
            action(url,token).let { if (it is ApiResult.Problem && it.code == "tailscale.elevation_required") ApiResult.Problem(403,ProblemCodes.ELEVATION_REQUIRED,null) else it }
        }.also { currentCoroutineContext().ensureActive(); verify(owner) }
    }
    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("Tailscale login session changed")
        require(ServerCapabilities.TAILSCALE in owner.capabilities)
    }
    companion object { val recoverable = setOf(TailscaleLoginState.Issued,TailscaleLoginState.Unknown,TailscaleLoginState.ApprovalRequired) }
}
