package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class ElevationCoordinatorTest {
    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)

    private suspend fun login(): SessionState.Active {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(ServerConnectionIdentityRules.direct("https://test.invalid"), "user", charArrayOf('x')) {}
        return session.state.value as SessionState.Active
    }

    private fun TestScope.ask(coordinator: ElevationCoordinator, owner: SessionState.Active, target: String = "/a") =
        async(start = CoroutineStart.UNDISPATCHED) { coordinator.request(owner, "read", target, null) }

    @Test fun callerCancellationWithdrawsPrompt() = runTest {
        val coordinator = ElevationCoordinator(session, backgroundScope)
        val first = ask(coordinator, login())
        assertNotNull(coordinator.request.value)
        first.cancelAndJoin()
        assertNull(coordinator.request.value)
    }

    @Test fun concurrentRequestCannotReplaceDialog() = runTest {
        val coordinator = ElevationCoordinator(session, backgroundScope)
        val owner = login()
        val first = ask(coordinator, owner)
        val prompt = requireNotNull(coordinator.request.value)
        val second = ask(coordinator, owner, "/b")
        assertSame(prompt, coordinator.request.value)
        assertTrue(second.isCompleted)
        assertNull(second.await())
        coordinator.cancel(prompt)
        assertNull(first.await())
        assertNull(coordinator.request.value)
    }

    @Test fun identicalRetryRejectsStaleAnswerAndCancel() = runTest {
        val coordinator = ElevationCoordinator(session, backgroundScope)
        val owner = login()
        val first = ask(coordinator, owner)
        val old = requireNotNull(coordinator.request.value)
        first.cancelAndJoin()
        val second = ask(coordinator, owner)
        val prompt = requireNotNull(coordinator.request.value)
        assertNotEquals(old, prompt)
        val late = ElevationAnswer("old", charArrayOf('x'))
        coordinator.supply(old, late)
        coordinator.cancel(old)
        assertEquals('\u0000', late.password.single())
        assertSame(prompt, coordinator.request.value)
        val expected = ElevationAnswer("new", charArrayOf('y'))
        coordinator.supply(prompt, expected)
        assertSame(expected, second.await())
        assertEquals('y', expected.password.single())
        assertNull(coordinator.request.value)
    }

    @Test fun newLoginDoesNotWaitForCollectorOrInheritOldPrompt() = runTest {
        val coordinator = ElevationCoordinator(session, backgroundScope)
        val owner = login()
        val first = ask(coordinator, owner)
        val old = requireNotNull(coordinator.request.value)
        val replacement = login()
        val second = ask(coordinator, replacement)
        val current = requireNotNull(coordinator.request.value)
        assertSame(replacement, current.owner)
        val late = ElevationAnswer("old", charArrayOf('x'))
        coordinator.supply(old, late)
        assertNull(first.await())
        assertEquals('\u0000', late.password.single())
        assertNull(ask(coordinator, owner).await())
        runCurrent()
        assertSame(current, coordinator.request.value)
        session.clearSession()
        runCurrent()
        assertNull(second.await())
        assertNull(coordinator.request.value)
    }

    @Test fun logoutWinsBeforeSessionCollectorRuns() = runTest {
        val coordinator = ElevationCoordinator(session, backgroundScope)
        val result = ask(coordinator, login())
        val prompt = requireNotNull(coordinator.request.value)
        session.clearSession()
        val late = ElevationAnswer("old", charArrayOf('x'))
        coordinator.supply(prompt, late)
        assertNull(result.await())
        assertEquals('\u0000', late.password.single())
    }

    @Test fun cancellationAfterSupplyWipesUndeliveredAnswer() = runTest {
        val coordinator = ElevationCoordinator(session, backgroundScope)
        val result = ask(coordinator, login())
        val answer = ElevationAnswer("admin", charArrayOf('x'))
        coordinator.supply(requireNotNull(coordinator.request.value), answer)
        result.cancelAndJoin()
        assertEquals('\u0000', answer.password.single())
        assertNull(coordinator.request.value)
    }
}
