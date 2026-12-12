package app.relaxkonos.mobile.ui.manage.proxyserver

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ProxyServerDraftTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private val config = ProxyServerConfiguration(7L, emptyList(), "https://example.invalid/sub")

    @Test fun subscriptionBackKeepsAddressPrivateAndCancelRestoresDraft() {
        var closed = false
        var saved: SaveProxyServerConfiguration? = null
        rule.setContent { MaterialTheme {
            ProxyServerBaseUrlEditor(config, false, { saved = it }, { closed = true })
        } }
        rule.onNodeWithText(text(R.string.proxy_server_save_draft)).assertIsNotEnabled()
        val changed = "https://example.invalid/new"
        rule.onNode(hasSetTextAction()).performTextReplacement(changed)
        Espresso.closeSoftKeyboard()
        Espresso.pressBack()
        val message = text(R.string.ui_discard_draft_target).format(text(R.string.proxy_server_subscription_base))
        rule.onNodeWithText(message).assertIsDisplayed()
        Espresso.pressBack()
        rule.onNodeWithText(changed).assertExists()
        rule.onNodeWithText(text(R.string.proxy_server_save_draft)).performClick()
        rule.runOnIdle {
            assertFalse(closed)
            assertEquals(changed, saved?.subscriptionBaseUrl)
            assertEquals(7L, saved?.expectedRevision)
        }
    }

    @Test fun clearingSubscriptionRequiresExplicitSave() {
        var saved: SaveProxyServerConfiguration? = null
        rule.setContent { MaterialTheme { ProxyServerBaseUrlEditor(config, false, { saved = it }, {}) } }
        rule.onNode(hasSetTextAction()).performTextClearance()
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { assertNull(saved) }
        rule.onNodeWithText(text(R.string.proxy_server_save_draft)).performClick()
        rule.runOnIdle { assertNotNull(saved); assertNull(saved?.subscriptionBaseUrl) }
    }

    @Test fun inboundCloseHonorsBusyAndIdentifiesOriginalName() {
        val busy = mutableStateOf(false)
        var closed = false
        val inbound = ProxyServerInbound("id", "Original", ProxyServerProtocol.VlessReality, "0.0.0.0",
            24443, "example.invalid", 24443, "example.invalid", null, "example.invalid", 443, "/proxy", true)
        rule.setContent { MaterialTheme {
            ProxyServerInboundEditor(config.copy(inbounds = listOf(inbound)), inbound, busy.value,
                { fail("Discard must not save") }, { closed = true })
        } }
        rule.onNodeWithText(text(R.string.proxy_server_inbound_edit)).assertIsDisplayed()
        rule.onNodeWithText("Original").performTextReplacement("Changed")
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { busy.value = true }
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertDoesNotExist()
        rule.runOnIdle { assertFalse(closed); busy.value = false }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText(text(R.string.ui_discard_draft_target).format("Original")).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.editor_discard_changes)).performClick()
        rule.runOnIdle { assertTrue(closed) }
    }
}
