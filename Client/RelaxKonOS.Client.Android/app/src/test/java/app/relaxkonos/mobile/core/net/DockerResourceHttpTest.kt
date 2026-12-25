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
            assertEquals(listOf("POST " + DockerResourceRoutes.APPLY, "GET " + DockerResourceRoutes.receipt(change.action, id)), calls)
            calls.clear()
            val network = DockerNetworkReview(id, "e".repeat(64), "custom", "bridge", "local",
                "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64))
            val remove = DockerResourceChange(DockerResourceAction.DeleteNetwork, network.id, review = network)
            val receipt = RelaxKonApi("test", "test").dockerResourceChange("http://127.0.0.1:${server.address.port}", "token", remove)
            assertTrue(receipt is ApiResult.Success && receipt.value.success)
            assertEquals(listOf("POST /api/v1.0/docker/network-removals/apply",
                "GET /api/v1.0/docker/network-removals/operations/$id"), calls)
        } finally { server.stop(0) }
    }
    @Test fun `resource lifecycle uses actual methods confirmed bodies reviewed identities and no task keys`() = runTest {
        val requests = mutableListOf<List<String>>(); val id = "sha256:" + "a".repeat(64)
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { e ->
            requests += listOf(e.requestMethod, e.requestURI.toString(), e.requestBody.readBytes().decodeToString(), e.requestHeaders.getFirst("Authorization"), e.requestHeaders.getFirst("Idempotency-Key").orEmpty())
            val bytes = when (e.requestURI.path) {
                DockerResourceRoutes.REVIEW, DockerResourceRoutes.NETWORK_REVIEW, DockerResourceRoutes.CREATION_REVIEW, DockerResourceRoutes.VOLUME_REVIEW, DockerResourceRoutes.IMAGE_REVIEW -> JSONObject().put("change", JSONObject(requests.last()[2]))
                    .put("operationId", java.util.UUID.randomUUID().toString()).put("revision", "A".repeat(64))
                    .put("reviewId", "B".repeat(64)).put("expiresAt", System.currentTimeMillis()/1000 + 300).toString()
                DockerResourceRoutes.APPLY, DockerResourceRoutes.NETWORK_APPLY, DockerResourceRoutes.CREATION_APPLY, DockerResourceRoutes.VOLUME_APPLY, DockerResourceRoutes.IMAGE_APPLY -> JSONObject().put("operationId", JSONObject(requests.last()[2]).getJSONObject("review").getString("operationId"))
                    .put("success", true).put("problemCode", "").put("phase", "verified").toString()
                else -> """{"success":true,"problemCode":"","logLines":null,"logTruncated":false}"""
            }.toByteArray()
            e.sendResponseHeaders(200, bytes.size.toLong()); e.responseBody.use { it.write(bytes) }; e.close()
        }; server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            val changes = listOf(DockerResourceChange(DockerResourceAction.CreateContainer, container = DockerContainerCreate("web", "nginx", listOf("serve"))),
                DockerResourceChange(DockerResourceAction.PullImage, value = "nginx:alpine"))
            changes.forEach { assertTrue(api.dockerResourceChange(url, "token", it) is ApiResult.Success) }
            assertEquals(listOf("POST", "POST"), requests.map { it[0] })
            val image = DockerResourceChange(DockerResourceAction.DeleteImage, id, value = "nginx:alpine")
            val imageProof = (api.dockerImageRemovalReview(url, "token", image) as ApiResult.Success).value
            assertEquals("/api/v1.0/docker/image-removals/review", requests.last()[1])
            assertEquals(id, JSONObject(requests.last()[2]).getString("imageId"))
            assertTrue(runCatching { imageProof.body(image.copy(value = "nginx:latest")) }.isFailure)
            assertTrue(runCatching { imageProof.body(image.copy(force = true)) }.isFailure)
            assertTrue(api.dockerResourceChange(url, "token", image.copy(review = imageProof)) is ApiResult.Success)
            assertEquals("/api/v1.0/docker/image-removals/apply", requests.last()[1])
            assertEquals(imageProof.operationId, JSONObject(requests.last()[2]).getJSONObject("review").getString("operationId"))
            assertEquals("/api/v1.0/docker/image-removals/operations/" + imageProof.operationId,
                DockerResourceRoutes.receipt(image.action, imageProof.operationId))
            for (volume in listOf(
                DockerResourceChange(DockerResourceAction.CreateVolume, value = "data", driver = "local", labels = listOf("team=mobile")),
                DockerResourceChange(DockerResourceAction.DeleteVolume, "data"))) {
                val approval = (api.dockerVolumeReview(url, "token", volume) as ApiResult.Success).value
                assertEquals("/api/v1.0/docker/volume-changes/review", requests.last()[1])
                assertTrue(runCatching { approval.body(volume.copy(labels = listOf("team=changed"))) }.isFailure)
                assertTrue(runCatching { approval.body(volume.copy(force = true)) }.isFailure)
                assertTrue(api.dockerResourceChange(url, "token", volume.copy(review = approval)) is ApiResult.Success)
                assertEquals("POST", requests.last()[0])
                assertEquals("/api/v1.0/docker/volume-changes/apply", requests.last()[1])
                val confirmed = JSONObject(requests.last()[2])
                assertTrue(confirmed.getBoolean("confirmed"))
                val proof = confirmed.getJSONObject("review")
                val change = proof.getJSONObject("change")
                assertEquals(volume.volumeAction, change.getString("action"))
                assertEquals("local", change.getString("driver"))
                if (volume.labels.isEmpty()) assertTrue(!change.has("labels"))
                else assertEquals("team=mobile", change.getJSONArray("labels").getString(0))
                assertEquals("/api/v1.0/docker/volume-changes/operations/" + approval.operationId,
                    DockerResourceRoutes.receipt(volume.action, approval.operationId))
                change.put("name", "other")
                assertTrue(runCatching { DockerResourceWire.volumeReview(proof.toString(), volume) }.isFailure)
            }
            val creation = DockerResourceChange(DockerResourceAction.CreateNetwork, value = "custom", driver = "bridge")
            val approval = (api.dockerNetworkCreationReview(url, "token", creation) as ApiResult.Success).value
            assertEquals("/api/v1.0/docker/network-creations/review", requests.last()[1])
            assertTrue(runCatching { approval.body(creation.copy(driver = "overlay")) }.isFailure)
            assertTrue(api.dockerResourceChange(url, "token", creation.copy(review = approval)) is ApiResult.Success)
            assertEquals("/api/v1.0/docker/network-creations/apply", requests.last()[1])
            val body = JSONObject(requests.last()[2])
            assertTrue(body.getBoolean("confirmed"))
            assertEquals(approval.operationId, body.getJSONObject("review").getString("operationId"))
            assertEquals("/api/v1.0/docker/network-creations/operations/"+approval.operationId,
                DockerResourceRoutes.receipt(creation.action, approval.operationId))
            val network = DockerNetworkDetails("e".repeat(64), "custom", "bridge", "local", emptyList(), emptyMap())
            val proof = (api.dockerNetworkReview(url, "token", network) as ApiResult.Success).value
            assertEquals("/api/v1.0/docker/network-removals/review", requests.last()[1])
            val removal = DockerResourceChange(DockerResourceAction.DeleteNetwork, network.id, review = proof)
            assertTrue(runCatching { proof.body(removal.copy(target = "f".repeat(64))) }.isFailure)
            assertTrue(api.dockerResourceChange(url, "token", removal) is ApiResult.Success)
            assertEquals("POST", requests.last()[0])
            assertEquals("/api/v1.0/docker/network-removals/apply", requests.last()[1])
            val apply = JSONObject(requests.last()[2])
            assertTrue(apply.getBoolean("confirmed"))
            val reviewed = apply.getJSONObject("review")
            assertEquals(proof.operationId, reviewed.getString("operationId"))
            assertEquals(network.id, reviewed.getJSONObject("change").getString("networkId"))
            assertTrue(runCatching { DockerResourceWire.networkReview(reviewed.toString(), network.copy(name = "other")) }.isFailure)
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
