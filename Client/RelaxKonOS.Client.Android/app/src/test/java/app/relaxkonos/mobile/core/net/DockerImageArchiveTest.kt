package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.util.Base64
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class DockerImageArchiveTest {
    private val bytes = exportedImageFixture()
    private val archive = DockerImageArchive.read(bytes.inputStream())
    private val change = DockerResourceChange(DockerResourceAction.ImportImage, archive = archive)
    private val id = java.util.UUID.randomUUID().toString()
    private val encoded = Base64.getEncoder().encodeToString(bytes)
    private fun review() = JSONObject().put("operationId", id).put("imageId", archive.imageId)
        .put("archiveDigest", archive.digest).put("layerCount", 1).put("revision", "A".repeat(64))
        .put("reviewId", "B".repeat(64)).put("expiresAt", System.currentTimeMillis() / 1000 + 300)

    @Test fun validatesProjectionWithoutExtractingOrRetainingProviderBuffers() {
        assertEquals("sha256:7b761d5e2ca5e87c0390d88b162a46b03617c29de5a6a0e3eb1cf0fd018a7c9d", archive.imageId)
        assertEquals(1, archive.layerCount)
        assertFalse(change.toString().contains(encoded))
        bytes.fill(0)
        val saved = java.io.ByteArrayOutputStream()
        archive.save(saved)
        assertArrayEquals(exportedImageFixture(), saved.toByteArray())
        for (offset in listOf(0, 124, 156, 345, 512, 11264, 12288, bytes.lastIndex)) {
            val corrupt = exportedImageFixture().apply { this[offset] = 1 }
            assertTrue(runCatching { DockerImageArchive.read(corrupt.inputStream()) }.isFailure)
        }
        assertTrue(runCatching { DockerImageArchive.read(ByteArray(DockerImageArchive.MAX_BYTES + 1).inputStream()) }.isFailure)
        assertTrue(runCatching { DockerImageArchive.decode(encoded, archive.digest) }.isFailure)
    }
    @Test fun rejectsSubstitutedReviewsAndRepackaging() {
        for ((key, value) in listOf("operationId" to "other", "imageId" to archive.digest,
            "archiveDigest" to archive.imageId, "layerCount" to 2, "expiresAt" to 1, "contentBase64" to encoded)) {
            assertTrue(runCatching { DockerResourceWire.importReview(review().put(key, value).toString(), change) }.isFailure)
        }
        val proof = DockerResourceWire.importReview(review().toString(), change)
        val padded = DockerImageArchive.read((bytes + ByteArray(512)).inputStream())
        assertEquals(archive.imageId, padded.imageId)
        assertFalse(proof.matches(change.copy(archive = padded)))
        assertFalse(proof.matches(change.copy(force = true)))
    }
    @Test fun buildReviewAndLostReplyAreBoundToTheSelectedContext() = runTest {
        val tar = ByteArray(2048)
        fun write(offset: Int, text: String) { text.encodeToByteArray().copyInto(tar, offset) }
        write(0, "Dockerfile")
        write(100, "0000644")
        write(108, "0000000")
        write(116, "0000000")
        val recipe = "FROM scratch AS first\nRUN /bin/true\nFROM first\nFROM scratch\nCOPY --from=0 /demo /demo\n"
        write(124, recipe.length.toString(8).padStart(11, '0'))
        write(136, "00000000000")
        write(148, "        ")
        write(156, "0")
        write(257, "ustar")
        write(263, "00")
        write(148, tar.sumOf { it.toInt() and 255 }.toString(8).padStart(6, '0') + "\u0000 ")
        write(512, recipe)
        val context = DockerBuildContext.read(tar.inputStream())
        val original = Base64.getEncoder().encodeToString(tar)
        tar.fill(0)
        assertTrue(runCatching { DockerBuildContext.read(tar.inputStream()) }.isFailure)
        assertTrue(runCatching { DockerBuildContext.read(bytes.inputStream()) }.isFailure)
        val build = DockerResourceChange(DockerResourceAction.BuildImage, build = context)
        fun proof() = JSONObject().put("operationId", id).put("stageBases", org.json.JSONArray(listOf("scratch", "scratch", "scratch")))
            .put("contextDigest", context.digest).put("reference", context.reference)
            .put("fileCount", 1).put("runsCommands", true).put("revision", "A".repeat(64))
            .put("reviewId", "B".repeat(64)).put("expiresAt", System.currentTimeMillis() / 1000 + 300)
        for ((key, value) in listOf("contextDigest" to "0".repeat(64), "reference" to "other", "fileCount" to 0,
            "stageBases" to org.json.JSONArray(listOf("scratch")), "stageBases" to org.json.JSONArray(listOf("scratch", "sha256:" + "a".repeat(64), "scratch")),
            "runsCommands" to false, "runsCommands" to "true", "contentBase64" to original)) {
            assertTrue(runCatching { DockerResourceWire.buildReview(proof().put(key, value).toString(), build) }.isFailure)
        }
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val calls = mutableListOf<String>()
        val posts = mutableListOf<JSONObject>()
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.path
            calls += exchange.requestMethod + " " + path
            if (exchange.requestMethod == "POST") posts += JSONObject(exchange.requestBody.bufferedReader().readText())
            val response = (if (path.endsWith("review")) proof()
                else JSONObject().put("operationId", id).put("phase", "verified").put("success", true)
                    .put("problemCode", "")).toString().toByteArray()
            exchange.sendResponseHeaders(if (path.endsWith("apply")) 503 else 200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:${server.address.port}"
            val review = (api.dockerBuildReview(url, "token", build) as ApiResult.Success).value
            val result = api.dockerResourceChange(url, "token", build.copy(review = review))
            assertTrue(result is ApiResult.Success && result.value.success)
            val route = "/api/v1.0/docker/image-builds"
            assertEquals(listOf("POST $route/review", "POST $route/apply", "GET $route/operations/$id"), calls)
            assertEquals("$route/operations/$id", DockerResourceRoutes.receipt(DockerResolutionTarget("image_build", id)))
            assertEquals(original, posts.first().getString("contentBase64"))
            assertEquals(posts.first().toString(), posts.last().getJSONObject("review").getJSONObject("change").toString())
            assertTrue(posts.last().getBoolean("confirmed"))
        } finally { server.stop(0) }
    }

    @Test fun exportReviewAndRecoveryAreBoundToOneImageAndOneSubmission() = runTest {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val calls = mutableListOf<String>()
        val posts = mutableListOf<JSONObject>()
        val root = "/api/v1.0/docker"
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.path
            calls += exchange.requestMethod + " " + path
            if (exchange.requestMethod == "POST") posts += JSONObject(exchange.requestBody.bufferedReader().readText())
            val response = when {
                path.contains("image-exports") -> JSONObject().put("imageId", archive.imageId).put("contentBase64", encoded)
                path.endsWith("review") -> review()
                else -> JSONObject().put("operationId", id).put("phase", "verified").put("success", true).put("problemCode", "")
            }.toString().toByteArray()
            exchange.sendResponseHeaders(if (path.endsWith("apply")) 503 else 200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:${server.address.port}"
            val exported = api.dockerExport(url, "token", archive.imageId)
            assertEquals(archive.digest, (exported as ApiResult.Success).value.digest)
            val proof = (api.dockerImportReview(url, "token", change) as ApiResult.Success).value
            val result = api.dockerResourceChange(url, "token", change.copy(review = proof))
            assertTrue(result is ApiResult.Success && result.value.success)
            assertEquals(listOf("GET $root/image-exports/${archive.imageId}", "POST $root/image-imports/review",
                "POST $root/image-imports/apply", "GET $root/image-imports/operations/$id"), calls)
            assertTrue(posts.last().getBoolean("confirmed"))
            val applied = posts.last().getJSONObject("review")
            assertEquals(id, applied.getString("operationId"))
            for (body in listOf(posts.first(), applied.getJSONObject("change"))) {
                assertEquals(2, body.length())
                assertEquals(encoded, body.getString("contentBase64"))
                assertEquals(archive.imageId, body.getString("imageId"))
            }
            assertTrue(api.dockerExport(url, "token", archive.digest) is ApiResult.Transport)
        } finally { server.stop(0) }
    }
}
