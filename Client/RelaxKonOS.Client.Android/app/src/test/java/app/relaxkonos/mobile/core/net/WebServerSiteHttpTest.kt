package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.ui.manage.websites.WebSiteDraft
import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class WebServerSiteHttpTest {
    private suspend fun serve(status: Int, payload: String, call: suspend (String, List<Triple<String, String, String>>) -> Unit) {
        val requests = mutableListOf<Triple<String, String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            assertEquals("Bearer token", exchange.requestHeaders.getFirst("Authorization"))
            assertNull(exchange.requestHeaders.getFirst("Idempotency-Key"))
            requests += Triple(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestBody.readBytes().decodeToString())
            if (status == 204) exchange.sendResponseHeaders(status, -1) else {
                val bytes = payload.toByteArray(); exchange.sendResponseHeaders(status, bytes.size.toLong()); exchange.responseBody.use { it.write(bytes) }
            }
            exchange.close()
        }
        server.start()
        try { call("http://127.0.0.1:${server.address.port}", requests) } finally { server.stop(0) }
    }
    private val site = WebPublishingWire.site(WEB_SITE)
    private val definition = WebSiteDraft.from(site).request()!!
    private val revision = "a".repeat(64)
    private val intent = PublicationIntent("nginx", revision, definition, null)
    private val review = PublicationReview(intent, "b".repeat(64), java.time.Instant.now().epochSecond + 300, "11111111-2222-4333-8444-555555555555")
    private val withdrawal = review.copy(intent = PublicationIntent("nginx", revision, null, site))
    private val api = RelaxKonApi("test", "test")
    private val route = "/api/v1.0/webservers/nginx/publication-records"

    @Test fun `only observed publications are offered and review binds the definition`() = runTest {
        serve(200, """{"pendingOperationId":null,"revision":"$revision","records":[$WEB_SITE]}""") { url, requests ->
            assertEquals(ApiResult.Success(NginxPublicationRecords(listOf(site), revision, null)), api.webServerPublications(url, "token", "nginx"))
            assertEquals("GET" to route, requests.single().let { it.first to it.second })
        }
        val body = JSONObject(review.commit().toByteArray().decodeToString())
        val approved = body.getJSONObject("review").toString()
        serve(200, approved) { url, requests ->
            assertEquals(ApiResult.Success(review), api.previewPublication(url, "token", intent))
            assertEquals("$route/preview", requests.single().second)
            assertEquals(body.getJSONObject("intent").toString(), JSONObject(requests.single().third).toString())
        }
        assertTrue(runCatching { PublicationWire.review(intent, approved.replace("site1", "other")) }.isFailure)
        assertTrue(runCatching { PublicationWire.records("nginx", "[$WEB_SITE]") }.isFailure)
    }
    @Test fun `receipt lookup and explicit acknowledgement are bound to the reviewed operation`() = runTest {
        val id = review.operationId
        val proof = """{"operationId":"$id","updatedAt":null,"withdrawn":false,"outcome":"unconfirmed"}"""
        serve(200, proof) { url, requests ->
            val response = api.publicationReceipt(url, "token", "nginx", id)
            assertEquals("unconfirmed", (response as ApiResult.Success).value.outcome)
            assertEquals("GET" to "$route/operations/$id", requests.single().let { it.first to it.second })
        }
        serve(200, proof.replace("unconfirmed", "acknowledged")) { url, requests ->
            val result = api.acknowledgePublication(url, "token", "nginx", id, revision)
            assertEquals("acknowledged", (result as ApiResult.Success).value.outcome)
            assertEquals("POST" to "$route/operations/$id/acknowledge", requests.single().let { it.first to it.second })
            val body = JSONObject(requests.single().third)
            assertTrue(body.getBoolean("confirmed"))
            assertEquals(revision, body.getString("expectedRevision"))
        }
        assertTrue(runCatching { PublicationWire.receipt(id, proof.replace(id, "other")) }.isFailure)
        assertTrue(runCatching { PublicationWire.receipt(id, proof.replace("unconfirmed", "committed")) }.isFailure)
        assertTrue(runCatching { PublicationWire.records("nginx", """{"records":[]}""") }.isFailure)
    }
    @Test fun `confirmed publication includes exact revision and precise version`() = runTest {
        val changed = WEB_SITE.replace("1234567Z", "1234568Z")
        serve(200, """{"operationId":"${review.operationId}","siteId":"site1","record":$changed,"withdrawn":false}""") { url, requests ->
            assertTrue(api.commitPublication(url, "token", review) is ApiResult.Success)
            assertEquals("POST" to "$route/commit", requests.single().let { it.first to it.second })
            val body = JSONObject(requests.single().third)
            assertTrue(body.getBoolean("confirmed"))
            assertEquals(review.reviewId, body.getJSONObject("review").getString("reviewId"))
            assertEquals(revision, body.getJSONObject("intent").getString("expectedRevision"))
            assertEquals(site.updatedAt, body.getJSONObject("intent").getJSONObject("definition").getString("expectedUpdatedAt"))
        }
    }
    @Test fun `withdrawal carries original record and requires explicit result`() = runTest {
        serve(200, """{"operationId":"${review.operationId}","siteId":"site1","withdrawn":true}""") { url, requests ->
            assertEquals(ApiResult.Success(null), api.commitPublication(url, "token", withdrawal))
            val sent = JSONObject(requests.single().third).getJSONObject("intent")
            assertEquals(site.updatedAt, sent.getString("withdrawUpdatedAt"))
            assertEquals(site.id, sent.getString("withdrawId"))
        }
        serve(202, WEB_OPERATION) { url, _ -> assertTrue(api.commitPublication(url, "token", withdrawal) is ApiResult.Transport) }
    }
    @Test fun `conflicts and ambiguous responses remain distinguishable`() = runTest {
        serve(409, """{"problemCode":"webserver.site_changed"}""") { url, _ ->
            assertEquals("webserver.site_changed", (api.commitPublication(url, "token", review) as ApiResult.Problem).code)
        }
        serve(200, "{}") { url, _ -> assertTrue(api.commitPublication(url, "token", review) is ApiResult.Transport) }
        assertTrue(runCatching { review.copy(expiry = 1).commit() }.isFailure)
    }
}
