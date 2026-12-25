package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
class DockerResourceHttpTest {
    @Test fun `pending container submission is followed by one scoped GET without a second POST`() = runTest {
        val id = java.util.UUID.randomUUID().toString()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val calls = mutableListOf<String>()
        server.createContext("/") { exchange ->
            calls += exchange.requestMethod + " " + exchange.requestURI.path
            exchange.requestBody.readBytes()
            val verified = exchange.requestMethod == "GET"
            val bytes = JSONObject().put("operationId", id).put("success", verified)
                .put("phase", if (verified) "verified" else "reconcile")
                .put("problemCode", if (verified) "" else "docker.operation_unavailable").toString().toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val review = DockerContainerReview(id, "a".repeat(64), "test", "running", "stop", null, false,
                "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64))
            val change = DockerResourceChange(DockerResourceAction.Stop, review.id, review = review)
            val result = RelaxKonApi("test", "test").dockerResourceChange("http://127.0.0.1:${server.address.port}", "token", change)
            assertTrue(result is ApiResult.Success && result.value.success)
            assertEquals(listOf("POST " + DockerResourceRoutes.APPLY, "GET " + DockerResourceRoutes.receipt(id)), calls)
        } finally { server.stop(0) }
    }
    @Test fun `resource lifecycle uses actual methods confirmed bodies encoded identities and no task keys`() = runTest {
        val requests = mutableListOf<List<String>>(); val id = "sha256:" + "a".repeat(64)
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { e ->
            requests += listOf(e.requestMethod, e.requestURI.toString(), e.requestBody.readBytes().decodeToString(), e.requestHeaders.getFirst("Authorization"), e.requestHeaders.getFirst("Idempotency-Key").orEmpty())
            val bytes = when (e.requestURI.path) {
                DockerResourceRoutes.REVIEW -> JSONObject().put("change", JSONObject(requests.last()[2]))
                    .put("operationId", java.util.UUID.randomUUID().toString()).put("revision", "A".repeat(64))
                    .put("reviewId", "B".repeat(64)).put("expiresAt", System.currentTimeMillis()/1000 + 300).toString()
                DockerResourceRoutes.APPLY -> JSONObject().put("operationId", JSONObject(requests.last()[2]).getJSONObject("review").getString("operationId"))
                    .put("success", true).put("problemCode", "").put("phase", "verified").toString()
                else -> """{"success":true,"problemCode":"","logLines":null,"logTruncated":false}"""
            }.toByteArray()
            e.sendResponseHeaders(200, bytes.size.toLong()); e.responseBody.use { it.write(bytes) }; e.close()
        }; server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            val changes = listOf(DockerResourceChange(DockerResourceAction.CreateContainer, container = DockerContainerCreate("web", "nginx", listOf("serve"))),
                DockerResourceChange(DockerResourceAction.PullImage, value = "nginx:alpine"), DockerResourceChange(DockerResourceAction.DeleteImage, id),
                DockerResourceChange(DockerResourceAction.CreateNetwork, value = "custom", driver = "bridge"), DockerResourceChange(DockerResourceAction.DeleteNetwork, "e".repeat(64)),
                DockerResourceChange(DockerResourceAction.CreateVolume, value = "data", driver = "local", labels = listOf("team=mobile")), DockerResourceChange(DockerResourceAction.DeleteVolume, "data"))
            changes.forEach { assertTrue(api.dockerResourceChange(url, "token", it) is ApiResult.Success) }
            assertEquals(listOf("POST", "POST", "DELETE", "POST", "DELETE", "POST", "DELETE"), requests.map { it[0] })
            assertEquals(id, JSONObject(requests[2][2]).getString("imageReference"))
            assertTrue(requests[2][1].contains("sha256%3A")); assertEquals("/api/v1.0/docker/networks/" + "e".repeat(64) + "?confirmed=true", requests[4][1])
            assertTrue(requests[4][2].isEmpty() && requests[6][2].isEmpty()); assertEquals("team=mobile", JSONObject(requests[5][2]).getJSONArray("labels").getString(0))
            val target = DockerContainerDetails("a".repeat(64), "app", "image", "", "running", "", "", "", "",
                emptyList(), emptyList(), emptyList(), emptyList(), emptyMap())
            for (action in listOf(DockerResourceAction.RenameContainer, DockerResourceAction.DeleteContainer,
                DockerResourceAction.Start, DockerResourceAction.Stop, DockerResourceAction.Restart, DockerResourceAction.Pause, DockerResourceAction.Unpause)) {
                val change = DockerResourceChange(action, target.id, if (action == DockerResourceAction.RenameContainer) "renamed" else null,
                    force = action == DockerResourceAction.DeleteContainer)
                val review = (api.dockerContainerReview(url, "token", change, target) as ApiResult.Success).value
                assertEquals(DockerResourceRoutes.REVIEW, requests.last()[1])
                assertTrue(api.dockerResourceChange(url, "token", change.copy(review = review)) is ApiResult.Success)
                assertEquals(DockerResourceRoutes.APPLY, requests.last()[1])
                val request = JSONObject(requests.last()[2])
                assertTrue(request.getBoolean("confirmed"))
                val submitted = request.getJSONObject("review")
                assertEquals(review.operationId, submitted.getString("operationId"))
                assertEquals(change.nativeAction, submitted.getJSONObject("change").getString("action"))
                assertEquals(change.force, submitted.getJSONObject("change").getBoolean("force"))
                assertTrue(runCatching { review.body(change.copy(force = !change.force)) }.isFailure)
            }
            assertTrue(requests.all { it[3] == "Bearer token" && it[4].isEmpty() })
        } finally { server.stop(0) }
    }
}
