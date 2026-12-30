package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class AuthRefreshHttpTest {
    private val tokens = """{"accessToken":"next","refreshToken":"rotated","accessTokenExpiresAt":"2026-01-01T00:00:00Z","refreshTokenExpiresAt":"2026-01-02T00:00:00Z"}"""

    private suspend fun request(response: String): ApiResult<AuthTokens> {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        var route = ""
        var payload = ""
        var authorization: String? = null
        server.createContext("/") { exchange ->
            route = exchange.requestMethod + " " + exchange.requestURI
            authorization = exchange.requestHeaders.getFirst("Authorization")
            payload = exchange.requestBody.bufferedReader().use { it.readText() }
            val bytes = response.toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").refresh("http://127.0.0.1:${server.address.port}", "current")
            assertEquals("POST /api/v1.0/auth/refresh", route)
            assertNull(authorization)
            assertEquals(1, JSONObject(payload).length())
            assertEquals("current", JSONObject(payload).getString("refreshToken"))
            return result
        } finally {
            server.stop(0)
        }
    }

    @Test fun refreshReadsTokensFromResponseEnvelope() = runTest {
        val result = request("""{"tokens":$tokens}""")
        assertTrue(result is ApiResult.Success)
        assertEquals(AuthTokens("next", "rotated", 1767225600000L, 1767312000000L),
            (result as ApiResult.Success).value)
    }

    @Test fun flatTokensAreNotARefreshResponse() = runTest {
        assertTrue(request(tokens) is ApiResult.Transport)
    }
}
