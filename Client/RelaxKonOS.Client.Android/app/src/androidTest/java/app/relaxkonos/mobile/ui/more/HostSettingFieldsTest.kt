package app.relaxkonos.mobile.ui.more

import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Rule
import org.junit.Test

class HostSettingFieldsTest {
    @get:Rule val rule = createComposeRule()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private val field get() = rule.onNode(hasSetTextAction())
    private val error = SemanticsMatcher.keyIsDefined(SemanticsProperties.Error)

    @Test fun hostNameKeepsInvalidTextAndUsesReportedLimit() {
        val name = mutableStateOf("host")
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, true) {
                HostNameField(name.value, 8, true) { name.value = it }
            }
        }
        field.assert(!error).performTextReplacement("long-host")
        field.assert(error).assert(hasText("long-host"))
        rule.onNodeWithText(context.getString(R.string.host_settings_hostname_length, 8)).assertExists()
        for (bad in listOf("-host", "123", "host-", "")) {
            field.performTextReplacement(bad)
            field.assert(error)
            rule.onNodeWithText(context.getString(R.string.host_settings_hostname_rule, 8)).assertExists()
        }
        field.performTextReplacement("node-123")
        field.assert(!error)
        rule.onNodeWithText(context.getString(R.string.host_settings_hostname_rule, 8)).assertDoesNotExist()
    }

    @Test fun partialZoneQueriesAreNotErrors() {
        val zones = listOf("UTC", "America/New_York")
        val query = mutableStateOf("UTC")
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                val value = query.value
                HostZoneField(value, value in zones,
                    HostTimeZoneChoices.suggestions(0L, zones, value, "UTC", "UTC").isNotEmpty(), true) { query.value = it }
            }
        }
        field.assert(!error).performTextReplacement("New York")
        field.assert(!error)
        val hint = rule.onNodeWithText(context.getString(R.string.host_settings_zone_pick_match))
        hint.assertExists()
        field.performTextReplacement("America/New_York")
        hint.assertDoesNotExist()
        field.assert(!error).performTextReplacement("x".repeat(257))
        field.assert(error)
        val unsupported = rule.onNodeWithText(context.getString(R.string.host_settings_zone_unsupported))
        unsupported.assertExists()
        rule.onNodeWithContentDescription(context.getString(R.string.host_settings_zone_clear)).performClick()
        field.assert(!error).assert(hasText(""))
        unsupported.assertDoesNotExist()
    }
}
