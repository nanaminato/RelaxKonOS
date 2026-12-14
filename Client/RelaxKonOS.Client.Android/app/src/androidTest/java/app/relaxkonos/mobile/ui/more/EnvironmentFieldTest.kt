package app.relaxkonos.mobile.ui.more

import androidx.compose.runtime.mutableStateOf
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
