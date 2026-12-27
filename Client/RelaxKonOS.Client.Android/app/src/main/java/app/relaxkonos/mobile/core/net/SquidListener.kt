package app.relaxkonos.mobile.core.net

import java.time.Instant
import java.time.OffsetDateTime
import java.time.ZoneOffset
import org.json.JSONObject

data class SquidListenerTarget(val instance: String, val key: String, val revision: String, val port: Int, val running: Boolean)
data class SquidListenerReview(val target: SquidListenerTarget, val desired: Int, val expiresAt: String, val id: String) {
    val valid get() = OffsetDateTime.parse(expiresAt).let {
        it.offset == ZoneOffset.UTC && it.toInstant().isAfter(Instant.now())
    }
}
data class SquidListenerReport(val review: SquidListenerReview, val outcome: String, val validationId: String?) {
    val operationId get() = requireNotNull(validationId).take(32).lowercase().let {
        InstallationRoutes.canonicalId(listOf(it.take(8),it.substring(8,12),it.substring(12,16),it.substring(16,20),it.takeLast(12)).joinToString("-"))
    }
}
data class SquidListenerReceipt(val operationId: String, val outcome: String)

internal object SquidListenerWire {
    const val root = SquidWire.ROOT + "/native/listener/"
    private val digest = Regex("[0-9A-F]{64}")
    private fun JSONObject.exact(vararg names: String) = apply { require(keys().asSequence().toSet() == names.toSet()) }

    fun intent(target: SquidListenerTarget, desired: Int): JSONObject {
        require(target.port in 1024..65535 && desired in 1024..65535 && desired != target.port)
        require(listOf(target.instance,target.key,target.revision).all(digest::matches))
        return JSONObject().put("instanceRef",target.instance).put("resourceKey",target.key)
            .put("expectedRevision",target.revision).put("desiredPort",desired)
    }

    fun review(value: JSONObject, target: SquidListenerTarget, desired: Int): SquidListenerReview {
        value.exact("intent","previousPort","running","expiresAt","reviewId")
        val request = value.getJSONObject("intent").exact("instanceRef","resourceKey","expectedRevision","desiredPort")
        val expected = intent(target,desired)
        require(expected.keys().asSequence().all { request.get(it) == expected.get(it) })
        require(value.get("previousPort") == target.port && value.get("running") == target.running)
        val expiresAt = value.get("expiresAt") as String
        val id = value.get("reviewId") as String
        require(digest.matches(id))
        return SquidListenerReview(target, desired, expiresAt, id).also { require(it.valid) }
    }

    fun body(review: SquidListenerReview): JSONObject {
        require(review.valid && digest.matches(review.id))
        return JSONObject().put("intent",intent(review.target,review.desired)).put("previousPort",review.target.port)
            .put("running",review.target.running).put("expiresAt",review.expiresAt).put("reviewId",review.id)
    }

    fun report(payload: String, expected: SquidListenerReview): SquidListenerReport {
        val result = JSONObject(payload)
        require(review(result.getJSONObject("review"),expected.target,expected.desired) == expected)
        val outcome = result.get("outcome") as String
        require(outcome in setOf("accepted","rejected","unavailable","changed","timedOut"))
        val id = if (result.isNull("validationId")) null else result.get("validationId") as String
        if (outcome == "accepted") require(id != null && digest.matches(id)) else require(id == null)
        return SquidListenerReport(expected,outcome,id)
    }

    fun submit(report: SquidListenerReport): JsonBody {
        require(report.outcome == "accepted" && digest.matches(requireNotNull(report.validationId)))
        return SquidWire.body(JSONObject().put("confirmed",true).put("report",JSONObject()
            .put("review",body(report.review)).put("outcome",report.outcome).put("validationId",report.validationId)))
    }

    fun receipt(payload: String, id: String): SquidListenerReceipt {
        val value = JSONObject(payload).exact("operationId","result")
        require(value.get("operationId") == InstallationRoutes.canonicalId(id))
        val result = value.getJSONObject("result").exact("commit","outcome")
        val commit = result.get("commit") as String
        val outcome = result.get("outcome") as String
        require(when (commit) {
            "published" -> outcome in setOf("configurationOnly","verified","reconciledCandidate","reconcile")
            "restored" -> outcome in setOf("compensated","reconciledOriginal","reconcile")
            "notSubmitted" -> outcome in setOf("conflict","denied","invalid","reconcile")
            "unknown" -> outcome == "reconcile"
            else -> false
        })
        return SquidListenerReceipt(id,outcome)
    }
}
