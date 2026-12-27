package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

internal fun checkedProxyRemovalId(value: String) = InstallationRoutes.canonicalId(value).also {
    require(it == value && it != "00000000-0000-0000-0000-000000000000")
}

internal fun checkedRemovalPlan(value: String) = value.also { require(it.matches(Regex("uplan-[a-f0-9]{32}"))) }

data class SubscriptionTarget(val id: String, val profileId: String, val missing: Boolean) {
    init { checkedProxyRemovalId(id); checkedProxyRemovalId(profileId) }
}

class SubscriptionRemovalReview internal constructor(val planId: String, val target: SubscriptionTarget,
    private val expiresAt: String, private val proof: String) {
    val expiresMillis = IsoInstant.requireEpochMillis(expiresAt)
    init {
        checkedRemovalPlan(planId)
        require(proof.length in 1..2048 && proof.none(Char::isISOControl))
    }
    override fun toString() = "SubscriptionRemovalReview"
    internal fun confirmation(): JsonBody {
        val plan = JsonBody().string("planId", planId).string("subscriptionId", target.id)
            .string("profileId", target.profileId).bool("profileMissing", target.missing)
            .string("expiresAt", expiresAt).string("proof", proof)
        return JsonBody().objectField("review", plan).string("confirmedSubscriptionId", target.id)
    }
}

data class SubscriptionRemovalReceipt(val planId: String, val target: SubscriptionTarget, val removedAtMillis: Long) {
    fun matches(plan: SubscriptionRemovalReview) = planId == plan.planId && target == plan.target && removedAtMillis > 0
}

internal object SubscriptionRemovalWire {
    private fun target(row: JSONObject, missing: Boolean) =
        SubscriptionTarget(row.get("subscriptionId") as String, row.get("profileId") as String, missing)

    fun orphans(payload: String): List<SubscriptionTarget> {
        val rows = JSONArray(payload)
        return List(rows.length()) { i ->
            val row = rows.getJSONObject(i)
            require(row.length() == 2)
            target(row, true)
        }.also { list -> require(list.distinctBy { it.id }.size == list.size) }
    }
    fun review(payload: String) = JSONObject(payload).let {
        require(it.length() == 6)
        SubscriptionRemovalReview(it.get("planId") as String, target(it, it.get("profileMissing") as Boolean),
            it.get("expiresAt") as String, it.get("proof") as String)
    }
    fun receipt(payload: String) = JSONObject(payload).let {
        require(it.length() == 5)
        SubscriptionRemovalReceipt(checkedRemovalPlan(it.get("planId") as String), target(it, it.get("profileMissing") as Boolean),
            IsoInstant.requireEpochMillis(it.get("removedAt") as String))
    }
}
