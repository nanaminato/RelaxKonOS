package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Test

class ProxyServerHttpTest {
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
