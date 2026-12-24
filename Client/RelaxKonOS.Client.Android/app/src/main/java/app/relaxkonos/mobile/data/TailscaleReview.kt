package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

/** Pair both reads inside a single grant. An explicit read can request elevation, a background refresh cannot. */
internal suspend fun RelaxKonGateway.readTailscaleReview(url: String, token: String,
    verify: () -> Unit): ApiResult<TailscaleControl> {
    val result = tailscaleControl(url,token)
    currentCoroutineContext().ensureActive()
    verify()
    if (result !is ApiResult.Success) return result
    val view = result.value
    if (view.decisions.values.all { it == "management_required" })
        return ApiResult.Problem(403,ProblemCodes.ELEVATION_REQUIRED,null)
    if (view.scopeRef == null) return result
    return when (val status = tailscaleStatus(url,token)) {
        is ApiResult.Success -> {
            if (status.value.scopeRef != view.scopeRef || status.value.nodeState != view.state ||
                status.value.peersRestricted || view.allows("preferences") && !status.value.peersComplete)
                ApiResult.Problem(409,"tailscale.observation_changed",null)
            else ApiResult.Success(view.copy(observed = status.value))
        }
        is ApiResult.Problem -> status
        is ApiResult.Transport -> status
    }
}

// No rejection is inferred from a timeout, bare HTTP status, late grant loss or an unreadable receipt.
internal fun ApiResult<*>.refusedBeforeTailscaleDispatch() = this is ApiResult.Problem && status == 409 &&
    code in setOf("tailscale.plan_expired","tailscale.revision_conflict","tailscale.login.state_changed",
        "tailscale.login_required","tailscale.control_unavailable")

/** No durable record or host mutation is created until the user submits the reviewed plan. */
internal class TailscaleReviewSession {
    private var owner: SessionState.Active? = null
    private var pending: Any? = null
    fun clear() { owner = null; pending = null }
    fun consume(session: SessionState.Active, value: Any) {
        require(owner === session && pending === value)
        clear()
    }
    fun recovery(session: SessionState.Active, preview: TailscaleRecovery) {
        owner = session
        pending = preview
    }
    suspend fun prepare(session: SessionState.Active, control: TailscaleControl, action: String,
        preferences: TailscalePreferences?, now: () -> Instant,
        call: suspend (TailscalePlanRequest) -> ApiResult<TailscalePlan>): ApiResult<TailscalePlan> {
        clear()
        if (!control.allows(action)) return ApiResult.Problem(409,"tailscale." + control.decisions[action],null)
        val request = TailscalePlanRequest(UUID.randomUUID().toString(),requireNotNull(control.scopeRef),
            requireNotNull(control.revision),action,preferences)
        request.body()
        val result = call(request)
        if (result is ApiResult.Success) {
            val plan = result.value
            check(plan.request == request && plan.before == control.state && plan.expiresAt > now())
            check(plan.previousPreferences == control.preferences.takeIf { action == "preferences" })
            TailscaleWire.revision(plan.reviewId)
            owner = session
            pending = plan
        }
        return result
    }
}
