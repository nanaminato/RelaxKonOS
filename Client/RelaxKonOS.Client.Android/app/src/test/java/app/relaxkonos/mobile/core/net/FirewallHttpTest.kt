package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class FirewallHttpTest {
    @Test fun `all mutation routes use current structured bodies without passwords`() = runTest {
        val requests = mutableListOf<List<String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += listOf(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestBody.readBytes().decodeToString(),
                exchange.requestHeaders.getFirst("Authorization"), exchange.requestHeaders.getFirst("Idempotency-Key").orEmpty())
            val path = exchange.requestURI.path
            val body = requests.last()[2]
            // Opt-in integration run with a real socket delay beyond the generic read timeout.
            if (System.getenv("RK_FIREWALL_SLOW_APPLY") == "1" && path.endsWith("/rules/apply") &&
                requests.count { it[1].endsWith("/rules/apply") } == 1) {
                Thread.sleep(21_000)
                println("Delayed first firewall rule receipt by 21 seconds")
            }
            val bytes = if (path.endsWith("/preview")) {
                val change = JSONObject(body)
                val affected = org.json.JSONArray()
                if (change.has("ruleRef")) affected.put(JSONObject().put("ruleRef", change.getString("ruleRef"))
                    .put("before", JSONObject().put("action", "allow")))
                JSONObject().put("reviewId", "preview").put("change", change).put("affected", affected)
                    .put("expiresAt", java.time.Instant.now().plusSeconds(90).toString())
                    .put("blockers", org.json.JSONArray()).toString().toByteArray()
            } else {
                val id = if (body.isEmpty()) path.substringAfterLast('/') else JSONObject(body).getString("operationId")
                """{"operationId":"$id","phase":"verified","updatedAt":"2026-01-01T00:00:00Z","checks":{"allowedPath":true,"deniedPath":true,"managementPath":true}}""".toByteArray()
            }
            exchange.sendResponseHeaders(200, bytes.size.toLong()); exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            val rule = FirewallRule(7, "allow", "in", "tcp", "192.0.2.0/24", "any", "443", "IPv4")
            val original = rule.copy(resourceKey = "B".repeat(64), revision = "C".repeat(64),
                actions = setOf("update", "remove"), native = """{"action":"allow"}""")
            val changes = listOf(FirewallChange(FirewallChangeKind.Enabled, enabled = true), FirewallChange(FirewallChangeKind.Defaults, incoming = "deny", outgoing = "allow"),
                FirewallChange(FirewallChangeKind.Create, rule = rule),
                FirewallChange(FirewallChangeKind.Update, original, rule = original.copy(action = "deny")),
                FirewallChange(FirewallChangeKind.Remove, original))
            changes.forEach { change ->
                val id = java.util.UUID.randomUUID()
                val review = (api.reviewFirewall(url, "token", change, "A".repeat(64)) as ApiResult.Success).value
                assertEquals(ApiResult.Success(FirewallResult(true, "")), api.changeFirewall(url, "token", review, id))
                assertEquals(ApiResult.Success(FirewallResult(true, "")), api.firewallReceipt(url, "token", change.kind, id))
                if (change.original != null) {
                    val intent = JSONObject(requests[requests.size - 3][2])
                    assertEquals("B".repeat(64), intent.getString("ruleRef"))
                    assertEquals("C".repeat(64), intent.getString("expectedRevision"))
                    assertFalse(intent.has("number") || intent.has("displayNumber"))
                    assertEquals(change.kind == FirewallChangeKind.Update, intent.has("desired"))
                    assertEquals("firewallRuleApply", change.capability)
                    assertTrue(review.target(id).startsWith("firewall:rule:"))
                }
                val calls = requests.takeLast(3)
                assertEquals(listOf("POST", "POST", "GET"), calls.map { it[0] })
                val root = "/api/v1.0/firewall"
                val route = if (change.kind in setOf(FirewallChangeKind.Enabled, FirewallChangeKind.Defaults)) "policy" else "rules"
                assertEquals("$root/$route/preview", calls[0][1])
                assertEquals("$root/$route/apply", calls[1][1])
                assertEquals(if (route == "rules") "$root/operations/$id" else "$root/policy/operations/$id", calls[2][1])
                val body = JSONObject(calls[1][2])
                assertEquals("preview", body.getString("reviewId"))
                assertEquals(id.toString(), body.getString("operationId"))
                assertEquals(JSONObject(calls[0][2]).toString(), body.getJSONObject("change").toString())
            }
            assertTrue(requests.all { it[3] == "Bearer token" && !it[2].contains("credentialConfirmation") })
            assertEquals("192.0.2.0/24", JSONObject(requests[6][2]).getJSONObject("desired").getString("source"))
        } finally { server.stop(0) }
    }

    @Test fun `only complete native observations support review`() {
        val key = "A".repeat(64)
        val row = """{"resourceKey":"$key","providerId":"firewall.ufw","origin":"native","revision":"$key","actions":[{"action":"update","availability":"requiresConfirmation","reasonCode":"review_required"},{"action":"remove","availability":"requiresConfirmation","reasonCode":"review_required"}],"value":{"ambiguous":false,"displayNumber":1,"action":"allow","direction":"in","ufw":{"family":"IPv4","source":"any","destination":"any","protocol":"tcp","port":"443"}}}"""
        val json = """{"ruleSetRevision":"$key","create":{"action":"create","availability":"requiresConfirmation"},"rules":{"summary":{"outcome":"complete"},"items":[$row]}}"""
        val rules = FirewallWire.rules(json)
        assertTrue(rules.canReview)
        assertEquals("443", rules.items.single().port)
        assertTrue(runCatching { FirewallWire.rules("[]") }.isFailure)
        assertTrue(runCatching { FirewallWire.rules(json.replace("complete", "partial")) }.isFailure)
        val partial = json.replace("complete", "partial").replaceFirst("\"$key\"", "null")
            .replace("\"revision\":\"$key\"", "\"revision\":null").replace("requiresConfirmation", "denied")
        assertFalse(FirewallWire.rules(partial).canReview)
        assertTrue(runCatching { FirewallWire.rules(json.replace("native", "managed")) }.isFailure)
        val original = rules.items.single()
        val removal = FirewallChange(FirewallChangeKind.Remove, original)
        val preview = JSONObject().put("change", removal.intent(key)).put("blockers", org.json.JSONArray())
            .put("reviewId", "ticket").put("expiresAt", java.time.Instant.now().plusSeconds(60).toString())
            .put("affected", org.json.JSONArray().put(JSONObject().put("ruleRef", key)
                .put("before", JSONObject(requireNotNull(original.native)))))
        assertEquals(removal, FirewallWire.preview(preview.toString(), removal, key).change)
        assertTrue(runCatching { FirewallWire.preview(preview.toString().replace("443", "444"), removal, key) }.isFailure)
        assertTrue(runCatching { FirewallWire.preview(preview.put("affected", org.json.JSONArray()).toString(), removal, key) }.isFailure)
        assertTrue(runCatching { removal.copy(original = original.copy(actions = emptySet())).intent(key) }.isFailure)
    }
}
