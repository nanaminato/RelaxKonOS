package app.relaxkonos.mobile.ui.more

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class EnvironmentPathListTest {
    @get:Rule val rule = createComposeRule()

    @Test fun compactLinuxPath() = verify(320, ":")
    @Test fun wideWindowsPath() = verify(760, ";")

    private fun verify(width: Int, separator: String) {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val initial = listOf("one", "", "one", "two").joinToString(separator)
        val value = mutableStateOf(initial)
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1.3f)) {
                RelaxKonOSTheme(ColorMode.Dark, highContrast = true) {
                    Column(Modifier.width(width.dp).verticalScroll(rememberScrollState())) {
                        EnvironmentPathList(value.value, separator, true) { value.value = it }
                    }
                }
            }
        }
        val row = hasText("two") and !hasSetTextAction()
        rule.onNode(row).performScrollTo().performClick().assertIsSelected()
        rule.onNodeWithText(context.getString(R.string.host_settings_path_new)).performScrollTo().performClick()
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().performTextReplacement("tools")
        rule.onNode(row).assertIsNotSelected()
        rule.runOnIdle { assertEquals(initial + separator + "tools", value.value) }
        rule.onNodeWithText(context.getString(R.string.host_settings_path_up)).performScrollTo().performClick()
        rule.onNode(hasText("tools") and !hasSetTextAction()).assertIsSelected()
        rule.runOnIdle {
            assertEquals(listOf("one", "", "one", "tools", "two").joinToString(separator), value.value)
        }
    }
}
