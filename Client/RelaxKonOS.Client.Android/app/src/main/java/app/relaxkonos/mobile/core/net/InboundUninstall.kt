package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONObject

sealed interface InboundRemovalTarget {
    val id: String
    val removalRevision: String

    val label get() = when (this) {
        is ProxyServerSubscription -> formats.joinToString()
        is ProxyServerPrincipal -> displayName
        is ProxyServerCredential -> name
    }
    val eligible get() = removalRevision.matches(Regex("[A-F0-9]{64}")) && when (this) {
        is ProxyServerSubscription -> revoked
        is ProxyServerPrincipal -> credentialCount == 0
        is ProxyServerCredential -> !enabled && !applied && subscriptionsToRevoke == 0
    }
    val collection get() = when (this) {
        is ProxyServerSubscription -> ProxyServerRoutes.SUBSCRIPTIONS
        is ProxyServerPrincipal -> ProxyServerRoutes.PRINCIPALS
        is ProxyServerCredential -> ProxyServerRoutes.CREDENTIALS
    }
    val itemRoute get() = "$collection/" + InstallationRoutes.canonicalId(id)
}

class InboundUninstallReview internal constructor(
    val target: InboundRemovalTarget, val plan: String, val expiry: Instant, private val payload: String,
) {
    val localDeadline = minOf(expiry, Instant.now().plusSeconds(300))
    internal fun request() = JsonBody().raw("review", payload).bool("confirmed", true)
    override fun toString() = "InboundUninstallReview(redacted)"
}

class InboundUninstallGrant internal constructor(val review: InboundUninstallReview, val id: String, val expiry: Instant) {
    override fun toString() = "InboundUninstallGrant(redacted)"
}

internal object InboundUninstallWire {
    fun review(body: String, target: InboundRemovalTarget): InboundUninstallReview {
        val json = JSONObject(body)
        val plan = json.get("planId") as String
        val expiry = Instant.ofEpochSecond((json.get("expiresUnixSeconds") as Number).toString().toLong())
        val id = InstallationRoutes.canonicalId(target.id)
        when (target) {
            is ProxyServerSubscription -> require(json.length() == 6 && json.get("subscriptionId") == id &&
                json.get("credentialId") == InstallationRoutes.canonicalId(target.credentialId))
            is ProxyServerPrincipal -> require(json.length() == 7 && json.get("principalId") == id &&
                json.get("displayName") == target.displayName &&
                json.get("relaxKonOSUserId") == (target.userId ?: JSONObject.NULL))
            is ProxyServerCredential -> require(json.length() == 6 && json.get("credentialId") == id &&
                json.get("name") == target.name)
        }
        require(target.eligible && json.get("removalRevision") == target.removalRevision &&
            plan.matches(Regex("uplan-[a-f0-9]{32}")) && plan != "uplan-" + "0".repeat(32) &&
            (json.get("proof") as String).matches(Regex("[A-F0-9]{64}")) &&
            expiry > Instant.now() && expiry <= Instant.now().plusSeconds(305))
        return InboundUninstallReview(target, plan, expiry, json.toString())
    }

    fun grant(body: String, review: InboundUninstallReview): InboundUninstallGrant {
        val json = JSONObject(body)
        val id = json.get("authorizationId") as String
        val expiry = Instant.parse(json.get("expiresAt") as String)
        val record = InstallationRoutes.canonicalId(review.target.id)
        val (field, kind) = when (review.target) {
            is ProxyServerCredential -> "credentialId" to "inc"
            is ProxyServerSubscription -> "subscriptionId" to "ins"
            is ProxyServerPrincipal -> "principalId" to "inp"
        }
        val prefix = record.replace("-", "")
        require(json.length() == 4 && json.get("planId") == review.plan && json.get(field) == record &&
            id.matches(Regex("$kind-$prefix-[a-f0-9]{64}")) && expiry <= review.expiry && expiry > Instant.now())
        return InboundUninstallGrant(review, id, minOf(expiry, review.localDeadline))
    }
}
