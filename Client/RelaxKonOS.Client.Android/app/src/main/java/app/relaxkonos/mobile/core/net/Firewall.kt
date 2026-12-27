package app.relaxkonos.mobile.core.net

import java.net.InetAddress
import java.time.Instant
import java.util.UUID
import java.security.MessageDigest
import org.json.JSONObject

data class FirewallProfile(val profile: String, val enabled: Boolean?, val incoming: String?, val outgoing: String?)

data class FirewallPolicy(val revision: String?, val canReview: Boolean, val profiles: List<FirewallProfile>) {
    val isAvailable get() = profiles.isNotEmpty()
    val backend get() = when {
        !isAvailable -> ""
        profiles.singleOrNull()?.profile == "ufw" -> "ufw"
        else -> "windows-defender"
    }
    val isEnabled get() = isAvailable && profiles.all { it.enabled == true }
    val defaultIncomingPolicy get() = profiles.map { it.incoming }.distinct().singleOrNull()
    val defaultOutgoingPolicy get() = profiles.map { it.outgoing }.distinct().singleOrNull()
}

data class FirewallRule(val number: Int, val action: String, val direction: String, val protocol: String,
    val source: String, val destination: String, val port: String, val addressFamily: String,
    val resourceKey: String? = null, val displayName: String? = null)
data class FirewallResult(val success: Boolean, val problemCode: String) {
    val settled get() = success || problemCode == "firewall.restored" || problemCode == "firewall.not_dispatched"
}
data class FirewallRules(val items: List<FirewallRule>, val revision: String?, val outcome: String, val canReview: Boolean)
data class FirewallFacts(val policy: FirewallPolicy, val snapshot: FirewallRules) {
    fun revisionFor(kind: FirewallChangeKind): String? {
        if (snapshot.revision != policy.revision) return null
        return if (kind == FirewallChangeKind.Create) snapshot.revision.takeIf { snapshot.canReview }
        else policy.revision.takeIf { policy.canReview }
    }
    val rules get() = snapshot.items
}
enum class FirewallChangeKind { Enabled, Defaults, Create }
data class FirewallChange(val kind: FirewallChangeKind, val number: Int? = null, val enabled: Boolean? = null,
    val incoming: String? = null, val outgoing: String? = null, val rule: FirewallRule? = null) {
    fun validate() {
        when (kind) {
            FirewallChangeKind.Enabled -> require(enabled != null)
            FirewallChangeKind.Defaults -> require(incoming in FirewallValues.policies && outgoing in FirewallValues.policies)
            FirewallChangeKind.Create -> {
                val value = requireNotNull(rule)
                require(value.action in FirewallValues.actions && value.direction in FirewallValues.directions && value.protocol in FirewallValues.protocols)
                require(FirewallValues.endpoint(value.source) && FirewallValues.endpoint(value.destination) && FirewallValues.port(value.port))
            }
        }
    }
    fun intent(revision: String): JSONObject {
        validate()
        require(Regex("[A-F0-9]{64}").matches(revision))
        return when (kind) {
            FirewallChangeKind.Enabled -> JSONObject().put("action", "setEnabled").put("expectedRevision", revision).put("enabled", enabled)
            FirewallChangeKind.Defaults -> JSONObject().put("action", "setDefaults").put("expectedRevision", revision)
                .put("incoming", incoming).put("outgoing", outgoing)
            FirewallChangeKind.Create -> requireNotNull(rule).let {
                JSONObject().put("kind", "create").put("expectedRuleSetRevision", revision)
                    .put("desired", JSONObject().put("action", it.action).put("direction", it.direction)
                        .put("protocol", it.protocol).put("source", it.source).put("destination", it.destination)
                        .put("port", it.port.ifEmpty { "any" }))
            }
        }
    }
    val capability get() = when (kind) {
        FirewallChangeKind.Enabled -> "firewallSetEnabled"
        FirewallChangeKind.Defaults -> "firewallSetDefaults"
        FirewallChangeKind.Create -> "firewallRuleApply"
    }
    val route get() = if (kind == FirewallChangeKind.Create) "rules" else "policy"
}

data class FirewallReview(val change: FirewallChange, val revision: String, val reviewId: String?,
    val expiresAt: Instant?, val blockers: List<String>) {
    fun target(id: UUID): String {
        val part = when (change.kind) {
            FirewallChangeKind.Enabled -> "enabled"
            FirewallChangeKind.Defaults -> "defaults"
            FirewallChangeKind.Create -> "rule"
        }
        val binding = id.toString().replace("-", "") + "\n" + requireNotNull(reviewId)
        val hash = MessageDigest.getInstance("SHA-256").digest(binding.toByteArray()).joinToString("") { "%02X".format(it) }
        return "firewall:$part:$hash"
    }
}
object FirewallValues {
    val actions = listOf("allow", "deny", "reject", "limit")
    val policies = listOf("allow", "deny", "reject")
    val directions = listOf("in", "out")
    val protocols = listOf("tcp", "udp", "any")
    fun port(value: String): Boolean {
        if (value == "any" || value.isEmpty()) return true
        val parts = value.split(':'); if (parts.size !in 1..2) return false
        val numbers = parts.map { it.toIntOrNull() ?: return false }
        return numbers.all { it in 1..65535 } && (numbers.size == 1 || numbers[0] <= numbers[1])
    }
    fun endpoint(value: String): Boolean {
        if (value in setOf("any", "anywhere")) return true
        val parts = value.split('/'); if (parts.size !in 1..2) return false
        val address = parts[0]
        val ipv6 = address.contains(':')
        val valid = if (ipv6) address.matches(Regex("[0-9a-fA-F:.]+")) && runCatching { InetAddress.getByName(address) }.isSuccess
            else address.split('.').let { bytes -> bytes.size == 4 && bytes.all { it.isNotEmpty() && it.all(Char::isDigit) && it.toIntOrNull() in 0..255 } }
        return valid && (parts.size == 1 || parts[1].toIntOrNull() in 0..if (ipv6) 128 else 32)
    }
}
object FirewallRoutes {
    const val ROOT = "/api/v1.0/firewall"
}

internal object FirewallWire {
    private val token = Regex("[A-F0-9]{64}")
    fun rules(payload: String): FirewallRules {
        val root = JSONObject(payload)
        val rules = root.getJSONObject("rules")
        val outcome = rules.getJSONObject("summary").getString("outcome")
        require(outcome in setOf("complete", "partial", "unavailable", "unsupported"))
        val revision = nullable(root, "ruleSetRevision")
        require(if (outcome == "complete") revision != null && token.matches(revision) else revision == null)
        val array = rules.getJSONArray("items")
        require(array.length() <= 16384 && (outcome in setOf("complete", "partial") || array.length() == 0))
        val items = (0 until array.length()).map { index ->
            val entry = array.getJSONObject(index)
            val key = entry.getString("resourceKey").also { require(token.matches(it)) }
            val row = entry.getJSONObject("value")
            val action = row.getString("action")
            val direction = row.getString("direction")
            val ufw = row.optJSONObject("ufw")
            val windows = row.optJSONObject("windows")
            require((ufw != null) != (windows != null))
            if (ufw != null) {
                require(entry.getString("providerId") == "firewall.ufw")
                val number = row.getInt("displayNumber")
                require(number > 0 && (revision == null || number == index + 1))
                FirewallRule(number, action, direction, ufw.getString("protocol"), ufw.getString("source"),
                    ufw.getString("destination"), ufw.getString("port"), ufw.getString("family"), key)
            } else {
                require(entry.getString("providerId") == "firewall.windows")
                val ports = requireNotNull(windows).optJSONObject("ports")
                val addresses = windows.optJSONObject("addresses")
                val inbound = direction == "in"
                fun range(field: String) = addresses?.optJSONArray(field)?.join(", ")?.replace("\"", "") ?: "—"
                FirewallRule(index + 1, action, direction, ports?.optString("protocol") ?: "—",
                    range(if (inbound) "remote" else "local"), range(if (inbound) "local" else "remote"),
                    ports?.optJSONArray(if (inbound) "local" else "remote")?.join(", ")?.replace("\"", "") ?: "—",
                    "Windows", key, row.optString("displayName", "Windows"))
            }
        }
        require(items.distinctBy { it.resourceKey }.size == items.size)
        val create = root.getJSONObject("create")
        require(create.getString("action") == "create")
        return FirewallRules(items, revision, outcome, revision != null && create.getString("availability") == "requiresConfirmation")
    }
    fun policy(payload: String): FirewallPolicy {
        val obj = JSONObject(payload)
        val revision = nullable(obj, "revision")
        val available = obj.get("canReview") as Boolean
        require(revision != null || !available)
        val profiles = profiles(obj, "profiles")
        if (revision != null) {
            require(token.matches(revision) && obj.getJSONObject("summary").getString("outcome") == "complete")
            require(profiles.all { it.enabled != null && it.incoming != null && it.outgoing != null })
            require(profiles.singleOrNull()?.let { it.profile == "ufw" && it.enabled == true } == true ||
                profiles.size == 3 && profiles.map { it.profile }.toSet() == setOf("domain", "private", "public"))
        }
        return FirewallPolicy(revision, available, profiles)
    }

    private fun profiles(obj: JSONObject, field: String): List<FirewallProfile> {
        val rows = obj.getJSONArray(field)
        return List(rows.length()) { index ->
            val row = rows.getJSONObject(index)
            val profile = row.get("profile") as String
            require(profile in setOf("ufw", "domain", "private", "public", "unknown"))
            val enabled = row.get("enabled").let { if (it === JSONObject.NULL) null else it as Boolean }
            fun action(key: String) = nullable(row, key)?.also {
                require(it in FirewallValues.policies && (profile == "ufw" || it != "reject"))
            }
            FirewallProfile(profile, enabled, action("incoming"), action("outgoing"))
        }
    }

    fun body(intent: JSONObject) = JsonBody().apply {
        intent.keys().forEach { key -> when (val field = intent.get(key)) { is String -> string(key, field); else -> raw(key, field.toString()) } }
    }
    fun preview(payload: String, change: FirewallChange, revision: String): FirewallReview {
        val obj = JSONObject(payload)
        val expected = change.intent(revision)
        fun matches(input: JSONObject, wanted: JSONObject): Boolean =
            input.keys().asSequence().all { wanted.has(it) || input.isNull(it) } &&
                wanted.keys().asSequence().all { key ->
                    val field = wanted.get(key)
                    if (field is JSONObject) matches(input.getJSONObject(key), field) else input.get(key) == field
                }
        require(matches(obj.getJSONObject("change"), expected))
        val blockers = obj.getJSONArray("blockers").let { a -> List(a.length()) { a.getString(it).also { s -> require(s.isNotBlank()) } } }
        val review = nullable(obj, "reviewId")
        val expiry = nullable(obj, "expiresAt")?.let(Instant::parse)
        require(if (blockers.isEmpty()) !review.isNullOrBlank() && review.length <= 4096 && expiry?.isAfter(Instant.now()) == true
                else review == null && expiry == null)
        return FirewallReview(change, revision, review, expiry, blockers)
    }
    fun result(payload: String, id: UUID): FirewallResult {
        val obj = JSONObject(payload)
        require(obj.getString("operationId") == id.toString())
        require(Instant.parse(obj.getString("updatedAt")) != Instant.EPOCH)
        val phase = obj.getString("phase")
        require(obj.has("checks"))
        val checks = if (obj.isNull("checks")) null else obj.getJSONObject("checks")
        val passed = checks?.let { c ->
            listOf("allowedPath", "deniedPath", "managementPath").map { c.get(it) as Boolean }.all { it }
        }
        when (phase) {
            "verified", "restored" -> require(passed == true)
            "restoring" -> require(passed == false)
            "recoveryRequired" -> Unit
            "prepared", "notDispatched", "dispatching", "unconfirmed", "committed" -> require(checks == null)
            else -> error("Invalid firewall operation phase")
        }
        return when (phase) {
            "verified" -> FirewallResult(true, "")
            "restored" -> FirewallResult(false, "firewall.restored")
            "notDispatched" -> FirewallResult(false, "firewall.not_dispatched")
            else -> FirewallResult(false, "firewall.unverified")
        }
    }
    private fun nullable(json: JSONObject, key: String): String? {
        require(json.has(key))
        return if (json.isNull(key)) null else json.get(key) as String
    }
}
