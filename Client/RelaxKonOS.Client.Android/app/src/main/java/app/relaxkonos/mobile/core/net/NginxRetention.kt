package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONArray
import org.json.JSONObject

data class NginxRecovery(val originalPlan: String, val digest: String, val committed: Boolean)
data class RetainedNginx(val id: String, val revision: String, val files: Int, val directories: Int,
    val bytes: Long, val recovery: NginxRecovery?)
data class NginxRemovalReceipt(val plan: String, val id: String, val revision: String)

class NginxRetentionReview internal constructor(val target: RetainedNginx, val plan: String,
    val expiry: Instant, private val payload: String) {
    val receiptPlan get() = target.recovery?.originalPlan ?: plan
    internal fun request() = JsonBody().raw("review", payload).bool("confirmed", true)
    override fun toString() = "NginxRetentionReview(redacted)"
}

class NginxRetentionGrant internal constructor(val review: NginxRetentionReview, val code: String, val expiry: Instant) {
    override fun toString() = "NginxRetentionGrant(redacted)"
}

internal object NginxRetentionWire {
    val root = WebPublishingRoutes.servers() + "/nginx/retained"
    fun validPlan(value: String) = value.matches(Regex("uplan-[a-f0-9]{32}")) && value != "uplan-" + "0".repeat(32)
    fun targetPath(target: RetainedNginx) = "$root/${InstallationRoutes.canonicalId(target.id)}/uninstall"
    fun receiptPath(plan: String): String {
        require(validPlan(plan))
        return "$root/uninstall/receipts/$plan"
    }
    private fun JSONObject.id() = (get("id") as String).also {
        require(InstallationRoutes.canonicalId(it) == it && it != "00000000-0000-0000-0000-000000000000")
    }
    private fun JSONObject.digest(field: String) = (get(field) as String).also { require(it.matches(Regex("[A-F0-9]{64}"))) }
    private fun JSONObject.plan(field: String) = (get(field) as String).also { require(validPlan(it)) }
    private fun target(json: JSONObject): RetainedNginx = with(json) {
        require(length() == 6 && has("recovery"))
        val recovery = if (isNull("recovery")) null else with(getJSONObject("recovery")) {
            require(length() == 3)
            NginxRecovery(plan("originalPlanId"), digest("digest"), get("receiptCommitted") as Boolean)
        }
        val files = get("files") as Int
        val directories = get("directories") as Int
        val bytes = (get("bytes") as Number).toString().toLong()
        require(files in 1..4096 && directories in 0..(4096 - files) && bytes in 1L..268435456L)
        RetainedNginx(id(), digest("revision"), files, directories, bytes, recovery)
    }
    fun inventory(body: String): List<RetainedNginx> = with(JSONArray(body)) {
        require(length() <= 128)
        List(length()) { target(getJSONObject(it)) }.also { require(it.distinctBy { row -> row.id }.size == it.size) }
    }
    fun review(body: String, expected: RetainedNginx): NginxRetentionReview = with(JSONObject(body)) {
        val expiry = Instant.ofEpochSecond((get("expiresUnixSeconds") as Number).toString().toLong())
        val plan = plan("planId")
        require(length() == 4 && target(getJSONObject("target")) == expected && plan != expected.recovery?.originalPlan &&
            expiry > Instant.now() && expiry <= Instant.now().plusSeconds(305))
        digest("proof")
        NginxRetentionReview(expected, plan, expiry, toString())
    }
    fun grant(body: String, review: NginxRetentionReview): NginxRetentionGrant = with(JSONObject(body)) {
        val expiry = Instant.parse(get("expiresAt") as String)
        val code = get("authorizationId") as String
        val prefix = review.target.id.replace("-", "")
        require(length() == 4 && plan("planId") == review.plan && id() == review.target.id &&
            code.matches(Regex("ngx-$prefix-[a-f0-9]{64}")) && expiry <= review.expiry && expiry > Instant.now())
        NginxRetentionGrant(review, code, expiry)
    }
    fun receipt(body: String, expected: String): NginxRemovalReceipt = with(JSONObject(body)) {
        require(length() == 3 && plan("planId") == expected)
        NginxRemovalReceipt(expected, id(), digest("revision"))
    }
}
