package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

data class SquidUpstream(val host: String, val port: Int)
data class SquidNativeConfiguration(val service: String, val outcome: String, val listeners: List<Int?>, val target: SquidListenerTarget? = null)
enum class SquidAccessMode(val wire: String) { IpWhitelist("ipWhitelist"), Password("password"), PasswordAndIpWhitelist("passwordAndIpWhitelist") }

data class SquidConfiguration(val bindAddress: String = "127.0.0.1", val port: Int = 3128,
    val allowRemoteClients: Boolean = false, val allowedNetworks: List<String> = listOf("127.0.0.1/32", "::1/128"),
    val allowedDomains: List<String> = emptyList(), val deniedDomains: List<String> = emptyList(), val upstream: SquidUpstream? = null, val accessMode: SquidAccessMode = SquidAccessMode.IpWhitelist) {
    fun json(): JSONObject = JSONObject().put("accessMode", accessMode.wire).put("bindAddress", bindAddress).put("port", port).put("allowRemoteClients", allowRemoteClients)
        .put("allowedNetworks", JSONArray(allowedNetworks)).put("allowedDomains", JSONArray(allowedDomains)).put("deniedDomains", JSONArray(deniedDomains))
        .put("upstream", upstream?.let { JSONObject().put("host", it.host).put("port", it.port) } ?: JSONObject.NULL)
    fun body(): JsonBody = SquidWire.body(json())
}
data class SquidStatus(val supported: Boolean, val installed: Boolean, val running: Boolean, val enabled: Boolean,
    val managed: Boolean, val configurationRevision: String, val packageManagementSupported: Boolean, val recoveryRequired: Boolean)
data class SquidSnapshot(val configuration: SquidConfiguration?, val desiredRevision: Long, val publishedRevision: Long?,
    val lastProblemCode: String?, val status: SquidStatus, val matchesPublishedConfiguration: Boolean)
data class SquidPreview(val valid: Boolean, val configuration: String?, val errors: List<String>)
data class SquidValidation(val valid: Boolean, val problemCode: String?, val diagnostics: String)
enum class SquidAction { Start, Stop, Restart, Reload, Enable, Disable, Install, Uninstall }
data class SquidAccount(val username: String, val enabled: Boolean)
enum class SquidAccountAction { Create, SetPassword, SetEnabled, Delete }
data class SquidAccountMutation(val action: SquidAccountAction, val username: String, val password: String? = null, val enabled: Boolean? = null) {
    init {
        require(Regex("[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}").matches(username))
        require(when (action) {
            SquidAccountAction.Create, SquidAccountAction.SetPassword -> password != null && password.length in 8..128 && password.none { Character.isISOControl(it) } && enabled == null
            SquidAccountAction.SetEnabled -> password == null && enabled != null
            SquidAccountAction.Delete -> password == null && enabled == null
        })
    }
    fun json() = JSONObject().put("action", action.name).put("username", username)
        .put("password", password ?: JSONObject.NULL).put("enabled", enabled ?: JSONObject.NULL)
    override fun toString() = "SquidAccountMutation(action=$action, username=$username, password=[redacted], enabled=$enabled)"
}
data class SquidRequest(val action: SquidAction? = null, val account: SquidAccountMutation? = null) {
    init { require(listOf(action, account).count { it != null } == 1) }
    val route get() = SquidWire.ROOT + if (account != null) "/accounts" else "/lifecycle"
    fun json(): JSONObject = account?.json() ?: requireNotNull(action).let { JSONObject().put("action", it.name.lowercase()) }
    fun body() = SquidWire.body(json())
}
internal object SquidWire {
    fun nativeConfiguration(payload: String): SquidNativeConfiguration {
        val root = JSONObject(payload)
        val service = root.getString("service")
        val directives = root.getJSONObject("directives")
        val outcome = directives.getJSONObject("summary").getString("outcome")
        val items = directives.getJSONArray("items")
        val digest = Regex("[0-9A-F]{64}")
        val revision = if (root.isNull("revision")) null else root.getString("revision").also { require(digest.matches(it)) }
        require(root.getString("authentication") in setOf("undeclared", "ncsaFile", "unknown"))
        require(items.length() <= 2048)
        if (service == "running" || service == "stopped") {
            require(digest.matches(root.getString("instanceRef")))
            require(outcome == "partial" || (outcome == "complete" && revision != null))
        } else {
            require(items.length() == 0 && root.isNull("instanceRef") && revision == null)
            require(outcome == when (service) {
                "absent" -> "complete"
                "unsupported" -> "unsupported"
                "unknown" -> "unavailable"
                else -> error("Unexpected service state")
            })
        }
        val keys = mutableSetOf<String>()
        val ports = mutableListOf<Int?>()
        var target: SquidListenerTarget? = null
        for (i in 0 until items.length()) {
            val row = items.getJSONObject(i)
            require(row.getString("providerId") == "squid.native" && row.getString("origin") == "native")
            require(row.has("revision") && (if (row.isNull("revision")) null else row.getString("revision")) == revision)
            val key = row.getString("resourceKey")
            require(digest.matches(key) && keys.add(key))
            val value = row.getJSONObject("value")
            require(value.get("order") == i + 1)
            val actions = row.getJSONArray("actions")
            require(actions.length() in 1..2)
            val edit = actions.getJSONObject(0)
            require(edit.get("action") == "edit" && edit.get("availability") == "denied")
            if (actions.length() == 2) {
                val preview = actions.getJSONObject(1)
                require(preview.get("action") == "preview" && preview.get("availability") == "allowed" &&
                    preview.has("reasonCode") && preview.isNull("reasonCode"))
                require(outcome == "complete" && target == null && revision != null && value.get("kind") == "listener" &&
                    value.get("category") == "http_port" && value.get("port") as Int in 1024..65535)
                target = SquidListenerTarget(root.getString("instanceRef"),key,revision,value.getInt("port"),service == "running")
            }
            when (value.getString("kind")) {
                "listener" -> {
                    require(value.getString("category") in setOf("http_port", "https_port"))
                    ports.add(if (value.isNull("port")) null else (value.get("port") as Int).also { require(it in 1..65535) })
                }
                "include", "acl", "access", "authentication", "other" -> Unit
                else -> error("Unexpected directive")
            }
        }
        require(target == null || ports.size == 1)
        return SquidNativeConfiguration(service, outcome, ports, target)
    }

    const val ROOT = "/api/v1.0/gateway-proxy/squid"
    fun body(json: JSONObject): JsonBody = JsonBody().also { body -> json.keys().forEach { key -> body.raw(key, json.get(key).let { if (it is String) JSONObject.quote(it) else it.toString() }) } }
    private fun strings(json: JSONObject, key: String): List<String> = json.getJSONArray(key).let { array ->
        require(array.length() <= 4096); (0 until array.length()).map { array.getString(it) }
    }
    fun configuration(j: JSONObject): SquidConfiguration = SquidConfiguration(j.getString("bindAddress"), j.getInt("port"), j.getBoolean("allowRemoteClients"),
        strings(j, "allowedNetworks"), strings(j, "allowedDomains"), strings(j, "deniedDomains"),
        if (j.isNull("upstream")) null else j.getJSONObject("upstream").let { SquidUpstream(it.getString("host"), it.getInt("port")) },
        SquidAccessMode.entries.single { it.wire == j.getString("accessMode") })
    fun accounts(payload: String): List<SquidAccount> = JSONArray(payload).let { array ->
        require(array.length() <= 4096)
        (0 until array.length()).map { array.getJSONObject(it).let { SquidAccount(it.getString("username"), it.getBoolean("enabled")) } }
    }
    fun request(j: JSONObject): SquidRequest = if (j.has("username")) SquidRequest(account = SquidAccountMutation(
        SquidAccountAction.entries.single { it.name == j.getString("action") }, j.getString("username"),
        j.optional("password"), if (j.isNull("enabled")) null else j.getBoolean("enabled")))
        else SquidRequest(action = SquidAction.entries.single { it.name.lowercase() == j.getString("action") })
    fun snapshot(payload: String): SquidSnapshot = JSONObject(payload).let { root ->
        val state = root.getJSONObject("state"); val s = root.getJSONObject("status")
        SquidSnapshot(if (state.isNull("configuration")) null else configuration(state.getJSONObject("configuration")), state.getLong("desiredRevision"),
            if (state.isNull("publishedRevision")) null else state.getLong("publishedRevision"), state.optional("lastProblemCode"),
            SquidStatus(s.getBoolean("supported"), s.getBoolean("installed"), s.getBoolean("running"), s.getBoolean("enabled"), s.getBoolean("managed"),
                s.getString("configurationRevision"), s.getBoolean("packageManagementSupported"), s.getBoolean("recoveryRequired")), root.getBoolean("matchesPublishedConfiguration"))
    }
    fun preview(payload: String): SquidPreview = JSONObject(payload).let { SquidPreview(it.getBoolean("valid"), it.optional("configuration"), strings(it, "errors")) }
    fun validation(payload: String): SquidValidation = JSONObject(payload).let { SquidValidation(it.getBoolean("valid"), it.optional("problemCode"), it.getString("diagnostics")) }
    private fun JSONObject.optional(key: String): String? { require(has(key)); return if (isNull(key)) null else getString(key) }
}
