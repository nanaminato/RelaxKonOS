package app.relaxkonos.mobile.ui.manage.database

import androidx.lifecycle.ViewModelStore
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.DatabaseRepository
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import kotlinx.coroutines.test.*
import org.junit.Assert.*
import org.junit.Before
import org.junit.After
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class DatabaseViewModelTest {
    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)
    private val store = ViewModelStore()
    private lateinit var model: DatabaseViewModel
    private val engine = DatabaseEngine.PostgreSql
    private val instance = DatabaseInstance(engine, "main", "nativeService", "running", "available", "ref", "credential", true)
    private val verified = DatabaseConnection(instance, "connection", "16")
    private var probes = 0
    private var reads = 0

    @Before fun setup() {
        Dispatchers.setMain(StandardTestDispatcher())
        model = DatabaseViewModel(session, DatabaseRepository(gateway, session))
        store.put("database", model)
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let {
            it.copy(server = it.server.copy(capabilities = setOf(ServerCapabilities.DATABASE), privilegedOperations = false))
        }) }
        gateway.onDatabaseInstances = {
            ApiResult.Success(DatabaseList("partial", if (it == engine) listOf(instance) else emptyList()))
        }
        gateway.onTestDatabase = { probes++; ApiResult.Success(DatabaseProbe("verified", verified)) }
        gateway.onDatabaseObjects = { reads++; ApiResult.Success(DatabaseList("complete", listOf(DatabaseObject("table", "t")))) }
    }

    @After fun cleanup() { store.clear(); Dispatchers.resetMain() }

    private suspend fun TestScope.enter(): SessionState.Active {
        session.login(ServerConnectionIdentityRules.direct("https://review.invalid"), "review-user", "test".toCharArray()) {}
        val owner = session.state.value as SessionState.Active
        model.refresh(owner, engine)
        advanceUntilIdle()
        model.select(instance)
        return owner
    }

    @Test fun probesAndReadsAreExplicitAndDoNotSurviveEngineSwitch() = runTest {
        val owner = enter()
        assertEquals(0, probes)
        model.test(instance)
        model.test(instance)
        advanceUntilIdle()
        assertEquals(1, probes)
        assertEquals(0, reads)
        model.read(verified)
        advanceUntilIdle()
        assertEquals("t", model.state.objects!!.rows.single().name)
        model.refresh(owner, DatabaseEngine.MySql)
        advanceUntilIdle()
        model.select(instance)
        model.test(instance)
        model.read(verified)
        advanceUntilIdle()
        assertNull(model.state.objects)
        assertNull(model.state.selected)
        assertNull(model.state.connection)
        assertEquals(1, probes)
        assertEquals(1, reads)
    }

    @Test fun accessRevocationClearsEverythingAndLogoutRejectsOldOwner() = runTest {
        val owner = enter()
        model.test(instance)
        advanceUntilIdle()
        gateway.onDatabaseObjects = { ApiResult.Problem(403, "forbidden", null) }
        model.read(verified)
        advanceUntilIdle()
        assertEquals(DatabaseState(owner, engine, error = DatabaseError.Denied), model.state)
        gateway.onLogout = { _, _, _ -> ApiResult.Success(Unit) }
        session.logout()
        advanceUntilIdle()
        model.refresh(owner, engine)
        advanceUntilIdle()
        assertEquals(DatabaseState(), model.state)
    }

    @Test fun leavingDetailsCancelsPendingProbe() = runTest {
        enter()
        gateway.onTestDatabase = { awaitCancellation() }
        model.test(instance)
        runCurrent()
        assertTrue(model.state.busy)
        model.select(null)
        advanceUntilIdle()
        assertFalse(model.state.busy)
        assertNull(model.state.connection)
    }
}
