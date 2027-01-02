package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

internal fun parseUploadSession(payload: String): ApiResult<UploadSession> = runCatching {
    val json = JSONObject(payload)
    UploadSession(
        uploadId = json.getString("uploadId"),
        offset = json.getLong("offset"),
        length = json.getLong("length"),
        chunkSize = json.optInt("chunkSize", UploadProtocol.DEFAULT_CHUNK_SIZE),
        elevated = json.optBoolean("elevated"),
        expiresAtMillis = IsoInstant.toEpochMillis(json.optString("expiresAt")),
    )
}.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed upload session.") })

internal fun parseAuthTokens(response: JSONObject): AuthTokens {
    val tokens = response.getJSONObject("tokens")
    return AuthTokens(
        accessToken = tokens.getString("accessToken"),
        refreshToken = tokens.getString("refreshToken"),
        accessTokenExpiresAtMillis = IsoInstant.toEpochMillis(tokens.optString("accessTokenExpiresAt")),
        refreshTokenExpiresAtMillis = IsoInstant.toEpochMillis(tokens.optString("refreshTokenExpiresAt")),
    )
}

private fun JSONObject.identity(): String {
    val value = getString("id")
    val id = java.util.UUID.fromString(value)
    require(id != java.util.UUID(0, 0) && id.toString().equals(value, ignoreCase = true))
    return id.toString()
}

internal fun parseLogin(payload: String): ApiResult<LoginSession> = runCatching {
    val json = JSONObject(payload)
    val server = json.getJSONObject("server")
    val capabilities = server.optJSONArray("capabilities") ?: JSONArray()
    // Required, not optional: the answer decides whether the shell warns before the first folder
    // open, and a missing one is a contract break rather than "assume usable".
    val eligibility = json.getJSONObject("executionEligibility")
    LoginSession(
        userId = json.getJSONObject("user").identity(),
        userName = json.getJSONObject("user").optString("username"),
        workspaceName = json.getJSONObject("workspace").getString("name"),
        controller = json.getString("assignedRole").let { require(it in setOf("controller", "observer")); it == "controller" },
        deviceId = json.getJSONObject("device").identity(),
        workspaceId = json.getJSONObject("workspace").identity(),
        server = ServerDescriptor(
            platform = server.optString("platform"),
            capabilities = (0 until capabilities.length()).map { capabilities.getString(it) }.toSet(),
            privilegedOperations = server.optJSONObject("host")?.getJSONObject("capabilities")?.getBoolean("privilegedOperations") == true,
        ),
        tokens = parseAuthTokens(json),
        executionEligibility = ExecutionEligibility(
            available = eligibility.getBoolean("available"),
            // Null when the identity is usable, so the absent-reason case is the normal one.
            reason = eligibility.optNullableString("reason"),
            privilegedFilesAvailable = eligibility.getBoolean("privilegedFilesAvailable"),
        ),
    )
}.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed login response.") })

/** Serialises one path into a JSON string literal. Paths are not secrets, so a plain builder is fine. */
private fun jsonString(value: String): String {
    val builder = StringBuilder("\"")
    for (char in value) {
        when {
            char == '"' -> builder.append("\\\"")
            char == '\\' -> builder.append("\\\\")
            char == '\n' -> builder.append("\\n")
            char == '\r' -> builder.append("\\r")
            char == '\t' -> builder.append("\\t")
            char < ' ' -> builder.append("\\u%04x".format(char.code))
            else -> builder.append(char)
        }
    }
    return builder.append('"').toString()
}

internal fun jsonStringArray(values: List<String>): String = values.joinToString(",", "[", "]") { jsonString(it) }

internal fun JSONObject.optNullableLong(name: String): Long? = if (isNull(name)) null else optLong(name)

/**
 * Reads a string the server is allowed to leave empty. This is the package's only way to read an
 * optional string, so no caller can invent a second, wrong rule.
 *
 * `optString` alone cannot answer this. Android's `org.json` renders a JSON null as the four-letter
 * string "null" (`JSON.toString(JSONObject.NULL)` -> `String.valueOf(NULL)`), so a blank-check keeps
 * it and the field reaches the UI as that literal word — which is exactly what put "null" in every
 * row of the process list: a Windows server never resolves a process owner, so `userName` is
 * genuinely null on the wire. Only `isNull` separates "the server sent nothing" from "the server
 * sent a value", and it answers the same way on Android and on the reference `org.json`.
 */
internal fun JSONObject.optNullableString(name: String): String? =
    if (isNull(name)) null else optString(name).takeIf { it.isNotBlank() }
