package app.relaxkonos.mobile.core.net

import java.time.OffsetDateTime
import java.util.UUID
import org.json.JSONObject

enum class DatabaseEngine(val segment: String, internal val wire: String) {
    PostgreSql("postgresql", "postgreSql"), MySql("mysql", "mySql");

    internal val root get() = "/api/v1.0/databases/$segment"
}

class DatabaseInstance(
    val engine: DatabaseEngine, val name: String, val source: String, val service: String, val credential: String,
    internal val reference: String, internal val credentialRef: String?, val canObserve: Boolean,
) {
    val canTest get() = credentialRef != null
}

class DatabaseConnection(val instance: DatabaseInstance, internal val reference: String, val version: String?)
class DatabaseProbe(val state: String, val connection: DatabaseConnection?)
class DatabaseObject(val kind: String, val name: String)
class DatabaseList<T>(val outcome: String, val rows: List<T>)

internal object DatabaseWire {
    private val reference = Regex("[A-F0-9]{128}")
    private val digest = Regex("[A-F0-9]{64}")
    private val identifier = Regex("[a-zA-Z0-9_.-]{1,128}")
    private val states = setOf("verified", "authRequired", "failed", "unavailable", "notTested")

    private fun JSONObject.text(field: String) = (get(field) as String).also {
        require(it.isNotBlank() && it.length <= 128 && it.none(Char::isISOControl))
    }
    private fun JSONObject.optional(field: String) = if (get(field) === JSONObject.NULL) null else text(field)
    private fun JSONObject.choice(field: String, vararg options: String) = text(field).also { require(it in options) }

    private fun JSONObject.decision(field: String): String {
        val row = getJSONObject(field)
        require(row.text("action") == "database.$field")
        val availability = row.choice("availability", "allowed", "denied", "requiresConfirmation", "unknown")
        val reason = row.optional("reasonCode")
        require(if (availability == "allowed") reason == null else reason?.matches(identifier) == true)
        return availability
    }

    private fun <T> observation(root: JSONObject, sourceId: String, instances: Boolean = false, parse: (JSONObject) -> T): DatabaseList<T> {
        val summary = root.getJSONObject("summary")
        val outcome = ObservationSummaryWire.coverage(summary)
        val date = OffsetDateTime.parse(summary.text("observedAtUtc"))
        require(date.year > 1 && date.offset.totalSeconds == 0)
        val sources = summary.getJSONArray("sources")
        require(sources.getJSONObject(0).text("sourceId") == sourceId)
        val hasContainers = instances && sources.length() == 2
        if (hasContainers) require(sources.getJSONObject(1).text("sourceId") == "$sourceId.containers")
        else require(sources.length() == 1)
        val items = root.getJSONArray("items")
        require(items.length() == 0 || outcome == "complete" || outcome == "partial")
        return DatabaseList(outcome, List(items.length()) {
            val row = items.getJSONObject(it)
            if (instances && row.text("source") == "container")
                require(hasContainers && sources.getJSONObject(1).text("status") == "succeeded")
            parse(row)
        })
    }

    fun instances(engine: DatabaseEngine, raw: String): DatabaseList<DatabaseInstance> {
        val seen = mutableSetOf<String>()
        return observation(JSONObject(raw), "database.${engine.segment}", instances = true) { row ->
            val ref = row.text("instanceRef")
            require(seen.add(ref) && reference.matches(ref) && row.text("engine") == engine.wire)
            require(digest.matches(row.text("revision")) && row.text("connectionState") in states)
            val source = row.choice("source", "nativeService", "container", "explicitRemote")
            val service = row.choice("serviceState", "running", "stopped", "unknown", "unsupported", "unavailable")
            val credential = row.choice("credentialState", "available", "missing", "keyUnavailable", "revoked")
            val id = row.optional("credentialRef")
            if (id != null) {
                require(credential == "available" && UUID.fromString(id).toString() == id && id != UUID(0, 0).toString())
            }
            val test = row.decision("testConnection")
            require((id != null) == (test == "allowed" || test == "requiresConfirmation"))
            val read = row.decision("observeObjects")
            val evidence = row.choice("maintenanceEvidence", "verified", "none", "drifted", "unavailable")
            val maintenance = row.decision("maintenance")
            if (maintenance in setOf("allowed", "requiresConfirmation")) {
                require(source == "nativeService" && evidence == "verified")
            }
            val backup = row.choice("backupState", "none", "scheduled", "pending", "verified", "attentionRequired")
            if (source == "container") {
                require(credential == "missing" && evidence == "none" && backup == "none" &&
                    row.text("connectionState") == "notTested" && test == "denied" && read == "denied" && maintenance == "denied")
            }
            row.optional("version")
            DatabaseInstance(engine, row.text("displayName"), source, service, credential, ref,
                id.takeIf { test == "allowed" }, read == "allowed")
        }
    }

    fun probe(instance: DatabaseInstance, raw: String): DatabaseProbe {
        val row = JSONObject(raw)
        require(row.text("instanceRef") == instance.reference)
        val state = row.text("state")
        val id = row.optional("connectionRef")
        val verified = row.get("identityVerified") as Boolean
        require(state in states && (state == "verified") == verified && verified == (id != null))
        val version = row.optional("serverVersion")
        return DatabaseProbe(state, id?.let {
            require(reference.matches(it) && instance.canTest)
            DatabaseConnection(instance, it, version)
        })
    }

    fun objects(connection: DatabaseConnection, raw: String): DatabaseList<DatabaseObject> {
        val reply = JSONObject(raw)
        require(reply.text("instanceRef") == connection.instance.reference &&
            reply.text("connectionRef") == connection.reference)
        val seen = mutableSetOf<String>()
        return observation(reply.getJSONObject("objects"), "database.${connection.instance.engine.segment}.objects") { item ->
            val ref = item.text("objectRef")
            require(digest.matches(ref) && seen.add(ref))
            item.optional("owner")
            DatabaseObject(item.choice("kind", "database", "schema", "table"), item.text("name"))
        }
    }

    fun request(instance: DatabaseInstance) = JsonBody().string("instanceRef", instance.reference)
        .string("credentialRef", requireNotNull(instance.credentialRef))
}
