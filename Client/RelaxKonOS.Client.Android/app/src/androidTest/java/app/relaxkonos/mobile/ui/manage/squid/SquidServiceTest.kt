package app.relaxkonos.mobile.ui.manage.squid

import androidx.compose.foundation.layout.Column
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
    @Test fun refreshSeparatesDraftFromSavedListenerAndClearsSupersededResults() {
        val saved = SquidConfiguration(bindAddress = "::1", port = 8080)
        val latest = facts.value.copy(configuration = saved)
        val draft = SquidDraft(port = "invalid")
        val beforeRead = SquidState(draft = draft).withSnapshot(latest)
        assertEquals(draft, beforeRead.draft)
        assertEquals("8080", beforeRead.initial.port)
        val state = mutableStateOf(beforeRead)
        rule.setContent { SquidListenerSummary(state.value) }
        rule.onNodeWithText("127.0.0.1:invalid", substring = true).assertIsDisplayed()
        val clean = SquidState(preview = "old", validation = SquidValidation(true, null, "")).withSnapshot(latest)
        assertEquals("", clean.preview)
        assertEquals(null, clean.validation)
        assertEquals(clean.initial, clean.draft)
        state.value = clean
        rule.onNodeWithText("[::1]:8080", substring = true).assertIsDisplayed()
        val changed = clean.copy(draft = clean.draft.copy(port = "8123", allowed = "a.example, b.example"))
        val refreshed = changed.withSnapshot(latest.copy(configuration = saved.copy(port = 8124)))
        assertEquals("8123", refreshed.draft.port)
        assertEquals("8124", refreshed.initial.port)
        val confirmed = refreshed.withSnapshot(latest.copy(configuration = changed.draft.configuration()))
        assertEquals(changed.draft, confirmed.draft)
        assertEquals(confirmed.initial, confirmed.draft)
        assertEquals(confirmed.draft, confirmed.withSnapshot(requireNotNull(confirmed.snapshot)).draft)
        assertEquals(null, confirmed.copy(problem = "squid.invalid").withDraft(draft).problem)
        assertEquals("squid.unavailable", confirmed.copy(problem = "squid.unavailable").withDraft(draft).problem)
        state.value = confirmed.copy(snapshot = null)
        rule.onNodeWithText("[::1]:8123", substring = true).assertDoesNotExist()
    }

    @Test fun listenerErrorsReplaceGenericFailureAndPreserveUnknownCodes() {
        val result = mutableStateOf(SquidValidation(false, "squid.listener.port_in_use", ""))
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                Column(Modifier.width(320.dp)) { SquidValidationFeedback(result.value) }
            }
        }
        for ((code, message) in listOf(
            "squid.listener.port_in_use" to R.string.squid_port_in_use,
            "squid.listener.address_unavailable" to R.string.squid_address_unavailable,
            "squid.process.failed" to R.string.squid_process_failed,
            "squid.configuration.adoption_required" to R.string.squid_adoption_required,
            "squid.configuration.parse_failed" to R.string.squid_invalid,
        )) {
            result.value = SquidValidation(false, code, "")
            rule.onNodeWithText(label(message)).assertIsDisplayed()
            rule.onNodeWithText(label(R.string.squid_unavailable)).assertDoesNotExist()
            rule.onNodeWithText(code, substring = true).assertDoesNotExist()
        }
        result.value = SquidValidation(false, "squid.other", "diagnostic line")
        rule.onNodeWithText("squid.other", substring = true).assertIsDisplayed()
        rule.onNodeWithText("diagnostic line").assertIsDisplayed()
        result.value = SquidValidation(false, null, "")
        rule.onNodeWithText(label(R.string.squid_invalid)).assertIsDisplayed()
        result.value = SquidValidation(true, null, "")
        rule.onNodeWithText(label(R.string.squid_validation_ok)).assertIsDisplayed()
        rule.onNodeWithText(label(R.string.squid_invalid)).assertDoesNotExist()
    }

    private fun show() {
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                Box(Modifier.width(320.dp)) {
                    SquidServiceActions(login.value, facts.value) { sent.add(it) }
                }
            }
        }
    }

    @Test fun createAccountRejectsDuplicatesAndNeverOffersExistingAccountActions() {
        val existing = SquidAccount("sample", true)
        val state = SquidState(accounts = listOf(existing), accountsKnown = true)
        val requests = mutableListOf<SquidAccountMutation>()
        rule.setContent {
            Column(Modifier.width(320.dp)) { SquidAccountEditor(state, null, true) { requests.add(it) } }
        }
        rule.onNodeWithText(label(R.string.squid_account_delete)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.squid_account_reset)).assertDoesNotExist()
        val name = rule.onAllNodes(hasSetTextAction())[0]
        val password = rule.onAllNodes(hasSetTextAction())[1]
        val create = rule.onNodeWithText(label(R.string.squid_account_create))
        name.performTextReplacement("-test")
        rule.onNodeWithText(label(R.string.squid_name_format)).assertExists()
        name.performTextReplacement("sample")
        password.performTextReplacement("test-only")
        rule.onNodeWithText(label(R.string.squid_name_taken)).assertExists()
        create.assertIsNotEnabled()
        name.performTextReplacement("new-user")
        create.performClick()
        rule.runOnIdle {
            assertEquals(SquidAccountAction.Create, requests.single().action)
            assertEquals("new-user", requests.single().username)
        }
        create.assertIsNotEnabled()
    }

    @Test fun existingAccountKeepsItsIdentityAndProtectsLastPasswordLogin() {
        val target = SquidAccount("sample", true)
        val state = mutableStateOf(SquidState(snapshot = facts.value, accounts = listOf(target), accountsKnown = true))
        val requests = mutableListOf<SquidAccountMutation>()
        rule.setContent {
            Column(Modifier.width(320.dp)) { SquidAccountEditor(state.value, target, true) { requests.add(it) } }
        }
        rule.onNodeWithText("sample").assertExists()
        rule.onNodeWithText(label(R.string.squid_account_create)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.squid_last_account)).assertExists()
        val delete = label(R.string.squid_account_delete)
        rule.onNodeWithText(delete).assertDoesNotExist()
        rule.onNode(hasSetTextAction()).performTextReplacement("test-only")
        rule.onNodeWithText(label(R.string.squid_account_reset)).performClick()
        rule.runOnIdle {
            assertEquals(SquidAccountAction.SetPassword, requests.single().action)
            assertEquals(false, state.value.allows(SquidAccountMutation(SquidAccountAction.Delete, target.username)))
            state.value = state.value.copy(accounts = listOf(target, SquidAccount("other", true)))
        }
        rule.onNodeWithText(delete).performClick()
        rule.onNodeWithText(label(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(1, requests.size) }
        rule.onNodeWithText(delete).performClick()
        rule.onNode(hasText(delete) and hasAnyAncestor(isDialog()) and hasClickAction()).performClick()
        rule.runOnIdle { assertEquals(SquidAccountMutation(SquidAccountAction.Delete, "sample"), requests.last()) }
    }

    @Test fun invalidPortsBlockSubmissionButNotDraftReplacement() {
        val draft = mutableStateOf(SquidDraft(port = "1023"))
        var loaded = 0
        var applied = 0
        rule.setContent {
            Box(Modifier.width(320.dp)) {
                SquidDraftActions(SquidState(snapshot = facts.value, draft = draft.value),
                    true, true, true, { loaded++ }, {}, {}, { applied++ })
            }
        }
        val submit = label(R.string.squid_apply)
        val load = label(R.string.squid_load)
        rule.onNodeWithText(submit).assertIsNotEnabled()
        rule.onNodeWithText(label(R.string.squid_preview)).assertIsNotEnabled()
        rule.onNodeWithText(label(R.string.squid_validate)).assertIsNotEnabled()
        rule.onNodeWithText(load).performClick()
        rule.onNodeWithText(label(R.string.squid_replace_draft)).assertExists()
        rule.onNodeWithText(label(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(0, loaded) }
        rule.onNodeWithText(load).performClick()
        rule.onNodeWithText(label(R.string.squid_replace)).performClick()
        rule.runOnIdle {
            assertEquals(1, loaded)
            draft.value = SquidDraft(port = "1024", parentPort = "0")
        }
        rule.onNodeWithText(submit).assertIsEnabled()
        rule.runOnIdle { draft.value = draft.value.copy(parent = "proxy") }
        rule.onNodeWithText(submit).assertIsNotEnabled()
        rule.runOnIdle { draft.value = draft.value.copy(parentPort = "65535") }
        rule.onNodeWithText(submit).performClick()
        rule.onNodeWithText(label(R.string.squid_apply_message)).assertExists()
        rule.onNode(hasText(submit) and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle {
            assertEquals(1, applied)
            draft.value = SquidDraft()
        }
        rule.onNodeWithText(load).performClick()
        rule.runOnIdle { assertEquals(2, loaded) }
        rule.onNode(isDialog()).assertDoesNotExist()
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
