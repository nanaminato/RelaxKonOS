package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Test

class ProxyServerHttpTest {
    @Test fun deleteCarriesOnlyTheReviewedCredential() = runTest {
        val id = "1a2b3c4d-5e6f-4a8b-9c0d-1e2f3a4b5c6d"
        val operation = "11111111-1111-1111-1111-111111111111"
        val requests = CopyOnWriteArrayList<Triple<String, String, String?>>()
        val bodies = CopyOnWriteArrayList<String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests.add(Triple(exchange.requestMethod, exchange.requestURI.toString(),
                exchange.requestHeaders.getFirst("Idempotency-Key")))
            bodies.add(exchange.requestBody.use { it.readBytes().decodeToString() })
            val reply = """{"operationId":"$operation"}""".toByteArray()
            exchange.responseHeaders.add("Content-Type", "application/json")
            exchange.sendResponseHeaders(202, reply.size.toLong())
            exchange.responseBody.use { it.write(reply) }
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").proxyServerDeleteCredential(
                "http://127.0.0.1:${server.address.port}", "fixture", id, DeleteProxyServerRecord("C".repeat(64)), "review")
            assertEquals(listOf(Triple("DELETE", "/api/v1.0/proxy-server/credentials/$id", "review")), requests)
            val body = org.json.JSONObject(bodies.single())
            assertEquals(2, body.length())
            assertEquals(true, body.getBoolean("confirmed"))
            assertEquals("C".repeat(64), body.getString("expectedRevision"))
            assertEquals(operation, (result as ApiResult.Success).value)
            val removed = RelaxKonApi("test", "test").proxyServerDeleteSubscription(
                "http://127.0.0.1:${server.address.port}", "fixture", id, DeleteProxyServerRecord("D".repeat(64)), "discard")
            assertEquals(Triple("POST", "/api/v1.0/proxy-server/subscriptions/$id/removal/apply", "discard"), requests[1])
            val confirm = org.json.JSONObject(bodies[1])
            assertEquals(2, confirm.length())
            assertEquals(true, confirm.getBoolean("confirmed"))
            assertEquals("D".repeat(64), confirm.getString("expectedRevision"))
            assertEquals(operation, (removed as ApiResult.Success).value)
        } finally {
            server.stop(0)
        }
    }

    @Test fun snapshotReadsAuthenticatedConfigurationOnce() = runTest {
        val requests = CopyOnWriteArrayList<Triple<String, String, String?>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests.add(Triple(exchange.requestMethod, exchange.requestURI.toString(),
                exchange.requestHeaders.getFirst("Authorization")))
            val body = """{
                "configuration":{"revision":7,"inbounds":[]},
                "principals":[],"credentials":[],"subscriptions":[],
                "status":{"supported":true,"installed":false,"running":false,"recoveryRequired":false,"applied":false},
                "capabilities":{"supported":true,"platform":"linux","architecture":"amd64","kernelVersion":"1.14.3",
                    "protocols":[],"statistics":false,"logs":false,"serviceControl":true,"bootAutostart":true,
                    "uninstall":false,"subscriptionHosting":true}
            }""".toByteArray()
            exchange.responseHeaders.add("Content-Type", "application/json")
            exchange.sendResponseHeaders(200, body.size.toLong())
            exchange.responseBody.use { it.write(body) }
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").proxyServerSnapshot("http://127.0.0.1:${server.address.port}", "fixture")
            assertEquals(listOf(Triple("GET", "/api/v1.0/proxy-server/configuration", "Bearer fixture")), requests)
            assertEquals(7L, (result as ApiResult.Success).value.configuration.revision)
        } finally {
            server.stop(0)
        }
    }
}
