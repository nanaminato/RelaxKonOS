package app.relaxkonos.mobile.core.net

import org.json.JSONObject

class ProfileRemovalReview internal constructor(val planId: String, val id: String, val name: String,
    val revision: Long, private val expiresAt: String, private val proof: String) {
    val expiresMillis = IsoInstant.requireEpochMillis(expiresAt)
    init {
        checkedRemovalPlan(planId)
        checkedProxyRemovalId(id)
        require(revision > 0 && name.isNotBlank() && name.length <= 128)
        require(proof.length in 1..4096 && proof.none(Char::isISOControl))
    }
    fun matches(profile: ProxyProfile) = id == profile.id && name == profile.name &&
        revision == profile.revision && !profile.active && profile.engineId == "mihomo"
    override fun toString() = "ProfileRemovalReview"
    internal fun confirmation(): JsonBody {
        val plan = JsonBody().string("planId", planId).string("profileId", id).string("name", name)
            .raw("revision", revision.toString()).string("expiresAt", expiresAt).string("proof", proof)
        return JsonBody().objectField("review", plan).string("confirmedProfileId", id)
    }
}

data class ProfileRemovalReceipt(val planId: String, val id: String, val revision: Long, val removedAtMillis: Long) {
    fun matches(plan: ProfileRemovalReview) = planId == plan.planId && id == plan.id &&
        revision == plan.revision && removedAtMillis > 0
}

internal object ProfileRemovalWire {
    private fun revision(row: JSONObject): Long = when (val value = row.get("revision")) {
        is Int -> value.toLong()
        is Long -> value
        else -> error("Invalid revision")
    }.also { require(it > 0) }
    fun review(payload: String) = JSONObject(payload).let {
        require(it.length() == 6)
        ProfileRemovalReview(it.get("planId") as String, it.get("profileId") as String, it.get("name") as String,
            revision(it), it.get("expiresAt") as String, it.get("proof") as String)
    }
    fun receipt(payload: String) = JSONObject(payload).let {
        require(it.length() == 4)
        ProfileRemovalReceipt(checkedRemovalPlan(it.get("planId") as String), checkedProxyRemovalId(it.get("profileId") as String),
            revision(it), IsoInstant.requireEpochMillis(it.get("removedAt") as String))
    }
}
