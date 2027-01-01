package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Alerts are server owned. Acknowledgement changes read state, never fault resolution. */
class EventAlertRepository(
    private val gateway: RelaxKonGateway,
    private val session: AuthSession,
    private val reviewCritical: suspend (String) -> ElevationOutcome,
) {
    private val requests = Mutex()
    suspend fun page(owner: SessionState.Active, cursor: String? = null, query: AlertQuery = AlertQuery()) =
        call(owner) { url, token -> gateway.alerts(url, token, cursor, query) }
    suspend fun events(owner: SessionState.Active, cursor: String? = null, query: EventQuery = EventQuery()) =
        call(owner) { url, token -> gateway.operationalEvents(url, token, cursor, query) }
    suspend fun detail(owner: SessionState.Active, id: String): ApiResult<app.relaxkonos.mobile.core.net.OperationalAlertDetail> =
        call(owner) { url, token -> gateway.alertDetail(url, token, id) }.let {
            if (it is ApiResult.Success && it.value.alert.id != id) ApiResult.Transport(null) else it
        }
    private val mutations = Mutex()
    @Volatile private var mutationOwner: SessionState.Active? = null
    private val unknown = java.util.Collections.synchronizedMap(mutableMapOf<String, Long>())
    fun hasUnknown(owner: SessionState.Active, id: String): Boolean = mutationOwner === owner && id in unknown

    suspend fun reconcile(owner: SessionState.Active, id: String): ApiResult<OperationalAlertDetail> = mutations.withLock {
        val result = detail(owner, id)
        // Once the server has advanced, an in-flight request with the old version
        // cannot commit. This says nothing about which actor advanced it.
        val expectedVersion = unknown[id]
        if (result is ApiResult.Success && mutationOwner === owner && expectedVersion != null &&
            result.value.alert.version > expectedVersion) unknown.remove(id)
        result
    }

    /** No idempotency/cancel contract exists for synchronous alert actions. Unknown writes are not replayed. */
    suspend fun mutate(owner: SessionState.Active, baseline: OperationalAlert, action: AlertMutation,
        reason: String? = null, expiresAtMillis: Long? = null): AlertMutationOutcome = mutations.withLock {
        if (session.state.value !== owner) throw CancellationException("Alert session changed")
        if (mutationOwner !== owner) { mutationOwner = owner; unknown.clear() }
        if (baseline.id in unknown) return@withLock AlertMutationOutcome(ApiResult.Problem(409, "event-alerts.result_unknown", null), true)
        if (!canMutateAlert(baseline, action) || reason?.length?.let { it > 512 } == true ||
            action in setOf(AlertMutation.Resolve, AlertMutation.Suppress) && reason.isNullOrBlank() ||
            action == AlertMutation.Suppress && (expiresAtMillis == null || expiresAtMillis <= System.currentTimeMillis() + 60_000))
            return@withLock AlertMutationOutcome(ApiResult.Problem(400, "event-alerts.invalid_request", null), false)
        if (action == AlertMutation.Suppress && baseline.severity == "critical") {
            val target = suppressionTarget(baseline, requireNotNull(reason), requireNotNull(expiresAtMillis))
            val grant = try {
                reviewCritical(target)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                ElevationOutcome.Transport(null)
            }
            if (session.state.value !== owner) throw CancellationException("Alert session changed")
            if (grant !is ElevationOutcome.Granted) {
                val code = (grant as? ElevationOutcome.Rejected)?.code ?: ProblemCodes.ELEVATION_REQUIRED
                val failure = if (grant is ElevationOutcome.Transport) ApiResult.Transport(null)
                    else ApiResult.Problem(403, code, null)
                return@withLock AlertMutationOutcome(failure, false)
            }
        }
        var sent = false; var finished = false
        try {
            val result = call(owner) { url, token ->
                when (val before = gateway.alertDetail(url, token, baseline.id)) {
                    is ApiResult.Success -> if (before.value.alert != baseline) return@call ApiResult.Problem(409, "event-alerts.invalid_transition", null)
                    is ApiResult.Problem -> return@call before
                    is ApiResult.Transport -> return@call before
                }
                if (session.state.value !== owner) throw CancellationException("Alert session changed")
                sent = true
                when (val receipt = gateway.mutateAlert(url, token, baseline.id, baseline.version, action, reason, expiresAtMillis?.let(IsoInstant::fromEpochMillis))) {
                    is ApiResult.Success -> {
                        if (session.state.value !== owner) throw CancellationException("Alert session changed")
                        val expected = expectedAlertStatus(action)
                        if (receipt.value.version != baseline.version + 1 || receipt.value.id != baseline.id || receipt.value.type != baseline.type || receipt.value.status != expected)
                            return@call ApiResult.Transport("Unexpected alert receipt.")
                        when (val after = gateway.alertDetail(url, token, baseline.id)) {
                            is ApiResult.Success -> if (after.value.alert == receipt.value) after else ApiResult.Transport("Alert readback changed.")
                            else -> ApiResult.Transport("Alert readback unavailable.")
                        }
                    }
                    is ApiResult.Problem -> receipt
                    is ApiResult.Transport -> receipt
                }
            }
            val uncertain = sent && (result is ApiResult.Transport || result is ApiResult.Problem && result.status >= 500)
            if (uncertain) unknown[baseline.id] = baseline.version
            finished = true
            AlertMutationOutcome(result, uncertain)
        } finally {
            if (sent && !finished && session.state.value === owner) unknown[baseline.id] = baseline.version
        }
    }

    private suspend fun <T> call(owner: SessionState.Active, request: suspend (String, String) -> ApiResult<T>): ApiResult<T> =
        requests.withLock {
            fun verify() { if (session.state.value !== owner) throw CancellationException("Alert session changed") }
            verify()
            val result = try {
                session.authenticated { url, token -> verify(); request(url, token) }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                ApiResult.Transport(null)
            }
            verify()
            result
        }
}

// IsoInstant.fromEpochMillis sends whole UTC seconds. Hash that exact deadline.
internal fun suppressionTarget(alert: OperationalAlert, reason: String, expiresAtMillis: Long): String {
    val review = "${alert.id.lowercase()}\n${alert.version}\n${expiresAtMillis / 1000}\n$reason"
    val bytes = java.security.MessageDigest.getInstance("SHA-256").digest(review.toByteArray(Charsets.UTF_8))
    return "event-alerts:suppress:" + bytes.joinToString("") { "%02X".format(java.util.Locale.ROOT, it) }
}

data class AlertMutationOutcome(val result: ApiResult<OperationalAlertDetail>, val mayHaveApplied: Boolean)

/** Closed current Server catalog; unknown sources never get a manual-resolution button. */
fun canMutateAlert(alert: OperationalAlert, action: AlertMutation): Boolean = when (action) {
    AlertMutation.Acknowledge -> alert.status == "open"
    AlertMutation.RemoveSuppression -> alert.status == "suppressed"
    AlertMutation.Suppress -> alert.status in setOf("open", "acknowledged")
    AlertMutation.Resolve -> alert.status in setOf("open", "acknowledged") && alert.type in setOf(
        "deployment.operation_failed", "backup.definition_failed", "docker.engine_unavailable", "docker.api_timeout", "docker.inventory_timeout", "docker.ping_timeout", "docker.version_timeout", "docker.network_inspect_timeout",
        "docker.container_list_timeout", "docker.image_list_timeout", "docker.network_list_timeout", "docker.volume_list_timeout",
        "docker.container_inspect_timeout", "docker.container_stats_timeout", "docker.container_logs_timeout", "docker.image_inspect_timeout", "docker.target_network_inspect_timeout", "docker.volume_inspect_timeout", "docker.operation_failed", "tunnel.disconnected", "event-center.source_degraded")
}

private fun expectedAlertStatus(action: AlertMutation): String = when (action) {
    AlertMutation.Acknowledge -> "acknowledged"
    AlertMutation.Resolve -> "resolved"
    AlertMutation.Suppress -> "suppressed"
    AlertMutation.RemoveSuppression -> "open"
}
