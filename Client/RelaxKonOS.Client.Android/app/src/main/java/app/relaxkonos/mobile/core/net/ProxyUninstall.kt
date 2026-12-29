package app.relaxkonos.mobile.core.net

import org.json.JSONObject

sealed class ProxyUninstallTarget(val id: String, val dataId: String, internal val path: String, prefix: String) {
    internal val codePrefix = prefix + checkedProxyRemovalId(id).replace("-", "") + "-"

    class Profile(val row: ProxyProfile) : ProxyUninstallTarget(row.id, "proxy.profiles", ProxyRoutes.profile(row.id), "prf-") {
        init { require(!row.active && row.engineId == "mihomo") }
    }
    class Subscription(val row: SubscriptionTarget, val name: String?) :
        ProxyUninstallTarget(row.id, "proxy.subscriptions", ProxyRoutes.subscription(row.id), "sub-")
}

// Keep the confirmation payload separate from immediate removal, even though the wire fields match.
class ProxyUninstallReview internal constructor(val target: ProxyUninstallTarget, val planId: String,
    val expires: Long, internal val body: JsonBody)

class ProxyUninstallGrant internal constructor(val review: ProxyUninstallReview, val code: String, val expires: Long)

internal object ProxyUninstallWire {
    fun review(target: ProxyUninstallTarget, payload: String): ProxyUninstallReview = when (target) {
        is ProxyUninstallTarget.Profile -> ProfileRemovalWire.review(payload).run {
            require(matches(target.row))
            ProxyUninstallReview(target, planId, expiresMillis, confirmation())
        }
        is ProxyUninstallTarget.Subscription -> SubscriptionRemovalWire.review(payload).let {
            require(it.target == target.row)
            ProxyUninstallReview(target, it.planId, it.expiresMillis, it.confirmation())
        }
    }.also { require(it.expires > System.currentTimeMillis()) }

    fun grant(review: ProxyUninstallReview, payload: String): ProxyUninstallGrant {
        val row = JSONObject(payload)
        val target = review.target
        require(row.length() == 5 && row.get("planId") == review.planId && row.get("dataId") == target.dataId &&
            row.get("recordId") == target.id)
        val code = row.get("authorizationId") as String
        require(code.startsWith(target.codePrefix) && code.removePrefix(target.codePrefix).matches(Regex("[0-9a-f]{64}")))
        val expires = IsoInstant.requireEpochMillis(row.get("expiresAt") as String)
        require(expires > System.currentTimeMillis() && expires <= review.expires)
        return ProxyUninstallGrant(review, code, expires)
    }
}
