package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

/** Android projection of the Docker REST contract. YAML execution remains entirely server-owned. */
data class DockerStatus(val available: Boolean, val problemCode: String, val serverVersion: String, val operatingSystem: String, val architecture: String)
data class DockerResourceCatalog(val containers: List<DockerContainer>, val images: List<DockerImage>,
    val networks: List<DockerNetwork>, val volumes: List<DockerVolume>)
data class DockerContainer(val id: String, val names: String, val image: String, val state: String, val status: String)
data class DockerImage(val id: String, val repository: String, val tag: String, val size: String, val createdSince: String)
data class DockerNetwork(val id: String, val name: String, val driver: String, val scope: String)
data class DockerVolume(val name: String, val driver: String, val mountpoint: String)
/** [usedBy] lists containers — running or stopped — that still reference the volume. The server
 * refuses to delete an in-use volume, so this is the impact shown before a deletion is attempted. */
data class DockerVolumeDetails(val name: String, val driver: String, val mountpoint: String, val usedBy: List<String>, val labels: Map<String, String>)
data class DockerStack(val name: String, val status: String, val configFiles: String, val configDirectory: String)
data class DockerStackService(val service: String, val container: String, val image: String, val state: String, val status: String)
data class DockerLogs(val lines: List<String>, val truncated: Boolean)
data class DockerOperation(val success: Boolean, val problemCode: String, val logLines: List<String>, val logTruncated: Boolean)

/** What the server's Compose parser resolved for a definition. Nothing has been applied. */
data class DockerStackActionReview(
    val projectName: String, val action: String, val revision: String, val reviewId: String,
    val containers: Int, val networks: Int, val volumes: Int,
) {
    init {
        require(projectName.matches(Regex("[a-z0-9][a-z0-9_-]{0,62}")))
        require(action in setOf("start", "stop", "restart", "delete", "discard"))
        require(revision.matches(Regex("[0-9A-F]{64}")) && reviewId.matches(Regex("[0-9]{10}[.][0-9A-F]{64}")))
        require(containers >= 0 && networks >= 0 && volumes >= 0)
        require(action != "discard" || containers == 0 && networks == 0 && volumes == 0)
    }
    override fun toString() = "DockerStackActionReview(redacted)"
}

data class DockerStackPreviewService(val service: String, val image: String, val ports: List<String>)
data class DockerStackPreview(
    val projectName: String,
    val definitionVersion: String,
    val services: List<DockerStackPreviewService>,
    val volumes: List<String>,
    val networks: List<String>,
)

/**
 * Lifecycle of one durable stack operation. An unrecognised value from a newer server is kept as
 * [UNKNOWN] instead of crashing the parser or being shown as a state it is not.
 */
enum class DockerStackOperationKind(val wire: String) {
    DEPLOY("deploy"), START("start"), STOP("stop"), RESTART("restart"), DELETE("delete"), DISCARD("discard"), UNKNOWN("");

    companion object {
        fun fromWire(value: String): DockerStackOperationKind = entries.firstOrNull { it.wire == value } ?: UNKNOWN
    }
}

/**
 * [PARTIAL_FAILED] and [INTERRUPTED] are terminal but do not mean "nothing happened": the first means
 * some services are not in their desired state, and the second means the server restarted while the
 * operation was active and the project was observed rather than replayed.
 */
enum class DockerStackOperationState(val wire: String) {
    QUEUED("queued"), RUNNING("running"), SUCCEEDED("succeeded"), PARTIAL_FAILED("partialFailed"),
    FAILED("failed"), CANCELLED("cancelled"), INTERRUPTED("interrupted"), UNKNOWN("");

    /** True while the server may still change the outcome. */
    val active: Boolean get() = this == QUEUED || this == RUNNING

    /** True once the caller has to decide whether to retry, stop, or remove the project. */
    val needsAttention: Boolean get() = this == PARTIAL_FAILED || this == INTERRUPTED || this == FAILED

    companion object {
        fun fromWire(value: String): DockerStackOperationState = entries.firstOrNull { it.wire == value } ?: UNKNOWN
    }
}

/**
 * A durable Compose operation. It is the authoritative answer to "what happened to my stack", so a
 * client that lost its connection reads this record instead of guessing from a broken request.
 */
data class DockerStackOperation(
    val operationId: String,
    val projectName: String,
    val kind: DockerStackOperationKind,
    val state: DockerStackOperationState,
    val stage: String,
    val problemCode: String?,
    val recoveryProblemCode: String?,
    val createdAt: String,
    val cancellable: Boolean,
    val services: List<DockerStackService>,
)

/** Bounded, sanitized output of the step that produced an operation outcome. */
data class DockerStackOperationDiagnostics(val lines: List<String>, val truncated: Boolean)

/** Kept here with the models so routes cannot be scattered through Compose screens. */
object DockerRoutes {
    private const val ROOT = "/api/v1.0/docker"
    const val INVENTORY = "$ROOT/inventory"
    const val STATUS = "$ROOT/status"
    const val CATALOG = "$ROOT/inventory/catalog"
    const val STACKS = "$ROOT/stacks"
    const val SOURCE = "$ROOT/compose/source"
    const val SOURCE_REVIEW = "$ROOT/compose/review"
    const val DRAFT_APPLY = "$ROOT/compose/drafts/apply"
    const val DRAFT_REVIEW = "$ROOT/compose/drafts/review"
    const val STACK_OPERATION_BY_REQUEST = "$ROOT/stack-operations/by-request"
    fun containerLogs(id: String, tail: Int) = DockerResourceRoutes.resource(DockerResourceKind.Containers, id) + "/logs?tail=$tail"
    fun stackServices(name: String) = "$STACKS/${encodePath(name)}/services"
    fun volumeDetails(name: String) = "$ROOT/volumes/${encodePath(name)}"
    private fun projectAction(name: String, action: String): String {
        require(action in setOf("start", "stop", "restart", "delete", "discard"))
        require(name.matches(Regex("[a-z0-9][a-z0-9_-]{0,62}")))
        return "$ROOT/compose/projects/${encodePath(name)}/$action"
    }
    fun actionReview(name: String, action: String) = projectAction(name, action) + "/review"
    fun actionApply(name: String, action: String) = projectAction(name, action) + "/apply"
    fun stackOperations(name: String, limit: Int) = "$STACKS/${encodePath(name)}/operations?limit=$limit"
    fun stackOperation(operationId: String) = "$ROOT/stack-operations/${encodePath(operationId)}"
    fun stackOperationDiagnostics(operationId: String) = "$ROOT/stack-operations/${encodePath(operationId)}/diagnostics"
    fun stackOperationCancel(operationId: String) = "$ROOT/stack-operations/${encodePath(operationId)}/cancel"
    private fun encodePath(value: String) = java.net.URLEncoder.encode(value, "UTF-8")
}

internal object DockerWire {
    fun status(body: String): DockerStatus = JSONObject(body).let { json ->
        DockerStatus(json.getBoolean("isAvailable"), json.getString("problemCode"), nullableStatus(json, "serverVersion"),
            nullableStatus(json, "operatingSystem"), nullableStatus(json, "architecture"))
    }
    fun catalog(body: String): DockerResourceCatalog {
        val data = JSONObject(body)
        fun <T> rows(key: String, mapper: (JSONObject) -> T): List<T> = data.getJSONArray(key).let { array ->
            List(array.length()) { mapper(array.getJSONObject(it)) }
        }
        val catalog = DockerResourceCatalog(
            rows("containers") { json -> DockerContainer(json.getString("id"), json.getString("names"), json.getString("image"), json.getString("state"), json.getString("status")) },
            rows("images") { json -> DockerImage(json.getString("id"), json.getString("repository"), json.getString("tag"), json.getString("size"), json.getString("createdSince")) },
            rows("networks") { json -> DockerNetwork(json.getString("id"), json.getString("name"), json.getString("driver"), json.getString("scope")) },
            rows("volumes") { json -> DockerVolume(json.getString("name"), json.getString("driver"), json.getString("mountpoint")) }
        )
        val id = Regex("[0-9a-f]{64}")
        val image = Regex("sha256:[0-9a-f]{64}")
        require(catalog.containers.all { id.matches(it.id) && it.names.isNotBlank() } &&
            catalog.containers.distinctBy { it.id }.size == catalog.containers.size)
        require(catalog.images.all { image.matches(it.id) } &&
            catalog.images.distinctBy { Triple(it.id, it.repository, it.tag) }.size == catalog.images.size)
        require(catalog.networks.all { id.matches(it.id) && it.name.isNotBlank() } &&
            catalog.networks.distinctBy { it.id }.size == catalog.networks.size)
        require(catalog.volumes.all { it.name.isNotBlank() } &&
            catalog.volumes.distinctBy { it.name }.size == catalog.volumes.size)
        return catalog
    }
    fun volumeDetails(body: String) = DockerResourceWire.volume(body)
    fun stacks(body: String) = array(body) { json -> DockerStack(json.optString("name"), json.optString("status"), json.optString("configFiles"), json.optString("configDirectory")) }
    fun services(body: String) = array(body) { json -> service(json) }
    fun logs(body: String) = JSONObject(body).let { DockerLogs(it.getJSONArray("lines").let { a -> require(a.length() <= 1000); List(a.length()) { a.getString(it) } }, it.getBoolean("truncated")) }
    fun operation(body: String) = JSONObject(body).let {
        require(it.has("logLines"))
        DockerOperation(it.getBoolean("success"), it.getString("problemCode"), if (it.isNull("logLines")) emptyList() else it.getJSONArray("logLines").strings(), it.getBoolean("logTruncated"))
    }
    private fun nullableStatus(json: JSONObject, key: String): String { require(json.has(key)); return if (json.isNull(key)) "" else json.getString(key) }
    fun actionReview(body: String, name: String, action: String): DockerStackActionReview {
        val json = JSONObject(body)
        require(json.get("projectName") == name && json.get("action") == action)
        return DockerStackActionReview(name, action, json.get("revision") as String, json.get("reviewId") as String,
            json.get("containers") as Int, json.get("networks") as Int, json.get("volumes") as Int)
    }

    fun preview(body: String): DockerStackPreview = JSONObject(body).let { json ->
        DockerStackPreview(
            json.optString("projectName"), json.optString("definitionVersion"),
            (json.optJSONArray("services") ?: JSONArray()).let { array ->
                List(array.length()) { index ->
                    val item = array.getJSONObject(index)
                    DockerStackPreviewService(item.optString("service"), item.optString("image"), item.optJSONArray("ports").strings())
                }
            },
            json.optJSONArray("volumes").strings(), json.optJSONArray("networks").strings())
    }
    fun stackOperation(body: String): DockerStackOperation = JSONObject(body).let { json ->
        DockerStackOperation(
            json.optString("operationId"), json.optString("projectName"),
            DockerStackOperationKind.fromWire(json.optString("kind")), DockerStackOperationState.fromWire(json.optString("state")),
            json.optString("stage"), json.optNullableString("problemCode"), json.optNullableString("recoveryProblemCode"),
            json.optString("createdAt"), json.optBoolean("cancellable"),
            (json.optJSONArray("services") ?: JSONArray()).let { array -> List(array.length()) { service(array.getJSONObject(it)) } })
    }
    fun stackOperations(body: String) = array(body) { json -> stackOperation(json.toString()) }
    fun diagnostics(body: String) = JSONObject(body).let { DockerStackOperationDiagnostics(it.optJSONArray("lines").strings(), it.optBoolean("truncated")) }
    private fun service(json: JSONObject) = DockerStackService(json.optString("service"), json.optString("container"), json.optString("image"), json.optString("state"), json.optString("status"))
    private fun <T> array(body: String, mapper: (JSONObject) -> T): List<T> = JSONArray(body).let { array -> List(array.length()) { mapper(array.getJSONObject(it)) } }
    private fun JSONArray?.strings(): List<String> = if (this == null) emptyList() else List(length()) { optString(it) }
}
