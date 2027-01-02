package app.relaxkonos.mobile.ui.manage.guardian

import app.relaxkonos.mobile.core.net.guardianFixture
import androidx.lifecycle.ViewModelStore
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.GuardianRepository
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import kotlinx.coroutines.test.*
import org.junit.*
import org.junit.Assert.*

@OptIn(ExperimentalCoroutinesApi::class)
class GuardianViewModelTest {
    private val workload = GuardianWorkload("job", "Job", "running", "running", 10, 0, null, 0,
        "/bin/job", "/tmp", false, "review", null, null)
    private suspend fun TestScope.review(): GuardianActionReview {
        login(); runCurrent()
        gateway.onGuardianWorkloads = { ApiResult.Success(listOf(workload)) }
        model.load(owner); advanceUntilIdle(); model.select("job"); advanceUntilIdle()
        model.requestAction(owner, workload, "restart")
        return requireNotNull(model.actionReview)
    }
    @Test fun `stopped observation withdraws action and rejects old confirmation`() = runTest {
        val review = review(); model.stopObserving()
        assertNull(model.actionReview)
        model.confirmAction(review); advanceUntilIdle(); assertEquals(0, actions)
    }
    @Test fun `explicit refresh withdraws action and old confirmation cannot consume reopened review`() = runTest {
        val old = review(); model.load(owner); advanceUntilIdle()
        assertNull(model.actionReview)
        model.requestAction(owner, workload, "restart")
        val fresh = requireNotNull(model.actionReview)
        model.confirmAction(old); advanceUntilIdle(); assertEquals(0, actions)
        model.confirmAction(fresh); model.confirmAction(fresh); advanceUntilIdle(); assertEquals(1, actions)
    }
    @Test fun `background reads pause during review and changing selection withdraws it`() = runTest {
        val review = review()
        var reads = 0
        gateway.onGuardianStatus = { reads++; ApiResult.Success(GuardianStatus(true, true, "", "test")) }
        model.load(owner, reconcile = false); advanceUntilIdle()
        assertEquals(0, reads); assertSame(review, model.actionReview)
        model.select(null); model.confirmAction(review); advanceUntilIdle(); assertEquals(0, actions)
    }
    @Test fun `same account login rejects old action confirmation immediately`() = runTest {
        val review = review(); login()
        model.confirmAction(review); advanceUntilIdle(); assertEquals(0, actions)
        assertNull(model.actionReview)
    }
    @Test fun `old dismissal cannot withdraw reopened action review`() = runTest {
        val old = review()
        model.dismissAction(old)
        model.requestAction(owner, workload, "restart")
        val fresh = requireNotNull(model.actionReview)
        model.dismissAction(old)
        assertSame(fresh, model.actionReview)
        model.confirmAction(fresh); advanceUntilIdle(); assertEquals(1, actions)
    }
    @Test fun `stopped detail read cannot restore definition or logs`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        lateinit var reply: kotlin.coroutines.Continuation<ApiResult<List<GuardianLog>>>
        gateway.onGuardianLogs = { kotlin.coroutines.suspendCoroutine { reply = it } }
        model.select("job"); runCurrent()
        model.stopObserving()
        reply.resumeWith(Result.success(ApiResult.Success(emptyList())))
        advanceUntilIdle()
        assertNull(model.state.value.definition)
        assertTrue(model.state.value.logs.isEmpty())
        assertFalse(model.state.value.error)
    }
    @Test fun `stopping observation releases loading even when old read ignores cancellation`() = runTest {
        login(); runCurrent()
        lateinit var reply: kotlin.coroutines.Continuation<ApiResult<List<GuardianWorkload>>>
        gateway.onGuardianWorkloads = { kotlin.coroutines.suspendCoroutine { reply = it } }
        model.load(owner); runCurrent()
        assertTrue(model.state.value.loading)
        model.stopObserving(); runCurrent()
        assertFalse(model.state.value.loading)
        gateway.onGuardianWorkloads = { ApiResult.Success(emptyList()) }
        model.load(owner); runCurrent()
        reply.resumeWith(Result.success(ApiResult.Success(emptyList())))
        advanceUntilIdle()
        assertFalse(model.state.value.loading)
        assertFalse(model.state.value.stale)
        assertFalse(model.state.value.error)
    }
    private val gateway = FakeGateway()
    @Test fun `unexpected status exception revokes facts and permits explicit recovery`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        gateway.onGuardianStatus = { error("private status failure") }
        model.load(owner); advanceUntilIdle()
        assertNull(model.state.value.status); assertTrue(model.state.value.stale)
        assertTrue(model.state.value.error); assertFalse(model.state.value.loading)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(0, actions)
        gateway.onGuardianStatus = { ApiResult.Success(GuardianStatus(true, true, "", "test")) }
        model.load(owner); advanceUntilIdle(); assertFalse(model.state.value.stale)
    }
    @Test fun `unexpected detail exception revokes mutation permission`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        gateway.onGuardianLogs = { error("private logs failure") }
        model.select("job"); advanceUntilIdle()
        assertEquals(definition, model.state.value.definition); assertTrue(model.state.value.stale)
        assertTrue(model.state.value.error)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(0, actions)
    }
    @Test fun `unexpected editor exception retains draft and releases loading`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        model.beginEdit(definition, false)
        val draft = requireNotNull(model.editing)
        gateway.onGuardianDefinition = { error("private editor failure") }
        model.readEditor(); advanceUntilIdle()
        assertSame(draft, model.editing); assertTrue(model.state.value.stale)
        assertTrue(model.state.value.error); assertFalse(model.state.value.loading)
    }
    @Test fun `unexpected action exception blocks replay until explicit reconciliation`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        gateway.onGuardianAction = { _, _ -> actions++; error("private action failure") }
        model.act("job", "restart"); advanceUntilIdle()
        assertTrue(model.state.value.unknown); assertTrue(model.state.value.error)
        assertFalse(model.state.value.loading)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(1, actions)
        model.load(owner); advanceUntilIdle(); assertFalse(model.state.value.unknown)
    }
    private val session = AuthSession(gateway)
    private val store = ViewModelStore()
    private lateinit var model: GuardianViewModel
    private lateinit var owner: SessionState.Active
    private val definition = GuardianDefinition("job", "Job", "/bin/job", emptyList(), "/tmp", false, 15, 3, null, "review", "uid:1000")
    private var actions = 0
    @Test fun `encrypted file has a hard read limit and cannot be empty`() {
        val full = guardianFixture().decodeToString().padEnd(GuardianBackupLimit).encodeToByteArray()
        assertArrayEquals(full, readGuardianFile(full.inputStream()))
        assertThrows(IllegalArgumentException::class.java) { readGuardianFile((full + 1.toByte()).inputStream()) }
        assertThrows(IllegalArgumentException::class.java) { readGuardianFile(byteArrayOf().inputStream()) }
    }
    @Test fun `picker result requires the same observed workload and a running Guardian`() = runTest {
        val pending = review()
        assertFalse(model.canTransfer(owner, workload))
        model.dismissAction(pending)
        assertTrue(model.canTransfer(owner, workload))
        assertFalse(model.canTransfer(owner))
        var restores = 0
        gateway.onGuardianRestore = { restores++; ApiResult.Success("job") }
        model.restore(owner, byteArrayOf(1)); advanceUntilIdle()
        assertEquals(0, restores)
        val changed = workload.copy(name = "Changed")
        gateway.onGuardianWorkloads = { ApiResult.Success(listOf(changed)) }
        model.load(owner); advanceUntilIdle()
        assertFalse(model.canTransfer(owner, workload))
        assertTrue(model.canTransfer(owner, changed))
        model.select(null); advanceUntilIdle()
        assertTrue(model.canTransfer(owner))
        gateway.onGuardianStatus = { ApiResult.Success(GuardianStatus(false, false, "", "offline")) }
        model.load(owner); advanceUntilIdle()
        assertFalse(model.canTransfer(owner))
        model.restore(owner, byteArrayOf(1)); advanceUntilIdle()
        assertEquals(0, restores)
    }

    @Test fun `restore requires stopped readback and never repeats an uncertain submission`() = runTest {
        login(); runCurrent()
        var count = 0
        gateway.onGuardianWorkloads = { ApiResult.Success(listOf(workload)) }
        gateway.onGuardianRestore = { count++; ApiResult.Success("job") }
        gateway.onGuardianBackup = { ApiResult.Success(guardianFixture()) }
        model.load(owner); advanceUntilIdle()
        model.select("job"); advanceUntilIdle()
        val data = requireNotNull(model.backup(owner, workload))
        model.select(null)
        model.restore(owner, data)
        model.restore(owner, data)
        advanceUntilIdle()
        assertTrue(model.state.value.unknown)
        model.restore(owner, data); advanceUntilIdle()
        assertEquals(1, count)
        gateway.onGuardianWorkloads = { ApiResult.Success(listOf(workload.copy(desiredState = "Stopped", actualState = "Stopped", processId = null))) }
        model.load(owner); advanceUntilIdle()
        model.restore(owner, data); advanceUntilIdle()
        assertEquals(2, count)
        assertFalse(model.state.value.unknown || model.state.value.error)
        val old = owner
        login(); runCurrent()
        model.load(owner); advanceUntilIdle()
        model.restore(old, data); advanceUntilIdle()
        assertEquals(2, count)
    }
    @Test fun observerCanInspectButCannotStartActionOrTransfer() = runTest {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().copy(controller = false)) }
        login(); runCurrent()
        gateway.onGuardianWorkloads = { ApiResult.Success(listOf(workload)) }
        model.load(owner); advanceUntilIdle()
        assertFalse(model.canTransfer(owner))
        model.select(workload.id); advanceUntilIdle()
        assertEquals(definition, model.state.value.definition)
        assertFalse(model.canTransfer(owner, workload))
        model.beginEdit(definition, false)
        model.requestAction(owner, workload, "restart")
        model.act(workload.id, "restart"); advanceUntilIdle()
        assertNull(model.editing)
        assertNull(model.actionReview)
        assertEquals(0, actions)
    }
    @Before fun setup() {
        Dispatchers.setMain(StandardTestDispatcher())
        model = GuardianViewModel(session, GuardianRepository(gateway, session))
        store.put("guardian", model)
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().copy(controller = true)) }
        gateway.onGuardianStatus = { ApiResult.Success(GuardianStatus(true, true, "", "test")) }
        gateway.onGuardianWorkloads = { ApiResult.Success(emptyList()) }
        gateway.onGuardianDefinition = { ApiResult.Success(GuardianDefinitionResult(true, "", definition)) }
        gateway.onGuardianLogs = { ApiResult.Success(emptyList()) }
        gateway.onGuardianAction = { _, _ -> actions++; throw CancellationException("private action detail") }
    }
    @After fun cleanup() { store.clear(); Dispatchers.resetMain() }
    private suspend fun login() {
        session.login(ServerConnectionIdentityRules.direct("https://guardian-review.invalid"), "review", "test".toCharArray()) {}
        owner = session.state.value as SessionState.Active
    }
    @Test fun `cancelled read revokes facts and explicit refresh restores them`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        assertFalse(model.state.value.stale)
        gateway.onGuardianStatus = { throw CancellationException("private read detail") }
        model.load(owner); advanceUntilIdle()
        assertNull(model.state.value.status); assertTrue(model.state.value.stale)
        assertTrue(model.state.value.error); assertFalse(model.state.value.loading)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(0, actions)
        gateway.onGuardianStatus = { ApiResult.Success(GuardianStatus(true, true, "", "test")) }
        model.load(owner); advanceUntilIdle(); assertFalse(model.state.value.stale)
    }
    @Test fun `cancelled mutation remains unknown and cannot repeat before reconciliation`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        model.act("job", "restart"); advanceUntilIdle()
        assertTrue(model.state.value.unknown); assertTrue(model.state.value.error); assertFalse(model.state.value.loading)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(1, actions)
        model.load(owner); advanceUntilIdle(); assertFalse(model.state.value.unknown)
    }
    @Test fun `cancelled editor read retains draft and revokes old facts`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        model.beginEdit(definition, false)
        val draft = model.editing
        gateway.onGuardianDefinition = { throw CancellationException("private definition detail") }
        model.readEditor(); advanceUntilIdle()
        assertSame(draft, model.editing); assertTrue(model.state.value.stale); assertTrue(model.state.value.error)
        assertFalse(model.state.value.loading)
    }
    @Test fun `stale editor blocks repository save and clears supplied approval`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        model.beginEdit(definition, false)
        val draft = requireNotNull(model.editing)
        gateway.onGuardianDefinition = { throw CancellationException("private definition detail") }
        model.readEditor(); advanceUntilIdle()
        var reads = 0
        gateway.onGuardianDefinition = { reads++; ApiResult.Success(GuardianDefinitionResult(true, "", definition)) }
        val password = "test approval".toCharArray()
        model.save(draft, definition, GuardianApproval("root", password)); advanceUntilIdle()
        assertEquals(0, reads); assertSame(draft, model.editing)
        assertTrue(password.all { it == '\u0000' })
    }
    @Test fun `failed editor read revokes baseline until successful reread`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        model.beginEdit(definition, false)
        gateway.onGuardianDefinition = { ApiResult.Transport(null) }
        model.readEditor(); advanceUntilIdle()
        assertTrue(model.state.value.stale)
        gateway.onGuardianDefinition = { ApiResult.Success(GuardianDefinitionResult(true, "", definition)) }
        model.readEditor(); advanceUntilIdle()
        assertFalse(model.state.value.stale); assertFalse(model.state.value.error)
    }
    @Test fun `switching selection does not let cancelled old read revoke new facts`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        val pending = CompletableDeferred<ApiResult<GuardianDefinitionResult>>()
        var reads = 0
        gateway.onGuardianDefinition = { id -> if (++reads == 1) pending.await()
            else ApiResult.Success(GuardianDefinitionResult(true, "", definition.copy(id = id))) }
        model.select("job"); runCurrent()
        model.select("other"); model.select("job"); advanceUntilIdle()
        assertEquals("job", model.state.value.definition?.id)
        assertFalse(model.state.value.stale); assertFalse(model.state.value.error)
    }
    @Test fun `failed detail read revokes mutation permission and retains problem code`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        gateway.onGuardianDefinition = { ApiResult.Problem(503, "guardian.agent_unavailable", null) }
        model.select("job"); advanceUntilIdle()
        assertTrue(model.state.value.stale)
        assertEquals("guardian.agent_unavailable", model.state.value.problemCode)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(0, actions)
    }
    @Test fun `failed log read revokes mutation permission and retains problem code`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        gateway.onGuardianLogs = { ApiResult.Problem(503, "guardian.agent_unavailable", null) }
        model.select("job"); advanceUntilIdle()
        assertTrue(model.state.value.stale)
        assertEquals("guardian.agent_unavailable", model.state.value.problemCode)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(0, actions)
    }
    @Test fun `background polling preserves failed detail gate until explicit refresh`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        gateway.onGuardianDefinition = { ApiResult.Problem(503, "guardian.agent_unavailable", null) }
        model.select("job"); advanceUntilIdle()
        model.load(owner, reconcile = false); advanceUntilIdle()
        assertTrue(model.state.value.stale); assertTrue(model.state.value.error)
        assertEquals("guardian.agent_unavailable", model.state.value.problemCode)
        model.act("job", "restart"); advanceUntilIdle(); assertEquals(0, actions)
        model.load(owner); advanceUntilIdle()
        assertFalse(model.state.value.stale); assertFalse(model.state.value.error)
    }
    @Test fun `background polling preserves rejected action feedback until explicit refresh`() = runTest {
        login(); runCurrent(); model.load(owner); advanceUntilIdle()
        gateway.onGuardianAction = { _, _ -> actions++; ApiResult.Problem(403, "guardian.agent_permission_denied", null) }
        model.act("job", "restart"); advanceUntilIdle()
        model.load(owner, reconcile = false); advanceUntilIdle()
        assertTrue(model.state.value.error)
        assertEquals("guardian.agent_permission_denied", model.state.value.problemCode)
        assertEquals(1, actions)
        model.load(owner); advanceUntilIdle()
        assertFalse(model.state.value.error); assertNull(model.state.value.problemCode)
    }
    @Test fun `observation initializes facts before starting background polling`() = runTest {
        login(); runCurrent()
        gateway.onGuardianStatus = { delay(100); ApiResult.Success(GuardianStatus(true, true, "", "test")) }
        try {
            model.observe(owner, true); runCurrent()
            model.load(owner)
            advanceTimeBy(101); runCurrent()
            assertFalse(model.state.value.loading); assertFalse(model.state.value.stale)
        } finally { model.stopObserving(); runCurrent() }
    }
}
