package app.relaxkonos.mobile.ui.common

import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.StateRestorationTester
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import org.junit.Rule
import org.junit.Test

class PasswordTextFieldTest {
    @get:Rule val rule = createComposeRule()

    @Test fun revealEndsWhenDisabledPausedOrRecreated() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val enabled = mutableStateOf(true)
        val owner = object : LifecycleOwner {
            override val lifecycle = LifecycleRegistry(this)
        }
        rule.runOnUiThread { owner.lifecycle.currentState = Lifecycle.State.RESUMED }
        val restoration = StateRestorationTester(rule)
        val input = mutableStateOf("")
        restoration.setContent {
            CompositionLocalProvider(LocalLifecycleOwner provides owner) {
                PasswordTextField(input.value, { input.value = it }, "Password", enabled = enabled.value)
            }
        }
        val show = rule.onNodeWithContentDescription(context.getString(R.string.password_show))
        val hide = rule.onNodeWithContentDescription(context.getString(R.string.password_hide))
        val field = rule.onNodeWithText("Password")
        field.performTextInput("sample")
        fun reveal() {
            show.performClick()
            hide.assertIsDisplayed()
            field.assertTextContains("sample")
        }
        fun masked() {
            show.assertIsDisplayed()
            field.assert(SemanticsMatcher.keyIsDefined(androidx.compose.ui.semantics.SemanticsProperties.Password))
            rule.runOnIdle { org.junit.Assert.assertEquals("sample", input.value) }
        }
        reveal()
        field.performImeAction()
        masked()
        reveal()
        rule.runOnIdle { enabled.value = false }
        masked()
        rule.runOnIdle { enabled.value = true }
        reveal()
        rule.runOnIdle { owner.lifecycle.currentState = Lifecycle.State.STARTED }
        masked()
        rule.runOnIdle { owner.lifecycle.currentState = Lifecycle.State.RESUMED }
        reveal()
        restoration.emulateSavedInstanceStateRestore()
        masked()
    }
}
