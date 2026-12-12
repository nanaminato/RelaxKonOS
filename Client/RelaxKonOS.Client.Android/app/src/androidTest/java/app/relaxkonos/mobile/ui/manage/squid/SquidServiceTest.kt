package app.relaxkonos.mobile.ui.manage.squid

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.width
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
import app.relaxkonos.mobile.core.net.*
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class SquidServiceTest {
    @get:Rule val rule = createComposeRule()
    private val status = SquidStatus(true, true, true, true, true, "v1", true, false)
    private val facts = mutableStateOf(SquidSnapshot(null, 1, 1L, null, status, true))
    private val login = mutableStateOf("first")
    private val sent = mutableListOf<SquidAction>()
    private fun label(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private fun show() {
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                Box(Modifier.width(320.dp)) {
                    SquidServiceActions(login.value, facts.value) { sent.add(it) }
                }
            }
        }
    }

    @Test fun actionsFollowServiceAndRecoveryState() {
        show()
        rule.onNodeWithText(label(R.string.squid_start)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.squid_enable)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.squid_reload)).assertIsDisplayed().performClick()
        rule.runOnIdle {
            assertEquals(listOf(SquidAction.Reload), sent)
            facts.value = facts.value.copy(status = status.copy(recoveryRequired = true))
        }
        rule.onNodeWithText(label(R.string.squid_restart)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.squid_stop)).assertIsDisplayed()
        rule.onNodeWithText(label(R.string.squid_disable)).assertIsDisplayed()
        rule.runOnIdle { facts.value = facts.value.copy(status = status.copy(running = false, enabled = false)) }
        rule.onNodeWithText(label(R.string.squid_stop)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.squid_start)).performClick()
        rule.onNodeWithText(label(R.string.squid_enable)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(listOf(SquidAction.Reload, SquidAction.Start), sent) }
    }

    @Test fun interruptionsRequireOneExplicitConfirmation() {
        show()
        for ((id, action) in listOf(R.string.squid_stop to SquidAction.Stop, R.string.squid_restart to SquidAction.Restart)) {
            val text = label(id)
            rule.onNodeWithText(text).performClick()
            rule.onNodeWithText(label(R.string.common_cancel)).performClick()
            rule.runOnIdle { assertEquals(0, sent.size) }
            rule.onNodeWithText(text).performClick()
            rule.onNode(hasText(text) and hasAnyAncestor(isDialog())).assertIsDisplayed().performClick()
            rule.runOnIdle { assertEquals(listOf(action), sent); sent.clear() }
        }
    }

    @Test fun staleConfirmationCannotReachAnotherSessionOrRevision() {
        show()
        rule.onNodeWithText(label(R.string.squid_stop)).performClick()
        rule.onNode(isDialog()).assertExists()
        rule.runOnIdle { login.value = "second" }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.squid_restart)).performClick()
        rule.onNode(isDialog()).assertExists()
        rule.runOnIdle { facts.value = facts.value.copy(desiredRevision = 2) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, sent.size) }
    }
}
