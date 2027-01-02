package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class ProxyHttpTest {
    @Test fun uninstallBindsGrantToReviewAndKeepsCodesOutOfPaths() = runTest {
        val id = "11111111-1111-1111-1111-111111111111"
        val profile = "22222222-2222-2222-2222-222222222222"
        val plan = "uplan-" + "a".repeat(32)
        val expiry = "2099-01-01T10:00:00.7654321+00:00"
        val code = "sub-" + "1".repeat(32) + "-" + "a".repeat(64)
        val row = """"planId":"$plan","profileId":"$profile","expiresAt":"$expiry","proof":"private-proof""""
        val review = """{$row,"subscriptionId":"$id","profileMissing":true}"""
        val grant = """{"planId":"$plan","recordId":"$id","dataId":"proxy.subscriptions","authorizationId":"$code","expiresAt":"$expiry"}"""
        val target = ProxyUninstallTarget.Subscription(SubscriptionTarget(id, profile, true), null)
        val draft = ProxyUninstallTarget.Profile(ProxyProfile(profile, "Profile", "mihomo", false, 2))
        val payload = """{$row,"name":"Profile","revision":2}"""
        assertSame(draft, ProxyUninstallWire.review(draft, payload).target)
        assertTrue(runCatching { ProxyUninstallWire.review(draft, payload.replace(":2}", ":3}")) }.isFailure)
        assertTrue(runCatching { ProxyUninstallWire.review(target, review.replace("true", "false")) }.isFailure)
        val calls = mutableListOf<Pair<String, String>>()
        val replies = listOf(review, review, grant, "", "")
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val step = calls.size
            val bytes = replies[step].toByteArray()
            calls += (exchange.requestMethod + " " + exchange.requestURI) to exchange.requestBody.bufferedReader().readText()
            if (step > 0) exchange.responseHeaders.add("Cache-Control", "no-store")
            if (step != 3) exchange.responseHeaders.add("Referrer-Policy", "no-referrer")
            exchange.sendResponseHeaders(if (bytes.isEmpty()) 204 else 200, if (bytes.isEmpty()) -1 else bytes.size.toLong())
            if (bytes.isNotEmpty()) exchange.responseBody.write(bytes)
            exchange.close()
        }
        server.start()
        try {
            val base = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test", "test")
            assertTrue(api.reviewProxyUninstall(base, "token", target) is ApiResult.Transport)
            val selected = (api.reviewProxyUninstall(base, "token", target) as ApiResult.Success).value
            val issued = (api.authorizeProxyUninstall(base, "token", selected) as ApiResult.Success).value
            assertSame(selected, issued.review)
            assertFalse(issued.toString().contains(code))
            assertFalse(selected.toString().contains("private-proof"))
            for (bad in listOf(grant.replace("sub-", "prf-"), grant.replace("sub-1", "sub-2"),
                grant.replace(id, profile), grant.replace(plan, "uplan-" + "b".repeat(32)),
                grant.replace("2099", "2100"), grant.replace("2099", "2020"), grant.replace("subscriptions", "profiles"),
                grant.replace("}", ""","unexpected":true}"""))) {
                assertTrue(runCatching { ProxyUninstallWire.grant(selected, bad) }.isFailure)
            }
            assertTrue(api.revokeProxyUninstall(base, "token", issued) is ApiResult.Transport)
            assertTrue(api.revokeProxyUninstall(base, "token", issued) is ApiResult.Success)
            val path = "POST /api/v1.0/proxy/subscriptions/$id/uninstall/"
            val revoke = "POST /api/v1.0/proxy/uninstall/revoke"
            assertTrue(calls.map { it.first } == listOf(path + "review", path + "review", path + "authorize", revoke, revoke))
            assertTrue(calls[2].second.contains(expiry) && calls[2].second.contains(""""confirmedSubscriptionId":"$id""""))
            assertTrue(calls.last().second == """{"authorizationId":"$code"}""")
        } finally { server.stop(0) }
    }

    @Test fun reviewedRemovalPreservesExactExpiryAndChecksReceipt() = runTest {
        val id = "11111111-1111-1111-1111-111111111111"
        val profile = "22222222-2222-2222-2222-222222222222"
        val plan = "uplan-" + "a".repeat(32)
        val expiry = "2035-07-01T10:00:00.7654321+00:00"
        val row = """"subscriptionId":"$id","profileId":"$profile""""
        val selection = """"planId":"$plan",$row,"profileMissing":true"""
        val review = """{$selection,"expiresAt":"$expiry","proof":"do-not-log"}"""
        val receipt = """{$selection,"removedAt":"2026-12-24T00:00:00Z"}"""
        val draft = """"planId":"$plan","profileId":"$profile","revision":2"""
        val draftReview = """{$draft,"name":"Example","expiresAt":"$expiry","proof":"private-proof"}"""
        val draftResult = """{$draft,"removedAt":"2026-12-24T00:00:00Z"}"""
        val replies = listOf("""[{$row}]""", review, receipt, receipt, draftReview, draftResult, draftResult)
        val calls = mutableListOf<List<String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val bytes = replies[calls.size].toByteArray()
            calls += listOf(exchange.requestMethod, exchange.requestURI.path, exchange.requestHeaders.getFirst("Authorization"),
                exchange.requestBody.readBytes().decodeToString())
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }
        server.start()
        try {
            val base = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test", "test")
            val missing = (api.proxySubscriptionOrphans(base, "token") as ApiResult.Success).value.single()
            val proposal = (api.reviewProxySubscriptionRemoval(base, "token", id) as ApiResult.Success).value
            assertEquals(missing, proposal.target)
            assertFalse(proposal.toString().contains("do-not-log"))
            val result = (api.removeProxySubscription(base, "token", proposal) as ApiResult.Success).value
            assertTrue(result.matches(proposal))
            assertEquals(result, (api.proxySubscriptionRemovalReceipt(base, "token", plan) as ApiResult.Success).value)
            val path = "/api/v1.0/proxy/subscriptions"
            assertEquals(listOf("$path/removal/orphans", "$path/$id/removal/review", "$path/$id/removal/apply",
                "$path/removal/receipts/$plan"), calls.map { it[1] })
            assertEquals(listOf("GET", "POST", "POST", "GET"), calls.map { it[0] })
            assertTrue(calls.all { it[2] == "Bearer token" })
            val body = org.json.JSONObject(calls[2][3])
            assertEquals(id, body.getString("confirmedSubscriptionId"))
            assertEquals(expiry, body.getJSONObject("review").getString("expiresAt"))
            assertTrue(runCatching { api.proxySubscriptionRemovalReceipt(base, "token", "../x") }.isFailure)
            assertTrue(runCatching { SubscriptionRemovalWire.review(review.replace("true", "1")) }.isFailure)
            assertTrue(runCatching { SubscriptionRemovalWire.orphans("""[{$row},{$row}]""") }.isFailure)
            val approved = (api.reviewProxyProfileRemoval(base, "token", profile) as ApiResult.Success).value
            assertFalse(approved.toString().contains("private-proof"))
            val removed = (api.removeProxyProfile(base, "token", approved) as ApiResult.Success).value
            assertTrue(removed.matches(approved))
            assertEquals(removed, (api.proxyProfileRemovalReceipt(base, "token", plan) as ApiResult.Success).value)
            val root = "/api/v1.0/proxy/profiles"
            assertEquals(listOf("$root/$profile/removal/review", "$root/$profile/removal/apply",
                "$root/removal/receipts/$plan"), calls.drop(4).map { it[1] })
            assertEquals(listOf("POST", "POST", "GET"), calls.drop(4).map { it[0] })
            val request = org.json.JSONObject(calls[5][3])
            assertEquals(profile, request.getString("confirmedProfileId"))
            assertEquals(expiry, request.getJSONObject("review").getString("expiresAt"))
            assertTrue(runCatching { ProfileRemovalWire.receipt(draftResult.replace(":2,", ":2.5,")) }.isFailure)
        } finally { server.stop(0) }
    }

    @Test fun encryptedSubscriptionRoundTrip() = runTest {
        val id = "11111111-1111-1111-1111-111111111111"
        val profile = "22222222-2222-2222-2222-222222222222"
        val row = """{"id":"$id","profileId":"$profile","name":"Test","isActive":false,"lastUpdatedAt":null}"""
        val calls = mutableListOf<List<String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            calls += listOf(exchange.requestMethod, exchange.requestURI.path, exchange.requestHeaders.getFirst("Authorization"),
                exchange.requestBody.readBytes().decodeToString())
            val bytes = (if (calls.size == 1) org.json.JSONObject().put("data", java.util.Base64.getEncoder().encodeToString(subscriptionFixture())).toString() else row).toByteArray()
            exchange.sendResponseHeaders(if (calls.size == 1) 200 else 201, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }
        server.start()
        try {
            val base = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test", "test")
            val data = (api.backupProxySubscription(base, "token", id) as ApiResult.Success).value
            assertArrayEquals(subscriptionFixture(), data)
            val url = "https://example.test/feed?key=new"
            val receipt = api.restoreProxySubscription(base, "token", SubscriptionRestore(data, url))
            assertEquals(ApiResult.Success(ProxySubscription(id, "Test", profile, false, null)), receipt)
            assertEquals(listOf("POST", "/api/v1.0/proxy/subscriptions/$id/backup", "Bearer token", ""), calls[0])
            assertEquals(listOf("POST", "/api/v1.0/proxy/subscriptions/restore", "Bearer token"), calls[1].take(3))
            val body = org.json.JSONObject(calls[1].last())
            assertEquals(3, body.length()); assertEquals(java.util.Base64.getEncoder().encodeToString(data), body.getString("data"))
            assertTrue(body.getBoolean("confirmed")); assertEquals(url, body.getString("sourceUrl"))
            assertTrue(runCatching { ProxyWire.restored(row.replace("false","true")) }.isFailure)
        } finally { server.stop(0) }
    }
    @Test fun subscriptionTransferRejectsInvalidFilesAndLinks() {
        val data = subscriptionFixture().decodeToString().padEnd(SubscriptionBackupLimit).encodeToByteArray()
        fun read(bytes: ByteArray) = app.relaxkonos.mobile.ui.manage.proxy.readSubscriptionFile(bytes.inputStream())
        assertArrayEquals(data, read(data))
        assertTrue(runCatching { read(byteArrayOf()) }.isFailure)
        assertTrue(runCatching { read(data + 1.toByte()) }.isFailure)
        assertTrue(runCatching { ProxyWire.backup("""{"data":"AQ"}""") }.isFailure)
        listOf("http://example.test", "https://u@host.test", "https://host.test#key", "https://127.0.0.1").forEach {
            assertTrue(runCatching { SubscriptionRestore(data, it) }.isFailure)
        }
    }

    @Test fun `controller configuration reads routing and DNS from one authenticated request`() = runTest {
        val requests = mutableListOf<List<String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += listOf(exchange.requestMethod, exchange.requestURI.path, exchange.requestHeaders.getFirst("Authorization"))
            val bytes = """{"routing":{"mode":"rule","problemCode":"proxy.controller_response_invalid"},"dns":{"enabled":true,"hijackEnabled":false,"mode":"fake-ip","problemCode":""}}""".toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").proxyControllerConfiguration("http://127.0.0.1:${server.address.port}", "token")
            assertEquals(listOf(listOf("GET", "/api/v1.0/proxy/controller-config", "Bearer token")), requests)
            assertEquals(ApiResult.Success(ProxyControllerConfiguration(ProxyRoutingMode.Rule,
                "proxy.controller_response_invalid", ProxyDns(true, false, "fake-ip", ""))), result)
        } finally { server.stop(0) }
    }

    @Test fun `node selection preserves emoji names in the actual HTTP body`() = runTest {
        val group = "CrossWall (克洛斯)"
        val proxy = "🇺🇸美国自动选择"
        var received = false
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            assertEquals("PUT", exchange.requestMethod)
            assertEquals("${ProxyRoutes.GROUPS}/$group/selection", exchange.requestURI.path)
            assertEquals(proxy, org.json.JSONObject(exchange.requestBody.readBytes().decodeToString()).getString("proxy"))
            assertEquals("Bearer token", exchange.requestHeaders.getFirst("Authorization"))
            received = true
            exchange.sendResponseHeaders(204, -1); exchange.close()
        }
        server.start()
        try {
            assertTrue(RelaxKonApi("test", "test").selectProxyNode("http://127.0.0.1:${server.address.port}", "token", group, proxy) is ApiResult.Success)
            assertTrue(received)
        } finally { server.stop(0) }
    }

    @Test fun `JSON strings and character array credentials preserve supplementary characters`() {
        val value = "🇯🇵日本 🧑‍💻 \"quoted\" \\ path\n"
        val body = JsonBody().string("name", value).secret("password", value.toCharArray())
        val result = org.json.JSONObject(body.toByteArray().decodeToString())
        assertEquals(value, result.getString("name"))
        assertEquals(value, result.getString("password"))
    }

    @Test fun `runtime sources use current authenticated managed catalog route`() = runTest {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext(ManagedRuntimeRoutes.SOURCES) { exchange ->
            assertEquals("GET", exchange.requestMethod)
            assertEquals("Bearer token", exchange.requestHeaders.getFirst("Authorization"))
            val bytes = """[{"runtimeId":"mihomo","baseUri":"https://release.invalid/","confirmationFingerprint":"fingerprint","identity":{"sourceId":"official","publisher":"Publisher","enabled":true,"trust":"confirmed","trustRevision":5}}]""".toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").managedRuntime("http://127.0.0.1:${server.address.port}", "token", "GET", ManagedRuntimeRoutes.SOURCES)
            assertTrue(result is ApiResult.Success)
            assertEquals("official", ManagedRuntimeWire.sources((result as ApiResult.Success).value).single().id)
        } finally { server.stop(0) }
    }
    @Test fun `TUN uses profile body and stable key while settings PUT retains nested options`() = runTest {
        val requests = mutableListOf<List<String>>(); val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += listOf(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestBody.readBytes().decodeToString(), exchange.requestHeaders.getFirst("Idempotency-Key").orEmpty())
            if (exchange.requestURI.path.endsWith("/settings")) { exchange.sendResponseHeaders(204, -1); exchange.close() }
            else { val bytes = """{"operationId":"$PROXY_ID"}""".toByteArray(); exchange.sendResponseHeaders(202, bytes.size.toLong()); exchange.responseBody.use { it.write(bytes) }; exchange.close() }
        }; server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            assertTrue(api.proxyQueue(url, "token", ProxyAction.EnableTun, PROXY_ID, "tun-key") is ApiResult.Success)
            assertTrue(api.saveProxySettings(url, "token", ProxyDiagnosticsWire.settings(PROXY_SETTINGS)) is ApiResult.Success)
            assertEquals("/api/v1.0/proxy/tun/enable", requests[0][1]); assertEquals("tun-key", requests[0][3]); assertTrue(requests[0][2].contains(PROXY_ID))
            assertEquals("PUT", requests[1][0]); assertEquals("/api/v1.0/proxy/settings", requests[1][1]); assertEquals("", requests[1][3])
            assertTrue(requests[1][2].contains("\"guardIntervalSeconds\":42"))
        } finally { server.stop(0) }
    }
    @Test fun `queued actions keep stable key and current route while YAML apply is synchronous`() = runTest {
        val requests = mutableListOf<List<String>>(); val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += listOf(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestBody.readBytes().decodeToString(), exchange.requestHeaders.getFirst("Idempotency-Key").orEmpty(), exchange.requestHeaders.getFirst("Authorization"))
            if (exchange.requestURI.path.endsWith("/apply")) { exchange.sendResponseHeaders(204, -1); exchange.close() }
            else { val bytes = """{"operationId":"$PROXY_ID"}""".toByteArray(); exchange.sendResponseHeaders(202, bytes.size.toLong()); exchange.responseBody.use { it.write(bytes) }; exchange.close() }
        }; server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            assertTrue(api.proxyQueue(url, "token", ProxyAction.Start, null, "original-key") is ApiResult.Success)
            assertTrue(api.proxyQueue(url, "token", ProxyAction.RefreshSubscription, PROXY_ID, "refresh-key") is ApiResult.Success)
            assertTrue(api.applyProxyConfiguration(url, "token", PROXY_ID, "mode: rule\n") is ApiResult.Success)
            assertEquals("/api/v1.0/proxy/lifecycle/start", requests[0][1]); assertEquals("original-key", requests[0][3])
            assertEquals("/api/v1.0/proxy/subscriptions/$PROXY_ID/refresh", requests[1][1]); assertEquals("refresh-key", requests[1][3])
            assertEquals("/api/v1.0/proxy/profiles/$PROXY_ID/configuration/apply", requests[2][1]); assertEquals("", requests[2][3])
            assertTrue(requests[2][2].contains("\"yaml\":\"mode: rule\\n\"")); assertTrue(requests.all { it[0] == "POST" && it[4] == "Bearer token" })
        } finally { server.stop(0) }
    }
}
