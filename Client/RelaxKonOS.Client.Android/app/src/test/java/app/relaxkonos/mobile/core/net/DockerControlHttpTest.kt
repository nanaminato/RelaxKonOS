package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class DockerControlHttpTest {
    @Test fun `engine and user mirror writes use exact methods bodies without fake task keys`() = runTest {
        val requests = mutableListOf<List<String>>()
        val id = "11111111-1111-1111-1111-111111111111"
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += listOf(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestBody.readBytes().decodeToString(),
                exchange.requestHeaders.getFirst("Authorization"), exchange.requestHeaders.getFirst("Idempotency-Key").orEmpty())
            val payload = if (exchange.requestURI.path.endsWith("/review"))
                """{"operationId":"$id","change":${requests.last()[2]},"revision":"${"a".repeat(64)}","expiresAt":${System.currentTimeMillis()/1000+300},"reviewId":"${"B".repeat(64)}"}"""
                else if (exchange.requestURI.path.contains("/engine-changes/"))
                    """{"operationId":"$id","success":true,"phase":"verified","problemCode":""}"""
                else """{"id":"$id","target":"docker","name":"Mirror","endpoint":"mirror.example","isSelected":false}"""
            if (exchange.requestMethod == "DELETE" || exchange.requestURI.path.endsWith("selection")) exchange.sendResponseHeaders(204, -1)
            else { val bytes = payload.toByteArray(); exchange.sendResponseHeaders(if (exchange.requestMethod == "POST" && !exchange.requestURI.path.contains("engine")) 201 else 200, bytes.size.toLong()); exchange.responseBody.use { it.write(bytes) } }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            DockerEngineAction.entries.forEach {
                val proof = (api.dockerEngineReview(url, "token", it) as ApiResult.Success).value
                assertTrue(api.dockerEngineApply(url, "token", proof) is ApiResult.Success)
                assertTrue(api.dockerEngineReceipt(url, "token", proof.operationId) is ApiResult.Success)
            }
            assertTrue(api.dockerCreateMirror(url, "token", DockerMirrorRequest("Mirror", "https://mirror.example")) is ApiResult.Success)
            assertTrue(api.dockerUpdateMirror(url, "token", id, DockerMirrorRequest("Changed", "mirror.example:443")) is ApiResult.Success)
            assertTrue(api.dockerDeleteMirror(url, "token", id) is ApiResult.Success)
            assertTrue(api.dockerSelectMirror(url, "token", id) is ApiResult.Success)
            assertTrue(api.dockerSelectMirror(url, "token", null) is ApiResult.Success)
            requests.take(9).chunked(3).forEachIndexed { index, triple ->
                val action = DockerEngineAction.entries[index]
                assertEquals(listOf("POST", "POST", "GET"), triple.map { it[0] })
                assertEquals(listOf("review", "apply", "operations/$id").map { DockerControlRoutes.ENGINE + it }, triple.map { it[1] })
                val apply = JSONObject(triple[1][2])
                assertTrue(apply.getBoolean("confirmed"))
                val change = apply.getJSONObject("review").getJSONObject("change")
                assertEquals(action.wire, change.getString("action"))
                assertEquals(action == DockerEngineAction.Stop, change.getBoolean("stopActivationSocket"))
            }
            val mirrors = requests.drop(9)
            assertEquals(listOf("POST", "PUT", "DELETE", "PUT", "PUT"), mirrors.map { it[0] })
            assertEquals("Changed", JSONObject(mirrors[1][2]).getString("name")); assertTrue(mirrors[2][2].isEmpty())
            assertEquals(id, JSONObject(mirrors[3][2]).getString("mirrorId")); assertTrue(JSONObject(mirrors[4][2]).isNull("mirrorId"))
            assertTrue(requests.all { it[3] == "Bearer token" && it[4].isEmpty() })
            assertTrue(mirrors.all { it[1].startsWith("/api/v1.0/image-mirrors/docker") })
        } finally { server.stop(0) }
    }
}
