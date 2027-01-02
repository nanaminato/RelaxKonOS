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
import org.junit.Rule
import org.junit.Test

class ServerInformationTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val owner = SessionState.Active(
        "server-" + "1234567890".repeat(6), "https://example.invalid", "alice", "Work",
        setOf("zz.preview", ServerCapabilities.FILES), "Linux", ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "a",
    )
    private val session = mutableStateOf<SessionState.Active?>(owner)
    private fun label(id: Int) = rule.activity.getString(id)
    private fun page() {
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                    ServerInformationContent(session.value, null, Modifier.requiredSize(320.dp, 420.dp))
                }
            }
        }
    }

    @Test fun shortWindowStacksIdentityAndClearsDetailsOnSameServerLogin() {
        page()
        val id = rule.onNodeWithText(owner.serviceId)
        id.performScrollTo().assertIsDisplayed()
        val labelBounds = rule.onNodeWithText(label(R.string.home_label_server)).fetchSemanticsNode().boundsInRoot
        check(id.fetchSemanticsNode().boundsInRoot.top >= labelBounds.bottom)
        val show = rule.onNodeWithText(label(R.string.server_information_show_details))
        show.performScrollTo().performClick()
        val raw = rule.onNodeWithText(owner.capabilities.sorted().joinToString("\n"))
        raw.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { session.value = owner.copy(workspaceName = "Other", sessionInstanceId = "second") }
        raw.assertDoesNotExist()
        rule.onNodeWithText(label(R.string.more_server_information)).assertIsDisplayed()
        rule.onNodeWithText("Work").assertDoesNotExist()
        rule.onNodeWithText("Other").performScrollTo().assertIsDisplayed()
        show.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { session.value = null }
        show.assertDoesNotExist()
        id.assertDoesNotExist()
        rule.onNodeWithText(label(R.string.server_information_unavailable)).assertIsDisplayed()
    }

    @Test fun emptyReportDoesNotOfferAnEmptyDisclosure() {
        session.value = owner.copy(capabilities = emptySet(), serverPlatform = " ")
        page()
        rule.onNodeWithText(label(R.string.server_information_not_reported)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(label(R.string.server_information_features_empty)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(label(R.string.server_information_features_note)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.server_information_show_details)).assertDoesNotExist()
    }
}
