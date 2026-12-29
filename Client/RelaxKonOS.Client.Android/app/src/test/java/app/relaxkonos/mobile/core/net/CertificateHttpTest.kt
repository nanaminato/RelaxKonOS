package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class CertificateHttpTest {
    @Test fun `live deployment GET uses the deployment path without mutation key`() = runTest {
        serve(200, KESTREL_JSON) { url, requests ->
            assertTrue(RelaxKonApi("test", "test").kestrelCertificateDeployment(url, "token", CERTIFICATE_ID) is ApiResult.Success)
            assertEquals(listOf("GET", "/api/v1.0/certificates/$CERTIFICATE_ID/deployments/kestrel", ""), requests.single().take(3))
        }
    }
    @Test fun `uninstall exchanges validate transport privacy exact selection and grant scope`() = runTest {
        val api = RelaxKonApi("test", "test")
        val cert = CertificateWire.certificate(CERTIFICATE_JSON)
        val expiry = java.time.Instant.now().plusSeconds(240)
        val plan = "uplan-" + "a".repeat(32)
        val proof = "C".repeat(64)
        val code = "crt-" + CERTIFICATE_ID.replace("-", "") + "-" + "d".repeat(64)
        val json = org.json.JSONObject(CERTIFICATE_JSON)
        val payload = org.json.JSONObject().put("certificateId", CERTIFICATE_ID).put("primaryDomain", cert.primaryDomain)
            .put("material", json.getJSONObject("deletionReview")).put("fingerprintSha256", cert.fingerprintSha256)
            .put("expiresUnixSeconds", expiry.epochSecond).put("planId", plan).put("proof", proof).toString()
        val response = org.json.JSONObject().put("certificateId", CERTIFICATE_ID).put("planId", plan)
            .put("authorizationId", code).put("expiresAt", expiry.minusSeconds(10).toString()).toString()
        val root = "/api/v1.0/certificates"
        serve(200, payload) { url, _ -> assertTrue(api.reviewCertificateUninstall(url, "token", cert) is ApiResult.Transport) }
        lateinit var review: CertificateUninstallReview
        serve(200, payload, true) { url, requests ->
            review = (api.reviewCertificateUninstall(url, "token", cert) as ApiResult.Success).value
            assertEquals(listOf("POST", "$root/$CERTIFICATE_ID/uninstall/review", "", ""), requests.single())
            assertFalse(review.toString().contains(proof))
            assertTrue(api.reviewCertificateUninstall(url, "token", cert.copy(fingerprintSha256 = "changed")) is ApiResult.Transport)
            assertTrue(api.reviewCertificateUninstall(url, "token", cert.copy(deletionReview = null)) is ApiResult.Transport)
        }
        serve(403, """{"problemCode":"elevation-required"}""") { url, _ ->
            assertEquals(ProblemCodes.ELEVATION_REQUIRED, (api.authorizeCertificateUninstall(url, "token", review) as ApiResult.Problem).code)
        }
        lateinit var grant: CertificateUninstallGrant
        serve(200, response, true) { url, requests ->
            grant = (api.authorizeCertificateUninstall(url, "token", review) as ApiResult.Success).value
            assertEquals(listOf("POST", "$root/$CERTIFICATE_ID/uninstall/authorize", ""), requests.single().take(3))
            val body = org.json.JSONObject(requests.single().last())
            assertEquals(proof, body.getJSONObject("review").getString("proof"))
            assertTrue(body.getBoolean("confirmed"))
            assertFalse(grant.toString().contains(code))
        }
        for (bad in listOf(response.replace(plan, "uplan-" + "b".repeat(32)), response.replace("crt-", "cps-"))) {
            serve(200, bad, true) { url, _ -> assertTrue(api.authorizeCertificateUninstall(url, "token", review) is ApiResult.Transport) }
        }
        serve(204, "", true) { url, requests ->
            assertTrue(api.revokeCertificateUninstall(url, "token", grant) is ApiResult.Success)
            assertEquals(listOf("POST", "$root/uninstall/revoke", ""), requests.single().take(3))
            assertEquals(code, org.json.JSONObject(requests.single().last()).getString("authorizationId"))
        }
    }
    private suspend fun serve(status: Int, payload: String, privateHeaders: Boolean = false, call: suspend (String, List<List<String>>) -> Unit) {
        val requests = mutableListOf<List<String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            assertEquals("Bearer token", exchange.requestHeaders.getFirst("Authorization"))
            requests += listOf(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestHeaders.getFirst("Idempotency-Key").orEmpty(), exchange.requestBody.readBytes().decodeToString())
            if (privateHeaders) {
                exchange.responseHeaders.add("Cache-Control", "no-store")
                exchange.responseHeaders.add("Referrer-Policy", "no-referrer")
            }
            if (status == 204) {
                exchange.sendResponseHeaders(204, -1)
                exchange.close()
                return@createContext
            }
            val bytes = payload.toByteArray(); exchange.sendResponseHeaders(status, bytes.size.toLong()); exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }
        server.start()
        try { call("http://127.0.0.1:${server.address.port}", requests) } finally { server.stop(0) }
    }
    @Test fun `creation carries original key and current route`() = runTest {
        serve(202, CERTIFICATE_OPERATION_JSON) { url, requests ->
            assertTrue(RelaxKonApi("test", "test").certificateMutation(url, "token", CertificateAction.Issue, null, JsonBody(), "original") is ApiResult.Success)
            assertEquals(listOf("POST", "/api/v1.0/certificates", "original"), requests.single().take(3))
        }
    }
    @Test fun `delete carries confirmed JSON body and does not mistake no record for success`() = runTest {
        serve(409, """{"problemCode":"certificate.not_found"}""") { url, requests ->
            val result = RelaxKonApi("test", "test").certificateMutation(url, "token", CertificateAction.Delete, CERTIFICATE_ID, JsonBody().bool("confirmed", true).string("expectedRevision", "A".repeat(64)), "original")
            assertEquals("certificate.not_found", (result as ApiResult.Problem).code)
            assertEquals("A".repeat(64), org.json.JSONObject(requests.single()[3]).getString("expectedRevision"))
            assertEquals("DELETE", requests.single()[0]); assertTrue(requests.single()[3].contains("\"confirmed\":true"))
        }
    }
    @Test fun `preflight and cancellation use their own routes without mutation keys`() = runTest {
        serve(200, CERTIFICATE_PREFLIGHT_JSON) { url, requests ->
            assertTrue(RelaxKonApi("test", "test").certificatePreflight(url, "token", listOf("a.test"), CertificateChallenge.DirectHttp01) is ApiResult.Success)
            assertEquals("/api/v1.0/certificates/preflight", requests.single()[1]); assertEquals("", requests.single()[2])
        }
        serve(200, CERTIFICATE_OPERATION_JSON) { url, requests ->
            assertTrue(RelaxKonApi("test", "test").cancelCertificateOperation(url, "token", CERTIFICATE_OPERATION_ID) is ApiResult.Success)
            assertEquals("/api/v1.0/certificates/operations/$CERTIFICATE_OPERATION_ID/cancel", requests.single()[1])
        }
    }
    @Test fun `malformed or missing operation response remains unverified`() = runTest {
        serve(202, "{}") { url, _ -> assertTrue(RelaxKonApi("test", "test").certificateMutation(url, "token", CertificateAction.SelfSigned, null, JsonBody(), "original") is ApiResult.Transport) }
        serve(404, "") { url, _ -> assertTrue(RelaxKonApi("test", "test").certificateOperation(url, "token", CERTIFICATE_OPERATION_ID) is ApiResult.Problem) }
    }
}
