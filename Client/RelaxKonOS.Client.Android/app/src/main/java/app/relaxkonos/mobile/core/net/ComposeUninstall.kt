package app.relaxkonos.mobile.core.net

import java.security.MessageDigest
import java.time.Instant
import org.json.JSONObject

class ComposeUninstallReview internal constructor(val project: String, val plan: String, val revision: String,
    val expiry: Instant, private val proof: String) {
    // Keep the server timestamp intact for confirmation. Clock skew must not increase local exposure.
    val localDeadline = minOf(expiry, Instant.now().plusSeconds(300))
    internal fun request() = JsonBody().raw("review", JSONObject().put("projectName", project).put("planId", plan)
        .put("revision", revision).put("reviewId", proof).put("expiresAt", expiry.toString()).toString()).bool("confirmed", true)
    override fun toString() = "ComposeUninstallReview(redacted)"
}

class ComposeUninstallGrant internal constructor(val review: ComposeUninstallReview, val id: String, val expiry: Instant) {
    override fun toString() = "ComposeUninstallGrant(redacted)"
}

internal object ComposeUninstallWire {
    const val root = "/api/v1.0/docker/compose/sources"
    fun path(project: String): String {
        require(project.matches(Regex("[a-z0-9][a-z0-9_-]{0,62}")))
        return "$root/$project/uninstall"
    }

    fun review(body: String, project: String): ComposeUninstallReview {
        val json = JSONObject(body)
        val plan = json.get("planId") as String
        val revision = json.get("revision") as String
        val proof = json.get("reviewId") as String
        val expiry = Instant.parse(json.get("expiresAt") as String)
        require(json.get("projectName") == project && plan.matches(Regex("uplan-[a-f0-9]{32}")) &&
            plan != "uplan-" + "0".repeat(32) && revision.matches(Regex("[0-9A-F]{64}")) &&
            proof.matches(Regex("[0-9]{10}[.][A-F0-9]{64}")) && expiry == Instant.ofEpochSecond(proof.take(10).toLong()) &&
            expiry > Instant.now() && expiry <= Instant.now().plusSeconds(305))
        return ComposeUninstallReview(project, plan, revision, expiry, proof)
    }

    fun grant(body: String, review: ComposeUninstallReview): ComposeUninstallGrant {
        val json = JSONObject(body)
        val id = json.get("authorizationId") as String
        val expiry = Instant.parse(json.get("expiresAt") as String)
        val prefix = MessageDigest.getInstance("SHA-256").digest(review.project.toByteArray()).take(16)
            .joinToString("") { "%02x".format(it) }
        require(json.get("planId") == review.plan && json.get("projectName") == review.project &&
            id.matches(Regex("cps-$prefix-[a-f0-9]{64}")) && expiry <= review.expiry && expiry > Instant.now())
        return ComposeUninstallGrant(review, id, minOf(expiry, review.localDeadline))
    }
}
