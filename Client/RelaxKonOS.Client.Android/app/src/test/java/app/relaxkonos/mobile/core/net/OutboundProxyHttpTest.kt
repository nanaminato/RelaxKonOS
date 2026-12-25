package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class OutboundProxyHttpTest {
    private data class Request(val method: String, val route: String, val authorization: String?, val body: String)
    private suspend fun serve(status: Int, response: String, block: suspend (String, List<Request>) -> Unit) {
        val requests = mutableListOf<Request>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += Request(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestHeaders.getFirst("Authorization"), exchange.requestBody.readBytes().decodeToString())
            val bytes = response.toByteArray()
            exchange.sendResponseHeaders(status, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try { block("http://127.0.0.1:${server.address.port}", requests) } finally { server.stop(0) }
    }
    @Test fun reviewedSaveAndReceiptUseAuthenticatedRequests() = runTest {
        val api = RelaxKonApi("test", "test")
        val route = "/api/v1.0/docker/proxy"
        val id = java.util.UUID.randomUUID().toString()
        lateinit var change: OutboundProxyChange
        lateinit var proof: OutboundProxyReview
        serve(200, PROXY_STATUS) { url, requests ->
            val status = (api.outboundProxyStatus(url, "token") as ApiResult.Success).value
            change = OutboundProxyChange(status.revision, status.settings)
            assertEquals(route, requests.single().route)
            assertEquals("GET", requests.single().method)
        }
        val response = JSONObject().put("operationId", id).put("revision", "B".repeat(64))
            .put("expiresAt", System.currentTimeMillis() / 1000 + 300).put("reviewId", "C".repeat(64))
        serve(200, response.toString()) { url, requests ->
            proof = (api.reviewOutboundProxy(url, "token", change) as ApiResult.Success).value
            assertEquals("$route/review", requests.single().route)
            assertEquals("POST", requests.single().method)
            assertFalse(JSONObject(requests.single().body).has("confirmed"))
        }
        serve(200, """{"operationId":"$id","phase":"verified","success":true,"problemCode":""}""") { url, requests ->
            assertTrue(api.applyOutboundProxy(url, "token", proof) is ApiResult.Success)
            assertTrue(api.outboundProxyReceipt(url, "token", id) is ApiResult.Success)
            assertEquals(listOf("POST", "GET"), requests.map { it.method })
            assertEquals(listOf("$route/apply", "$route/operations/$id"), requests.map { it.route })
            assertTrue(requests.all { it.authorization == "Bearer token" })
            val body = JSONObject(requests.first().body)
            assertTrue(body.getBoolean("confirmed"))
            val sent = body.getJSONObject("review")
            assertEquals(id, sent.getString("operationId"))
            assertEquals(change.settings!!.httpProxy, sent.getJSONObject("change").getJSONObject("settings").getString("httpProxy"))
        }
    }
    @Test fun `named refusal stays a problem and malformed write leaves result unknown`() = runTest {
        serve(400, """{"problemCode":"docker.proxy.problem.configuration_invalid"}""") { url, _ ->
            val result = RelaxKonApi("test", "test").reviewOutboundProxy(url, "token", OutboundProxyChange("A".repeat(64), OutboundProxyWire.status(PROXY_STATUS).settings))
            assertEquals("docker.proxy.problem.configuration_invalid", (result as ApiResult.Problem).code)
        }
        serve(200, "{}") { url, _ ->
            assertTrue(RelaxKonApi("test", "test").reviewOutboundProxy(url, "token", OutboundProxyChange("A".repeat(64), null)) is ApiResult.Transport)
        }
    }
}
