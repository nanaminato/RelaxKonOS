package app.relaxkonos.mobile.ui.common

import androidx.activity.compose.setContent
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import app.relaxkonos.mobile.MainActivity
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.ElevationAnswer
import app.relaxkonos.mobile.data.ElevationCoordinator
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ElevationPromptFlowTest {
    @get:Rule val rule = createAndroidComposeRule<MainActivity>()

    @Test fun retryAndReloginCannotInheritAnOpenForm() = runBlocking {
        val container = (rule.activity.application as RelaxKonApplication).container
        val session = AuthSession(object : RelaxKonGateway by container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) =
                ApiResult.Success(LoginSession("review", "review", ServerDescriptor("linux", emptySet(), true),
                    AuthTokens("test-access", "test-refresh", null, null),
                    userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
        })
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
        val prompts = ElevationCoordinator(session, scope)
        suspend fun login() {
            session.login(ServerConnectionIdentityRules.direct("https://test.invalid"), "review", charArrayOf('x')) {}
        }
        fun ask() = scope.async(start = CoroutineStart.UNDISPATCHED) {
            prompts.request(session.state.value as SessionState.Active, "read", "/review", null)
        }
        fun label(id: Int) = rule.activity.getString(id)
        fun form() = rule.onAllNodes(hasSetTextAction()).assertCountEquals(2)
        fun assertEmpty() {
            for (i in 0..1) assertTrue(form()[i].fetchSemanticsNode().config[SemanticsProperties.EditableText].isEmpty())
            rule.onNodeWithContentDescription(label(R.string.password_show)).assertExists()
        }
        try {
            login()
            rule.runOnUiThread { rule.activity.setContent { MaterialTheme { ElevationDialog(container, prompts) } } }
            val first = ask()
            val old = requireNotNull(prompts.request.value)
            form()[0].performTextInput("first")
            form()[1].performTextInput("one")
            rule.onNodeWithContentDescription(label(R.string.password_show)).performClick()
            rule.onNodeWithContentDescription(label(R.string.password_hide)).assertExists()
            assertNull(withTimeout(2_000) { ask().await() })
            assertSame(old, prompts.request.value)

            // No intervening UI frame with an empty coordinator is required.
            val retry = rule.runOnIdle {
                first.cancel()
                ask()
            }
            assertEmpty()
            val late = ElevationAnswer("first", charArrayOf('x'))
            prompts.supply(old, late)
            assertTrue(late.password.all { it == '\u0000' })
            assertFalse(retry.isCompleted)
            form()[0].performTextInput("second")
            form()[1].performTextInput("two")
            rule.onNodeWithText(label(R.string.elevation_confirm)).performClick()
            val answer = requireNotNull(withTimeout(5_000) { retry.await() })
            try {
                assertEquals("second", answer.account)
                assertTrue(answer.password.contentEquals(charArrayOf('t', 'w', 'o')))
            } finally {
                answer.password.fill('\u0000')
            }
            rule.onAllNodes(hasSetTextAction()).assertCountEquals(0)

            val before = ask()
            form()[0].performTextInput("previous")
            login()
            assertNull(withTimeout(5_000) { before.await() })
            val after = ask()
            assertEmpty()
            rule.onNodeWithText(label(R.string.common_cancel)).performClick()
            assertNull(withTimeout(5_000) { after.await() })
            val finalRequest = ask()
            form()
            session.clearSession()
            assertNull(withTimeout(5_000) { finalRequest.await() })
            rule.onAllNodes(hasSetTextAction()).assertCountEquals(0)
            Unit
        } finally {
            scope.cancel()
        }
    }
}
