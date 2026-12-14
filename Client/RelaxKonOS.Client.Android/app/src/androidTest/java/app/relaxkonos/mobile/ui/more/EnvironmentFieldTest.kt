package app.relaxkonos.mobile.ui.more

import androidx.compose.runtime.mutableStateOf
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.core.net.HostEnvironmentVariable
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.HostEnvironmentMutation
import app.relaxkonos.mobile.core.net.HostSettingsRules
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class EnvironmentFieldTest {
    @get:Rule val rule = createComposeRule()

    @Test fun filteringUsesOnlyNamesAndDropsHiddenActionTargets() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val query = mutableStateOf("")
        val variables = listOf("APP_PATH", "LANG").map {
            HostEnvironmentVariable(it, "value-only", null, "string", "hostMachine", false, false, emptyList())
        }
        val actions = mutableListOf<String>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.width(300.dp)) {
                    EnvironmentSearch(query.value) { query.value = it }
                    WindowsEnvironmentRows(variables, query.value, true) { variable, delete ->
                        actions += "${variable?.name}/$delete"
                    }
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        val edit = rule.onNodeWithText(context.getString(R.string.common_edit))
        val delete = rule.onNodeWithText(context.getString(R.string.common_delete))
        rule.onNodeWithText("APP_PATH").performClick()
        field.performTextReplacement(" path ")
        edit.assertIsEnabled()
        rule.onNodeWithText("LANG").assertDoesNotExist()
        field.performTextReplacement("value-only")
        rule.onNodeWithText(context.getString(R.string.host_settings_variable_no_matches)).assertIsDisplayed()
        edit.assertIsNotEnabled()
        delete.assertIsNotEnabled()
        rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search)).performClick()
        field.assertIsFocused()
        delete.assertIsNotEnabled()
        rule.onNodeWithText("LANG").performClick()
        edit.performClick()
        rule.runOnIdle { assertEquals(listOf("LANG/false"), actions) }
    }

    @Test fun platformNames() = verify(isName = true)
    @Test fun emptyAndOversizedValues() = verify(isName = false)

    private fun verify(isName: Boolean) {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val text = mutableStateOf("")
        val windows = mutableStateOf(false)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, highContrast = false) {
                EnvironmentField(text.value, isName, windows.value, enabled = true) { text.value = it }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        fun check(input: String, problem: Int?) {
            field.performTextReplacement(input)
            rule.runOnIdle {
                assertEquals(input, text.value)
                val mutation = HostEnvironmentMutation(if (isName) input else "TEST", false, if (isName) "" else input, false)
                assertEquals(problem == null, HostSettingsRules.mutation(mutation, windows.value))
            }
            if (problem != null) rule.onNodeWithText(context.getString(problem)).assertExists()
            else field.assert(SemanticsMatcher.keyNotDefined(androidx.compose.ui.semantics.SemanticsProperties.Error))
        }
        if (isName) {
            check("2 HOME", R.string.host_settings_linux_name_rule)
            check("_HOME2", null)
            rule.runOnIdle { windows.value = true }
            check("2 HOME", null)
            check("A=B", R.string.host_settings_windows_name_rule)
            check("x".repeat(256), R.string.host_settings_name_length)
            check("x".repeat(255), null)
        } else {
            check("x".repeat(32768), R.string.host_settings_value_length)
            check("x".repeat(32767), null)
            check("", null)
        }
    }
}
