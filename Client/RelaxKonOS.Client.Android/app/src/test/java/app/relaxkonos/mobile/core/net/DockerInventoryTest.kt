package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DockerInventoryTest {
    private val summary = """{"outcome":"complete","observedAtUtc":"2026-01-01T00:00:00+00:00",
        "sources":[{"sourceId":"engine","status":"succeeded","issues":[]}]}"""
    private fun row(provider: String, key: String, value: String) = """
        {"providerId":"docker.$provider","resourceKey":"$key","origin":"native","revision":null,
        "actions":[],"value":$value}"""
    private val container = row("engine", "c",
        """{"kind":"container","name":"example","state":"running","volumeConsumers":[],"hasComposeHint":true}""")
    private val volume = row("engine", "v",
        """{"kind":"volume","name":"storage","state":"","volumeConsumers":["c"],"hasComposeHint":false}""")
    private val project = row("compose", "p", """{"name":"demo","members":[{"containerRef":"c","service":"app",
        "state":"running"}],"associationConflict":false,"missingInputs":["compose.source"]}""")
    private val payload = """{"resources":{"summary":$summary,"items":[$container,$volume]},
        "projects":{"summary":$summary,"items":[$project]}}"""

    @Test fun `overview reads resources consumers and projects together`() = runTest {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/api/v1.0/docker/inventory") { exchange ->
            val data = payload.encodeToByteArray()
            val valid = exchange.requestMethod == "GET" && exchange.requestHeaders.getFirst("Authorization") == "Bearer token"
            exchange.sendResponseHeaders(if (valid) 200 else 403, data.size.toLong())
            exchange.responseBody.use { it.write(data) }
            exchange.close()
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").dockerInventory("http://127.0.0.1:${server.address.port}", "token")
            val snapshot = (result as ApiResult.Success).value
            assertEquals("c", snapshot.resources.getValue("v").consumers.single())
            assertEquals("c", snapshot.projects.single().members.single().container)
            assertEquals(listOf("compose.source"), snapshot.projects.single().missing)
        } finally { server.stop(0) }
    }

    @Test fun `rejects orphan consumer duplicate membership stale rows or mixed samples`() {
        for (invalid in listOf(
            payload.replace("""["c"]""", """["p"]"""),
            payload.replace(project, "$project," + project.replace("\"p\"", "\"other\"")),
            payload.replaceFirst("running", "exited"),
            payload.replaceFirst("2026-01", "2026-02"),
            payload.replaceFirst("complete", "unavailable"),
            payload.replace(project, ""),
            payload.replaceFirst("true", "\"true\""),
        )) assertTrue(runCatching { DockerInventoryWire.parse(invalid) }.isFailure)
    }

    @Test fun `failed source cannot report an empty complete inventory`() {
        val failed = """{"outcome":"unavailable","observedAtUtc":"2026-01-01T00:00:00Z","sources":[
            {"sourceId":"engine","status":"failed","issues":[{"sourceId":"engine","code":"offline","retryable":true}]}]}"""
        val empty = payload.replace("$container,$volume", "").replace(project, "").replace(summary, failed)
        assertEquals("unavailable", DockerInventoryWire.parse(empty).resourceCoverage)
        assertTrue(runCatching { DockerInventoryWire.parse(empty.replace("unavailable", "complete")) }.isFailure)
    }

    @Test fun projectReviewRequiresCompleteCoverageAndUnambiguousRevision() {
        val reference = "A".repeat(64)
        val revision = "B".repeat(64)
        val identified = project.replace("\"p\"", "\"$reference\"").replace("\"revision\":null", "\"revision\":\"$revision\"")
        val sample = payload.replace(project, identified)
        fun target(body: String) = DockerInventoryWire.parse(body).projects.single().sourceTarget
        assertEquals(DockerSourceTarget(reference, revision), target(sample))
        assertNull(target(payload))
        assertNull(target(sample.replace("\"associationConflict\":false", "\"associationConflict\":true")))
        val partial = summary.replace("complete", "partial")
            .replace("\"issues\":[]", """"issues":[{"sourceId":"engine","code":"offline","retryable":true}]""")
        assertNull(target(sample.replaceFirst(summary, partial)))
        assertNull(target(sample.replace("\"projects\":{\"summary\":$summary", "\"projects\":{\"summary\":$partial")))
        assertTrue(runCatching { target(sample.replace(revision, "bad")) }.isFailure)
    }

    @Test fun selectedInputsStayOrderedAndOnlyTheTicketIsReviewed() = runTest {
        val target = DockerSourceTarget("A".repeat(64), "B".repeat(64))
        val choice = DockerSourceSelection("/tmp/test", listOf("z.yaml", "a.yaml"), listOf("env/test"), listOf("web"))
        val sourceRevision = "C".repeat(64)
        val ticket = """{"sourceRef":"ticket","sourceRevision":"$sourceRevision","expiresAt":"2099-02-03T00:00:00Z"}"""
        val report = """{"sourceRevision":"$sourceRevision","reviewId":"review","expiresAt":"2099-01-01T00:00:00Z","issues":[],
            "services":[{"service":"app","change":"possible_replacement","existingContainers":1,"namedMounts":2,"publishedPorts":3}]}"""
        val requests = java.util.concurrent.CopyOnWriteArrayList<Pair<String, org.json.JSONObject>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/api/v1.0/docker/compose/") { exchange ->
            val path = exchange.requestURI.path
            val valid = exchange.requestMethod == "POST" && exchange.requestHeaders.getFirst("Authorization") == "Bearer token"
            requests += path to org.json.JSONObject(exchange.requestBody.bufferedReader().use { it.readText() })
            val bytes = (if (path.endsWith("/source")) ticket else report).encodeToByteArray()
            exchange.sendResponseHeaders(if (valid) 200 else 403, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val url = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test", "test")
            val selected = (api.dockerSelectSource(url, "token", target, choice) as ApiResult.Success).value
            val result = (api.dockerSourceReview(url, "token", target, selected) as ApiResult.Success).value
            assertEquals(DockerSourceImpact("app", "possible_replacement", 1, 2, 3), result.services.single())
            assertEquals(listOf(DockerRoutes.SOURCE, DockerRoutes.SOURCE_REVIEW), requests.map { it.first })
            requests.forEach { (_, body) ->
                assertEquals(target.revision, body.getJSONObject("target").getString("expectedRevision"))
                assertEquals(target.projectRef, body.getJSONObject("target").getString("projectRef"))
            }
            val files = requests.first().second.getJSONObject("selection")
            assertEquals(choice.files, List(2) { files.getJSONArray("files").getString(it) })
            assertEquals("env/test", files.getJSONArray("environmentFiles").getString(0))
            assertEquals("web", files.getJSONArray("profiles").getString(0))
            assertEquals(2, requests.last().second.length())
            assertEquals("ticket", requests.last().second.getString("sourceRef"))
            for (bad in listOf(report.replace(sourceRevision, "D".repeat(64)), report.replace("2099", "2001"),
                report.replace("possible_replacement", "delete"), report.replace(":3}", ":-1}"),
                report.replace("\"issues\":[]", "\"issues\":[\"blocked\"]"))) {
                assertTrue(runCatching { DockerSourceWire.report(bad, selected) }.isFailure)
            }
            val blocked = """{"sourceRevision":"$sourceRevision","reviewId":null,"expiresAt":null,"services":[],"issues":["blocked"]}"""
            assertEquals(listOf("blocked"), DockerSourceWire.report(blocked, selected).issues)
            for (bad in listOf("../escape", "C:\\dir", "/other", "env/test", "a//b")) {
                assertFalse(choice.copy(files = listOf(bad)).valid())
            }
        } finally { server.stop(0) }
    }
}
