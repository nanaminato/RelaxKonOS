package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.time.Instant
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class ComposeUninstallTest {
    @Test fun slightlyAheadServerClockKeepsOriginalProofButRejectsLongLifetimes() {
        val now = Instant.now()
        fun response(seconds: Long): String {
            val expiry = Instant.ofEpochSecond(now.epochSecond + seconds)
            return JSONObject().put("projectName", "shop").put("planId", "uplan-" + "a".repeat(32))
                .put("revision", "A".repeat(64)).put("reviewId", expiry.epochSecond.toString() + "." + "B".repeat(64))
                .put("expiresAt", expiry.toString().replace("Z", "+00:00")).toString()
        }
        val review = ComposeUninstallWire.review(response(302), "shop")
        assertEquals(now.epochSecond + 302, review.expiry.epochSecond)
        assertTrue(review.localDeadline <= Instant.now().plusSeconds(300))
        val grant = JSONObject().put("projectName", "shop").put("planId", review.plan)
            .put("authorizationId", "cps-8d9001d32c6a703d95921a77115050f3-" + "b".repeat(64))
            .put("expiresAt", review.expiry.toString())
        assertEquals(review.localDeadline, ComposeUninstallWire.grant(grant.toString(), review).expiry)
        assertTrue(runCatching { ComposeUninstallWire.review(response(310), "shop") }.isFailure)
        assertTrue(runCatching { ComposeUninstallWire.review(response(-1), "shop") }.isFailure)
    }

    @Test fun scopedPostRequiresPrivateResponseAndExplicitNoContent() = runTest {
        val plan = "uplan-" + "a".repeat(32)
        val code = "cps-8d9001d32c6a703d95921a77115050f3-" + "b".repeat(64)
        val expiry = Instant.ofEpochSecond(Instant.now().epochSecond + 240)
        val proof = expiry.epochSecond.toString() + "." + "A".repeat(64)
        val selection = JSONObject().put("projectName", "shop").put("planId", plan).put("revision", "C".repeat(64))
            .put("reviewId", proof).put("expiresAt", expiry.toString()).toString()
        val grant = JSONObject().put("projectName", "shop").put("planId", plan).put("authorizationId", code)
            .put("expiresAt", expiry.toString()).toString()
        val seen = mutableListOf<Pair<String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            seen.add(exchange.requestMethod + " " + exchange.requestURI to exchange.requestBody.bufferedReader().readText())
            val number = seen.size
            if (number != 4) exchange.responseHeaders.add("Cache-Control", "no-store")
            if (number != 5) exchange.responseHeaders.add("Referrer-Policy", "no-referrer")
            val response = (if (number == 2) grant else selection).toByteArray()
            if (number == 3 || number == 6) exchange.sendResponseHeaders(if (number == 3) 204 else 200, -1)
            else {
                exchange.sendResponseHeaders(200, response.size.toLong())
                exchange.responseBody.use { it.write(response) }
            }
            exchange.close()
        }
        server.start()
        try {
            val url = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test", "test")
            val review = (api.reviewComposeUninstall(url, "token", "shop") as ApiResult.Success).value
            val issued = (api.authorizeComposeUninstall(url, "token", review) as ApiResult.Success).value
            assertFalse(review.toString().contains(proof))
            assertFalse(issued.toString().contains(code))
            assertTrue(api.revokeComposeUninstall(url, "token", issued) is ApiResult.Success)
            repeat(2) { assertTrue(api.reviewComposeUninstall(url, "token", "shop") is ApiResult.Transport) }
            assertTrue(api.revokeComposeUninstall(url, "token", issued) is ApiResult.Transport)
            val root = "POST /api/v1.0/docker/compose/sources"
            val base = "$root/shop/uninstall"
            assertEquals(listOf("$base/review", "$base/authorize", "$root/uninstall/revoke",
                "$base/review", "$base/review", "$root/uninstall/revoke"), seen.map { it.first })
            val body = JSONObject(seen[1].second)
            assertTrue(body.getBoolean("confirmed"))
            assertEquals(proof, body.getJSONObject("review").getString("reviewId"))
            assertEquals(code, JSONObject(seen[2].second).getString("authorizationId"))
            for (invalid in listOf(grant.replace("shop", "other"), grant.replace(plan, "another"),
                grant.replace("8d9001", "8d9002"), grant.replace(code, code.uppercase()),
                grant.replace(expiry.toString(), expiry.plusSeconds(1).toString()),
                grant.replace(expiry.toString(), Instant.EPOCH.toString()))) {
                assertTrue(runCatching { ComposeUninstallWire.grant(invalid, review) }.isFailure)
            }
            assertTrue(runCatching { ComposeUninstallWire.review(selection, "other") }.isFailure)
            assertTrue(runCatching { ComposeUninstallWire.path("../other") }.isFailure)
        } finally { server.stop(0) }
    }
}
