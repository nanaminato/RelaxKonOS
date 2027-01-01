package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class EventAlertRepositoryTest {
    private val gateway = FakeGateway(); private val session = AuthSession(gateway)
    private val repository = EventAlertRepository(gateway, session) { error("Unexpected critical suppression") }
    private fun alert(id: String = "selected") = OperationalAlert(1, id, "deployment.operation_failed", "error", "open", "deployment.failed", 1, 1,
        "applicationDeployment", "app", null, 0, "event", null, null, null)
    @Test fun `critical review matches the server UTF8 digest and the actual whole second deadline`() {
        val row = alert("00112233-4455-6677-8899-aabbccddeeff").copy(version = 7, severity = "critical")
        assertEquals("event-alerts:suppress:5B1A9C0B41B3F057B76542C624118B05045D1DBB94BD4559233E01BFA94ACC84",
            suppressionTarget(row, "计划维护", 2000000000999L))
    }
    @Test fun `critical suppression rechecks the selected revision after elevation and never writes on rejection`() = runTest {
        val owner = signIn()
        val original = alert("00112233-4455-6677-8899-aabbccddeeff").copy(severity = "critical")
        var current = original
        val expiry = System.currentTimeMillis() + 600000
        var reviews = 0
        var writes = 0
        val reviewed = EventAlertRepository(gateway, session) { target ->
            assertEquals(suppressionTarget(original, "maintenance", expiry), target)
            reviews++
            if (reviews == 1) ElevationOutcome.Cancelled else {
                if (reviews == 2) current = original.copy(version = 2)
                ElevationOutcome.Granted(null)
            }
        }
        gateway.onAlertDetail = { ApiResult.Success(detail(current)) }
        gateway.onMutateAlert = { _, _, _, _, _ ->
            writes++
            current = current.copy(version = 2, status = "suppressed")
            ApiResult.Success(current)
        }
        suspend fun suppress() = reviewed.mutate(owner, original, AlertMutation.Suppress, "maintenance", expiry)
        assertEquals(403, (suppress().result as ApiResult.Problem).status)
        assertEquals(409, (suppress().result as ApiResult.Problem).status)
        assertEquals(0, writes)
        current = original
        assertTrue(suppress().result is ApiResult.Success)
        assertEquals(1, writes)
        assertEquals(3, reviews)
    }
    @Test fun `Docker API timeout can be resolved while open`() {
        for (type in listOf("docker.api_timeout", "docker.inventory_timeout", "docker.ping_timeout", "docker.version_timeout", "docker.network_inspect_timeout",
        "docker.container_list_timeout", "docker.image_list_timeout", "docker.network_list_timeout", "docker.volume_list_timeout",
        "docker.container_inspect_timeout", "docker.container_stats_timeout", "docker.container_logs_timeout", "docker.image_inspect_timeout", "docker.target_network_inspect_timeout", "docker.volume_inspect_timeout")) {
            val timeout = alert().copy(type = type)
            assertTrue(canMutateAlert(timeout, AlertMutation.Resolve))
            assertFalse(canMutateAlert(timeout.copy(status = "resolved"), AlertMutation.Resolve))
        }
    }

    private suspend fun signIn(): SessionState.Active {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), "alice", "pw".toCharArray()) {}
        return session.state.value as SessionState.Active
    }
    private fun detail(alert: OperationalAlert) = OperationalAlertDetail(alert, emptyList(), emptyList())
    @Test fun `unexpected read exception returns safe transport and permits retry`() = runTest {
        val owner = signIn()
        gateway.onAlertDetail = { throw IllegalStateException("private read detail") }
        assertEquals(ApiResult.Transport(null), repository.detail(owner, "selected"))
        gateway.onAlertDetail = { ApiResult.Success(detail(alert())) }
        assertTrue(repository.detail(owner, "selected") is ApiResult.Success)
    }
    @Test fun `unexpected preflight exception does not dispatch or mark unknown`() = runTest {
        val owner = signIn(); var writes = 0
        gateway.onAlertDetail = { throw IllegalStateException("private preflight detail") }
        gateway.onMutateAlert = { _, _, _, _, _ -> writes++; ApiResult.Transport(null) }
        val outcome = repository.mutate(owner, alert(), AlertMutation.Acknowledge)
        assertEquals(ApiResult.Transport(null), outcome.result)
        assertFalse(outcome.mayHaveApplied); assertFalse(repository.hasUnknown(owner, "selected")); assertEquals(0, writes)
    }
    @Test fun `unexpected send exception retains unknown without replay and can reconcile`() = runTest {
        val owner = signIn(); var current = alert(); var writes = 0
        gateway.onAlertDetail = { ApiResult.Success(detail(current)) }
        gateway.onMutateAlert = { _, _, _, _, _ -> writes++; throw IllegalStateException("private send detail") }
        val outcome = repository.mutate(owner, alert(), AlertMutation.Acknowledge)
        assertEquals(ApiResult.Transport(null), outcome.result); assertTrue(outcome.mayHaveApplied)
        assertTrue(repository.hasUnknown(owner, "selected"))
        repository.mutate(owner, alert(), AlertMutation.Acknowledge); assertEquals(1, writes)
        current = current.copy(version = current.version + 1, status = "acknowledged")
        assertTrue(repository.reconcile(owner, "selected") is ApiResult.Success)
        assertFalse(repository.hasUnknown(owner, "selected")); assertEquals(1, writes)
    }
    @Test fun `detail for another alert cannot supply selected remediation`() = runTest {
        val owner = signIn(); gateway.onAlertDetail = { ApiResult.Success(detail(alert("other"))) }
        assertTrue(repository.detail(owner, "selected") is ApiResult.Transport)
    }
    @Test fun `confirmed acknowledgement verifies exact readback`() = runTest {
        val owner = signIn(); var current = alert(); var writes = 0
        gateway.onAlertDetail = { ApiResult.Success(detail(current)) }
        gateway.onMutateAlert = { id, version, action, note, expiry ->
            assertEquals(current.version, version)
            assertEquals("selected", id); assertEquals(AlertMutation.Acknowledge, action); assertEquals("checked", note); assertNull(expiry)
            writes++; current = current.copy(version = current.version + 1, status = "acknowledged"); ApiResult.Success(current)
        }
        val outcome = repository.mutate(owner, alert(), AlertMutation.Acknowledge, "checked")
        assertTrue(outcome.result is ApiResult.Success); assertFalse(outcome.mayHaveApplied); assertEquals(1, writes)
    }
    @Test fun `changed baseline and source owned resolution do not dispatch`() = runTest {
        val owner = signIn(); gateway.onAlertDetail = { ApiResult.Success(detail(alert().copy(occurrenceCount = 2))) }
        val stale = repository.mutate(owner, alert(), AlertMutation.Acknowledge)
        assertEquals(409, (stale.result as ApiResult.Problem).status)
        val automatic = repository.mutate(owner, alert().copy(type = "certificate.expiring_soon"), AlertMutation.Resolve, "done")
        assertEquals(400, (automatic.result as ApiResult.Problem).status)
    }
    @Test fun `lost receipt blocks replay and unchanged reconciliation does not clear gate`() = runTest {
        val owner = signIn(); var current = alert(); var writes = 0
        gateway.onAlertDetail = { ApiResult.Success(detail(current)) }
        gateway.onMutateAlert = { _, _, _, _, _ -> writes++; ApiResult.Transport(null) }
        assertTrue(repository.mutate(owner, alert(), AlertMutation.Acknowledge).mayHaveApplied)
        repository.reconcile(owner, "selected"); assertTrue(repository.hasUnknown(owner, "selected"))
        repository.mutate(owner, alert(), AlertMutation.Acknowledge); assertEquals(1, writes)
        current = current.copy(version = current.version + 1, status = "acknowledged")
        repository.reconcile(owner, "selected"); assertFalse(repository.hasUnknown(owner, "selected"))
    }
    @Test fun `unknown write cannot commit after recovery advances the version`() = runTest {
        val owner = signIn()
        var current = alert()
        gateway.onAlertDetail = { ApiResult.Success(detail(current)) }
        gateway.onMutateAlert = { _, _, _, _, _ -> ApiResult.Transport(null) }
        assertTrue(repository.mutate(owner, current, AlertMutation.Acknowledge).mayHaveApplied)
        current = current.copy(status = "acknowledged")
        repository.reconcile(owner, current.id)
        assertTrue(repository.hasUnknown(owner, current.id))
        current = current.copy(status = "resolved", version = 3)
        repository.reconcile(owner, current.id)
        assertFalse(repository.hasUnknown(owner, current.id))
    }
    @Test fun `wrong receipt cannot replace another alert and locks writes`() = runTest {
        val owner = signIn(); gateway.onAlertDetail = { ApiResult.Success(detail(alert())) }
        gateway.onMutateAlert = { _, _, _, _, _ -> ApiResult.Success(alert("other").copy(status = "acknowledged")) }
        val result = repository.mutate(owner, alert(), AlertMutation.Acknowledge)
        assertTrue(result.result is ApiResult.Transport); assertTrue(result.mayHaveApplied)
    }
    @Test fun `cancellation after dispatch retains uncertainty`() = runTest {
        val owner = signIn(); gateway.onAlertDetail = { ApiResult.Success(detail(alert())) }
        gateway.onMutateAlert = { _, _, _, _, _ -> throw CancellationException("Left page") }
        try { repository.mutate(owner, alert(), AlertMutation.Acknowledge); fail("Expected cancellation") } catch (_: CancellationException) { }
        assertTrue(repository.hasUnknown(owner, "selected"))
    }
    @Test fun `suppression requires a future expiry and nonblank bounded reason`() = runTest {
        val owner = signIn()
        listOf("", "x".repeat(513)).forEach { reason ->
            assertEquals(400, (repository.mutate(owner, alert(), AlertMutation.Suppress, reason, System.currentTimeMillis() + 600_000).result as ApiResult.Problem).status)
        }
        assertEquals(400, (repository.mutate(owner, alert(), AlertMutation.Suppress, "maintenance", System.currentTimeMillis()).result as ApiResult.Problem).status)
    }
}
