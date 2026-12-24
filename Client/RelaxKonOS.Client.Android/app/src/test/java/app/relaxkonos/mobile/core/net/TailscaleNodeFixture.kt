package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

internal fun nodeObservation(state: String = "connected", service: String = "running", self: String? = null,
    peers: String? = null, restricted: Boolean = false, account: String? = null): String {
    val sources = JSONArray()
    fun source(id: String, status: String = "succeeded") {
        val issues = JSONArray()
        if (status != "succeeded") issues.put(JSONObject().put("sourceId", id).put("code", "unknown").put("retryable", true))
        sources.put(JSONObject().put("sourceId", id).put("status", status).put("issues", issues))
    }
    val empty = state in setOf("unsupported", "unavailable")
    source("tailscale.service", when (state) { "unsupported" -> "unsupported"; "unavailable" -> "failed"; else -> "succeeded" })
    val gap = state in setOf("timedOut", "invalidResponse")
    if (!empty && service == "running") source("tailscale.status", if (gap) "failed" else "succeeded")
    if (self != null) source("tailscale.peers", if (peers == null) "failed" else "succeeded")
    val outcome = when {
        empty -> state
        gap || self != null && peers == null -> "partial"
        else -> "complete"
    }
    val summary = JSONObject().put("observedAtUtc", "2026-10-29T12:00:00Z").put("outcome", outcome).put("sources", sources)
    val items = JSONArray()
    if (!empty) items.put(JSONObject().put("state", state).put("service", service)
        .put("identitiesRestricted", restricted).put("scopeRef", JSONObject.NULL)
        .put("version", if (service == "running" && !gap) "1.2" else JSONObject.NULL)
        .put("network", if (self == null) JSONObject.NULL else "example.ts.net")
        .put("self", self?.let { JSONObject(it) } ?: JSONObject.NULL)
        .put("account", account?.let { JSONObject(it) } ?: JSONObject.NULL)
        .put("peers", peers?.let { JSONArray(it) } ?: JSONObject.NULL))
    return JSONObject().put("summary", summary).put("items", items).toString()
}
