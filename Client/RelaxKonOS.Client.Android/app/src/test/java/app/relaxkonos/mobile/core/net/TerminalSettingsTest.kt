package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class TerminalSettingsTest {
    private val payload = """{"fontFamily":"Cascadia Mono","fontSize":14,"colorScheme":"Campbell","backgroundColor":"#0C0C0C","foregroundColor":"#CCCCCC","cursorColor":"#FFFFFF","scrollbackLines":10000,"cursorStyle":"block","cursorBlink":true}"""
    private fun snapshot(value: String) = """{"value":$value,"revision":0,"persistedRevision":null}"""
    private fun parseValue(value: String) = TerminalSettingsWire.parse(snapshot(value))

    @Test fun `rejects unversioned values and invalid revision metadata`() {
        val valid = snapshot(payload)
        listOf(payload, valid.replace("\"revision\":0", "\"revision\":-1"),
            valid.replace("\"revision\":0", "\"revision\":0.5"),
            valid.replace("null", "1"), valid.replace(",\"persistedRevision\":null", "")).forEach {
            assertTrue(runCatching { TerminalSettingsWire.parse(it) }.isFailure)
        }
        assertTrue(runCatching { TerminalSettingsWire.body(TerminalSettings.Default) }.isFailure)
    }
    @Test fun `current appearance parser requires current presentation fields and validates bounds`() {
        assertEquals(TerminalSettings.Default.copy(revision = 0), parseValue(payload))
        listOf("fontFamily", "fontSize", "colorScheme", "backgroundColor", "foregroundColor", "cursorColor", "scrollbackLines", "cursorStyle", "cursorBlink").forEach { field ->
            assertTrue(runCatching { parseValue(JSONObject(payload).apply { remove(field) }.toString()) }.isFailure)
        }
        assertTrue(runCatching { parseValue(JSONObject(payload).put("fontSize", "14").toString()) }.isFailure)
        assertTrue(runCatching { TerminalSettingsWire.validate(TerminalSettings.Default.copy(fontSize = Double.NaN)) }.isFailure)
        assertTrue(runCatching { TerminalSettingsWire.validate(TerminalSettings.Default.copy(fontSize = 41.0)) }.isFailure)
        assertTrue(runCatching { TerminalSettingsWire.validate(TerminalSettings.Default.copy(cursorColor = "red")) }.isFailure)
        assertTrue(runCatching { TerminalSettingsWire.route("1-1-1-1-1") }.isFailure)
    }
    @Test fun `desktop presentation fields survive mobile appearance changes`() {
        val settings = TerminalSettings.Default.copy(revision = 0, scrollbackLines = 0, cursorStyle = "bar", cursorBlink = false)
        val changed = TerminalSettingsWire.scheme(settings, "Light")
        val decoded = parseValue(JSONObject(TerminalSettingsWire.body(changed).toByteArray().decodeToString()).getJSONObject("value").toString())
        assertEquals(changed, decoded)
        assertTrue(runCatching { TerminalSettingsWire.validate(settings.copy(scrollbackLines = -1)) }.isFailure)
        assertTrue(runCatching { TerminalSettingsWire.validate(settings.copy(cursorStyle = "invalid")) }.isFailure)
    }
    @Test fun `backend is optional on the wire and survives a roundtrip`() {
        // A document written before the backend field existed, or one holding JSON null, stays on the built-in renderer.
        assertEquals(TerminalBackends.BUILT_IN, parseValue(payload).backend)
        assertEquals(TerminalBackends.BUILT_IN, parseValue(JSONObject(payload).put("backend", JSONObject.NULL).toString()).backend)
        assertTrue(runCatching { parseValue(JSONObject(payload).put("backend", 7).toString()) }.isFailure)
        // Tokens are matched case-insensitively and trimmed, the same way the server normalizes them.
        assertEquals(TerminalBackends.XTERM_JS, parseValue(JSONObject(payload).put("backend", " XTerm ").toString()).backend)
        // An unknown token must not fail the whole read: it degrades to the built-in renderer instead.
        assertEquals(TerminalBackends.BUILT_IN, parseValue(JSONObject(payload).put("backend", "xterm-wasm").toString()).backend)
        assertTrue(runCatching { TerminalSettingsWire.validate(TerminalSettings.Default.copy(backend = "xterm-wasm")) }.isFailure)
        assertNull(runCatching { TerminalSettingsWire.validate(TerminalSettings.Default.copy(backend = TerminalBackends.XTERM_JS)) }.exceptionOrNull())
        // Saving an appearance change must not drop a backend picked on the desktop.
        assertEquals(TerminalBackends.XTERM_JS, TerminalSettingsWire.scheme(TerminalSettings.Default.copy(backend = TerminalBackends.XTERM_JS), "Light").backend)
    }
    @Test fun `workspace endpoint roundtrips appearance without any PTY command`() = runTest {
        val requests = mutableListOf<List<String>>(); val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { e -> requests += listOf(e.requestMethod, e.requestURI.toString(), e.requestBody.readBytes().decodeToString(), e.requestHeaders.getFirst("Authorization"))
            val bytes = snapshot(payload).toByteArray(); e.sendResponseHeaders(200, bytes.size.toLong()); e.responseBody.use { it.write(bytes) }; e.close() }
        server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"; val id = "11111111-1111-1111-1111-111111111111"
            assertTrue(api.terminalSettings(url, "token", id) is ApiResult.Success)
            assertTrue(api.saveTerminalSettings(url, "token", id, TerminalSettings.Default.copy(revision = 0, backend = TerminalBackends.XTERM_JS)) is ApiResult.Success)
            assertEquals(listOf("GET", "PUT"), requests.map { it[0] }); assertTrue(requests.all { it[1] == "/api/v1.0/workspaces/$id/terminal-settings" && it[3] == "Bearer token" })
            val update = JSONObject(requests[1][2])
            assertEquals(2, update.length())
            assertEquals(0L, update.getLong("expectedRevision"))
            assertEquals(10, update.getJSONObject("value").length())
            assertEquals(14.0, update.getJSONObject("value").getDouble("fontSize"), 0.0)
            assertEquals(TerminalBackends.XTERM_JS, update.getJSONObject("value").getString("backend"))
        } finally { server.stop(0) }
    }
}
