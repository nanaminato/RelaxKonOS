package app.relaxkonos.mobile.core.net

import java.time.Instant
import java.util.UUID
import org.json.JSONObject

/** Short-lived and foreground-only. Never serialize this into a browser or control journal. */
class CatalogRemovalReview(
    val applicationId: String, val revisionId: String, val name: String, val planId: String,
    val revisionCount: Int, val secretVersionCount: Int, val preservedVolumeCount: Int,
    private val expiresAt: String, private val proof: String,
) {
    override fun toString() = "CatalogRemovalReview"
    fun valid() = Instant.parse(expiresAt).isAfter(Instant.now())
    fun request(): JsonBody {
        val review = JSONObject().put("planId", planId).put("applicationId", applicationId).put("name", name)
            .put("revisionId", revisionId).put("revisionCount", revisionCount).put("secretVersionCount", secretVersionCount)
            .put("preservedVolumeCount", preservedVolumeCount).put("expiresAt", expiresAt).put("proof", proof)
        return JsonBody().raw("review", review.toString()).string("confirmedApplicationId", applicationId)
            .string("confirmedName", name)
    }
}

data class CatalogRemovalReceipt(val applicationId: String, val planId: String)

internal object CatalogRemovalWire {
    private val plan = Regex("uplan-[a-f0-9]{32}")
    fun review(text: String, id: String): CatalogRemovalReview {
        val json = JSONObject(text)
        fun count(key: String) = (json.get(key) as Int).also { require(it >= 0) }
        val value = CatalogRemovalReview(json.getString("applicationId"), json.getString("revisionId"),
            json.getString("name"), json.getString("planId"), count("revisionCount"), count("secretVersionCount"),
            count("preservedVolumeCount"), json.getString("expiresAt"), json.get("proof") as String)
        require(json.length() == 9 && value.applicationId == id && value.revisionCount > 0 && value.name.isNotBlank())
        require(UUID.fromString(value.revisionId).toString() == value.revisionId && plan.matches(value.planId))
        require(json.getString("proof").length in 1..4096 && value.valid())
        return value
    }

    fun receipt(text: String, id: String, planId: String): CatalogRemovalReceipt {
        val json = JSONObject(text)
        require(json.length() == 3 && plan.matches(planId) && json.getString("applicationId") == id
            && json.getString("planId") == planId && Instant.parse(json.getString("committedAt")).isAfter(Instant.EPOCH))
        return CatalogRemovalReceipt(id, planId)
    }
}
