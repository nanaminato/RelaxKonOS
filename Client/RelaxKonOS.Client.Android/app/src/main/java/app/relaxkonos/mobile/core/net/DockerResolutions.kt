package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

data class DockerResolutionTarget(val resource: String, val operationId: String) {
    internal fun body() = JsonBody().string("resource", resource).string("operationId", operationId)
    init {
        require(operationId == InstallationRoutes.canonicalId(operationId) && operationId.any { it != '-' && it != '0' })
        require(resource in setOf("container", "container_creation", "image", "image_build", "image_import", "image_pull", "volume", "network", "network_creation"))
    }
}

data class DockerResolutionReview(val target: DockerResolutionTarget, val action: String, val identity: String,
    val observedState: String, val observedId: String?, val observedName: String?,
    val effect: String, val beforeRevision: String, val currentRevision: String, val revision: String, val expiresAt: Long, val reviewId: String) {
    init { require(effect in setOf("expected", "unchanged", "diverged")) }
    internal fun body(): JsonBody {
        val facts = JsonBody().objectField("target", target.body()).string("action", action).string("identity", identity)
            .string("observedState", observedState).string("observedId", observedId).string("observedName", observedName)
            .string("effect", effect).string("beforeRevision", beforeRevision).string("currentRevision", currentRevision)
        val proof = JsonBody().string("operationId", target.operationId).objectField("change", facts)
            .string("revision", revision).raw("expiresAt", expiresAt.toString()).string("reviewId", reviewId)
        return JsonBody().objectField("review", proof).bool("confirmed", true)
    }
}

internal object DockerResolutionWire {
    private fun target(json: JSONObject) = DockerResolutionTarget(json.getString("resource"), json.getString("operationId"))
    fun pending(body: String): List<DockerResolutionTarget> {
        val items = JSONArray(body)
        return List(items.length()) { target(items.getJSONObject(it)) }.also { require(it.distinct().size == it.size) }
    }
    fun review(body: String, expected: DockerResolutionTarget): DockerResolutionReview {
        val json = JSONObject(body)
        val facts = json.getJSONObject("change")
        require(target(facts.getJSONObject("target")) == expected && json.getString("operationId") == expected.operationId)
        fun field(name: String) = facts.getString(name).also { require(it.isNotBlank() && it.none(Char::isISOControl)) }
        return DockerResolutionReview(expected, field("action"), field("identity"), field("observedState"),
            if (facts.isNull("observedId")) null else field("observedId"),
            if (facts.isNull("observedName")) null else field("observedName"),
            field("effect"), field("beforeRevision"), field("currentRevision"), json.getString("revision"), json.getLong("expiresAt"),
            json.getString("reviewId")).also {
                require(it.expiresAt > System.currentTimeMillis() / 1000)
                require(listOf(it.beforeRevision, it.currentRevision, it.revision, it.reviewId).all { value -> value.length == 64 })
            }
    }
}
