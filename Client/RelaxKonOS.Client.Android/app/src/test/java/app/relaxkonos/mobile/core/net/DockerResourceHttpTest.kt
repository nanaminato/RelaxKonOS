package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
class DockerResourceHttpTest {
    @Test fun resolutionChecksTargetAndLooksUpOriginalAfterUnavailableResponse() = runTest {
        val id = java.util.UUID.randomUUID().toString()
        val target = JSONObject().put("operationId", id).put("resource", "network_creation")
        val facts = JSONObject().put("target", target).put("action", "create").put("identity", "external")
            .put("observedId", "d".repeat(64)).put("observedState", "present").put("effect", "diverged")
            .put("beforeRevision", "a".repeat(64)).put("currentRevision", "b".repeat(64))
        val review = JSONObject().put("operationId", id).put("change", facts).put("revision", "c".repeat(64))
            .put("expiresAt", System.currentTimeMillis() / 1000 + 300).put("reviewId", "f".repeat(64))
        val receipt = JSONObject().put("operationId", id).put("success", false)
            .put("phase", "resolved").put("problemCode", "docker.current_state_accepted")
        assertTrue(runCatching { DockerResolutionWire.review(review.toString(), DockerResolutionTarget("network", id)) }.isFailure)
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val calls = mutableListOf<String>()
        val root = "/api/v1.0/docker"
        var sent = ""
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.path
            calls += exchange.requestMethod + " " + path
            val body = exchange.requestBody.bufferedReader().readText()
            val result = when {
                path.endsWith("/pending") -> "[$target]"
                path.endsWith("/review") -> review.toString()
                path.endsWith("/apply") -> { sent = body; "{}" }
                else -> receipt.toString()
            }.toByteArray()
            exchange.sendResponseHeaders(if (path.endsWith("/apply")) 503 else 200, result.size.toLong())
            exchange.responseBody.use { it.write(result) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:" + server.address.port
            val row = (api.dockerPendingResolutions(url, "token") as ApiResult.Success).value.single()
            val proof = (api.dockerResolutionReview(url, "token", row) as ApiResult.Success).value
            val result = (api.dockerResolutionApply(url, "token", proof) as ApiResult.Success).value
            assertEquals("resolved", result.phase)
            assertFalse(result.operation.success)
            assertTrue(JSONObject(sent).getBoolean("confirmed"))
            assertEquals("diverged", JSONObject(sent).getJSONObject("review").getJSONObject("change").getString("effect"))
            facts.remove("effect")
            assertTrue(runCatching { DockerResolutionWire.review(review.toString(), row) }.isFailure)
            facts.put("effect", "unknown")
            assertTrue(runCatching { DockerResolutionWire.review(review.toString(), row) }.isFailure)
            assertEquals(id, JSONObject(sent).getJSONObject("review").getJSONObject("change").getJSONObject("target").getString("operationId"))
            assertEquals(listOf("GET $root/resolutions/pending", "POST $root/resolutions/review", "POST $root/resolutions/apply",
                "GET $root/network-creations/operations/$id"), calls)
        } finally { server.stop(0) }
    }

    @Test fun `pending container submission is followed by one scoped GET without a second POST`() = runTest {
        val id = java.util.UUID.randomUUID().toString()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val expireReceipt = java.util.concurrent.atomic.AtomicBoolean()
        val calls = mutableListOf<String>()
        server.createContext("/") { exchange ->
            calls += exchange.requestMethod + " " + exchange.requestURI.path
            exchange.requestBody.readBytes()
            val verified = exchange.requestMethod == "GET"
            val bytes = JSONObject().put("operationId", id).put("success", verified)
                .put("phase", if (verified) "verified" else "reconcile")
                .put("problemCode", if (verified) "" else "docker.operation_unavailable").toString().toByteArray()
            exchange.sendResponseHeaders(if (verified && expireReceipt.get()) 401 else 200, bytes.size.toLong())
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
            expireReceipt.set(true)
            val expired = RelaxKonApi("test", "test").dockerResourceChange("http://127.0.0.1:${server.address.port}", "token", change)
            assertTrue(expired is ApiResult.Transport)
            assertEquals(listOf("POST " + DockerResourceRoutes.APPLY, "GET " + DockerResourceRoutes.receipt(change.action, id)), calls)
            calls.clear()
            expireReceipt.set(false)
            val draft = DockerContainerCreate("demo", "example:stable", listOf("echo"))
            val expires = System.currentTimeMillis() / 1000 + 300
            for (operation in listOf(
                DockerResourceChange(DockerResourceAction.CreateContainer, container = draft, review =
                    DockerContainerCreationReview(id, "sha256:" + "a".repeat(64), "b".repeat(64), draft, "A".repeat(64), expires, "B".repeat(64))),
                DockerResourceChange(DockerResourceAction.PullImage, value = draft.image, review =
                    DockerPullReview(id, draft.image, "A".repeat(64), expires, "B".repeat(64)))
            )) {
                val recovered = RelaxKonApi("test", "test").dockerResourceChange("http://127.0.0.1:${server.address.port}", "token", operation)
                assertTrue(recovered is ApiResult.Success && recovered.value.success)
                assertEquals(listOf("POST " + DockerResourceRoutes.route(operation),
                    "GET " + DockerResourceRoutes.receipt(operation.action, id)), calls)
                calls.clear()
            }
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
                DockerResourceRoutes.CREATE_REVIEW -> JSONObject().put("imageId", id).put("networkId", "b".repeat(64))
                    .put("operationId", java.util.UUID.randomUUID().toString()).put("revision", "A".repeat(64))
                    .put("reviewId", "B".repeat(64)).put("expiresAt", System.currentTimeMillis()/1000 + 300).toString()
                DockerResourceRoutes.PULL_REVIEW, DockerResourceRoutes.REVIEW, DockerResourceRoutes.NETWORK_REVIEW, DockerResourceRoutes.CREATION_REVIEW, DockerResourceRoutes.VOLUME_REVIEW, DockerResourceRoutes.IMAGE_REVIEW -> JSONObject().put("change", JSONObject(requests.last()[2]))
                    .put("operationId", java.util.UUID.randomUUID().toString()).put("revision", "A".repeat(64))
                    .put("reviewId", "B".repeat(64)).put("expiresAt", System.currentTimeMillis()/1000 + 300).toString()
                DockerResourceRoutes.CREATE_APPLY, DockerResourceRoutes.PULL_APPLY, DockerResourceRoutes.APPLY, DockerResourceRoutes.NETWORK_APPLY, DockerResourceRoutes.CREATION_APPLY, DockerResourceRoutes.VOLUME_APPLY, DockerResourceRoutes.IMAGE_APPLY -> JSONObject().put("operationId", JSONObject(requests.last()[2]).getJSONObject("review").getString("operationId"))
                    .put("success", true).put("problemCode", "").put("phase", "verified").toString()
                else -> """{"success":true,"problemCode":"","logLines":null,"logTruncated":false}"""
            }.toByteArray()
            e.sendResponseHeaders(200, bytes.size.toLong()); e.responseBody.use { it.write(bytes) }; e.close()
        }; server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            val changes = listOf(DockerResourceChange(DockerResourceAction.CreateContainer, container = DockerContainerCreate("web", "nginx", listOf("serve"))),
                DockerResourceChange(DockerResourceAction.PullImage, value = "nginx:alpine"))
            val creationProof = (api.dockerContainerCreationReview(url, "token", changes.first()) as ApiResult.Success).value
            assertEquals(id, creationProof.imageId)
            assertTrue(runCatching { creationProof.body(changes.first().copy(container =
                changes.first().container!!.copy(environment = listOf("VAR=other")))) }.isFailure)
            assertTrue(api.dockerResourceChange(url, "token", changes.first().copy(review = creationProof)) is ApiResult.Success)
            val original = JSONObject(requests.first()[2])
            assertEquals(original.toString(), JSONObject(requests.last()[2]).getJSONObject("review").getJSONObject("change").toString())
            val pullProof = (api.dockerPullReview(url, "token", changes.last()) as ApiResult.Success).value
            assertTrue(runCatching { pullProof.body(changes.last().copy(value = "other")) }.isFailure)
            assertTrue(api.dockerResourceChange(url, "token", changes.last().copy(review = pullProof)) is ApiResult.Success)
            assertEquals(listOf("container-creations/review", "container-creations/apply", "image-pulls/review", "image-pulls/apply"),
                requests.map { it[1].removePrefix("/api/v1.0/docker/") })
            assertTrue(requests.all { it[0] == "POST" })
            assertEquals("/api/v1.0/docker/container-creations/operations/" + creationProof.operationId,
                DockerResourceRoutes.receipt(changes.first().action, creationProof.operationId))
            assertEquals("/api/v1.0/docker/image-pulls/operations/" + pullProof.operationId,
                DockerResourceRoutes.receipt(changes.last().action, pullProof.operationId))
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
                DockerResourceChange(DockerResourceAction.DeleteVolume, "data", driver = "local"),
                DockerResourceChange(DockerResourceAction.CreateVolume, value = "data", driver = "rkfixture:latest"),
                DockerResourceChange(DockerResourceAction.DeleteVolume, "data", driver = "rkfixture:latest"))) {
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
                assertEquals(volume.driver, change.getString("driver"))
                assertTrue(runCatching { approval.body(volume.copy(driver = "other")) }.isFailure)
                if (volume.action == DockerResourceAction.DeleteVolume) assertTrue(!change.has("labels"))
                else assertEquals(JSONArray(volume.labels).toString(), change.getJSONArray("labels").toString())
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
