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

    @Test fun linuxRowsKeepNewAndWarningsVisibleAndEditTheOriginalValue() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val entry = HostEnvironmentVariable("TOOLS", "/tools/".repeat(32), "expanded", "string",
            "hostMachine", false, false, listOf("warning"))
        val edits = mutableListOf<HostEnvironmentVariable?>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.width(300.dp)) {
                    LinuxEnvironmentRows(listOf(entry), "", true) { edits.add(it) }
                }
            }
        }
        val preview = rule.onNodeWithText(context.getString(R.string.host_settings_expanded, "expanded"))
        val warning = rule.onNodeWithText(context.getString(R.string.host_settings_warning))
        val add = rule.onNodeWithText(context.getString(R.string.host_settings_path_new))
        warning.assertIsDisplayed()
        preview.assertDoesNotExist()
        rule.onNodeWithText(context.getString(R.string.common_expand)).performClick()
        preview.performScrollTo().assertIsDisplayed()
        add.assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.common_collapse)).performScrollTo().performClick()
        preview.assertDoesNotExist()
        warning.assertIsDisplayed()
        rule.onNodeWithText("TOOLS").performClick()
        add.performClick()
        rule.runOnIdle { assertEquals(listOf(entry, null), edits) }
    }

    @Test fun selectedWindowsVariableShowsItsPreviewAndWarningsOnlyWhileSelected() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val item = HostEnvironmentVariable("USER_TOOLS_DIRECTORY", "%ROOT%", "C:/tools", "expandString",
            "hostUser", false, false, listOf("preview"))
        val entries = listOf(item,
            item.copy(name = "EMPTY", rawValue = "", expandedPreview = null, warnings = emptyList()),
            item.copy(name = "MASKED", rawValue = null, expandedPreview = null, masked = true, warnings = emptyList()))
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, true) {
                Column(Modifier.width(300.dp)) {
                    WindowsEnvironmentRows(entries, "", true) { _, _ -> error("Selection must not submit a change") }
                }
            }
        }
        val warning = rule.onNodeWithText(context.getString(R.string.host_settings_warning))
        val preview = rule.onNodeWithText(context.getString(R.string.host_settings_expanded, "C:/tools"))
        warning.assertDoesNotExist()
        preview.assertDoesNotExist()
        rule.onNodeWithText(item.name).performClick().assertIsSelected()
        preview.assertIsDisplayed()
        warning.assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.host_settings_empty_value)).performScrollTo().performClick()
        warning.assertDoesNotExist()
        preview.assertDoesNotExist()
        val edit = rule.onNodeWithText(context.getString(R.string.common_edit))
        edit.assertIsEnabled()
        rule.onNodeWithText(context.getString(R.string.host_settings_masked)).performScrollTo().performClick()
        edit.assertIsNotEnabled()
    }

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
                    EnvironmentSearch(query.value, canClearOnBack = true) { query.value = it }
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
        field.performTextReplacement("ＰＡＴＨ　app")
        edit.assertIsEnabled()
        rule.onNodeWithText("LANG").assertDoesNotExist()
        field.performTextReplacement("app only")
        edit.assertIsNotEnabled()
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

    @Test fun windowsFilterRestoresTheUnfilteredListPosition() {
        val query = mutableStateOf("")
        val variables = List(60) {
            HostEnvironmentVariable("VAR_$it", "v", null, "string", "hostMachine", false, false, emptyList())
        }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.width(300.dp)) {
                    WindowsEnvironmentRows(variables, query.value, true) { _, _ -> error("Filtering must not edit") }
                }
            }
        }
        rule.onNode(hasScrollToIndexAction()).performScrollToIndex(42)
        rule.onNodeWithText("VAR_42").assertIsDisplayed()
        rule.runOnIdle { query.value = "ＶＡＲ　_12" }
        rule.onNodeWithText("VAR_12").assertIsDisplayed()
        rule.runOnIdle { query.value = "" }
        rule.onNodeWithText("VAR_42").assertIsDisplayed()
    }

    @Test fun systemBackClearsFilterBeforeLeavingAndDefersToEditor() {
        val query = mutableStateOf("　")
        val editing = mutableStateOf(true)
        var exits = 0
        lateinit var dispatcher: androidx.activity.OnBackPressedDispatcher
        rule.setContent {
            dispatcher = checkNotNull(androidx.activity.compose.LocalOnBackPressedDispatcherOwner.current).onBackPressedDispatcher
            androidx.activity.compose.BackHandler { exits++ }
            RelaxKonOSTheme(ColorMode.Light, false) {
                EnvironmentSearch(query.value, canClearOnBack = !editing.value) { query.value = it }
            }
        }
        rule.runOnIdle {
            dispatcher.onBackPressed()
            assertEquals(1, exits)
            assertEquals("　", query.value)
            editing.value = false
        }
        for (draft in listOf("　", "path")) {
            rule.runOnIdle { query.value = draft }
            rule.runOnIdle {
                dispatcher.onBackPressed()
                assertEquals("", query.value)
                assertEquals(1, exits)
            }
        }
        rule.runOnIdle {
            dispatcher.onBackPressed()
            assertEquals(2, exits)
        }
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
