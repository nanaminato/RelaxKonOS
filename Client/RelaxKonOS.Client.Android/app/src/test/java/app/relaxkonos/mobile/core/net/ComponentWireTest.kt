package app.relaxkonos.mobile.core.net

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ComponentWireTest {
    @Test
    fun `shared partial package keeps independent decisions`() {
        val wire = requireNotNull(javaClass.getResourceAsStream("/partial-package.json")).bufferedReader().use { it.readText() }
        val view = ComponentWire.stateView(wire, "git")
        assertEquals("partial", view.outcome)
        assertFalse(view.canEnter("update"))
        assertTrue(view.canEnter("uninstall"))
        assertFalse(view.canEnter("register"))
    }

    @Test
    fun `shared invalid states cannot expose actions`() {
        fun resource(name: String) = requireNotNull(javaClass.getResourceAsStream("/$name"))
            .bufferedReader().use { it.readText().replace("\r\n", "\n") }
        val wire = resource("partial-package.json")
        val cases = org.json.JSONArray(resource("invalid-state-cases.json"))
        assertTrue(cases.length() > 0)
        repeat(cases.length()) { index ->
            val case = cases.getJSONObject(index)
            val id = case.getString("id")
            val body = wire.replace(case.getString("find"), case.getString("replace"))
            assertTrue(id, body != wire)
            org.json.JSONObject(body)
            val error = runCatching { ComponentWire.stateView(body, "git") }.exceptionOrNull()
            assertTrue(id, error is IllegalArgumentException || error is org.json.JSONException)
        }
    }

    private val complete = """"operationStatus":"none","observation":{"outcome":"complete","observedAtUtc":"2026-12-13T00:00:00Z","sources":[{"sourceId":"fixture","status":"succeeded","issues":[]}]},"actions":[]"""
    private val unavailable = """"operationStatus":"none","observation":{"outcome":"unavailable","observedAtUtc":"2026-12-13T00:00:00Z","sources":[{"sourceId":"fixture","status":"failed","issues":[{"sourceId":"fixture","code":"observation.timeout","retryable":true}]}]},"actions":[]"""
    private val unsupported = unavailable.replace("unavailable", "unsupported").replace("failed", "unsupported")

    @Test
    fun `rejects missing observation and false completeness`() {
        val body = """{"componentId":"docker","state":null,"modes":[],"problems":[]}"""
        assertTrue(runCatching { ComponentWire.stateView(body, "docker") }.isFailure)
        assertTrue(runCatching { ComponentWire.stateView(body.replaceFirst("{", "{${unavailable.replace("unavailable", "complete")},"), "docker") }.isFailure)
    }
    @Test
    fun `actions are scoped to their declared mode and duplicates are refused`() {
        val decision = """{"mode":"systemPackage","decision":{"action":"update","availability":"requiresConfirmation","reasonCode":"observation.confirmationRequired"}}"""
        fun parse(actions: String) = ComponentWire.stateView(
            """{${complete.replace("\"actions\":[]", "\"actions\":[$actions]")},"componentId":"nginx",
                "state":{"componentId":"nginx","hostId":"host","revision":4,"ownership":"managed",
                "mode":"systemPackage","target":{"os":"linux","architecture":"x64","serviceHost":"systemd"},
                "recoveryRequired":false},"modes":[{"mode":"systemPackage","platform":"linux","available":true}],
                "problems":[]}""", "nginx")
        assertTrue(parse(decision).canEnter("update"))
        assertFalse(parse(decision).canEnter("uninstall"))
        assertTrue(runCatching { parse("$decision,$decision") }.isFailure)
        assertTrue(runCatching { parse(decision.replace("systemPackage", "nativeInstaller")) }.isFailure)
        assertTrue(runCatching { parse(decision.replace("reasonCode", "missing")) }.isFailure)
    }

    @Test
    fun `parses a managed component state`() {
        val view = ComponentWire.stateView(
            """
            {$complete,"componentId":"nginx","state":{"componentId":"nginx","hostId":"host-1","revision":7,
            "ownership":"managed","mode":"systemPackage",
            "target":{"os":"linux","architecture":"x64","distribution":"debian","libc":"glibc",
            "installMode":"SystemPackage","serviceHost":"systemd"},
            "activeVersion":"1.24.0","recoveryRequired":false},
            "modes":[{"mode":"systemPackage","platform":"linux-x64","available":true,"problemCode":null}],
            "problems":[],"pendingOperationId":null}
            """.trimIndent(),
            "nginx",
        )
        assertEquals("nginx", view.componentId)
        assertEquals("managed", view.ownership)
        assertEquals("1.24.0", view.version)
        assertTrue(view.installed)
        assertFalse(view.recoveryRequired)
        assertFalse(view.unsupported)
        assertEquals("linux / x64 / systemd", view.state?.target)
        assertEquals(7L, view.state?.revision)
    }

    @Test
    fun `parses a verified external package and its version change`() {
        val view = ComponentWire.stateView(
            """
            {$complete,"componentId":"squid","state":{"componentId":"squid","hostId":"host-1","revision":8,
            "ownership":"external","mode":"systemPackage",
            "target":{"os":"linux","architecture":"x64","serviceHost":"systemd"},
            "activeVersion":"6.13-1","recoveryRequired":false},
            "modes":[{"mode":"systemPackage","platform":"linux","available":true,"problemCode":null}],
            "problems":[],"pendingOperationId":null,
            "installedPackage":{"packageName":"squid","version":"6.13-1","architecture":"amd64",
            "executableSha256":"${"a".repeat(64)}"},
            "externalPackageChange":true,"recordedPackageVersion":"6.12-1"}
            """.trimIndent(),
            "squid",
        )
        assertEquals("squid", view.installedPackage?.packageName)
        assertEquals("6.13-1", view.installedPackage?.version)
        assertEquals("amd64", view.installedPackage?.architecture)
        assertEquals("a".repeat(64), view.installedPackage?.executableSha256)
        assertTrue(view.externalPackageChange)
        assertEquals("6.12-1", view.recordedPackageVersion)
        assertEquals("external", view.ownership)
    }

    @Test
    fun `parses an unsupported component with its declared modes`() {
        val view = ComponentWire.stateView(
            """
            {$unsupported,"componentId":"samba","state":null,
            "modes":[{"mode":"systemPackage","platform":"windows-x64","available":false,
            "problemCode":"component.platform_unsupported"}],
            "problems":["component.platform_unsupported"],"pendingOperationId":null}
            """.trimIndent(),
            "samba",
        )
        assertNull(view.state)
        assertTrue(view.unsupported)
        assertFalse(view.installed)
        assertEquals(listOf("component.platform_unsupported"), view.problems)
    }

    @Test
    fun `a pending operation alone does not imply recovery`() {
        val view = ComponentWire.stateView(
            """
            {${unavailable.replace("\"none\"", "\"reviewRequired\"")},"componentId":"docker","state":null,"modes":[],"problems":[],
            "pendingOperationId":"11111111-1111-1111-1111-111111111111"}
            """.trimIndent(),
            "docker",
        )
        assertFalse(view.recoveryRequired)
        assertEquals("11111111-1111-1111-1111-111111111111", view.pendingOperationId)
    }

    @Test
    fun `rejects a response for another component`() {
        var failed = false
        try {
            ComponentWire.stateView(
                """{"componentId":"nginx","state":null,"modes":[],"problems":[],"pendingOperationId":null}""",
                "docker",
            )
        } catch (_: IllegalArgumentException) {
            failed = true
        }
        assertTrue(failed)
    }

    @Test
    fun `rejects an unknown ownership value`() {
        var failed = false
        try {
            ComponentWire.stateView(
                """
                {"componentId":"nginx","state":{"componentId":"nginx","hostId":"host-1","revision":1,
                "ownership":"borrowed","mode":"systemPackage",
                "target":{"os":"linux","architecture":"x64","serviceHost":"systemd"},
                "activeVersion":null,"recoveryRequired":false},
                "modes":[],"problems":[],"pendingOperationId":null}
                """.trimIndent(),
                "nginx",
            )
        } catch (_: IllegalArgumentException) {
            failed = true
        }
        assertTrue(failed)
    }

    @Test
    fun `parses the host pinned archive list`() {
        val view = ComponentWire.stateView(
            """
            {$complete,"componentId":"frpc","state":{"componentId":"frpc","hostId":"host-1","revision":9,
            "ownership":"absent","mode":"managedArchive",
            "target":{"os":"linux","architecture":"x64","serviceHost":"systemd"},
            "activeVersion":null,"recoveryRequired":false},
            "modes":[{"mode":"managedArchive","platform":"linux","available":true,"problemCode":null}],
            "problems":[],"pendingOperationId":null,
            "pinnedArchives":[{"releaseId":"rel-1","version":"v0.61.0","rid":"linux-x64",
            "sourceUri":"https://github.com/fatedier/frp/releases/download/v0.61.0/frp.tar.gz",
            "sha256":"${"a".repeat(64)}","format":"tar.gz","maximumBytes":1048576,
            "affectedComponents":["frpc","frps"]}],
            "pinRevision":42}
            """.trimIndent(),
            "frpc",
        )
        assertEquals(1, view.pinnedArchives.size)
        assertEquals("v0.61.0", view.pinnedArchives.single().version)
        assertEquals(42L, view.pinRevision)
        assertTrue(view.installed.not())
    }

    @Test
    fun `rejects a pinned archive that does not name this component`() {
        var failed = false
        try {
            ComponentWire.stateView(
                """
                {$unavailable,"componentId":"frpc","state":null,"modes":[],"problems":[],"pendingOperationId":null,
                "pinnedArchives":[{"releaseId":"rel-1","version":"v0.61.0","rid":"linux-x64",
                "sourceUri":"https://github.com/fatedier/frp/releases/download/v0.61.0/frp.tar.gz",
                "sha256":"${"a".repeat(64)}","format":"tar.gz","maximumBytes":1048576,
                "affectedComponents":["frps"]}],"pinRevision":42}
                """.trimIndent(),
                "frpc",
            )
        } catch (_: IllegalArgumentException) {
            failed = true
        }
        assertTrue(failed)
    }

    @Test
    fun `a pinned install names the host release and its pin revision`() {
        val state = ComponentState(
            componentId = "frpc", hostId = "host-1", revision = 9, ownership = "absent",
            mode = "managedArchive", target = "linux / x64 / systemd", activeVersion = null, recoveryRequired = false,
        )
        val pin = ComponentPinnedArchive(
            releaseId = "rel-1", version = "v0.61.0", rid = "linux-x64",
            sourceUri = "https://github.com/fatedier/frp/releases/download/v0.61.0/frp.tar.gz",
            sha256 = "a".repeat(64), format = "tar.gz", maximumBytes = 1048576,
            affectedComponents = listOf("frpc", "frps"),
        )
        val body = ComponentWire.planBody("frpc", ComponentChange.Install, state, true, "key", pin, 42)
            .toByteArray().toString(Charsets.UTF_8)
        assertTrue(body.contains("\"mode\":\"ManagedArchive\""))
        assertTrue(body.contains("\"sourceId\":\"host-pins\""))
        assertTrue(body.contains("\"expectedSourceRevision\":42"))
        assertTrue(body.contains("\"releaseId\":\"rel-1\""))
        assertTrue(body.contains("\"requestedVersion\":\"v0.61.0\""))
        assertTrue(body.contains("\"keepData\":true"))
    }

    @Test
    fun `a package install sends no pinned identity`() {
        val state = ComponentState(
            componentId = "docker", hostId = "host-1", revision = 3, ownership = "absent",
            mode = "systemPackage", target = "linux / x64 / systemd", activeVersion = null, recoveryRequired = false,
        )
        val body = ComponentWire.planBody("docker", ComponentChange.Install, state, true, "key")
            .toByteArray().toString(Charsets.UTF_8)
        assertTrue(body.contains("\"mode\":\"SystemPackage\""))
        assertFalse(body.contains("sourceId"))
        assertFalse(body.contains("releaseId"))
        assertTrue(body.contains("\"expectedSourceRevision\":0"))
    }
}
