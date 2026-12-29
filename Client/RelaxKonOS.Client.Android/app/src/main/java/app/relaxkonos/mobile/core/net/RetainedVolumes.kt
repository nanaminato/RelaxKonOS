package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONArray
import org.json.JSONObject

enum class VolumeOutcome { Removed, Rejected, Unverified }
data class VolumeReceipt(val plan: String, val outcome: VolumeOutcome)
data class RetainedVolume(val applicationId: String, val key: String, val name: String, val instancePlan: String,
                          val lastAttempt: VolumeReceipt?) {
    val eligible get() = lastAttempt == null || lastAttempt.outcome == VolumeOutcome.Rejected
}

class VolumeReview(val volume: RetainedVolume, val plan: String, private val expires: String, private val proof: String) {
    override fun toString() = "VolumeReview"
    fun valid() = volume.eligible && Instant.parse(expires).isAfter(Instant.now())
    fun request(): JsonBody {
        val review = JSONObject().put("planId", plan).put("applicationId", volume.applicationId)
            .put("key", volume.key).put("name", volume.name).put("instanceRemovalPlanId", volume.instancePlan)
            .put("expiresAt", expires).put("proof", proof)
        return JsonBody().raw("review", review.toString()).string("confirmedApplicationId", volume.applicationId)
            .string("confirmedVolumeName", volume.name)
    }
}

internal object RetainedVolumes {
    const val path = "/api/v1.0/application-deployments/catalog-removal/volumes"
    private val plan = Regex("uplan-[a-f0-9]{32}")
    private val keyFormat = Regex("[a-z][a-z0-9_-]{0,31}")
    fun route(row: RetainedVolume): String {
        require(row.applicationId == InstallationRoutes.canonicalId(row.applicationId) && keyFormat.matches(row.key))
        return path + "/" + row.applicationId + "/" + row.key
    }
    fun receiptRoute(review: VolumeReview): String {
        require(plan.matches(review.plan))
        return route(review.volume) + "/receipts/" + review.plan
    }
    private fun parse(json: JSONObject, id: String, key: String): VolumeReceipt {
        require(json.length() == 5 && json.get("applicationId") == id && json.get("key") == key)
        Instant.parse(json.getString("recordedAt"))
        val outcome = when (json.get("outcome")) {
            "removed" -> VolumeOutcome.Removed
            "rejected" -> VolumeOutcome.Rejected
            "unverified" -> VolumeOutcome.Unverified
            else -> error("Invalid volume outcome")
        }
        return VolumeReceipt((json.get("planId") as String).also { require(plan.matches(it)) }, outcome)
    }
    fun receipt(text: String, review: VolumeReview) =
        parse(JSONObject(text), review.volume.applicationId, review.volume.key).also { require(it.plan == review.plan) }

    fun inventory(text: String): List<RetainedVolume> {
        val rows = JSONArray(text)
        return List(rows.length()) { i ->
            val json = rows.getJSONObject(i)
            val id = json.get("applicationId") as String
            val key = json.get("key") as String
            require(json.length() == 6 && json.has("lastAttempt"))
            val last = if (json.isNull("lastAttempt")) null else parse(json.getJSONObject("lastAttempt"), id, key)
            val row = RetainedVolume(id, key, json.get("name") as String, json.get("instanceRemovalPlanId") as String, last)
            route(row)
            val compact = id.replace("-", "")
            require(plan.matches(row.instancePlan) && (row.name == "relaxkonos-ad-" + compact.take(12) + "-" + key ||
                row.name == "relaxkonos-ca-${compact}_$key"))
            Instant.parse(json.getString("retiredAt"))
            row
        }.also {
            require(it.distinctBy { row -> row.name }.size == it.size)
            require(it.distinctBy { row -> row.applicationId to row.key }.size == it.size)
        }
    }
    fun review(text: String, row: RetainedVolume): VolumeReview {
        val json = JSONObject(text)
        val proof = json.get("proof") as String
        require(json.length() == 7 && json.get("applicationId") == row.applicationId && json.get("key") == row.key &&
            json.get("name") == row.name && json.get("instanceRemovalPlanId") == row.instancePlan && proof.length in 1..4096)
        return VolumeReview(row, json.get("planId") as String, json.get("expiresAt") as String, proof).also {
            require(it.valid() && plan.matches(it.plan) && it.plan != row.lastAttempt?.plan)
        }
    }
}
