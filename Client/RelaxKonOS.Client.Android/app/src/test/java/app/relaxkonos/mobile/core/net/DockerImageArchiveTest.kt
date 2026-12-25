package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.util.Base64
import java.util.zip.GZIPInputStream
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

// DockerImportArchive.Read(...).Payload from the synthetic DockerImportChecks image.
internal fun exportedImageFixture() = GZIPInputStream(Base64.getDecoder().decode(
    "H4sIAAAAAAAC/+3bT2vCMBgG8H6UkbOTJKbpH9hpeNpOY5chMtIm0YzaSlPHRPzuS6cw52UX7Rg8v0vgLS+h0Ce5vK3U1rS3" +
    "dNypNroWGkghvtbgbOXipHasJwnn0Q2NBrDx/avTQfYCAAAAAAAAAAAAAAAAAAAAAAAAALiAsqmtW4zffFNHfzP/GSZAZfJz" +
    "/pNRxjD/OYgdaTzJSeXqzQcZEdWWS9eZstu0JpTVSksRyoevhOQ7Mq3fST4jD9OXu6XT2tRkvh+Rtmk66/vn3XbdN1b9WLEP" +
    "ndpZ++q075v8UvFY5qmwNuMyYzajmaJxwbkwrIylKgqRSmEpK4RNzaRMY2FEKJZJoSzTEyu1jHnYcY/gXshK1c4a313zBPgt" +
    "/yHu5/kXE4n8D2G2I/fHcJOTuyAk98msm2e16JM7H5HHQ6BDiqvvPwZCEueIEADAv/QJM6PyRAA2AAA="
).inputStream()).use { it.readBytes() }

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
