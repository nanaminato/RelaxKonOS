package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

data class FirewallChangeOutcome(val result: ApiResult<FirewallResult>, val facts: ApiResult<FirewallFacts>,
    val storageFailed: Boolean = false)

class FirewallRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val elevations: ElevationRepository, private val journal: FirewallMutationJournal) {
    private val mutations = Mutex()
    fun pending(owner: SessionState.Active) = journal.pending(owner.also(::verify))
    suspend fun facts(owner: SessionState.Active): ApiResult<FirewallFacts> {
        val status = call(owner, gateway::firewallStatus)
        if (status !is ApiResult.Success) return failure(status)
        if (!status.value.isAvailable) return ApiResult.Success(FirewallFacts(status.value, FirewallRules(emptyList(), null, "unavailable", false), FirewallPolicy(null, false)))
        val policy = call(owner, gateway::firewallPolicy)
        if (policy !is ApiResult.Success) return failure(policy)
        val rules = call(owner, gateway::firewallRules)
        return if (rules is ApiResult.Success) ApiResult.Success(FirewallFacts(status.value, rules.value, policy.value)) else failure(rules)
    }
    suspend fun change(owner: SessionState.Active, expected: FirewallFacts, change: FirewallChange,
        provider: ElevationAnswerProvider): FirewallChangeOutcome =
        mutations.withLock {
            verify(owner); require(owner.privilegedOperations && expected.status.isAvailable)
            change.validate(); require(journal.pending(owner).isEmpty())
            val current = facts(owner)
            if (current !is ApiResult.Success) return@withLock FirewallChangeOutcome(failure(current), current)
            if (current.value != expected) return@withLock FirewallChangeOutcome(ApiResult.Problem(409, "firewall.facts_changed", null), current)
            val revision = expected.revisionFor(change.kind)
            if (revision == null)
                return@withLock FirewallChangeOutcome(ApiResult.Problem(409, "firewall.unverified", null), current)
            val preview = call(owner) { url, token -> gateway.reviewFirewall(url, token, change, revision) }
            if (preview !is ApiResult.Success) return@withLock FirewallChangeOutcome(failure(preview), current)
            val review = preview.value
            if (review.blockers.isNotEmpty())
                return@withLock FirewallChangeOutcome(ApiResult.Problem(409, "firewall.review_blocked", null), current)
            if (review.change != change || review.revision != revision ||
                review.reviewId.isNullOrBlank() || review.expiresAt?.isAfter(java.time.Instant.now()) != true)
                return@withLock FirewallChangeOutcome(ApiResult.Problem(409, "firewall.unverified", null), current)
            val id = java.util.UUID.randomUUID()
            val elevated = elevations.elevateHost(change.capability, review.target(id), provider, tryAutomatic = true)
            verify(owner)
            if (elevated !is ElevationOutcome.Granted) {
                val code = (elevated as? ElevationOutcome.Rejected)?.code ?: ProblemCodes.ELEVATION_REQUIRED
                return@withLock FirewallChangeOutcome(ApiResult.Problem(403, code, null), current)
            }
            val latest = facts(owner)
            if (latest !is ApiResult.Success) return@withLock FirewallChangeOutcome(failure(latest), latest)
            if (latest.value != expected || !review.expiresAt.isAfter(java.time.Instant.now()))
                return@withLock FirewallChangeOutcome(ApiResult.Problem(409, "firewall.facts_changed", null), latest)
            val pending = journal.begin(owner, change.kind, change.number, id)
            val result = call(owner) { url, token -> gateway.changeFirewall(url, token, review, id) }
            verify(owner)
            // Only explicit pre-mutation authorization refusals prove that no host change occurred.
            val refused = result is ApiResult.Problem && result.code in setOf(ProblemCodes.ELEVATION_REQUIRED, ProblemCodes.UNAUTHORIZED)
            // The write receipt and its one follow-up read are independent evidence.
            // A failed verification must not erase a known successful write or trigger another read.
            val confirmed = try { facts(owner) }
            catch (cancelled: CancellationException) {
                currentCoroutineContext().ensureActive()
                verify(owner)
                ApiResult.Transport(null)
            } catch (_: Exception) { verify(owner); ApiResult.Transport(null) }
            val complete = refused || result is ApiResult.Success && result.value.settled &&
                confirmed is ApiResult.Success && confirmed.value.status.isAvailable
            val storageFailed = if (complete) {
                try { journal.complete(pending); false } catch (_: Exception) { true }
            } else false
            FirewallChangeOutcome(result, confirmed, storageFailed)
        }
    suspend fun acceptFacts(owner: SessionState.Active, pending: PendingFirewallChange): ApiResult<FirewallFacts> = mutations.withLock {
        verify(owner); require(pending in journal.pending(owner))
        val receipt = call(owner) { url, token -> gateway.firewallReceipt(url, token, pending.kind, pending.operationId) }
        if (receipt !is ApiResult.Success) return@withLock failure(receipt)
        if (!receipt.value.settled) return@withLock ApiResult.Problem(409, "firewall.unverified", null)
        val current = facts(owner).also {
            currentCoroutineContext().ensureActive()
            verify(owner)
            if (it is ApiResult.Success && it.value.status.isAvailable) journal.complete(pending)
        }
        if (current is ApiResult.Success && current.value.status.isAvailable && !receipt.value.success)
            ApiResult.Problem(409, receipt.value.problemCode, null)
        else current
    }
    private suspend fun <T> call(owner: SessionState.Active, request: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        verify(owner)
        return session.authenticated { url, token -> verify(owner); request(url, token) }.also { verify(owner) }
    }
    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("Firewall session changed")
        require(ServerCapabilities.FIREWALL in owner.capabilities)
    }
    private fun <T> failure(value: ApiResult<*>): ApiResult<T> = when (value) {
        is ApiResult.Problem -> value
        is ApiResult.Transport -> value
        is ApiResult.Success -> error("Expected unavailable result")
    }
}
