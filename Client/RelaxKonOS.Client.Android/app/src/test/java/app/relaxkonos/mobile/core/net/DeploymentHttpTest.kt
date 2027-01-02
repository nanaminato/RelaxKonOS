package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DeploymentHttpTest {
    @Test fun uninstallIsBoundToTheReviewAndRequiresPrivateResponses() = runTest {
        val application = java.util.UUID.randomUUID().toString()
        val id = java.util.UUID.randomUUID().toString()
        val plan = "uplan-" + "a".repeat(32)
        val root = "/api/v1.0/backup-recovery"
        val base = "$root/backups/$id/uninstall"
        val code = "bdf-" + id.replace("-", "") + "-" + "d".repeat(64)
        val review = """{"planId":"$plan","backupId":"$id","applicationId":"$application","verifiedAt":"2026-12-01T08:02:01Z","length":100,"expiresAt":"2026-12-01T08:04:01Z","proof":"opaque"}"""
        val grant = """{"planId":"$plan","backupId":"$id","authorizationId":"$code","expiresAt":"2026-12-01T08:04:00Z"}"""
        val seen = mutableListOf<Pair<String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            seen.add(exchange.requestMethod + " " + exchange.requestURI.toString() to exchange.requestBody.bufferedReader().readText())
            val number = seen.size
            if (number != 4) exchange.responseHeaders.add("Cache-Control", "no-store")
            if (number != 5) exchange.responseHeaders.add("Referrer-Policy", "no-referrer")
            val response = (if (number == 2) grant else review).toByteArray()
            if (number == 3) exchange.sendResponseHeaders(204, -1) else {
                exchange.sendResponseHeaders(200, response.size.toLong())
                exchange.responseBody.use { it.write(response) }
            }
            exchange.close()
        }
        server.start()
        try {
            val url = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test", "test")
            val selected = (api.reviewBackupUninstall(url, "token", application, id) as ApiResult.Success).value
            val issued = (api.authorizeBackupUninstall(url, "token", selected) as ApiResult.Success).value
            assertEquals(code, issued.authorizationId)
            assertFalse(issued.toString().contains(code))
            assertTrue(api.revokeBackupUninstall(url, "token", issued.authorizationId) is ApiResult.Success)
            repeat(2) { assertTrue(api.reviewBackupUninstall(url, "token", application, id) is ApiResult.Transport) }
            assertTrue(api.revokeBackupUninstall(url, "token", code) is ApiResult.Transport)
            assertEquals(listOf("POST $base/review", "POST $base/authorize", "POST $root/uninstall/revoke",
                "POST $base/review", "POST $base/review", "POST $root/uninstall/revoke"), seen.map { it.first })
            val revoke = org.json.JSONObject(seen[2].second)
            assertEquals(1, revoke.length())
            assertEquals(code, revoke.getString("authorizationId"))
            val sent = org.json.JSONObject(seen[1].second)
            assertEquals(id, sent.getString("confirmedBackupId"))
            assertEquals("opaque", sent.getJSONObject("review").getString("proof"))
            for (invalid in listOf(grant.replace(plan, "other"), grant.replace(id, application),
                grant.replace(code, code.uppercase()), grant.replace(id.replace("-", ""), application.replace("-", "")),
                grant.replace("08:04:00", "08:04:02"))) {
                assertTrue(runCatching { BackupRecoveryWire.uninstallGrant(invalid, selected) }.isFailure)
            }
            assertTrue(runCatching { api.revokeBackupUninstall(url, "token", "$code/..") }.isFailure)
            assertEquals(6, seen.size)
        } finally { server.stop(0) }
    }

    @Test fun removalConfirmsOnlyTheReviewedBackupAndChecksReceiptScope() = runTest {
        val application = java.util.UUID.randomUUID().toString()
        val id = java.util.UUID.randomUUID().toString()
        val plan = "uplan-" + "a".repeat(32)
        val base = "/api/v1.0/backup-recovery/backups/$id/removal/"
        val review = """{"planId":"$plan","backupId":"$id","applicationId":"$application","verifiedAt":"2026-12-01T08:02:01.1234567+00:00","length":100,"expiresAt":"2026-12-01T08:04:01+00:00","proof":"opaque"}"""
        val receipt = """{"planId":"$plan","backupId":"$id","applicationId":"$application","cleanupPending":true}"""
        val seen = mutableListOf<Pair<String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val index = seen.size
            seen += (exchange.requestMethod + " " + exchange.requestURI.path) to exchange.requestBody.readBytes().decodeToString()
            val response = when (index) {
                0 -> review
                1 -> receipt
                2 -> receipt.replace(id, application)
                else -> review.replace(application, id)
            }.toByteArray()
            exchange.sendResponseHeaders(if (index == 1) 202 else 200, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
        }
        server.start()
        try {
            val url = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test", "test")
            val selected = (api.reviewBackupRemoval(url, "token", application, id) as ApiResult.Success).value
            assertFalse(selected.toString().contains("opaque"))
            assertTrue((api.applyBackupRemoval(url, "token", selected) as ApiResult.Success).value.cleanupPending)
            assertTrue(api.backupRemovalReceipt(url, "token", application, id, plan) is ApiResult.Transport)
            assertTrue(api.reviewBackupRemoval(url, "token", application, id) is ApiResult.Transport)
            assertEquals(listOf("POST " + base + "review", "POST " + base + "apply", "GET " + base + "receipts/" + plan,
                "POST " + base + "review"), seen.map { it.first })
            val sent = org.json.JSONObject(seen[1].second)
            assertEquals(id, sent.getString("confirmedBackupId"))
            assertEquals("opaque", sent.getJSONObject("review").getString("proof"))
        } finally { server.stop(0) }
    }

    @Test fun descriptorRoundTripChecksRouteKeyAndTarget() = runTest {
        val applicationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        val application = """{"id":"$applicationId","name":"website","sourceKind":"image","workloadKind":"web",
            "desiredState":"stopped","actualState":"unknown","readinessLevel":"http","containerPort":8080,
            "hostPort":null,"bindAddress":"127.0.0.1","currentRevisionId":null,"containerId":null,"currentRevisionNumber":null,"containerName":null,"domain":null,"driftProblemCode":null,"siteId":null,"catalogTemplateId":null,"catalogTemplateVersion":null,
            "healthCheckPath":null,"limits":{"cpuCores":null,"memoryBytes":null,"pidsLimit":null},"volumes":[],"configuration":[],"updatedAt":"2026-10-01T00:00:00Z"}"""
        val bundle = "11111111-2222-3333-4444-555555555555"
        val file = descriptorFixture(applicationId, bundle)
        val encoded = java.util.Base64.getEncoder().encodeToString(file.toByteArray())
        val requests = mutableListOf<List<String?>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += listOf(exchange.requestMethod, exchange.requestURI.path, exchange.requestHeaders.getFirst("Authorization"),
                exchange.requestHeaders.getFirst("Idempotency-Key"), exchange.requestBody.readBytes().decodeToString())
            val response = when (requests.size) {
                1 -> """{"data":"$encoded"}"""
                2 -> application
                else -> application.replace(applicationId, bundle)
            }.toByteArray()
            exchange.sendResponseHeaders(if (requests.size == 1) 200 else 201, response.size.toLong())
            exchange.responseBody.use { it.write(response) }
            exchange.close()
        }
        server.start()
        try {
            val base = "http://127.0.0.1:" + server.address.port
            val api = RelaxKonApi("test","test")
            val exported = (api.exportDeploymentDescriptor(base, "token", applicationId) as ApiResult.Success).value
            assertArrayEquals(file.toByteArray(), exported.bytes())
            val input = app.relaxkonos.mobile.ui.manage.deployments.readDescriptorFile(exported.bytes().inputStream())
            assertTrue(api.restoreDeploymentDescriptor(base, "token", input) is ApiResult.Success)
            assertTrue(api.restoreDeploymentDescriptor(base, "token", input) is ApiResult.Transport)
            val root = "/api/v1.0/backup-recovery/applications/$applicationId/"
            assertEquals(listOf("POST", root+"export-descriptor", "Bearer token", null, ""), requests.first())
            assertEquals(listOf("POST", root+"restore-descriptor", "Bearer token", bundle.replace("-","")), requests[1].take(4))
            assertEquals(requests[1], requests[2])
            val json = org.json.JSONObject(requireNotNull(requests[1][4]))
            assertEquals(2, json.length()); assertTrue(json.getBoolean("confirmed")); assertEquals(encoded, json.getString("data"))
            assertTrue(runCatching { DeploymentDescriptor.response("""{"data":"$encoded"}""", bundle) }.isFailure)
            assertTrue(runCatching { DeploymentDescriptor.read(file.replace("descriptor.", "other.").toByteArray()) }.isFailure)
            assertTrue(runCatching { DeploymentDescriptor.read(ByteArray(DescriptorLimit + 1)) }.isFailure)
            for (bad in listOf(file + "{}", file.replace("Watermark\":0", "Watermark\":1"),
                file.replace("Watermark\":0", "Watermark\":\"0\""), file.replace("Nonce", "Unexpected"),
                file.replace("AQ==", ""), file.replace("AQ==", "AQ"), file.replace("AAAAAA==", "AAAA"),
                file.replace(""""SchemaVersion":1""", """"SchemaVersion":1,"SchemaVersion":1"""))) {
                assertTrue(bad != file && runCatching { DeploymentDescriptor.read(bad.toByteArray()) }.isFailure)
            }
            assertTrue(runCatching { DeploymentDescriptor.response("""{"data":"$encoded","data":"$encoded"}""", applicationId) }.isFailure)
        } finally { server.stop(0) }
    }

    private suspend fun <T> serve(status: Int, body: String?, block: suspend (String, MutableList<String>) -> T): T {
        val requests = mutableListOf<String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += "${exchange.requestMethod} ${exchange.requestURI} ${exchange.requestHeaders.getFirst("Authorization")}"
            val bytes = body?.toByteArray()
            exchange.sendResponseHeaders(status, bytes?.size?.toLong() ?: -1)
            if (bytes != null) exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        return try { block("http://127.0.0.1:${server.address.port}", requests) } finally { server.stop(0) }
    }

    @Test fun `application list uses authenticated GET on current route`() = runTest {
        serve(200, "[]") { url, requests ->
            assertEquals(ApiResult.Success(emptyList<DeploymentApplication>()), RelaxKonApi("test", "test").deploymentApplications(url, "token"))
            assertEquals(listOf("GET /api/v1.0/application-deployments/applications Bearer token"), requests)
        }
    }

    @Test fun `bodyless authorization responses preserve HTTP verdicts`() = runTest {
        for (status in listOf(401, 403, 404)) serve(status, null) { url, _ ->
            val result = RelaxKonApi("test", "test").deploymentApplications(url, "token")
            assertEquals(status, (result as ApiResult.Problem).status)
        }
    }

    @Test fun `unstructured server failure is not a permission verdict`() = runTest {
        serve(503, "unavailable") { url, _ ->
            assertTrue(RelaxKonApi("test", "test").deploymentApplications(url, "token") is ApiResult.Transport)
        }
    }

    @Test fun `malformed successful response cannot become an empty application list`() = runTest {
        serve(200, "{}") { url, _ ->
            assertTrue(RelaxKonApi("test", "test").deploymentApplications(url, "token") is ApiResult.Transport)
        }
    }

    @Test fun `domain problem remains readable even with service unavailable status`() = runTest {
        serve(503, """{"problemCode":"application-deployment.store_unavailable","traceId":"trace-1"}""") { url, _ ->
            assertEquals(ApiResult.Problem(503, "application-deployment.store_unavailable", "trace-1"),
                RelaxKonApi("test", "test").deploymentApplications(url, "token"))
        }
    }

    @Test fun `application logs are read through bounded route`() = runTest {
        serve(200, """{"applicationId":"d3708cc7-3e7e-42ad-b498-11466a48af23","revisionId":"34561902-8b7b-4305-966a-458a0ef79881","containerId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","lines":["ready"],"truncated":false}""") { url, requests ->
            assertEquals(ApiResult.Success(DeploymentLog("d3708cc7-3e7e-42ad-b498-11466a48af23", "34561902-8b7b-4305-966a-458a0ef79881", "a".repeat(64), listOf("ready"), false)),
                RelaxKonApi("test", "test").deploymentLogs(url, "token", "d3708cc7-3e7e-42ad-b498-11466a48af23", tail = 20))
            assertEquals(listOf("GET /api/v1.0/application-deployments/applications/d3708cc7-3e7e-42ad-b498-11466a48af23/logs?tail=20 Bearer token"), requests)
        }
    }

    @Test fun `templates come from the server contract`() = runTest {
        serve(200, """[{"sourceKind":"javaJar","templateVersion":"1.0","displayName":"Java JAR","defaultBaseImage":"eclipse-temurin:21-jre",
            "supportedPlatforms":[],"requiresArchive":true,"requiresImageReference":false,"supportsSelfContained":false,"defaultContainerPort":8080}]""") { url, requests ->
            val templates = (RelaxKonApi("test", "test").deploymentTemplates(url, "token") as ApiResult.Success).value
            assertEquals("javaJar", templates.single().sourceKind)
            assertEquals(listOf("GET /api/v1.0/application-deployments/templates Bearer token"), requests)
        }
    }

    @Test fun `image tags and operation output use the desktop deployment routes`() = runTest {
        serve(200, """{"available":true,"tags":[{"tag":"1.27","imageReference":"nginx:1.27"}]}""") { url, requests ->
            val tags = RelaxKonApi("test", "test").deploymentImageTags(url, "token", "nginx")
            assertEquals("nginx:1.27", (tags as ApiResult.Success).value.tags.single().imageReference)
            assertEquals(listOf("GET /api/v1.0/application-deployments/image-tags?repository=nginx Bearer token"), requests)
        }
        val operationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        serve(200, """{"operationId":"$operationId","applicationId":"$operationId","kind":"deploy","stage":"building",
            "problemCode":null,"lines":["build output"],"truncated":false}""") { url, requests ->
            val result = RelaxKonApi("test", "test").deploymentOperationDiagnostics(url, "token", operationId)
            assertEquals(listOf("build output"), (result as ApiResult.Success).value.lines)
            assertEquals(listOf("GET /api/v1.0/application-deployments/operations/$operationId/logs Bearer token"), requests)
        }
    }

    @Test fun `archive deployment streams staging input then submits only its opaque reference`() = runTest {
        val applicationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        val requests = mutableListOf<Pair<String, String>>()
        val application = """{"id":"$applicationId","name":"worker","sourceKind":"pythonProject","workloadKind":"worker",
            "desiredState":"stopped","actualState":"unknown","readinessLevel":"process","containerPort":8000,
            "hostPort":null,"bindAddress":"127.0.0.1","currentRevisionId":null,"containerId":null,"currentRevisionNumber":null,"containerName":null,"domain":null,"driftProblemCode":null,"siteId":null,"catalogTemplateId":null,"catalogTemplateVersion":null,
            "healthCheckPath":null,"limits":{"cpuCores":null,"memoryBytes":null,"pidsLimit":null},"volumes":[],"configuration":[],"updatedAt":"2026-10-01T00:00:00Z"}"""
        val operation = """{"operationId":"op-archive","applicationId":"$applicationId","kind":"deploy","state":"queued",
            "stage":"queued","progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-09-27T00:00:00Z","cancellable":true}"""
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += exchange.requestURI.path to exchange.requestBody.readBytes().decodeToString()
            val response = when {
                exchange.requestURI.path.endsWith("/uploads") -> """{"referenceId":"archive-1","fileName":"worker.zip","length":3,"expiresAt":"2026-09-27T01:00:00Z"}"""
                exchange.requestURI.path.endsWith("/deploy") -> operation
                else -> application
            }
            val bytes = response.toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val definition = ArchiveDeploymentDefinition("pythonProject", "worker", 8000, "worker", "process", null,
                baseImage = "python:3.13-slim", runtimeVersion = "3.13", programEntry = "worker.main",
                hostPort = 8081, bindAddress = "127.0.0.1", arguments = listOf("--workers", "2"),
                limits = DeploymentLimits(1.5, 512L * 1024 * 1024, 100),
                volumes = listOf(DeploymentVolume("worker-data", "/data", false)), siteId = "site42")
            val created = api.createArchiveDeployment("http://127.0.0.1:${server.address.port}", "token", definition, "create-key")
            val staged = api.uploadDeploymentArchive("http://127.0.0.1:${server.address.port}", "token", "worker.zip", 3L) {
                "zip".byteInputStream()
            }
            val deployed = api.deployArchive("http://127.0.0.1:${server.address.port}", "token", applicationId,
                (staged as ApiResult.Success).value.referenceId, definition, "2026-10-01T00:00:00.1234567+00:00", "deploy-key")
            assertEquals(applicationId, (created as ApiResult.Success).value.id)
            assertEquals("deploy", (deployed as ApiResult.Success).value.kind)
            assertTrue(requests[0].second.contains("\"sourceKind\":\"pythonProject\""))
            assertTrue(requests[0].second.contains("\"hostPort\":8081"))
            assertTrue(requests[0].second.contains("\"cpuCores\":1.5"))
            assertTrue(requests[0].second.contains("\"containerPath\":\"/data\""))
            assertTrue(requests[0].second.contains("\"siteId\":\"site42\""))
            assertTrue(requests[1].second.contains("filename=\"worker.zip\""))
            assertTrue(requests[1].second.contains("zip"))
            assertTrue(requests[2].second.contains("\"archiveReferenceId\":\"archive-1\""))
            assertTrue(requests[2].second.contains("\"arguments\":[\"--workers\",\"2\"]"))
            assertFalse(requests[2].second.contains("worker.zip"))
        } finally {
            server.stop(0)
        }
    }

    @Test fun `image definition and deployment use separate idempotent mutations`() = runTest {
        val requests = mutableListOf<Triple<String, String?, String>>()
        val applicationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        val application = """{"id":"$applicationId","name":"website","sourceKind":"image","workloadKind":"web",
            "desiredState":"stopped","actualState":"unknown","readinessLevel":"http","containerPort":8080,
            "hostPort":null,"bindAddress":"127.0.0.1","currentRevisionId":null,"containerId":null,"currentRevisionNumber":null,"containerName":null,"domain":null,"driftProblemCode":null,"siteId":null,"catalogTemplateId":null,"catalogTemplateVersion":null,
            "healthCheckPath":null,"limits":{"cpuCores":null,"memoryBytes":null,"pidsLimit":null},"volumes":[],"configuration":[],"updatedAt":"2026-10-01T00:00:00Z"}"""
        val operation = """{"operationId":"op-1","applicationId":"$applicationId","kind":"deploy","state":"queued",
            "stage":"queued","progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-09-27T00:00:00Z","cancellable":true}"""
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += Triple(exchange.requestURI.path, exchange.requestHeaders.getFirst("Idempotency-Key"), exchange.requestBody.readBytes().decodeToString())
            val response = if (exchange.requestURI.path.endsWith("/deploy")) operation else application
            val bytes = response.toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val created = api.createImageDeployment("http://127.0.0.1:${server.address.port}", "token",
                ImageDeploymentDefinition("website", 8080, hostPort = 18080, readinessLevel = "process",
                    configuration = listOf(DeploymentConfigEntry("TOKEN", "not-in-summary", true))), "definition-key")
            assertEquals(applicationId, (created as ApiResult.Success).value.id)
            val deployed = api.deployRevision("http://127.0.0.1:${server.address.port}", "token", applicationId,
                DeploymentRevisionSource(imageReference = "nginx:1.27", arguments = listOf(" exact ", "", "last")),
                "2026-10-01T00:00:00.1234567+00:00", "deployment-key")
            assertEquals(applicationId, (deployed as ApiResult.Success).value.applicationId)
            assertEquals(listOf("definition-key", "deployment-key"), requests.map { it.second })
            assertTrue(requests[0].third.contains("\"sourceKind\":\"image\""))
            assertTrue(requests[0].third.contains("\"name\":\"TOKEN\""))
            assertTrue(requests[0].third.contains("\"isSecret\":true"))
            assertTrue(requests[0].third.contains("\"hostPort\":18080"))
            assertTrue(requests[0].third.contains("\"readinessLevel\":\"process\""))
            assertTrue(requests[1].third.contains("\"imageReference\":\"nginx:1.27\""))
            assertTrue(requests[1].third.contains("\"arguments\":[\" exact \",\"\",\"last\"]"))
            assertTrue(requests[1].third.contains("\"confirmed\":true"))
        } finally {
            server.stop(0)
        }
    }

    @Test fun `lifecycle action uses closed route and durable idempotency key`() = runTest {
        val applicationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        val operation = """{"operationId":"op-2","applicationId":"$applicationId","kind":"stop","state":"queued",
            "stage":"queued","progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-09-27T00:00:00Z","cancellable":true}"""
        val requests = mutableListOf<Triple<String, String?, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += Triple(exchange.requestURI.path, exchange.requestHeaders.getFirst("Idempotency-Key"), exchange.requestBody.readBytes().decodeToString())
            val bytes = operation.toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").deploymentLifecycle("http://127.0.0.1:${server.address.port}", "token",
                applicationId, DeploymentLifecycleAction.Stop, "2026-10-01T00:00:00.1234567Z", "stop-key")
            assertEquals("stop", (result as ApiResult.Success).value.kind)
            assertEquals("/api/v1.0/application-deployments/applications/$applicationId/stop", requests.single().first)
            assertEquals("stop-key", requests.single().second)
            assertEquals("2026-10-01T00:00:00.1234567Z", org.json.JSONObject(requests.single().third).getString("expectedUpdatedAt"))
            assertTrue(requests.single().third.contains("\"force\":false"))
            assertTrue(requests.single().third.contains("\"confirmed\":true"))
        } finally {
            server.stop(0)
        }
    }

    @Test fun `rollback targets a server known revision with confirmation and idempotency`() = runTest {
        val applicationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        val revisionId = "2aa17c34-9f0a-45a6-a57a-c738946c312f"
        val operation = """{"operationId":"op-rollback","applicationId":"$applicationId","kind":"rollback","state":"queued",
            "stage":"queued","progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-09-27T00:00:00Z","cancellable":true}"""
        val requests = mutableListOf<Triple<String, String?, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += Triple(exchange.requestURI.path, exchange.requestHeaders.getFirst("Idempotency-Key"), exchange.requestBody.readBytes().decodeToString())
            val bytes = operation.toByteArray()
            exchange.sendResponseHeaders(202, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").rollbackDeployment("http://127.0.0.1:${server.address.port}", "token",
                applicationId, revisionId, "2026-10-01T00:00:00.1234567Z", "rollback-key")
            assertEquals("rollback", (result as ApiResult.Success).value.kind)
            assertEquals("2026-10-01T00:00:00.1234567Z", org.json.JSONObject(requests.single().third).getString("expectedUpdatedAt"))
            assertEquals("/api/v1.0/application-deployments/applications/$applicationId/rollback", requests.single().first)
            assertEquals("rollback-key", requests.single().second)
            assertTrue(requests.single().third.contains("\"revisionId\":\"$revisionId\""))
            assertTrue(requests.single().third.contains("\"confirmed\":true"))
        } finally {
            server.stop(0)
        }
    }

    @Test fun `application deletion retains volumes and is idempotent`() = runTest {
        val applicationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        val operation = """{"operationId":"op-delete","applicationId":"$applicationId","kind":"delete","state":"queued",
            "stage":"queued","progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-09-27T00:00:00Z","cancellable":true}"""
        val requests = mutableListOf<Triple<String, String?, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += Triple(exchange.requestMethod + " " + exchange.requestURI.path, exchange.requestHeaders.getFirst("Idempotency-Key"), exchange.requestBody.readBytes().decodeToString())
            val bytes = operation.toByteArray()
            exchange.sendResponseHeaders(202, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").deleteDeployment("http://127.0.0.1:${server.address.port}", "token", applicationId, "2026-10-01T00:00:00.1234567Z", "delete-key")
            assertEquals("delete", (result as ApiResult.Success).value.kind)
            assertEquals("DELETE /api/v1.0/application-deployments/applications/$applicationId", requests.single().first)
            assertEquals("delete-key", requests.single().second)
            assertEquals("2026-10-01T00:00:00.1234567Z", org.json.JSONObject(requests.single().third).getString("expectedUpdatedAt"))
            assertTrue(requests.single().third.contains("\"deleteVolumes\":false"))
            assertTrue(requests.single().third.contains("\"confirmed\":true"))
        } finally {
            server.stop(0)
        }
    }

    @Test fun `cancellable operation posts only to its UUID cancel route`() = runTest {
        val operationId = "a14da5df-2a18-4f68-bfd9-e2e2934b8f36"
        val applicationId = "d3708cc7-3e7e-42ad-b498-11466a48af23"
        val operation = """{"operationId":"$operationId","applicationId":"$applicationId","kind":"deploy","state":"running",
            "stage":"pulling","progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-09-27T00:00:00Z","cancellable":false}"""
        val requests = mutableListOf<String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += "${exchange.requestURI.path} ${exchange.requestHeaders.getFirst("Idempotency-Key")}"
            val bytes = operation.toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val result = RelaxKonApi("test", "test").cancelDeploymentOperation("http://127.0.0.1:${server.address.port}", "token", operationId, "cancel-key")
            assertFalse((result as ApiResult.Success).value.cancellable)
            assertEquals(listOf("/api/v1.0/application-deployments/operations/$operationId/cancel cancel-key"), requests)
        } finally {
            server.stop(0)
        }
    }
}
