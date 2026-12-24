package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.*
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.time.Instant

class TailscaleControlRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val elevations: ElevationRepository, private val references: TailscaleOperationReferences,
    private val now: () -> Instant = Instant::now) {
    private val changes = Mutex()
    private val reviews = TailscaleReviewSession()
    fun records(owner: SessionState.Active) = references.read(owner.also(::verify))
    suspend fun control(owner: SessionState.Active, provider: ElevationAnswerProvider?) = changes.withLock {
        reviews.clear()
        if (provider == null) {
            verify(owner)
            session.authenticated { url,token ->
                verify(owner)
                gateway.readTailscaleReview(url,token) { verify(owner) }
            }.also { currentCoroutineContext().ensureActive(); verify(owner) }
        } else elevated(owner,provider) { url,token -> gateway.readTailscaleReview(url,token) { verify(owner) } }
    }
    /** Requests the same precise grant the peer list uses, without submitting a host change. */
    suspend fun authorizeView(owner: SessionState.Active, provider: ElevationAnswerProvider): ApiResult<Unit> {
        verify(owner)
        val result = when (val outcome = elevations.elevateHost("hostNetworkChange","host/tailscale",provider,tryAutomatic = true)) {
            is ElevationOutcome.Granted -> ApiResult.Success(Unit)
            ElevationOutcome.Cancelled -> ApiResult.Problem(403,ProblemCodes.ELEVATION_REQUIRED,null)
            is ElevationOutcome.Rejected -> ApiResult.Problem(403,outcome.code,null)
            is ElevationOutcome.Transport -> ApiResult.Transport(outcome.detail)
        }
        currentCoroutineContext().ensureActive(); verify(owner)
        return result
    }
    suspend fun prepare(owner: SessionState.Active, baseline: TailscaleControl, action: TailscaleAction,
        provider: ElevationAnswerProvider, preferences: TailscalePreferences? = null): ApiResult<TailscalePlan> = changes.withLock {
        verify(owner)
        require(owner.privilegedOperations && baseline.allows(action.key))
        require(records(owner).none { it.phase != TailscaleReferencePhase.Known })
        require((action == TailscaleAction.ConfigurePreferences) == (preferences != null))
        require(preferences == null || preferences != baseline.preferences)
        reviews.prepare(owner,baseline,action.key,preferences,now) { request ->
            elevated(owner,provider) { url,token -> gateway.prepareTailscale(url,token,request) }
        }
    }
    suspend fun execute(owner: SessionState.Active, plan: TailscalePlan, confirmed: Boolean,
        provider: ElevationAnswerProvider): ApiResult<TailscaleOperation> = changes.withLock {
        verify(owner)
        require(owner.privilegedOperations && confirmed && plan.expiresAt > now())
        require(records(owner).none { it.phase != TailscaleReferencePhase.Known || it.operationId == plan.operationId })
        reviews.consume(owner,plan)
        references.remember(owner,plan.operationId,TailscaleReferencePhase.Executing)
        currentCoroutineContext().ensureActive()
        verify(owner)
        val result = elevated(owner,provider) { url,token ->
            if (plan.expiresAt <= now()) ApiResult.Problem(409,"tailscale.plan_expired",null)
            else gateway.executeTailscale(url,token,plan)
        }
        if (result is ApiResult.Success) {
            check(result.value.action.key == plan.request.action)
            accept(owner,plan.operationId,result.value)
        } else if (result.refusedBeforeTailscaleDispatch()) references.discardRejected(owner,plan.operationId)
        result
    }
    suspend fun read(owner: SessionState.Active, id: String, provider: ElevationAnswerProvider = ElevationAnswerProvider.Declines): ApiResult<TailscaleOperation> = changes.withLock {
        require(records(owner).any { it.operationId == id })
        val result = elevated(owner,provider) { url,token -> gateway.tailscaleOperation(url,token,id) }
        if (result is ApiResult.Success) accept(owner,id,result.value)
        result
    }
    suspend fun recovery(owner: SessionState.Active, id: String, provider: ElevationAnswerProvider): ApiResult<TailscaleRecovery> = changes.withLock {
        require(records(owner).any { it.operationId == id })
        elevated(owner,provider) { url,token -> gateway.tailscaleRecovery(url,token,id) }.also { result ->
            if (result is ApiResult.Success) {
                check(result.value.operationId == id)
                check(result.value.login == false)
                check(!result.value.canClose || result.value.expiresAt != null && result.value.expiresAt > now())
                reviews.recovery(owner,result.value)
            }
        }
    }
    suspend fun close(owner: SessionState.Active, preview: TailscaleRecovery, confirmed: Boolean,
        provider: ElevationAnswerProvider): ApiResult<TailscaleOperation> = changes.withLock {
        verify(owner); require(owner.privilegedOperations && confirmed && preview.canClose && preview.reviewId != null && preview.expiresAt != null && preview.expiresAt > now())
        require(records(owner).any { it.operationId == preview.operationId })
        reviews.consume(owner,preview)
        references.mark(owner,preview.operationId,TailscaleReferencePhase.Closing)
        currentCoroutineContext().ensureActive(); verify(owner)
        val result = elevated(owner,provider) { url,token ->
            if (preview.expiresAt <= now()) ApiResult.Problem(409,"tailscale.plan_expired",null)
            else gateway.closeTailscale(url,token,preview.operationId,preview.reviewId)
        }
        if (result is ApiResult.Success) {
            check(result.value.closed)
            accept(owner,preview.operationId,result.value)
        }
        result
    }
    private fun accept(owner: SessionState.Active, id: String, operation: TailscaleOperation) {
        verify(owner); check(operation.operationId == id)
        check(!operation.closed || operation.state == TailscaleOperationState.Unknown)
        val reference = records(owner).single { it.operationId == id }
        val resolved = if (reference.phase == TailscaleReferencePhase.Closing) operation.closed else
            operation.closed || operation.state in setOf(TailscaleOperationState.Applied,TailscaleOperationState.Rejected)
        if (resolved) references.mark(owner,id,TailscaleReferencePhase.Known)
        else if (reference.phase == TailscaleReferencePhase.Known)
            references.mark(owner,id,TailscaleReferencePhase.Executing)
    }
    private suspend fun <T> elevated(owner: SessionState.Active, provider: ElevationAnswerProvider, action: suspend (String,String) -> ApiResult<T>): ApiResult<T> {
        verify(owner)
        return elevations.withElevation("hostNetworkChange","host/tailscale",provider) { url,token ->
            verify(owner)
            action(url,token).let { if (it is ApiResult.Problem && it.code == "tailscale.elevation_required") ApiResult.Problem(403,ProblemCodes.ELEVATION_REQUIRED,null) else it }
        }.also { currentCoroutineContext().ensureActive(); verify(owner) }
    }
    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("Tailscale session changed")
        require(ServerCapabilities.TAILSCALE in owner.capabilities)
    }
}
