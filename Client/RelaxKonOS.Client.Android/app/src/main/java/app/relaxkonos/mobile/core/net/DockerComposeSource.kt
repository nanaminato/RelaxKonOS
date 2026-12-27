package app.relaxkonos.mobile.core.net

import java.time.OffsetDateTime
import org.json.JSONArray
import org.json.JSONObject

private val digest = Regex("[0-9A-F]{64}")

data class DockerSourceTarget(val projectRef: String, val revision: String) {
    init { require(digest.matches(projectRef) && digest.matches(revision)) }
    internal fun body() = JsonBody().string("projectRef", projectRef).string("expectedRevision", revision)
}

data class DockerSourceSelection(val root: String, val files: List<String>, val environmentFiles: List<String>,
    val profiles: List<String>) {
    fun valid(): Boolean {
        val paths = files + environmentFiles
        val windows = Regex("^[A-Za-z]:\\\\").containsMatchIn(root)
        val parts = when {
            windows -> root.drop(3).split('\\')
            root.startsWith('/') -> root.drop(1).split('/')
            else -> return false
        }
        if (root.length > 4096 || root.any(Char::isISOControl) || parts.any { it in listOf("", ".", "..") }) return false
        return files.size in 1..16 && environmentFiles.size <= 16 && profiles.size <= 32 &&
            profiles.all { it.matches(Regex("[A-Za-z0-9][A-Za-z0-9_.-]{0,127}")) } &&
            profiles.distinct().size == profiles.size && paths.distinctBy { if (windows) it.lowercase() else it }.size == paths.size &&
            paths.all { path -> root.length + path.length + 1 <= 4096 && ':' !in path && !path.any(Char::isISOControl) &&
                path.split('/', '\\').none { it in listOf("", ".", "..") } }
    }

    internal fun body(): JsonBody {
        require(valid())
        return JsonBody().string("root", root).raw("files", JSONArray(files).toString())
            .raw("environmentFiles", JSONArray(environmentFiles).toString()).raw("profiles", JSONArray(profiles).toString())
    }
}

class DockerSourceTicket(val sourceRef: String, val revision: String, val expiresAt: Long)
data class DockerSourceImpact(val service: String, val change: String, val existing: Int, val mounts: Int, val ports: Int)
data class DockerSourceReport(val services: List<DockerSourceImpact>, val issues: List<String>, val expiresAt: Long?)

internal object DockerSourceWire {
    private fun JSONObject.expiry(): Long = OffsetDateTime.parse(get("expiresAt") as String).let {
        require(it.offset.totalSeconds == 0 && it.year > 1)
        it.toEpochSecond().also { time -> require(time > System.currentTimeMillis() / 1000) }
    }
    private fun JSONObject.count(key: String) = (get(key) as Int).also { require(it >= 0) }

    fun ticket(body: String): DockerSourceTicket = with(JSONObject(body)) {
        val ref = get("sourceRef") as String
        val revision = get("sourceRevision") as String
        require(ref.length in 1..131072 && ref.isNotBlank() && digest.matches(revision))
        DockerSourceTicket(ref, revision, expiry())
    }

    fun report(body: String, ticket: DockerSourceTicket): DockerSourceReport = with(JSONObject(body)) {
        require(get("sourceRevision") == ticket.revision && ticket.expiresAt > System.currentTimeMillis() / 1000)
        val issues = getJSONArray("issues").let { a ->
            List(a.length()) { (a.get(it) as String).also { code -> require(code.isNotBlank()) } }
        }
        val rows = getJSONArray("services")
        if (issues.isNotEmpty()) {
            require(rows.length() == 0 && get("reviewId") === JSONObject.NULL && get("expiresAt") === JSONObject.NULL)
            return DockerSourceReport(emptyList(), issues, null)
        }
        val id = get("reviewId") as String
        require(id.length in 1..4096 && id.isNotBlank() && rows.length() > 0)
        val services = List(rows.length()) { index ->
            with(rows.getJSONObject(index)) {
                val service = get("service") as String
                val change = get("change") as String
                require(service.isNotBlank() && change in setOf("create", "possible_replacement", "retain_orphan"))
                DockerSourceImpact(service, change, count("existingContainers"), count("namedMounts"), count("publishedPorts"))
            }
        }
        require(services.distinctBy { it.service }.size == services.size)
        DockerSourceReport(services, issues, minOf(expiry(), ticket.expiresAt))
    }
}
