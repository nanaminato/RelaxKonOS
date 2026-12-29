package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONObject

class InboundUninstallReview internal constructor(
    val credential: ProxyServerCredential, val plan: String, val expiry: Instant, private val payload: String,
) {
    val localDeadline = minOf(expiry, Instant.now().plusSeconds(300))
    internal fun request() = JsonBody().raw("review", payload).bool("confirmed", true)
    override fun toString() = "InboundUninstallReview(redacted)"
}

class InboundUninstallGrant internal constructor(val review: InboundUninstallReview, val id: String, val expiry: Instant) {
    override fun toString() = "InboundUninstallGrant(redacted)"
}

internal object InboundUninstallWire {
    fun review(body: String, credential: ProxyServerCredential): InboundUninstallReview {
        val json = JSONObject(body)
        val plan = json.get("planId") as String
        val expiry = Instant.ofEpochSecond((json.get("expiresUnixSeconds") as Number).toString().toLong())
        require(json.length() == 6 && plan.matches(Regex("uplan-[a-f0-9]{32}")) &&
            plan != "uplan-" + "0".repeat(32) && json.get("credentialId") == InstallationRoutes.canonicalId(credential.id) &&
            !credential.enabled && !credential.applied && credential.subscriptionsToRevoke == 0 &&
            json.get("name") == credential.name && json.get("removalRevision") == credential.removalRevision &&
            credential.removalRevision.matches(Regex("[A-F0-9]{64}")) &&
            (json.get("proof") as String).matches(Regex("[A-F0-9]{64}")) &&
            expiry > Instant.now() && expiry <= Instant.now().plusSeconds(305))
        return InboundUninstallReview(credential, plan, expiry, json.toString())
    }

    fun grant(body: String, review: InboundUninstallReview): InboundUninstallGrant {
        val json = JSONObject(body)
        val id = json.get("authorizationId") as String
        val expiry = Instant.parse(json.get("expiresAt") as String)
        val credential = InstallationRoutes.canonicalId(review.credential.id)
        val prefix = credential.replace("-", "")
        require(json.length() == 4 && json.get("planId") == review.plan && json.get("credentialId") == credential &&
            id.matches(Regex("inc-$prefix-[a-f0-9]{64}")) && expiry <= review.expiry && expiry > Instant.now())
        return InboundUninstallGrant(review, id, minOf(expiry, review.localDeadline))
    }
}
