package app.relaxkonos.mobile.ui.more

import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class HostPlanReviewTest {
    @get:Rule val rule = createComposeRule()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private val plan = HostSettingsPlan("plan", HostSettingsTarget("host/time", "hostMachine", null),
        "A".repeat(64), "2099-10-01T00:00:00Z", listOf(HostSettingsDifference("zone", "UTC", "Asia/Tokyo")),
        "hostTimeChange", "host/time", "immediate", "")

    @Test fun showsLocalExpiryAndGuardsApply() {
        val current = mutableStateOf(plan)
        val busy = mutableStateOf(false)
        var applied = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, true) {
                HostPlanReview(current.value, HostSettingKind.Time, busy.value, {}, { applied++ })
            }
        }
        val confirm = rule.onNodeWithText(context.getString(R.string.host_settings_apply))
        rule.onNodeWithText("UTC").assertExists()
        rule.onNodeWithText("Asia/Tokyo").assertExists()
        val local = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.MEDIUM)
            .format(java.util.Date(plan.expiryMillis()))
        rule.onNodeWithText(context.getString(R.string.host_settings_plan_expiry, local)).assertExists()
        confirm.performClick()
        rule.runOnIdle { assertEquals(1, applied); busy.value = true }
        confirm.assertIsNotEnabled()
        rule.runOnIdle {
            busy.value = false
            current.value = plan.copy(expiresAt = "2000-01-01T00:00:00Z")
        }
        confirm.assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.host_settings_review_expired)).assertIsDisplayed()
    }

    @Test fun variableReviewNamesActionsWithoutValues() {
        val changes = listOf(HostSettingsDifference("A", null, "[configured]"),
            HostSettingsDifference("B", "private-before", "private-after"),
            HostSettingsDifference("C", "[configured]", null))
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                HostPlanReview(plan.copy(differences = changes), HostSettingKind.Environment, false, {}, {})
            }
        }
        listOf(R.string.host_settings_path_new, R.string.host_settings_replace_value, R.string.common_delete).forEach {
            rule.onNodeWithText(context.getString(it)).performScrollTo().assertIsDisplayed()
        }
        rule.onNodeWithText("[configured]").assertDoesNotExist()
        rule.onNodeWithText("private-", substring = true).assertDoesNotExist()
    }
}
