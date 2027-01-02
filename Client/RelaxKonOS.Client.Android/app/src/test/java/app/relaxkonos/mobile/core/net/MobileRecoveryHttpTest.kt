package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class MobileRecoveryHttpTest {
    private val operationId = "13393223-1aae-4b27-8ad4-8ebba32a1d77"
    private val targetId = "ab403d7d-5933-491e-8938-cf939b329931"
    private val api = RelaxKonApi("test", "test")

    private data class Request(val method: String, val route: String, val key: String?, val body: String)

    private suspend fun serve(response: String, privateHeaders: Boolean = false, call: suspend (String, List<Request>) -> Unit) {
        val requests = mutableListOf<Request>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += Request(exchange.requestMethod, exchange.requestURI.toString(),
                exchange.requestHeaders.getFirst("Idempotency-Key"), exchange.requestBody.readBytes().decodeToString())
            val bytes = response.toByteArray()
            if (privateHeaders) {
                exchange.responseHeaders.add("Cache-Control", "no-store")
                exchange.responseHeaders.add("Referrer-Policy", "no-referrer")
            }
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
        }
        server.start()
        try { call("http://127.0.0.1:${server.address.port}", requests) } finally { server.stop(0) }
    }

    @Test fun `system uninstall binds protected approval to instance plan and expiry`() = runTest {
        val plan = "uplan-" + "a".repeat(32)
        val raw = """{"planId":"$plan","applicationId":"$targetId","name":"site","revisionId":"$operationId",
            "revisionCount":2,"secretVersionCount":3,"preservedVolumeCount":1,"expiresAt":"2099-04-01T00:00:00+00:00","proof":"private-proof"}"""
        val route = "/api/v1.0/application-deployments/applications/$targetId/catalog-removal/uninstall"
        val code = "dpl-" + targetId.replace("-", "") + "-" + "a".repeat(64)
        val issued = """{"planId":"$plan","applicationId":"$targetId","authorizationId":"$code","expiresAt":"2099-03-01T00:00:00Z"}"""
        val review = CatalogRemovalWire.review(raw, targetId)
        serve(raw, true) { url, calls ->
            assertTrue(api.reviewCatalogUninstall(url, "test", targetId) is ApiResult.Success)
            assertEquals(Request("POST", "$route/review", null, ""), calls.single())
        }
        serve(issued, true) { url, calls ->
            val grant = (api.authorizeCatalogUninstall(url, "test", review) as ApiResult.Success).value
            assertEquals(code, grant.authorizationId)
            assertFalse(grant.toString().contains(code))
            assertEquals("$route/authorize", calls.single().route)
            assertEquals(targetId, JSONObject(calls.single().body).getString("confirmedApplicationId"))
        }
        serve(issued) { url, _ -> assertTrue(api.authorizeCatalogUninstall(url, "test", review) is ApiResult.Transport) }
        for (bad in listOf(issued.replace(targetId, operationId), issued.replace("dpl-", "bdf-"),
            issued.replace(plan, "uplan-" + "b".repeat(32)), issued.replace("2099-03", "2099-05"),
            issued.replace("2099-03", "2000-03"), issued.replace(code, "dpl-" + "a".repeat(32) + "-" + "b".repeat(64)))) {
            assertTrue(runCatching { CatalogRemovalWire.grant(bad, review) }.isFailure)
        }
        serve("", true) { url, calls ->
            assertTrue(api.revokeCatalogUninstall(url, "test", code) is ApiResult.Transport)
            assertEquals("/api/v1.0/application-deployments/catalog-removal/uninstall/revoke", calls.single().route)
            assertEquals(code, JSONObject(calls.single().body).getString("authorizationId"))
        }
    }

    @Test fun volumeProofAndScopedReceipt() = runTest {
        val plan = "uplan-" + "a".repeat(32)
        val parent = "uplan-" + "b".repeat(32)
        val time = "2026-11-01T00:00:00Z"
        val name = "relaxkonos-ad-ab403d7d5933-content"
        val fields = """"applicationId":"$targetId","key":"content","name":"$name","instanceRemovalPlanId":"$parent""""
        val raw = """[{$fields,"retiredAt":"$time","lastAttempt":null}]"""
        val row = RetainedVolumes.inventory(raw).single()
        val compose = "relaxkonos-ca-" + targetId.replace("-", "") + "_content"
        val managed = raw.replace(name, compose)
        assertEquals(compose, RetainedVolumes.inventory(managed).single().name)
        assertTrue(runCatching { RetainedVolumes.inventory(managed.replace("_content", "_foreign")) }.isFailure)
        assertTrue(runCatching { RetainedVolumes.inventory(raw.dropLast(1) + "," + managed.drop(1)) }.isFailure)
        val path = "/api/v1.0/application-deployments/catalog-removal/volumes"
        val route = "$path/$targetId/content"
        serve(raw) { url, _ -> assertTrue(api.retainedVolumes(url, "test") is ApiResult.Transport) }
        serve(raw, true) { url, calls ->
            assertEquals(row, (api.retainedVolumes(url, "test") as ApiResult.Success).value.single())
            assertEquals(path, calls.single().route)
        }
        val preview = """{$fields,"planId":"$plan","expiresAt":"2099-01-01T00:00:00Z","proof":"private-proof"}"""
        val review = RetainedVolumes.review(preview, row)
        assertFalse(review.toString().contains("private-proof"))
        serve(preview, true) { url, calls ->
            assertEquals(plan, (api.reviewVolume(url, "test", row) as ApiResult.Success).value.plan)
            assertEquals("$route/review", calls.single().route)
        }
        serve(preview.replace(parent, plan), true) { url, _ ->
            assertTrue(api.reviewVolume(url, "test", row) is ApiResult.Transport)
        }
        val receipt = """{"planId":"$plan","applicationId":"$targetId","key":"content","outcome":"removed","recordedAt":"$time"}"""
        serve(receipt, true) { url, calls ->
            assertEquals(VolumeOutcome.Removed, (api.applyVolume(url, "test", review) as ApiResult.Success).value.outcome)
            assertEquals("$route/apply", calls.single().route)
            val body = JSONObject(calls.single().body)
            assertEquals(name, body.getString("confirmedVolumeName"))
            assertEquals(targetId, body.getString("confirmedApplicationId"))
        }
        serve(receipt.replace(plan, parent), true) { url, calls ->
            assertTrue(api.volumeReceipt(url, "test", review) is ApiResult.Transport)
            assertEquals("$route/receipts/$plan", calls.single().route)
        }
        for (outcome in listOf("rejected", "unverified", "removed")) {
            val inventory = raw.replace("null", receipt.replace("removed", outcome))
            assertEquals(outcome == "rejected", RetainedVolumes.inventory(inventory).single().eligible)
        }
    }

    @Test fun `retained removal protects proof and only accepts the exact receipt`() = runTest {
        val plan = "uplan-" + "a".repeat(32)
        val raw = """{"planId":"$plan","applicationId":"$targetId","name":"site","revisionId":"$operationId",
            "revisionCount":2,"secretVersionCount":3,"preservedVolumeCount":1,"expiresAt":"2099-04-01T00:00:00+00:00","proof":"private-proof"}"""
        val route = "/api/v1.0/application-deployments/applications/$targetId/catalog-removal"
        serve(raw) { url, _ -> assertTrue(api.reviewCatalogRemoval(url, "test", targetId) is ApiResult.Transport) }
        val review = CatalogRemovalWire.review(raw, targetId)
        assertFalse(review.toString().contains("private-proof"))
        serve(raw, true) { url, calls ->
            assertEquals(plan, (api.reviewCatalogRemoval(url, "test", targetId) as ApiResult.Success).value.planId)
            assertEquals(Request("POST", "$route/review", null, ""), calls.single())
        }
        val receipt = """{"planId":"$plan","applicationId":"$targetId","committedAt":"2026-12-01T00:00:00Z"}"""
        serve(receipt, true) { url, calls ->
            assertEquals(CatalogRemovalReceipt(targetId, plan), (api.applyCatalogRemoval(url, "test", review) as ApiResult.Success).value)
            assertEquals("$route/apply", calls.single().route)
            val body = JSONObject(calls.single().body)
            assertEquals(targetId, body.getString("confirmedApplicationId"))
            assertEquals("site", body.getString("confirmedName"))
            assertEquals("private-proof", body.getJSONObject("review").getString("proof"))
            assertTrue(api.catalogRemovalReceipt(url, "test", targetId, plan) is ApiResult.Success)
            assertEquals(Request("GET", "$route/receipts/$plan", null, ""), calls.last())
        }
        serve(receipt.replace(targetId, operationId), true) { url, _ ->
            assertTrue(api.catalogRemovalReceipt(url, "test", targetId, plan) is ApiResult.Transport)
        }
    }

    @Test fun `topology is read for an exact template version and port`() = runTest {
        val template = CatalogTemplate("2", "web-db", "1.0", "Official", "built-in", true, "Web", "",
            listOf("linux/amd64"), listOf("server.application-deployments.compose"), CatalogResources(null, null, null),
            emptyList(), emptyList(), 8080, "/", "", false)
        serve("""{"templateId":"web-db","templateVersion":"1.0","bindAddress":"127.0.0.1","hostPort":8081,
            "webService":"web","healthPath":"/health","services":[{"id":"web","imageReference":"web:1","containerPort":8080,
            "dependsOn":["db"],"volumes":[]},{"id":"db","imageReference":"db:1","containerPort":5432,"dependsOn":[],
            "volumes":[{"name":"database","containerPath":"/data","readOnly":false}]}]}""") { url, requests ->
            val topology = (api.previewCatalogTopology(url, "token", template, 8081) as ApiResult.Success).value
            assertTrue(template.requiresTopology)
            assertTrue(topology.matches(template, 8081))
            assertFalse(topology.matches(template, 8082))
            assertFalse(topology.matches(template.copy(version = "2.0"), 8081))
            assertEquals("db", topology.services.first().dependsOn.single())
            assertEquals("/data", topology.services.last().volumes.single().containerPath)
            assertEquals(Request("GET", "/api/v1.0/application-deployments/catalog/web-db/1.0/topology?hostPort=8081", null, ""), requests.single())
        }
    }

    @Test fun `retained data reinstall submits reviewed version revision and confirmation with original key`() = runTest {
        serve("""{"operationId":"$operationId","applicationId":"$targetId","kind":"reinstall","state":"queued","stage":"queued",
            "progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-11-11T00:00:00Z","cancellable":true}""") { url, requests ->
            val result = api.reinstallCatalogApplication(url, "token", targetId, operationId, "2026-10-01T00:00:00.1234567Z", "original-key")
            assertEquals("reinstall", (result as ApiResult.Success).value.kind)
            val request = requests.single()
            assertEquals("POST", request.method)
            assertEquals("/api/v1.0/application-deployments/applications/$targetId/catalog-reinstall", request.route)
            assertEquals("original-key", request.key)
            val body = JSONObject(request.body)
            assertEquals(setOf("revisionId", "expectedUpdatedAt", "confirmed"), body.keys().asSequence().toSet())
            assertEquals("2026-10-01T00:00:00.1234567Z", body.getString("expectedUpdatedAt"))
            assertEquals(operationId, body.getString("revisionId"))
            assertTrue(body.getBoolean("confirmed"))
        }
    }

    @Test fun `website recovery uses original operation routes and receipt`() = runTest {
        serve("""{"operationId":"$operationId","applicationId":"$targetId","webServerId":"nginx",
            "domain":"example.test","siteId":"site","certificateId":"$targetId","certificateOperationId":"$operationId",
            "state":"interrupted","stage":"completed","problemCode":"website.interrupted",
            "recoveryProblemCode":"website.site_application_unverified","interruptedFromStage":"certificate","checks":[]}""") { url, requests ->
            for (action in BootstrapRecovery.entries) {
                val result = api.recoverWebsiteBootstrap(url, "token", operationId, action) as ApiResult.Success
                assertEquals(operationId, result.value.operationId)
                assertTrue(result.value.canResumeBootstrap)
                assertTrue(result.value.canCleanupBootstrap)
            }
            assertEquals(BootstrapRecovery.entries.map { "/api/v1.0/website-publications/operations/$operationId/${it.route}" },
                requests.map { it.route })
            assertTrue(requests.all { it.method == "POST" })
        }
    }

    @Test fun `Nginx compensation selects only the known original operation kinds`() = runTest {
        serve("""{"operationId":"$operationId","instanceId":"nginx","kind":"integrate","state":"running",
            "stage":"integration-compensation-dispatch","problemCode":"webserver.native_recovery_required","compensationOperationId":"$targetId"}""") { url, requests ->
            val original = WebServerOperation(operationId, "nginx", "integrate", WebServerOperationState.Running,
                "reload", "webserver.native_recovery_required", null, null, null)
            val result = api.compensateWebServer(url, "token", original) as ApiResult.Success
            assertEquals(targetId, result.value.compensationOperationId)
            api.compensateWebServer(url, "token", original.copy(kind = "enable-acme-http01"))
            assertNull(original.copy(kind = "reload").compensationRoute())
            assertEquals(listOf("compensate-integration", "compensate-webroot").map { "/api/v1.0/webservers/operations/$operationId/$it" },
                requests.map { it.route })
            assertTrue(requests.all { it.method == "POST" && JSONObject(it.body).getBoolean("confirmed") })
        }
    }

    @Test fun `ACME recovery reads evidence and sends only the confirmed plan token`() = runTest {
        val receipt = """{"operationId":"$operationId","certificateId":"$targetId","kind":"renew","state":"failed",
            "stage":"completed","problemCode":"certificate.operation_interrupted"}"""
        val orderRoute = "/api/v1.0/certificates/operations/$operationId/acme-order"
        serve("""{"operation":$receipt,"remoteStatus":"valid"}""") { url, requests ->
            val result = api.certificateRecovery(url, "token", operationId, CertificateRecoveryRead.Observe) as ApiResult.Success
            assertEquals("valid", result.value.status)
            assertEquals(orderRoute, requests.single().route)
        }
        serve("""{"operation":$receipt,"status":"ready","target":"kestrel","issuedFingerprintSha256":"issued","planToken":"opaque"}""") { url, requests ->
            val result = api.certificateRecovery(url, "token", operationId, CertificateRecoveryRead.Plan) as ApiResult.Success
            assertEquals("opaque", result.value.planToken)
            assertEquals("issued", result.value.fingerprint)
            assertEquals("$orderRoute/certificate/kestrel-plan", requests.single().route)
        }
        serve("""{"operation":$receipt,"status":"applied","fingerprintSha256":"issued"}""") { url, requests ->
            val result = api.applyCertificateRecovery(url, "token", operationId, "opaque") as ApiResult.Success
            assertEquals("applied", result.value.status)
            val request = requests.single()
            assertEquals("$orderRoute/certificate/kestrel-recovery", request.route)
            val body = JSONObject(request.body)
            assertEquals(setOf("confirmed", "planToken"), body.keys().asSequence().toSet())
            assertTrue(body.getBoolean("confirmed"))
            assertEquals("opaque", body.getString("planToken"))
        }
    }
}
