package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import java.time.Instant
import java.util.UUID

/** The official client's closed preference set; arbitrary flags are never accepted. */
data class TailscalePreferences(val acceptDns: Boolean, val acceptRoutes: Boolean, val shieldsUp: Boolean,
    val exitNode: String?, val exitNodeAllowLanAccess: Boolean, val unattended: Boolean,
    val autoUpdate: Boolean, val advertiseExitNode: Boolean) {
    fun json(): JSONObject = JSONObject()
        .put("acceptDns", acceptDns).put("acceptRoutes", acceptRoutes).put("shieldsUp", shieldsUp)
        .put("exitNode", exitNode ?: JSONObject.NULL).put("exitNodeAllowLanAccess", exitNodeAllowLanAccess)
        .put("unattended", unattended).put("autoUpdate", autoUpdate).put("advertiseExitNode", advertiseExitNode)
}
data class TailscaleControl(val scopeRef: String?, val revision: String?, val state: String,
    val platform: String?, val preferences: TailscalePreferences?, val decisions: Map<String, String>,
    val observed: TailscaleStatus? = null) {
    fun allows(action: String) = decisions[action] == "review_required"
    val canControl get() = decisions.values.any { it == "review_required" }
    val connected get() = state == "connected"
}
enum class TailscaleAction(val key: String) {
    Connect("connect"), Disconnect("disconnect"), ConfigurePreferences("preferences"), Logout("logout")
}
enum class TailscaleOperationState { Applying, Applied, Rejected, Unknown }
data class TailscalePlanRequest(val operationId: String, val scopeRef: String, val expectedRevision: String,
    val action: String, val preferences: TailscalePreferences? = null) {
    fun body(): JsonBody {
        TailscaleWire.id(operationId)
        TailscaleWire.revision(scopeRef)
        TailscaleWire.revision(expectedRevision)
        require(action in TailscaleWire.actions && (action == "preferences") == (preferences != null))
        return JsonBody().string("operationId", operationId).string("scopeRef", scopeRef)
            .string("expectedRevision", expectedRevision).string("action", action)
            .also { if (preferences != null) it.raw("preferences", preferences.json().toString()) }
    }
}
data class TailscalePlan(val request: TailscalePlanRequest, val before: String,
    val previousPreferences: TailscalePreferences?, val expiresAt: Instant, val reviewId: String) {
    val operationId get() = request.operationId
    fun execution() = JsonBody().objectField("plan", JsonBody().objectField("request", request.body())
        .string("before", before).raw("previousPreferences", previousPreferences?.json()?.toString() ?: "null")
        .string("expiresAt", expiresAt.toString()).string("reviewId", reviewId)).bool("confirmed", true)
    override fun toString() = "TailscalePlan(operationId=$operationId)"
}
data class TailscaleOperation(val operationId: String, val action: TailscaleAction, val state: TailscaleOperationState,
    val closed: Boolean)
data class TailscaleRecovery(val operationId: String, val login: Boolean, val observedState: String,
    val closed: Boolean, val reviewId: String?, val expiresAt: Instant?) {
    val canClose get() = !closed && reviewId != null && expiresAt != null
    override fun toString() = "TailscaleRecovery(operationId=$operationId)"
}

data class TailscaleAccount(val loginName: String, val displayName: String)
data class TailscalePeer(val id: String, val hostName: String, val dnsName: String,
    val addresses: List<String>, val online: Boolean, val exitNode: Boolean, val os: String? = null,
    val tags: List<String> = emptyList(), val exitNodeOption: Boolean = false, val expired: Boolean = false,
    val keyExpiry: Instant? = null, val lastSeen: Instant? = null, val owner: String? = null)
data class TailscaleStatus(val state: String, val version: String?, val backendState: String?,
    val self: TailscalePeer?, val peers: List<TailscalePeer>, val peersRestricted: Boolean,
    val tailnetName: String? = null, val magicDnsSuffix: String? = null,
    val account: TailscaleAccount? = null, val exitNode: TailscalePeer? = null,
    val peersComplete: Boolean = false, val nodeState: String? = null, val scopeRef: String? = null)

object TailscaleWire {
    const val ROOT = "/api/v1.0/tailscale"
    const val STATUS = "/api/v1.0/tailscale/status"
    fun id(value: String) { require(UUID.fromString(value).toString() == value && value != "00000000-0000-0000-0000-000000000000") }
    fun revision(value: String) { require(value.matches(Regex("[A-F0-9]{64}"))) }
    fun operationRoute(value: String): String { id(value); return "$ROOT/operations/$value" }
    private fun flag(root: JSONObject, name: String) = (root.get(name) as? Boolean) ?: error("Invalid Tailscale boolean")
    private fun preferences(root: JSONObject): TailscalePreferences {
        val exitNode = if (!root.has("exitNode") || root.isNull("exitNode")) null else root.getString("exitNode").takeIf { it.isNotEmpty() }
        return TailscalePreferences(flag(root,"acceptDns"), flag(root,"acceptRoutes"), flag(root,"shieldsUp"), exitNode,
            flag(root,"exitNodeAllowLanAccess"), flag(root,"unattended"), flag(root,"autoUpdate"), flag(root,"advertiseExitNode"))
    }
    private fun optional(root: JSONObject, key: String): String? =
        if (!root.has(key) || root.isNull(key)) null else root.getString(key).takeIf { it.isNotEmpty() }
    private fun optionalInstant(root: JSONObject, key: String): Instant? = optional(root,key)?.let(Instant::parse)
    private fun objectOrNull(root: JSONObject, key: String) =
        if (!root.has(key) || root.isNull(key)) null else root.getJSONObject(key)
    private fun tags(value: JSONObject): List<String> {
        if (!value.has("tags") || value.isNull("tags")) return emptyList()
        val values = value.getJSONArray("tags")
        return List(values.length()) { values.getString(it) }
    }
    private fun peer(value: JSONObject): TailscalePeer {
        val addresses = value.getJSONArray("addresses")
        return TailscalePeer(value.getString("id"), value.getString("hostName"), value.getString("dnsName"),
            List(addresses.length()) { addresses.getString(it) }, flag(value,"online"), flag(value,"exitNode"),
            optional(value,"os"), tags(value), value.optBoolean("exitNodeOption", false), value.optBoolean("expired", false),
            optionalInstant(value,"keyExpiry"), optionalInstant(value,"lastSeen"), optional(value,"owner"))
    }
    private fun account(root: JSONObject) = TailscaleAccount(root.getString("loginName"), root.getString("displayName"))
    internal val actions = setOf("login", "connect", "disconnect", "preferences", "logout")
    private val nodes = setOf("connected", "offline")
    private fun JSONObject.token(key: String) = (get(key) as String).also(::revision)
    private fun JSONObject.requiredNullable(key: String): String? =
        if (get(key) === JSONObject.NULL) null else get(key) as String
    fun control(raw: String): TailscaleControl {
        val root = JSONObject(raw)
        require(root.keys().asSequence().toSet() == setOf("scopeRef","revision","state","platform","preferences","actions"))
        val scope = root.requiredNullable("scopeRef")?.also(::revision)
        val revision = root.requiredNullable("revision")?.also(::revision)
        val state = root.get("state") as String
        val platform = root.requiredNullable("platform")
        val prefs = objectOrNull(root,"preferences")?.let(::preferences)
        require((scope == null) == (revision == null))
        require(state in nodes || state in setOf("needsLogin","expired","starting","needsMachineAuth","unsupported",
            "notInstalled","serviceStopped","unreachable","timedOut","changed","invalidResponse"))
        require(scope == null || state in nodes || state == "needsLogin")
        require(platform == null || platform in setOf("windows","linux") && scope != null && state in nodes)
        require(prefs == null || scope != null && state in nodes)
        val rows = root.getJSONArray("actions")
        require(rows.length() == actions.size)
        val decisions = (0 until rows.length()).associate {
            val row = rows.getJSONObject(it)
            val key = row.get("action") as String
            val reason = row.get("reasonCode") as String
            when (row.get("availability")) {
                "denied" -> require(reason.isNotBlank() && reason != "review_required")
                "requiresConfirmation" -> {
                    require(reason == "review_required" && scope != null)
                    require(if (key == "login") state == "needsLogin" else state in nodes)
                    require(key != "preferences" || prefs != null)
                }
                else -> error("Unknown Tailscale decision")
            }
            key to reason
        }
        require(decisions.keys == actions)
        return TailscaleControl(scope, revision, state, platform, prefs, decisions)
    }
    fun plan(raw: String): TailscalePlan {
        val root = JSONObject(raw)
        val req = root.getJSONObject("request")
        val request = TailscalePlanRequest((req.get("operationId") as String).also(::id),req.token("scopeRef"),
            req.token("expectedRevision"),req.get("action") as String,objectOrNull(req,"preferences")?.let(::preferences))
        request.body()
        val state = root.get("before") as String
        require(if (request.action == "login") state == "needsLogin" else state in nodes)
        require(root.has("previousPreferences"))
        val previous = objectOrNull(root,"previousPreferences")?.let(::preferences)
        require((request.action == "preferences") == (previous != null))
        return TailscalePlan(request,state,previous,Instant.parse(root.getString("expiresAt")),root.token("reviewId"))
    }
    internal inline fun <reified T: Enum<T>> enumValue(value: String) =
        enumValues<T>().single { it.name.replaceFirstChar(Char::lowercase) == value }
    fun operation(raw: String): TailscaleOperation {
        val root = JSONObject(raw)
        require(root.keys().asSequence().toSet() == setOf("operationId","action","state","closed"))
        return TailscaleOperation(root.getString("operationId").also(::id),enumValue(root.getString("action")),
            enumValue(root.getString("state")),flag(root,"closed")).also {
            require(!it.closed || it.state == TailscaleOperationState.Unknown)
        }
    }
    fun recovery(raw: String): TailscaleRecovery {
        val root = JSONObject(raw)
        val review = if (root.isNull("reviewId")) null else root.token("reviewId")
        val expires = optionalInstant(root,"expiresAt")
        val state = root.get("observedState") as String
        require(state in setOf("Running","Stopped","NeedsLogin","NeedsMachineAuth","Unauthenticated","Unavailable"))
        val closed = flag(root,"closed")
        require((review == null) == (expires == null) && (review == null || !closed && state != "Unavailable"))
        return TailscaleRecovery(root.getString("operationId").also(::id),flag(root,"login"),state,closed,review,expires)
    }
    fun status(raw: String): TailscaleStatus {
        val root = JSONObject(raw)
        val summary = root.getJSONObject("summary")
        val coverage = ObservationSummaryWire.coverage(summary)
        val date = java.time.OffsetDateTime.parse(summary.get("observedAtUtc") as String)
        require(date.year > 1 && date.offset.totalSeconds == 0)
        val sources = summary.getJSONArray("sources").let { array ->
            List(array.length()) { array.getJSONObject(it) }.associate { it.getString("sourceId") to it.getString("status") }
        }
        require("tailscale.service" in sources && sources.keys.all {
            it in setOf("tailscale.service", "tailscale.status", "tailscale.peers")
        })
        val items = root.getJSONArray("items")
        if (coverage == "unsupported" || coverage == "unavailable") {
            require(items.length() == 0)
            return TailscaleStatus(coverage, null, null, null, emptyList(), false)
        }
        require(items.length() == 1)
        val node = items.getJSONObject(0)
        require(node.keys().asSequence().toSet() == setOf("state", "service", "version", "identitiesRestricted",
            "scopeRef", "self", "network", "account", "peers"))
        val state = node.get("state") as String
        val service = node.get("service") as String
        val restricted = flag(node, "identitiesRestricted")
        val version = if (node.isNull("version")) null else node.get("version") as String
        val signedIn = state in setOf("connected", "offline", "expired")
        val backend = when (state) {
            "connected" -> "Running"
            "offline" -> "Stopped"
            "starting" -> "Starting"
            "needsLogin" -> "NeedsLogin"
            "needsMachineAuth" -> "NeedsMachineAuth"
            "notInstalled", "serviceStopped", "unreachable", "timedOut", "changed", "invalidResponse", "expired" -> null
            else -> error("Unknown Tailscale node state")
        }
        require(service in setOf("unknown", "absent", "stopped", "running"))
        if (signedIn || backend != null) {
            require(service == "running" && !version.isNullOrBlank())
            require(sources["tailscale.status"] == "succeeded" && sources["tailscale.service"] == "succeeded")
        }
        if (state == "notInstalled") require(service == "absent")
        if (state == "serviceStopped") require(service == "stopped")
        if (!node.isNull("scopeRef")) {
            require(!restricted && state in setOf("connected", "offline", "needsLogin"))
            require((node.get("scopeRef") as String).matches(Regex("[0-9A-F]{64}")))
        }
        if (restricted || !signedIn) {
            require(listOf("self", "network", "account", "peers").all(node::isNull) && "tailscale.peers" !in sources)
        }
        val self = objectOrNull(node, "self")?.let(::peer)
        val network = if (node.isNull("network")) null else node.get("network") as String
        val peers = if (node.isNull("peers")) null else node.getJSONArray("peers")
        if (signedIn && !restricted) {
            require(self != null && self.id.isNotBlank() && !network.isNullOrBlank())
            require(self.expired == (state == "expired") && (state != "connected" || self.online))
            require(sources["tailscale.peers"] == if (peers == null) "failed" else "succeeded")
        }
        val ids = mutableSetOf(self?.id)
        val rows = if (peers == null) emptyList() else List(peers.length()) {
            peer(peers.getJSONObject(it)).also { row -> require(row.id.isNotBlank() && ids.add(row.id)) }
        }
        val display = when (state) {
            "notInstalled" -> "not-installed"
            "timedOut" -> "timeout"
            "invalidResponse" -> "invalid-response"
            else -> if (backend != null) "observed" else "unavailable"
        }
        return TailscaleStatus(display, version, backend, self, rows, restricted, network,
            account = objectOrNull(node, "account")?.let(::account), exitNode = rows.singleOrNull { it.exitNode },
            peersComplete = peers != null, nodeState = state, scopeRef = optional(node,"scopeRef"))
    }
}
