package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.WorkspaceSection
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class AboutNavigationTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun searchKeepsCompleteNoticesAndRestoresReadingPosition() {
        rule.setContent { MaterialTheme { AboutScreen(onBack = null) } }
        val context = rule.activity
        fun action(id: Int) = rule.onNodeWithContentDescription(context.getString(id))
        rule.onNodeWithText(context.getString(R.string.about_licenses_title)).performClick()
        val anchor = rule.onNodeWithText("Jaya File Manager")
        anchor.performScrollTo().assertIsDisplayed()
        val top = anchor.fetchSemanticsNode().boundsInRoot.top
        action(R.string.common_search).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("yamldotnet  aaubry")
        field.performImeAction()
        rule.onNodeWithText("YamlDotNet").assertIsDisplayed()
        anchor.assertDoesNotExist()
        field.performTextReplacement("nothing-matches-fixture")
        rule.onNodeWithText(context.getString(R.string.about_licenses_empty)).assertIsDisplayed()
        action(R.string.catalog_clear_search).performClick()
        field.assertIsFocused()
        field.performTextInput("yaml")
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        field.assertDoesNotExist()
        action(R.string.common_search).assertIsDisplayed()
        anchor.assertIsDisplayed()
        assertEquals(top, anchor.fetchSemanticsNode().boundsInRoot.top, 2f)
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardSearchReplacesTheQueryAndReturnsToTheSearchButton() {
        rule.setContent { MaterialTheme { AboutScreen(onBack = null) } }
        val context = rule.activity
        rule.onNodeWithText(context.getString(R.string.about_licenses_title)).performClick()
        val opener = rule.onNodeWithContentDescription(context.getString(R.string.common_search))
        opener.performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("nothing-matches-fixture")
        field.performImeAction()
        field.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput("aaubry")
        rule.onNodeWithText("YamlDotNet").assertIsDisplayed()
        field.performKeyInput { keyDown(Key.Escape) }
        field.assertIsFocused().assertTextContains("")
        field.performKeyInput {
            advanceEventTime(800)
            keyUp(Key.Escape)
        }
        field.assertIsFocused()
        field.performKeyInput { pressKey(Key.Escape) }
        field.assertDoesNotExist()
        opener.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        rule.onNode(hasSetTextAction()).assertIsFocused()
    }

    @Test fun compactLicenseSearchCanExitWithoutLeavingTheReader() {
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                    Box(Modifier.requiredSize(320.dp, 360.dp)) { AboutScreen(onBack = null) }
                }
            }
        }
        val context = rule.activity
        fun action(id: Int) = rule.onNodeWithContentDescription(context.getString(id))
        rule.onNodeWithText(context.getString(R.string.about_licenses_title)).assertIsDisplayed().performClick()
        action(R.string.common_search).assertIsDisplayed().performClick()
        rule.onNode(hasSetTextAction()).performTextInput("YamlDotNet")
        rule.onNode(hasText("YamlDotNet") and !hasSetTextAction()).performScrollTo().assertIsDisplayed()
        action(R.string.common_back).assertIsDisplayed().performClick()
        action(R.string.common_search).assertIsDisplayed()
        action(R.string.common_back).performClick()
        rule.onNodeWithText(context.getString(R.string.about_licenses_title)).assertIsDisplayed()
    }

    @Test fun hiddenLicensePageDoesNotConsumeOtherCategoriesBack() {
        val active = mutableStateOf(true)
        var shellBacks = 0
        rule.setContent {
            MaterialTheme {
                BackHandler { shellBacks++ }
                Column {
                    WorkspaceSection(active.value) {
                        AboutScreen(onBack = null, active = active.value)
                    }
                    WorkspaceSection(!active.value) { Text("Other category") }
                }
            }
        }
        val context = rule.activity
        rule.onNodeWithText(context.getString(R.string.about_licenses_title)).assertIsDisplayed().performClick()
        rule.onNodeWithContentDescription(context.getString(R.string.common_back)).assertIsDisplayed()
        rule.runOnIdle { active.value = false }
        rule.onNodeWithText("Other category").assertIsDisplayed()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        rule.runOnIdle { assertEquals(1, shellBacks); active.value = true }
        rule.onNodeWithContentDescription(context.getString(R.string.common_back)).assertIsDisplayed()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        rule.onNodeWithText(context.getString(R.string.about_licenses_title)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, shellBacks) }
    }
}
