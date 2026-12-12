package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.nav.Routes
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class MobileApplicationsTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val owner = SessionState.Active(
        "server-" + "1234567890".repeat(6), "https://example.invalid", "alice", "Work",
        setOf("zz.preview", ServerCapabilities.FILES), "Linux", ExecutionEligibility.Available, workspaceId = "a",
    )
    private val session = mutableStateOf<SessionState.Active?>(owner)
    private fun label(id: Int) = rule.activity.getString(id)
    private val routes = mutableListOf<String>()

    private fun page(openSettings: () -> Boolean = { error("Unexpected settings launch") }) {
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                    MobileApplicationsContent(session.value, null, Modifier.requiredSize(320.dp, 420.dp), openSettings) {
                        routes.add(it.route)
                    }
                }
            }
        }
    }

    @Test fun localSettingsErrorStaysInlineAndClearsOnRetry() {
        session.value = null
        var calls = 0
        page { ++calls == 2 }
        val open = rule.onNodeWithText(label(R.string.mobile_apps_os_open))
        val failure = rule.onNodeWithText(label(R.string.mobile_apps_os_failed))
        open.performScrollTo().performClick()
        failure.performScrollTo().assertIsDisplayed()
        rule.onNode(isDialog()).assertDoesNotExist()
        open.performScrollTo().performClick()
        failure.assertDoesNotExist()
        rule.onNodeWithText(label(R.string.server_information_unavailable)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(label(R.string.nav_files)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(2, calls) }
    }

    @Test fun availableRowsFollowLoginAndCapabilityChanges() {
        page()
        val files = rule.onNodeWithText(label(R.string.nav_files))
        val terminal = rule.onNodeWithText(label(R.string.nav_terminal))
        terminal.assertDoesNotExist()
        files.performScrollTo().assertHeightIsAtLeast(56.dp).performClick()
        rule.runOnIdle {
            assertEquals(listOf(Routes.FILES), routes)
            session.value = owner.copy(capabilities = setOf(ServerCapabilities.TERMINAL))
        }
        files.assertDoesNotExist()
        terminal.performScrollTo().performClick()
        rule.onNodeWithText(label(R.string.mobile_apps_packages_note)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(listOf(Routes.FILES, Routes.TERMINAL), routes)
            session.value = owner.copy(sessionInstanceId = "new-login")
        }
        rule.onNodeWithText(label(R.string.mobile_apps_title)).assertIsDisplayed()
        terminal.assertDoesNotExist()
        files.performScrollTo().assertIsDisplayed()
    }
}
