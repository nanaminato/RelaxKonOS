package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class ApplicationDeploymentWireTest {
    private val application = """{
        "id":"d3708cc7-3e7e-42ad-b498-11466a48af23", "name":"website",
        "sourceKind":"image", "workloadKind":"web", "desiredState":"running",
        "actualState":"unknown", "readinessLevel":"http", "containerPort":8080,
        "hostPort":null, "bindAddress":"127.0.0.1", "currentRevisionId":null,"containerId":null,"currentRevisionNumber":null,
        "containerName":null, "domain":null, "driftProblemCode":null,
        "catalogTemplateId":"personal-site", "catalogTemplateVersion":"1.0.0",
        "siteId":null, "healthCheckPath":"/health", "limits":{"cpuCores":1.5,"memoryBytes":16777217,"pidsLimit":512},
        "volumes":[{"name":"data","containerPath":"/app/data:live","readOnly":true}],
        "updatedAt":"2026-10-01T00:00:00.1234567+00:00",
        "configuration":[{"name":"TOKEN","value":"saved-secret","isSecret":true,"secretVersion":7}]
    }"""

    @Test fun `routes match the authoritative protocol version and encode only UUIDs`() {
        assertEquals("/api/v1.0/application-deployments/applications", ApplicationDeploymentRoutes.APPLICATIONS)
        assertEquals("/api/v1.0/docker/status", ApplicationDeploymentRoutes.RUNTIME)
        assertEquals("/api/v1.0/application-deployments/file-references", ApplicationDeploymentRoutes.FILE_REFERENCES)
        assertTrue(ApplicationDeploymentRoutes.application("d3708cc7-3e7e-42ad-b498-11466a48af23").endsWith("/d3708cc7-3e7e-42ad-b498-11466a48af23"))
        assertTrue(ApplicationDeploymentRoutes.rollback("d3708cc7-3e7e-42ad-b498-11466a48af23").endsWith("/rollback"))
        assertEquals("/api/v1.0/application-deployments/operations/d3708cc7-3e7e-42ad-b498-11466a48af23",
            ApplicationDeploymentRoutes.operation("d3708cc7-3e7e-42ad-b498-11466a48af23"))
        assertThrows(IllegalArgumentException::class.java) { ApplicationDeploymentRoutes.application("../operations") }
    }

    @Test fun `nullable runtime facts stay null and saved secret values are returned`() {
        val app = ApplicationDeploymentWire.applications("[$application]").single()
        assertNull(app.hostPort)
        assertNull(app.currentRevisionNumber)
        assertNull(app.containerName)
        assertNull(app.domain)
        assertEquals("personal-site", app.catalogTemplateId)
        assertEquals("1.0.0", app.catalogTemplateVersion)
        assertEquals("unknown", app.actualState)
        assertEquals("saved-secret", app.configuration.single().value)
        assertEquals(7, app.configuration.single().secretVersion)
        assertEquals("/health", app.healthCheckPath)
        assertEquals(16777217L, app.limits.memoryBytes)
        assertEquals("/app/data:live", app.volumes.single().containerPath)
        assertTrue(app.volumes.single().readOnly)
        assertEquals("2026-10-01T00:00:00.1234567+00:00", app.updatedAt)
    }

    @Test fun `missing definition fields and malformed secret metadata reject the response`() {
        for (field in listOf("limits", "volumes", "configuration", "updatedAt", "healthCheckPath", "catalogTemplateId", "catalogTemplateVersion")) {
            val json = JSONObject(application).apply { remove(field) }
            assertThrows(Exception::class.java) { ApplicationDeploymentWire.applications("[$json]") }
        }
        for (field in listOf("value", "secretVersion")) {
            val json = JSONObject(application)
            json.getJSONArray("configuration").getJSONObject(0).remove(field)
            assertThrows(Exception::class.java) { ApplicationDeploymentWire.applications("[$json]") }
        }
        val redacted = JSONObject(application)
        val entry = redacted.getJSONArray("configuration").getJSONObject(0).put("value", JSONObject.NULL)
        val reference = ApplicationDeploymentWire.applications("[$redacted]").single().configuration.single()
        assertTrue(reference.isSecret)
        assertNull(reference.value)
        assertEquals(7, reference.secretVersion)
        assertEquals(reference, ApplicationDeploymentWire.createdApplication(redacted.toString()).configuration.single())
        entry.put("secretVersion", JSONObject.NULL)
        assertThrows(Exception::class.java) { ApplicationDeploymentWire.applications("[$redacted]") }
        entry.put("isSecret", false)
        assertThrows(Exception::class.java) { ApplicationDeploymentWire.applications("[$redacted]") }
        assertThrows(Exception::class.java) { ApplicationDeploymentWire.applications("[${JSONObject(application).put("catalogTemplateId", JSONObject.NULL)}]") }
        assertThrows(Exception::class.java) { ApplicationDeploymentWire.applications("[${JSONObject(application).put("updatedAt", "2026-02-30T00:00:00Z")}]") }
    }

    @Test fun `missing required runtime state rejects the response`() {
        val json = JSONObject(application).apply { remove("actualState") }
        assertThrows(Exception::class.java) { ApplicationDeploymentWire.applications("[$json]") }
    }

    @Test fun `unfamiliar state is preserved without substituting stopped or running`() {
        val json = JSONObject(application).put("actualState", "futureState")
        assertEquals("futureState", ApplicationDeploymentWire.applications("[$json]").single().actualState)
    }

    @Test fun `snapshot reads active operation independently of recent history`() {
        val operation = """{"operationId":"op-1","applicationId":"d3708cc7-3e7e-42ad-b498-11466a48af23","kind":"deploy","state":"running","stage":"pulling",
            "progress":null,"problemCode":null,"recoveryProblemCode":null,"createdAt":"2026-09-26T12:00:00Z","cancellable":true}"""
        val snapshot = ApplicationDeploymentWire.snapshot("""{"application":$application,
            "revisions":[{"id":"rev-1","number":1,"imageReference":"image@sha256:abc","isCurrent":false,"catalogTemplateId":"personal-site","catalogTemplateVersion":"0.9.0"}],
            "operations":[],"activeOperation":$operation}""")
        assertTrue(snapshot.operations.isEmpty())
        assertEquals("pulling", snapshot.activeOperation!!.stage)
        assertEquals("d3708cc7-3e7e-42ad-b498-11466a48af23", snapshot.activeOperation.applicationId)
        assertNull(snapshot.activeOperation.progress)
        assertTrue(snapshot.activeOperation.cancellable)
        assertNotNull(snapshot.activeOperation.createdAtMillis)
        assertFalse(snapshot.revisions.single().isCurrent)
        assertEquals("0.9.0", snapshot.revisions.single().catalogTemplateVersion)
    }

    @Test fun `runtime missing and runtime available are authoritative booleans`() {
        val missing = ApplicationDeploymentWire.runtime("""{"isAvailable":false,"problemCode":"docker.not_installed","serverVersion":null,"operatingSystem":null,"architecture":null}""")
        assertFalse(missing.isAvailable)
        assertEquals("docker.not_installed", missing.problemCode)
        assertNull(missing.serverVersion)
        assertTrue(ApplicationDeploymentWire.runtime("""{"isAvailable":true,"problemCode":"","serverVersion":"28","operatingSystem":"linux","architecture":"amd64"}""").isAvailable)
        assertThrows(Exception::class.java) { ApplicationDeploymentWire.runtime("""{"problemCode":""}""") }
    }

    @Test fun `templates preserve server defaults rather than inventing Android defaults`() {
        val template = ApplicationDeploymentWire.templates("""[{"sourceKind":"pythonProject","templateVersion":"1.0",
            "displayName":"Python project","defaultBaseImage":"python:3.13-slim","supportedPlatforms":["linux/amd64"],
            "requiresArchive":true,"requiresImageReference":false,"supportsSelfContained":false,"defaultContainerPort":8000}]""").single()
        assertEquals("pythonProject", template.sourceKind)
        assertEquals("python:3.13-slim", template.defaultBaseImage)
        assertTrue(template.requiresArchive)
        assertEquals(8000, template.defaultContainerPort)
    }

    @Test fun `catalogue keeps a server version and never gives a secret field a stored value`() {
        val template = ApplicationDeploymentWire.catalog("""[{"schemaVersion":"2","id":"file-service","version":"1.0.0",
            "publisher":"RelaxKonOS","source":"built-in","trusted":true,"purpose":"File service","description":"Files",
            "supportedPlatforms":["linux/amd64"],"requiredCapabilities":["server.application-deployments"],
            "minimumResources":{"cpuCores":1,"memoryBytes":536870912,"pidsLimit":512},
            "fields":[{"id":"adminPassword","type":"secret","required":true,"defaultValue":null,"options":[],"labels":{"en":"Password","zh":"密码","ja":"パスワード"},"help":null}],
            "volumes":[{"name":"database","containerPath":"/database","readOnly":false}],"containerPort":80,"accessPath":"/","maintenanceNotes":"Keep data","withdrawn":false}]""").single()
        assertEquals("2", template.schemaVersion)
        assertEquals("1.0.0", template.version)
        assertTrue(template.trusted)
        assertEquals(listOf("linux/amd64"), template.supportedPlatforms)
        assertEquals(536870912L, template.minimumResources.memoryBytes)
        assertEquals("secret", template.fields.single().type)
        assertNull(template.fields.single().defaultValue)
    }

    @Test fun `catalogue blocks unverified schemas fields capabilities and incompatible platforms locally`() {
        val template = ApplicationDeploymentWire.catalog("""[{"schemaVersion":"1","id":"example","version":"2.0.0",
            "publisher":"Example","source":"remote","trusted":false,"purpose":"Example","description":"Example",
            "supportedPlatforms":["linux/arm64"],"requiredCapabilities":["server.application-deployments"],
            "minimumResources":{"cpuCores":1,"memoryBytes":536870912,"pidsLimit":512},
            "fields":[{"id":"mode","type":"enum","required":true,"defaultValue":"unsafe","options":["safe"],"labels":{"en":"Mode","zh":"模式","ja":"モード"},"help":null}],
            "volumes":[],"containerPort":80,"accessPath":"/","maintenanceNotes":"Keep data","withdrawn":false}]""").single()
        val result = template.compatibility(
            capabilities = setOf("server.application-deployments"),
            runtime = DeploymentRuntime(true, "", "28", "linux", "x86_64"),
        )
        assertFalse(result.canInstall)
        assertTrue(CatalogInstallBlocker.UnsupportedSchema in result.blockers)
        assertTrue(CatalogInstallBlocker.UntrustedSource in result.blockers)
        assertTrue(CatalogInstallBlocker.UnsupportedPlatform in result.blockers)
        assertTrue(CatalogInstallBlocker.InvalidField in result.blockers)
    }

    @Test fun `catalogue accepts a trusted known schema on a normalized platform`() {
        val template = ApplicationDeploymentWire.catalog("""[{"schemaVersion":"2","id":"example","version":"1.0.0",
            "publisher":"Example","source":"built-in","trusted":true,"purpose":"Example","description":"Example",
            "supportedPlatforms":["linux/arm64"],"requiredCapabilities":["server.application-deployments"],
            "minimumResources":{"cpuCores":1,"memoryBytes":536870912,"pidsLimit":512},
            "fields":[{"id":"mode","type":"enum","required":true,"defaultValue":"safe","options":["safe"],"labels":{"en":"Mode","zh":"模式","ja":"モード"},"help":null}],
            "volumes":[],"containerPort":80,"accessPath":"/","maintenanceNotes":"Keep data","withdrawn":false}]""").single()
        assertTrue(template.compatibility(setOf("server.application-deployments"),
            DeploymentRuntime(true, "", "28", "linux", "aarch64")).canInstall)
    }

    @Test fun `logs retain only bounded server output`() {
        val logs = ApplicationDeploymentWire.logs("""{"applicationId":"d3708cc7-3e7e-42ad-b498-11466a48af23","revisionId":"34561902-8b7b-4305-966a-458a0ef79881","containerId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","lines":["first","second"],"truncated":true}""")
        assertEquals(listOf("first", "second"), logs.lines)
        assertTrue(logs.truncated)
        assertThrows(Exception::class.java) { ApplicationDeploymentWire.logs("""{"lines":[],"truncated":false}""") }
        val valid = """{"applicationId":"d3708cc7-3e7e-42ad-b498-11466a48af23","revisionId":"34561902-8b7b-4305-966a-458a0ef79881","containerId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","lines":["one"],"truncated":false}"""
        for (bad in listOf(JSONObject(valid).put("containerId", "short"),
            JSONObject(valid).put("revisionId", JSONObject.NULL), JSONObject(valid).put("applicationId", "wrong"),
            JSONObject(valid).put("lines", org.json.JSONArray().put("x".repeat(513))),
            JSONObject(valid).put("lines", org.json.JSONArray().put(2)))) {
            assertThrows(Exception::class.java) { ApplicationDeploymentWire.logs(bad.toString()) }
        }
    }
}
