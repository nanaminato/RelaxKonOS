package app.relaxkonos.mobile.core.net

import java.time.OffsetDateTime
import org.json.JSONObject

data class DockerInventory(
    val resourceCoverage: String,
    val projectCoverage: String,
    val resources: Map<String, Resource>,
    val projects: List<Project>,
) {
    data class Resource(val kind: String, val name: String, val state: String, val consumers: List<String>, val compose: Boolean)
    data class Project(val name: String?, val conflict: Boolean, val missing: List<String>, val members: List<Member>,
        val sourceTarget: DockerSourceTarget?)
    data class Member(val container: String, val service: String?)
}

/** References are usable only within this response. A Compose label is not authority to change a project. */
internal object DockerInventoryWire {
    private val identifier = Regex("[A-Za-z0-9_.-]{1,128}")
    private fun JSONObject.id(field: String) = (get(field) as String).also { require(it.matches(identifier)) }
    private fun JSONObject.text(field: String) = (get(field) as String).also { require(it.isNotBlank()) }
    private fun JSONObject.nullable(field: String) = if (get(field) === JSONObject.NULL) null else get(field) as String
    private fun JSONObject.rows(field: String) = getJSONArray(field).let { a -> List(a.length()) { a.getJSONObject(it) } }
    private fun JSONObject.strings(field: String) = getJSONArray(field).let { a -> List(a.length()) { a[it] as String } }

    fun parse(body: String): DockerInventory {
        val root = JSONObject(body)
        val keys = mutableSetOf<String>()
        var observed: OffsetDateTime? = null
        fun projection(name: String, provider: String, accept: (String, JSONObject, String?) -> Unit): String {
            val part = root.getJSONObject(name)
            val summary = part.getJSONObject("summary")
            val date = OffsetDateTime.parse(summary.text("observedAtUtc"))
            require(date.offset.totalSeconds == 0 && date.year > 1 && (observed == null || date == observed))
            observed = date
            val result = ObservationSummaryWire.coverage(summary)
            val rows = part.rows("items")
            require(rows.isEmpty() || result in setOf("complete", "partial"))
            for (row in rows) {
                val key = row.text("resourceKey")
                require(row.id("providerId") == provider && keys.add(key))
                row.id("origin")
                require(row.nullable("revision")?.isBlank() != true)
                val actions = mutableSetOf<String>()
                for (action in row.rows("actions")) {
                    require(actions.add(action.id("action")))
                    when (action.id("availability")) {
                        "allowed" -> require(action.nullable("reasonCode") == null)
                        "denied", "unknown", "requiresConfirmation" -> action.id("reasonCode")
                        else -> error("Unknown action availability")
                    }
                }
                accept(key, row.getJSONObject("value"), row.nullable("revision"))
            }
            return result
        }
        val resources = linkedMapOf<String, DockerInventory.Resource>()
        val resourceCoverage = projection("resources", "docker.engine") { key, item, _ ->
            val kind = item.id("kind")
            require(kind in setOf("container", "image", "volume", "network"))
            val consumers = item.strings("volumeConsumers")
            val compose = item.get("hasComposeHint") as Boolean
            require(kind == "volume" || consumers.isEmpty())
            require(!compose || kind == "container")
            resources[key] = DockerInventory.Resource(kind, item.text("name"), item.get("state") as String, consumers, compose)
        }
        resources.values.forEach { row ->
            require(row.consumers.distinct().size == row.consumers.size && row.consumers.all { resources[it]?.kind == "container" })
        }
        val projects = mutableListOf<DockerInventory.Project>()
        val assigned = mutableSetOf<String>()
        val projectCoverage = projection("projects", "docker.compose") { ref, item, revision ->
            val conflict = item.get("associationConflict") as Boolean
            val project = item.nullable("name")
            require(conflict || !project.isNullOrBlank())
            val missing = item.strings("missingInputs")
            require(missing.all(identifier::matches))
            val members = item.rows("members").map { member ->
                val key = member.text("containerRef")
                val container = requireNotNull(resources[key])
                require(assigned.add(key) && container.compose && container.state == member.get("state"))
                val service = member.nullable("service")
                require(conflict || !service.isNullOrBlank())
                DockerInventory.Member(key, service)
            }
            require(members.isNotEmpty())
            val target = if (resourceCoverage == "complete" && !conflict && revision != null)
                DockerSourceTarget(ref, revision) else null
            projects.add(DockerInventory.Project(project, conflict, missing, members, target))
        }
        require(assigned.size == resources.values.count { it.compose })
        return DockerInventory(resourceCoverage, projectCoverage, resources,
            if (projectCoverage == "complete") projects else projects.map { it.copy(sourceTarget = null) })
    }
}
