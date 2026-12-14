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

    @Test fun removingLastEntryLeavesAnEditableEmptyPath() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val value = mutableStateOf("sole")
        val invalid = mutableStateOf<String?>(null)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, highContrast = false) {
                EnvironmentPathList(value.value, ":", true, invalid) { value.value = it }
            }
        }
        val warning = rule.onNodeWithText(context.getString(R.string.host_settings_path_empty_warning))
        warning.assertDoesNotExist()
        rule.onNodeWithText(context.getString(R.string.host_settings_path_select)).assertExists()
        rule.onNodeWithText("sole").performClick()
        val remove = rule.onNodeWithText(context.getString(R.string.common_delete))
        remove.performClick()
        rule.runOnIdle { assertEquals("", value.value) }
        remove.assertIsNotEnabled()
        warning.assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.host_settings_path_position, 1, 1)).assertExists()
        rule.onNodeWithText(context.getString(R.string.host_settings_path_empty)).assertIsSelected()
        rule.onNode(hasSetTextAction()).performTextReplacement("replacement")
        rule.runOnIdle { assertEquals("replacement", value.value) }
        warning.assertDoesNotExist()
        remove.assertIsEnabled()
    }

    @Test fun compactLinuxPath() = verify(320, ":")
    @Test fun wideWindowsPath() = verify(760, ";")

    private fun verify(width: Int, separator: String) {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val initial = listOf("one", "", "one", "two").joinToString(separator)
        val value = mutableStateOf(initial)
        val invalid = mutableStateOf<String?>(null)
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1.3f)) {
                RelaxKonOSTheme(ColorMode.Dark, highContrast = true) {
                    Column(Modifier.width(width.dp).verticalScroll(rememberScrollState())) {
                        EnvironmentPathList(value.value, separator, true, invalid) { value.value = it }
                    }
                }
            }
        }
        val row = hasText("two") and !hasSetTextAction()
        rule.onNode(row).performScrollTo().performClick().assertIsSelected()
        rule.onNodeWithText(context.getString(R.string.host_settings_path_new)).performScrollTo().performClick()
        val field = rule.onNode(hasSetTextAction())
        val warning = rule.onNodeWithText(context.getString(R.string.host_settings_path_empty_warning))
        warning.assertExists()
        field.assert(hasText(context.getString(R.string.host_settings_path_position, 5, 5)))
        val pasted = "tools" + separator + "bin"
        field.assertIsFocused().performTextReplacement(pasted)
        field.assert(hasText(pasted))
        warning.assertDoesNotExist()
        field.assert(SemanticsMatcher.expectValue(androidx.compose.ui.semantics.SemanticsProperties.Error,
            context.getString(R.string.host_settings_path_separator, separator)))
        rule.onNodeWithText(context.getString(R.string.host_settings_path_separator, separator)).assertExists()
        rule.onNode(row).assertIsNotEnabled()
        rule.runOnIdle { assertEquals(initial + separator, value.value); assertEquals(pasted, invalid.value) }
        rule.onNodeWithText(context.getString(R.string.host_settings_path_revert)).performScrollTo().performClick()
        field.assertIsFocused().assert(hasText(""))
        warning.assertExists()
        rule.runOnIdle { assertEquals(null, invalid.value) }
        field.performTextReplacement("x".repeat(32767 - initial.length))
        rule.onNodeWithText(context.getString(R.string.host_settings_path_too_long)).assertExists()
        rule.runOnIdle { assertEquals(initial + separator, value.value) }
        field.performTextReplacement("tools")
        rule.onNode(row).assertIsEnabled()
        rule.onNode(row).assertIsNotSelected()
        rule.runOnIdle { assertEquals(initial + separator + "tools", value.value) }
        rule.onNodeWithText(context.getString(R.string.host_settings_path_up)).performScrollTo().performClick()
        rule.onNode(hasText("tools") and !hasSetTextAction()).assertIsSelected()
        field.assert(hasText(context.getString(R.string.host_settings_path_position, 4, 5)))
        rule.runOnIdle {
            assertEquals(listOf("one", "", "one", "tools", "two").joinToString(separator), value.value)
        }
    }
}
