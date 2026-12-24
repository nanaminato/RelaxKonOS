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
}
