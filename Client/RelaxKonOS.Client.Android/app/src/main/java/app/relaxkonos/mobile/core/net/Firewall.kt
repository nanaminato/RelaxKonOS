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

data class WindowsFirewallRange(val values: List<String>, val negated: Boolean?)
data class WindowsIdentityFilter(val restricted: Boolean, val negated: Boolean?)
data class WindowsFirewallScope(
    val localAddress: WindowsFirewallRange, val remoteAddress: WindowsFirewallRange,
    val localPort: WindowsFirewallRange, val remotePort: WindowsFirewallRange, val interfaces: WindowsFirewallRange,
    val application: WindowsIdentityFilter?, val service: WindowsIdentityFilter?
)

data class FirewallRule(val number: Int, val action: String, val direction: String, val protocol: String,
    val source: String, val destination: String, val port: String, val addressFamily: String,
    val resourceKey: String? = null, val displayName: String? = null,
    val revision: String? = null, val actions: Set<String> = emptySet(), val native: String? = null,
    val windows: WindowsFirewallScope? = null) {
    fun editable(): FirewallRule {
        fun normalize(value: String) = if (value in setOf("Anywhere", "Any", "*")) "any" else value
        return copy(source = normalize(source), destination = normalize(destination), protocol = protocol.lowercase(),
            port = normalize(port).replace('-', ':'))
    }
}
data class FirewallResult(val success: Boolean, val problemCode: String) {
    val settled get() = success || problemCode == "firewall.restored" || problemCode == "firewall.not_dispatched"
}
data class FirewallRules(val items: List<FirewallRule>, val revision: String?, val outcome: String, val canReview: Boolean)
data class FirewallFacts(val policy: FirewallPolicy, val snapshot: FirewallRules) {
    fun revisionFor(kind: FirewallChangeKind): String? {
        if (snapshot.revision != policy.revision && (policy.revision != null || policy.backend != "windows-defender")) return null
        // A Windows profile can have unconfigured defaults while the rule inventory is complete.
        if (kind.isRule) return snapshot.revision.takeIf { snapshot.canReview && snapshot.outcome == "complete" }
        return policy.revision.takeIf { policy.canReview }
    }
    fun permits(change: FirewallChange): Boolean =
        revisionFor(change.kind) != null && (change.original == null || rules.singleOrNull {
            it.resourceKey == change.original.resourceKey
        } == change.original)
    val rules get() = snapshot.items
}
enum class FirewallChangeKind {
    Enabled, Defaults, Create, Update, Remove;
    val isRule get() = this == Create || this == Update || this == Remove
}

data class FirewallChange(val kind: FirewallChangeKind, val original: FirewallRule? = null, val enabled: Boolean? = null,
    val incoming: String? = null, val outgoing: String? = null, val rule: FirewallRule? = null) {
    fun validate() {
        require((kind == FirewallChangeKind.Update || kind == FirewallChangeKind.Remove) == (original != null))
        require((kind == FirewallChangeKind.Create || kind == FirewallChangeKind.Update) == (rule != null))
        if (original != null) {
            require(kind.name.lowercase() in original.actions && original.native != null)
            require(listOf(original.resourceKey, original.revision).all { it != null && Regex("[A-F0-9]{64}").matches(it) })
            if (rule != null) require(rule.resourceKey == original.resourceKey && rule.revision == original.revision &&
                rule != original.editable())
        }
        when (kind) {
            FirewallChangeKind.Enabled -> require(enabled != null)
            FirewallChangeKind.Defaults -> require(incoming in FirewallValues.policies && outgoing in FirewallValues.policies)
            FirewallChangeKind.Remove -> Unit
            FirewallChangeKind.Create, FirewallChangeKind.Update -> {
                val value = requireNotNull(rule)
                require(value.action in FirewallValues.actions && value.direction in FirewallValues.directions && value.protocol in FirewallValues.protocols)
                require(FirewallValues.endpoint(value.source) && FirewallValues.endpoint(value.destination) && FirewallValues.port(value.port))
                require(value.protocol != "any" || value.port in setOf("any", ""))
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
            else -> JSONObject().put("kind", kind.name.lowercase()).put("expectedRuleSetRevision", revision).apply {
                original?.let { put("ruleRef", it.resourceKey).put("expectedRevision", it.revision) }
                rule?.let {
                    put("desired", JSONObject().put("action", it.action).put("direction", it.direction)
                        .put("protocol", it.protocol).put("source", it.source).put("destination", it.destination)
                        .put("port", it.port.ifEmpty { "any" }))
                }
            }
        }
    }
    val capability get() = when (kind) {
        FirewallChangeKind.Enabled -> "firewallSetEnabled"
        FirewallChangeKind.Defaults -> "firewallSetDefaults"
        else -> "firewallRuleApply"
    }
    val route get() = if (kind.isRule) "rules" else "policy"
}

data class FirewallReview(val change: FirewallChange, val revision: String, val reviewId: String?,
    val expiresAt: Instant?, val blockers: List<String>) {
    fun target(id: UUID): String {
        val part = when (change.kind) {
            FirewallChangeKind.Enabled -> "enabled"
            FirewallChangeKind.Defaults -> "defaults"
            else -> "rule"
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
    private fun range(filter: JSONObject?, key: String): WindowsFirewallRange {
        val negated = filter?.opt("negated")?.takeUnless { it === JSONObject.NULL }?.let { it as Boolean }
        val array = filter?.optJSONArray(key) ?: return WindowsFirewallRange(emptyList(), negated)
        require(array.length() <= 1024)
        return WindowsFirewallRange(List(array.length()) { index ->
            (array.get(index) as String).also { require(it.isNotBlank() && it.length <= 4096 && it.none(Char::isISOControl)) }
        }, negated)
    }

    private fun identity(row: JSONObject, name: String): WindowsIdentityFilter? {
        val item = row.get(name)
        if (item === JSONObject.NULL) return null
        require(item is JSONObject && item.length() == 2)
        return WindowsIdentityFilter(item.get("restricted") as Boolean,
            item.get("negated").takeUnless { it === JSONObject.NULL }?.let { it as Boolean })
    }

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
            val observed = if (ufw != null) {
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
                val scope = WindowsFirewallScope(range(addresses, "local"), range(addresses, "remote"),
                    range(ports, "local"), range(ports, "remote"), range(windows.optJSONObject("interfaces"), "aliases"),
                    identity(windows, "application"), identity(windows, "service"))
                val protocol = ports?.opt("protocol") as? String
                if (revision != null) require(scope.application != null && scope.service != null &&
                    !protocol.isNullOrBlank() && listOf(scope.localAddress, scope.remoteAddress,
                    scope.localPort, scope.remotePort, scope.interfaces).all { it.values.isNotEmpty() })
                fun WindowsFirewallRange.draftValue() = if (negated == false) values.singleOrNull() ?: "—" else "—"
                FirewallRule(index + 1, action, direction, protocol?.lowercase() ?: "—",
                    (if (inbound) scope.remoteAddress else scope.localAddress).draftValue(),
                    (if (inbound) scope.localAddress else scope.remoteAddress).draftValue(),
                    (if (inbound) scope.localPort else scope.remotePort).draftValue(),
                    "Windows", key, row.opt("displayName") as? String ?: "Windows", windows = scope)
            }
            val itemRevision = if (entry.isNull("revision")) null else entry.get("revision") as String
            require(if (revision != null && !(row.get("ambiguous") as Boolean))
                itemRevision != null && token.matches(itemRevision) else itemRevision == null)
            val decisions = entry.getJSONArray("actions")
            require(decisions.length() == 2)
            val allowed = mutableSetOf<String>()
            val seen = mutableSetOf<String>()
            repeat(2) { i ->
                val decision = decisions.getJSONObject(i)
                val name = decision.getString("action")
                require(name in setOf("update", "remove") && seen.add(name))
                when (decision.getString("availability")) {
                    "denied" -> Unit
                    "requiresConfirmation" -> {
                        require(itemRevision != null && entry.getString("origin") in setOf("native", "local") &&
                            decision.getString("reasonCode") == "review_required")
                        observed.windows?.let { scope ->
                            require(listOf(scope.localAddress, scope.remoteAddress, scope.localPort, scope.remotePort,
                                scope.interfaces).all { it.negated == false && it.values.size == 1 })
                            require(scope.application == WindowsIdentityFilter(false, false) &&
                                scope.service == WindowsIdentityFilter(false, false))
                            val raw = requireNotNull(windows)
                            val type = raw.getJSONObject("interfaceType")
                            val ports = raw.getJSONObject("ports")
                            require(raw.get("enabled") == true && raw.get("storeType") == 1 &&
                                (raw.get("profiles") == 0 || raw.get("profiles") == 7) &&
                                type.get("types") == 0 && type.get("negated") == false &&
                                ports.get("dynamicTransport") == 0 &&
                                (ports.isNull("icmp") || ports.getJSONArray("icmp").length() == 0))
                            require(scope.interfaces.values.single() == "Any" &&
                                (if (direction == "in") scope.remotePort else scope.localPort).values.single() in setOf("Any", "*"))
                        }
                        allowed.add(name)
                    }
                    else -> error("Invalid rule decision")
                }
            }
            observed.copy(revision = itemRevision, actions = allowed, native = row.toString())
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
        if (change.kind.isRule) {
            val affected = obj.getJSONArray("affected")
            val original = change.original
            if (original == null) require(affected.length() == 0) else {
                // The confirmation showed one physical rule. A second rule needs its own explicit review.
                require(affected.length() == 1)
                val impact = affected.getJSONObject(0)
                require(impact.getString("ruleRef") == original.resourceKey)
                require(sameValue(impact.getJSONObject("before"), JSONObject(requireNotNull(original.native))))
            }
        }
        return FirewallReview(change, revision, review, expiry, blockers)
    }
    private fun sameValue(a: Any, b: Any): Boolean = when {
        a is JSONObject && b is JSONObject -> a.length() == b.length() &&
            a.keys().asSequence().all { b.has(it) && sameValue(a.get(it), b.get(it)) }
        a is org.json.JSONArray && b is org.json.JSONArray -> a.length() == b.length() &&
            (0 until a.length()).all { sameValue(a.get(it), b.get(it)) }
        else -> a == b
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
