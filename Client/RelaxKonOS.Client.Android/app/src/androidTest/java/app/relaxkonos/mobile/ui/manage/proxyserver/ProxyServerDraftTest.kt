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

    private val principal = ProxyServerPrincipal("owner", "Team", null, 1, "A".repeat(64))
    private val inbound = ProxyServerInbound("id", "Original", ProxyServerProtocol.VlessReality, "0.0.0.0",
        24443, "example.invalid", 24443, "example.invalid", null, "example.invalid", 443, "/proxy", true)

    @Test fun credentialRenamePreservesExpiryThroughSerialization() {
        val instant = "2032-01-30T18:24:51.037Z"
        val original = ProxyServerCredential("item", principal.id, "Device", listOf(inbound.id), true,
            IsoInstant.requireEpochMillis(instant), true, "A".repeat(64), 0)
        var saved: SaveProxyServerCredential? = null
        rule.setContent { MaterialTheme {
            CredentialEditor(original, listOf(principal), listOf(inbound), false,
                { id, owner, name, grants, enabled, expiry ->
                    saved = SaveProxyServerCredential(id, owner, name, grants, enabled, expiry)
                }, {})
        } }
        rule.onNodeWithText(text(R.string.proxy_server_credential_edit)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.onNodeWithText("Device").performTextReplacement("Tablet")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        rule.runOnIdle {
            assertEquals("Tablet", saved?.name)
            val body = org.json.JSONObject(requireNotNull(saved).body().toByteArray().decodeToString())
            assertEquals(instant, body.getString("expiresAt"))
        }
    }

    @Test fun unavailableOwnerAndGrantCannotBeSilentlyReplaced() {
        val original = ProxyServerCredential("item", "former", "Device", listOf("removed"), true, null, true, "A".repeat(64), 0)
        rule.setContent { MaterialTheme {
            CredentialEditor(original, listOf(principal), listOf(inbound), false,
                { _, _, _, _, _, _ -> fail() }, {})
        } }
        rule.onNodeWithText("Device").performTextReplacement("Tablet")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.proxy_server_choose_principal)).assertExists()
        rule.onNodeWithText(text(R.string.proxy_server_missing_grant)).assertExists()
        rule.onNodeWithText(principal.displayName).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.proxy_server_choose_principal)).assertDoesNotExist()
        rule.onNodeWithText(inbound.name).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
    }

    @Test fun missingGrantAndMixedProtocolsBlockSaveUntilCorrected() {
        val other = inbound.copy(id = "other", name = "Other", protocol = ProxyServerProtocol.Trojan)
        rule.setContent { MaterialTheme {
            CredentialEditor(null, listOf(principal), listOf(inbound, other), false,
                { _, _, _, _, _, _ -> fail() }, {})
        } }
        rule.onNodeWithText(text(R.string.proxy_server_credential_name)).performTextInput("Tablet")
        Espresso.closeSoftKeyboard()
        val save = rule.onNodeWithText(text(R.string.common_save))
        save.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.proxy_server_choose_inbound)).assertExists()
        rule.onNodeWithText(inbound.name).performScrollTo().performClick()
        save.assertIsEnabled()
        rule.onNodeWithText(other.name).performScrollTo().performClick()
        save.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.proxy_server_credential_grants_hint)).assertExists()
        rule.onNodeWithText(other.name).performScrollTo().performClick()
        val expiry = rule.onNodeWithText(text(R.string.proxy_server_credential_expiry))
        expiry.performScrollTo().performTextInput("2031-02-29")
        save.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.proxy_server_expiry_invalid)).assertExists()
        expiry.performTextReplacement("2032-02-29")
        save.assertIsEnabled()
        rule.onNodeWithText(text(R.string.proxy_server_expiry_invalid)).assertDoesNotExist()
    }

    @Test fun principalDiscardNamesOriginalAndKeepsEditsOnCancel() {
        var closed = false
        rule.setContent { MaterialTheme {
            PrincipalEditor(principal, false, { _, _, _ -> fail() }, { closed = true })
        } }
        rule.onNodeWithText(text(R.string.proxy_server_principal_edit)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.onNodeWithText("Team").performTextReplacement("Renamed")
        Espresso.closeSoftKeyboard()
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.ui_discard_draft_target).format("Team")).assertIsDisplayed()
        Espresso.pressBack()
        rule.onNodeWithText("Renamed").assertExists()
        rule.runOnIdle { assertFalse(closed) }
    }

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
