package app.relaxkonos.mobile.ui.files

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.CloudAuthorizationSession
import java.time.Instant
import app.relaxkonos.mobile.core.net.CloudConnection
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class CloudAuthorizationDialogTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    @Test fun sameNameAccountsKeepTheirIdentityAndDoNotOfferAnUnconfiguredForm() {
        val accounts = listOf(CloudConnection("12345678-one", "Work", "baidu-netdisk", false),
            CloudConnection("87654321-two", "Work", "baidu-netdisk", true))
        var opened: CloudConnection? = null
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, true) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    Column(Modifier.width(280.dp).verticalScroll(rememberScrollState())) {
                        CloudConnectionChoices(accounts, true) { opened = it }
                        CloudConnectionEditor(false, false, "", false, {}, {}, { error("Unconfigured") })
                    }
                }
            }
        }
        rule.onNodeWithText(text(R.string.cloud_read_only), substring = true).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("87654321", substring = true).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(accounts[1], opened) }
        rule.onNodeWithText(text(R.string.cloud_not_configured)).performScrollTo().assertIsDisplayed()
        rule.onNode(hasSetTextAction()).assertDoesNotExist()
    }

    @Test fun nameAndWritePermissionAreFrozenWhileStarting() {
        var starts = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, false) {
                var name by remember { mutableStateOf("") }
                var writes by remember { mutableStateOf(false) }
                var busy by remember { mutableStateOf(false) }
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    CloudConnectionEditor(true, busy, name, writes, { name = it }, { writes = it }) {
                        starts++
                        busy = true
                    }
                }
            }
        }
        val submit = rule.onNodeWithText(text(R.string.cloud_connect_baidu))
        val permission = rule.onNodeWithText(text(R.string.cloud_enable_writes))
        submit.assertIsNotEnabled()
        permission.assertIsOff().performClick()
        permission.assertIsOn()
        rule.onNode(hasSetTextAction()).performTextInput("Personal")
        submit.performScrollTo().assertIsEnabled().performClick()
        submit.assertIsNotEnabled()
        permission.assertIsNotEnabled().assertIsOn()
        rule.onNodeWithText("Personal").assertIsNotEnabled()
        rule.onNode(hasSetTextAction()).assertDoesNotExist()
        rule.runOnIdle { assertEquals(1, starts) }
    }

    private fun session(id: String, status: String = "pending", seconds: Long = 60) =
        CloudAuthorizationSession(id, status, null, "sample-code", Instant.now().plusSeconds(seconds), 1, null)

    @Test fun interruptedPollingRetriesOnlyTheOriginalSessionAndRejectsAnotherId() {
        val calls = mutableListOf<String>()
        val active = mutableStateOf(session("original"))
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column {
                    if (active.value.pending) {
                        CloudAuthorizationProgress(active.value, false, { id ->
                            calls.add(id)
                            when (calls.size) {
                                1 -> null
                                2 -> session("unrelated", "completed")
                                3 -> session("original")
                                else -> session("original", "completed")
                            }
                        }, { active.value = it }, { error("Browser opened") })
                    } else CloudAuthorizationResult(active.value.status)
                }
            }
        }
        val retry = text(R.string.cloud_check_status)
        repeat(2) {
            rule.waitUntil(5_000) { rule.onAllNodesWithText(retry).fetchSemanticsNodes().isNotEmpty() }
            rule.onNodeWithText(text(R.string.cloud_waiting)).assertDoesNotExist()
            rule.onNodeWithText("sample-code").assertIsDisplayed()
            rule.onNodeWithText(retry).performClick()
            rule.onNodeWithText(text(R.string.cloud_waiting)).assertIsDisplayed()
        }
        rule.waitUntil(6_000) { active.value.status == "completed" }
        rule.onNodeWithText(text(R.string.cloud_completed)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(List(4) { "original" }, calls) }
    }

    @Test fun expiredChallengeExposesNeitherCodeNorRetry() {
        val expired = session("old", seconds = -1)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, false) {
                CloudAuthorizationProgress(expired, false, { error("Expired request") },
                    { error("Expired update") }, { error("Browser opened") })
            }
        }
        rule.onNodeWithText(text(R.string.cloud_expired)).assertIsDisplayed()
        rule.onNodeWithText("sample-code").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.cloud_check_status)).assertDoesNotExist()
    }

    @Test fun onlyLocalizedResultsAreShown() {
        val status = mutableStateOf("completed")
        rule.setContent { RelaxKonOSTheme(ColorMode.Light, false) { CloudAuthorizationResult(status.value) } }
        for ((value, label) in listOf("completed" to R.string.cloud_completed, "expired" to R.string.cloud_expired,
            "denied" to R.string.cloud_denied, "cancelled" to R.string.cloud_cancelled, "unknown" to R.string.cloud_auth_failed)) {
            rule.runOnIdle { status.value = value }
            rule.onNodeWithText(text(label)).assertIsDisplayed()
            rule.onNodeWithText(value).assertDoesNotExist()
        }
    }
}
