package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class TunnelHttpTest {
    private suspend fun serve(status: Int, payload: String, protected: Boolean = false, call: suspend (String, List<List<String>>) -> Unit) {
        val requests = mutableListOf<List<String>>(); val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            assertEquals("Bearer token", exchange.requestHeaders.getFirst("Authorization"))
            requests += listOf(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestBody.readBytes().decodeToString(), exchange.requestHeaders.getFirst("Idempotency-Key").orEmpty())
            if (protected) {
                exchange.responseHeaders.add("Cache-Control", "no-store")
                exchange.responseHeaders.add("Referrer-Policy", "no-referrer")
            }
            val bytes = payload.toByteArray(); exchange.sendResponseHeaders(status, if (status == 204) -1 else bytes.size.toLong())
            if (status != 204) exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }; server.start()
        try { call("http://127.0.0.1:${server.address.port}", requests) } finally { server.stop(0) }
    }
    @Test fun `editing a profile reads its current configuration by id`() = runTest {
        serve(200, TUNNEL_PROFILE_JSON) { url, requests ->
            val result = RelaxKonApi("test", "test").tunnelProfile(url, "token", TUNNEL_PROFILE_ID)
            assertEquals(TUNNEL_PROFILE_ID, (result as ApiResult.Success).value.id)
            assertEquals("GET", requests.single()[0])
            assertEquals("/api/v1.0/tunnels/profiles/$TUNNEL_PROFILE_ID", requests.single()[1])
        }
    }
    @Test fun `profile detail and save require matching identity and next revision`() = runTest {
        serve(200, TUNNEL_PROFILE_JSON) { url, requests ->
            val api = RelaxKonApi("test", "test")
            val other = "27f5a44e-5526-410d-a6f8-abc012345678"
            val request = TunnelProfileRequest("edge", "frps.test", 7000, TunnelAuth.Token, TunnelTls.Force, TunnelRuntimeMode.Managed, null, 2)
            assertTrue(api.tunnelProfile(url, "token", other) is ApiResult.Transport)
            assertTrue(api.saveTunnelProfile(url, "token", other, request) is ApiResult.Transport)
            assertTrue(api.saveTunnelProfile(url, "token", TUNNEL_PROFILE_ID, request.copy(expectedRevision = 3)) is ApiResult.Transport)
            assertTrue(api.saveTunnelProfile(url, "token", null, request.copy(expectedRevision = null)) is ApiResult.Transport)
            assertEquals(4, requests.size)
        }
    }
    @Test fun `profile update sends PUT current revision and no invented idempotency key`() = runTest {
        serve(200, TUNNEL_PROFILE_JSON) { url, requests ->
            val request = TunnelProfileRequest("edge", "frps.test", 7000, TunnelAuth.Token, TunnelTls.Force, TunnelRuntimeMode.Managed, null, 2)
            assertTrue(RelaxKonApi("test", "test").saveTunnelProfile(url, "token", TUNNEL_PROFILE_ID, request) is ApiResult.Success)
            assertEquals("PUT", requests.single()[0]); assertEquals("/api/v1.0/tunnels/profiles/$TUNNEL_PROFILE_ID", requests.single()[1])
            assertTrue(requests.single()[2].contains("\"expectedRevision\":2")); assertEquals("", requests.single()[3])
        }
    }
    @Test fun `token goes only to dedicated write only endpoint and 204 has no reflection`() = runTest {
        serve(204, "") { url, requests ->
            assertTrue(RelaxKonApi("test", "test").setTunnelToken(url, "token", TUNNEL_PROFILE_ID, "private-token", 7L) is ApiResult.Success)
            assertEquals("/api/v1.0/tunnels/profiles/$TUNNEL_PROFILE_ID/secret", requests.single()[1])
            assertEquals("{\"token\":\"private-token\",\"expectedRevision\":7}", requests.single()[2])
        }
    }
    @Test fun `apply reports actual starting while external detection uses explicit host path`() = runTest {
        serve(200, """{"succeeded":true,"state":"starting","problemCode":""}""") { url, requests ->
            val result = RelaxKonApi("test", "test").applyTunnelProfile(url, "token", TUNNEL_PROFILE_ID) as ApiResult.Success<TunnelResult>
            assertEquals(TunnelConnectionState.Starting, result.value.state); assertEquals("POST", requests.single()[0]); assertEquals("", requests.single()[3])
        }
        serve(200, TUNNEL_RUNTIME_JSON.replace("managed", "external")) { url, requests ->
            assertTrue(RelaxKonApi("test", "test").detectTunnelRuntime(url, "token", "/opt/frp/frpc") is ApiResult.Success)
            assertEquals("/api/v1.0/tunnels/runtime/external/detect", requests.single()[1]); assertTrue(requests.single()[2].contains("executablePath"))
        }
    }
    @Test fun protectedUninstallBindsBothTargetsAndPostsCodeOnlyInBody() = runTest {
        val api = RelaxKonApi("test", "test")
        val operation = java.util.UUID.randomUUID().toString()
        val expiry = java.time.Instant.now().plusSeconds(120).truncatedTo(java.time.temporal.ChronoUnit.SECONDS).toString().replace("Z", ".1234567+00:00")
        for (target in listOf(TunnelRemovalTarget(TunnelWire.profile(TUNNEL_PROFILE_JSON)),
                TunnelRemovalTarget(TunnelWire.definition(TUNNEL_JSON)))) {
            val fields = """"operationId":"$operation","recordId":"${target.id}","dataId":"${target.dataId}","expiresAt":"$expiry""""
            val payload = """{$fields,"revision":${target.revision},"profileId":"$TUNNEL_PROFILE_ID","proof":"private-review"}"""
            serve(200, payload) { url, _ ->
                assertTrue(api.reviewTunnelUninstall(url, "token", target) is ApiResult.Transport)
            }
            val review = TunnelWire.uninstallReview(payload, target)
            serve(200, payload, true) { url, requests ->
                assertTrue(api.reviewTunnelUninstall(url, "token", target) is ApiResult.Success)
                assertEquals(listOf("POST", "/api/v1.0/tunnels/uninstall/review"), requests.single().take(2))
                assertEquals(target.id, org.json.JSONObject(requests.single()[2]).getString("recordId"))
            }
            val prefix = if (target.id == TUNNEL_PROFILE_ID) "tpf-" else "tdf-"
            val code = prefix + target.id.replace("-", "") + "-" + "a".repeat(64)
            val result = """{$fields,"authorizationId":"$code"}"""
            val grant = TunnelWire.uninstallGrant(result, review)
            assertFalse(grant.toString().contains(code))
            assertFalse(review.toString().contains("private-review"))
            for (bad in listOf(result.replace(operation, TUNNEL_ID), result.replace(code, code.uppercase()),
                result.replace(code, code + "a"), result.replace(code, code.replace(prefix, "foo-")),
                result.replace(expiry, "2001-01-01T00:00:00Z"), result.replace(expiry, "2099-01-01T00:00:00Z"),
                result.replace(code, prefix + "0".repeat(32) + "-" + "a".repeat(64)))) {
                assertTrue(runCatching { TunnelWire.uninstallGrant(bad, review) }.isFailure)
            }
            serve(200, result, true) { url, requests ->
                assertTrue(api.authorizeTunnelUninstall(url, "token", review) is ApiResult.Success)
                assertEquals(listOf("POST", "/api/v1.0/tunnels/uninstall/authorize"), requests.single().take(2))
                val body = org.json.JSONObject(requests.single()[2])
                assertEquals(target.dataId, body.getString("confirmedDataId"))
                assertEquals(operation, body.getJSONObject("review").getString("operationId"))
            }
            serve(204, "", true) { url, requests ->
                assertTrue(api.revokeTunnelUninstall(url, "token", grant) is ApiResult.Success)
                assertEquals(listOf("POST", "/api/v1.0/tunnels/uninstall/revoke"), requests.single().take(2))
                val body = org.json.JSONObject(requests.single()[2])
                assertEquals(1, body.length())
                assertEquals(code, body.getString("authorizationId"))
            }
            serve(204, "") { url, _ -> assertTrue(api.revokeTunnelUninstall(url, "token", grant) is ApiResult.Transport) }
            serve(200, "{}", true) { url, _ -> assertTrue(api.revokeTunnelUninstall(url, "token", grant) is ApiResult.Transport) }
        }
    }
}
