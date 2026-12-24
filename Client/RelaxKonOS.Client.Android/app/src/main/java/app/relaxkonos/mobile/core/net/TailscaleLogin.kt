package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import java.time.Instant

enum class TailscaleLoginState { Applying, Issued, Completed, ApprovalRequired, Unknown, Rejected }
data class TailscaleLoginOperation(val operationId: String, val state: TailscaleLoginState, val closed: Boolean)
class TailscaleLoginChallenge(val operationId: String, val authenticationUrl: String, val expiresAt: Instant) {
    override fun toString() = "TailscaleLoginChallenge(operationId=$operationId, authenticationUrl=<redacted>)"
}
object TailscaleLoginWire {
    const val OPERATIONS = "/api/v1.0/tailscale/login/operations"
    fun route(id: String): String { TailscaleWire.id(id); return "$OPERATIONS/$id" }
    fun officialUrl(value: String): Boolean {
        val prefix = "https://login.tailscale.com/a/"
        if (!value.startsWith(prefix)) return false
        return value.substring(prefix.length).matches(Regex("[A-Za-z0-9_-]{10,256}"))
    }
    fun operation(raw: String): TailscaleLoginOperation {
        val root = JSONObject(raw)
        require(root.keys().asSequence().toSet() == setOf("operationId","state","closed"))
        return TailscaleLoginOperation(root.getString("operationId").also(TailscaleWire::id),
            TailscaleWire.enumValue(root.getString("state")),root.get("closed") as Boolean).also {
            require(!it.closed || it.state in setOf(TailscaleLoginState.Issued,TailscaleLoginState.Unknown,TailscaleLoginState.ApprovalRequired))
        }
    }
    fun challenge(raw: String): TailscaleLoginChallenge {
        val root = JSONObject(raw)
        return TailscaleLoginChallenge(root.getString("operationId").also(TailscaleWire::id),root.getString("authenticationUrl").also { require(officialUrl(it)) },Instant.parse(root.getString("expiresAt")))
    }
}
