package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.asUnit
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import org.json.JSONObject

private const val ClientPlatform = "android"

interface RelaxKonAuthGateway {
    /**
     * The operating system class the server at [serverUrl] runs on, asked with no credential at all.
     *
     * Anonymous because of *when* it is needed: the connection list is opened before any session
     * exists, and a password is exactly what the user may not have for that server. The route answers
     * this one fact and nothing else (`RelaxKonOS.Protocol.ServerApiRoutes.HostOperatingSystem`).
     */
    suspend fun hostOperatingSystem(serverUrl: String): ApiResult<HostOperatingSystemKind> =
        ApiResult.Transport("Host operating system lookup is unavailable.")

    suspend fun login(serverUrl: String, identifier: String, password: CharArray): ApiResult<LoginSession>

    /** Enrols this Android Keystore public key with a one-time invitation issued by a Windows owner device. */
    suspend fun acceptOwnerDeviceInvitation(
        serverUrl: String,
        invitationToken: String,
        deviceName: String,
        publicKeySpki: String,
    ): ApiResult<OwnerDeviceEnrollment> = ApiResult.Transport("Owner-device pairing is unavailable.")

    /** Obtains the one-use nonce for a previously enrolled device key. */
    suspend fun ownerDeviceChallenge(serverUrl: String, deviceId: String): ApiResult<OwnerDeviceChallenge> =
        ApiResult.Transport("Owner-device sign-in is unavailable.")

    /** Exchanges a signature over an owner-device nonce for the regular RelaxKonOS session. */
    suspend fun signInWithOwnerDevice(
        serverUrl: String,
        challengeId: String,
        deviceId: String,
        signature: String,
    ): ApiResult<LoginSession> = ApiResult.Transport("Owner-device sign-in is unavailable.")

    suspend fun refresh(serverUrl: String, refreshToken: String): ApiResult<AuthTokens>

    suspend fun logout(serverUrl: String, accessToken: String, refreshToken: String): ApiResult<Unit>

    suspend fun requestElevation(
        serverUrl: String,
        accessToken: String,
        capability: String,
        target: String,
        password: CharArray?,
        administratorUsername: String?,
    ): ApiResult<ElevationGrant>
}

internal class RelaxKonAuthApi(
    private val clientVersion: String,
    private val deviceName: String,
) : RelaxKonAuthGateway {
    override suspend fun login(serverUrl: String, identifier: String, password: CharArray): ApiResult<LoginSession> {
        val body = JsonBody()
            .string("identifier", identifier.trim())
            .secret("password", password)
            .string("clientPlatform", ClientPlatform)
            .string("deviceName", deviceName)
            .string("clientVersion", clientVersion)
        return when (val parsed = execute("POST", serverUrl, AuthRoutes.LOGIN, accessToken = null, body = body)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> parseLogin(parsed.value)
        }
    }

    /**
     * Asks a server what its host runs on, without a credential and without a session.
     *
     * A missing or non-string `kind` is a contract break ([ApiResult.Transport]); a *name* this build
     * does not know is [HostOperatingSystemKind.Unknown], because a newer server naming a system this
     * version has no mark for is a normal answer, not a reason to fail a list row.
     */
    override suspend fun hostOperatingSystem(serverUrl: String): ApiResult<HostOperatingSystemKind> =
        when (val parsed = execute("GET", serverUrl, ServerHostRoutes.OPERATING_SYSTEM, accessToken = null, body = null)) {
            is ApiResult.Success -> runCatching {
                HostOperatingSystemKind.fromWire(JSONObject(parsed.value).getString("kind"))
            }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed host operating system response.") })
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
        }

    override suspend fun acceptOwnerDeviceInvitation(
        serverUrl: String,
        invitationToken: String,
        deviceName: String,
        publicKeySpki: String,
    ): ApiResult<OwnerDeviceEnrollment> {
        val body = JsonBody()
            .string("token", invitationToken)
            .string("deviceName", deviceName)
            .string("platform", ClientPlatform)
            .string("publicKeySpki", publicKeySpki)
            .string("clientVersion", clientVersion)
        return when (val parsed = execute("POST", serverUrl, OwnerDeviceRoutes.ACCEPT_INVITATION, accessToken = null, body = body)) {
            is ApiResult.Success -> runCatching {
                OwnerDeviceEnrollment(JSONObject(parsed.value).getString("id"))
            }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed owner-device enrollment response.") })
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
        }
    }

    override suspend fun ownerDeviceChallenge(serverUrl: String, deviceId: String): ApiResult<OwnerDeviceChallenge> {
        val body = JsonBody().string("deviceId", deviceId)
        return when (val parsed = execute("POST", serverUrl, OwnerDeviceRoutes.CHALLENGE, accessToken = null, body = body)) {
            is ApiResult.Success -> runCatching {
                val json = JSONObject(parsed.value)
                OwnerDeviceChallenge(json.getString("challengeId"), json.getString("nonce"))
            }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed owner-device challenge response.") })
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
        }
    }

    override suspend fun signInWithOwnerDevice(
        serverUrl: String,
        challengeId: String,
        deviceId: String,
        signature: String,
    ): ApiResult<LoginSession> {
        val body = JsonBody()
            .string("challengeId", challengeId)
            .string("deviceId", deviceId)
            .string("signature", signature)
        return when (val parsed = execute("POST", serverUrl, OwnerDeviceRoutes.SIGN_IN, accessToken = null, body = body)) {
            is ApiResult.Success -> parseLogin(parsed.value)
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
        }
    }

    override suspend fun refresh(serverUrl: String, refreshToken: String): ApiResult<AuthTokens> {
        val body = JsonBody().string("refreshToken", refreshToken)
        return when (val parsed = execute("POST", serverUrl, AuthRoutes.REFRESH, accessToken = null, body = body)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> runCatching {
                val json = JSONObject(parsed.value)
                AuthTokens(
                    accessToken = json.getString("accessToken"),
                    refreshToken = json.getString("refreshToken"),
                    accessTokenExpiresAtMillis = IsoInstant.toEpochMillis(json.optString("accessTokenExpiresAt")),
                    refreshTokenExpiresAtMillis = IsoInstant.toEpochMillis(json.optString("refreshTokenExpiresAt")),
                )
            }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed refresh response.") })
        }
    }

    override suspend fun logout(serverUrl: String, accessToken: String, refreshToken: String): ApiResult<Unit> {
        val body = JsonBody().string("refreshToken", refreshToken)
        return execute("POST", serverUrl, AuthRoutes.LOGOUT, accessToken, body).asUnit()
    }

    /** One-shot host elevation request. The password never outlives this call. */
    override suspend fun requestElevation(
        serverUrl: String,
        accessToken: String,
        capability: String,
        target: String,
        password: CharArray?,
        administratorUsername: String?,
    ): ApiResult<ElevationGrant> {
        val body = JsonBody()
            .string("capability", capability)
            .string("target", target)
            .nullableSecret("password", password)
            .string("administratorUsername", administratorUsername)
            .bool("includeDescendants", false)
        return when (val parsed = execute("POST", serverUrl, PrivilegedRoutes.ELEVATION, accessToken, body)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> runCatching {
                val json = JSONObject(parsed.value)
                ElevationGrant(json.optBoolean("elevated"), IsoInstant.toEpochMillis(json.optString("expiresAt")))
            }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed elevation response.") })
        }
    }
}
