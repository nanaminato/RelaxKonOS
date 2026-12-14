package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.Lifecycle
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import app.relaxkonos.mobile.ui.common.WorkspaceSection
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import app.relaxkonos.mobile.core.auth.CredentialStatus
import app.relaxkonos.mobile.security.model.SavedLogin

class ConnectionsConfirmationTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val active = mutableStateOf(true)
    private var mutations = 0
    private var sessionMatches = true
    private val login = SavedLogin("https://confirmation.invalid", "review", 1, "Review")
    private var records = listOf(login)
    private var status = CredentialStatus.SavedByScreenLock
    private val actions = object : ConnectionsActions {
        override val logins get() = records
        override fun isCurrentSession(expected: SessionState.Active?) = sessionMatches && expected == null
        override suspend fun resolvePlatforms() = 0
        override fun status(login: SavedLogin) = status
        override fun forgetPassword(login: SavedLogin) { mutations++ }
        override fun delete(login: SavedLogin) { mutations++ }
    }
    private fun text(id: Int) = rule.activity.getString(id)
    private fun show() {
        val container = (rule.activity.application as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) { MaterialTheme {
            Column {
                WorkspaceSection(active.value) { ConnectionsContent(actions, null, null, {}, {}, active.value) }
                WorkspaceSection(!active.value) { Text("Other settings") }
            }
        } } }
    }
    private fun open(deleting: Boolean) {
        val label = if (deleting) R.string.common_delete else R.string.connections_forget_password
        rule.onNodeWithContentDescription(text(R.string.connections_actions_title), substring = true)
            .performScrollTo().performClick()
        rule.onNodeWithText(text(label)).performClick()
        rule.onNode(isDialog()).assertExists()
    }
    private fun callback(deleting: Boolean): () -> Boolean {
        val label = if (deleting) R.string.common_delete else R.string.connections_forget_password
        return requireNotNull(rule.onNode(hasText(text(label)) and hasClickAction() and hasAnyAncestor(isDialog()))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
    }
    private fun verify(deleting: Boolean, boundary: String) {
        show(); open(deleting)
        val old = callback(deleting)
        when (boundary) {
            "hidden" -> {
                rule.runOnIdle { active.value = false }
                rule.onNodeWithText("Other settings").assertIsDisplayed()
                rule.runOnIdle { old(); assertEquals(0, mutations); active.value = true }
            }
            "paused" -> {
                rule.mainClock.autoAdvance = false
                try {
                    rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
                    rule.runOnUiThread { old(); assertEquals(0, mutations) }
                    rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
                } finally { rule.mainClock.autoAdvance = true }
            }
            else -> {
                rule.mainClock.autoAdvance = false
                try { rule.runOnUiThread { sessionMatches = false; old(); assertEquals(0, mutations) } }
                finally { rule.mainClock.autoAdvance = true }
                rule.runOnIdle { sessionMatches = true }
                rule.onNodeWithText(text(R.string.common_cancel)).performClick()
            }
        }
        rule.onNode(isDialog()).assertDoesNotExist()
        open(deleting)
        rule.runOnIdle { old(); assertEquals(0, mutations) }
        val fresh = callback(deleting)
        rule.runOnIdle { fresh(); fresh(); assertEquals(1, mutations) }
        rule.onNode(isDialog()).assertDoesNotExist()
    }
    @Test fun filterKeepsTheOriginalLoginTargetAndLeavesHostManagementSeparate() {
        records = (1..6).map { SavedLogin("https://team.invalid", "user$it", it.toLong(), "Office $it") }
        val container = (rule.activity.application as RelaxKonApplication).container
        val selected = mutableListOf<SavedLogin>()
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) { MaterialTheme {
            ConnectionsContent(actions, null, null, { selected.add(it) }, { error("Unexpected host navigation") }, true)
        } } }
        val search = rule.onNode(hasSetTextAction())
        search.performTextInput("Ｏｆｆｉｃｅ　team user6")
        search.performImeAction()
        rule.onNodeWithText("Office 1").assertDoesNotExist()
        rule.onNodeWithText("Office 6").assertIsDisplayed()
        rule.onNodeWithText(text(R.string.server_center_open)).assertDoesNotExist()
        rule.runOnIdle { assertTrue(selected.isEmpty()); assertEquals(0, mutations) }
        rule.onNodeWithText(text(R.string.more_switch_login)).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(listOf(records.last()), selected) }
        search.performTextReplacement("not-found")
        rule.onNodeWithText(text(R.string.connections_no_matches)).assertExists()
        rule.onNodeWithText(text(R.string.common_delete)).assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performClick()
        rule.onNodeWithText("Office 1").assertExists()
        rule.onNodeWithText(text(R.string.server_center_open)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, mutations) }
    }

    @Test fun changedRecordRequiresNewSelectionBeforeSwitchingSessions() {
        val container = (rule.activity.application as RelaxKonApplication).container
        val selected = mutableListOf<SavedLogin>()
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) { MaterialTheme {
            ConnectionsContent(actions, null, null, { selected.add(it) }, {}, true)
        } } }
        val switch = rule.onNodeWithText(text(R.string.more_switch_login))
        val updated = login.copy(displayName = "Renamed")
        switch.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { records = listOf(updated) }
        switch.performClick()
        rule.onNodeWithText(text(R.string.connections_record_changed)).assertIsDisplayed()
        rule.onNodeWithText("Renamed").assertExists()
        rule.onNodeWithText(login.identifier).assertExists()
        rule.runOnIdle { assertTrue(selected.isEmpty()); assertEquals(0, mutations) }
        switch.performScrollTo().performClick()
        rule.runOnIdle { assertEquals(listOf(updated), selected) }
        rule.onNodeWithText(text(R.string.connections_record_changed)).assertDoesNotExist()
    }

    @Test fun filteredMenuConfirmsOnlyTheMatchingAccount() {
        records = (1..6).map { SavedLogin("https://office.invalid", "member$it", it.toLong(), "Office") }
        show()
        val target = records[4]
        rule.onNode(hasSetTextAction()).performTextInput("member5")
        rule.onNodeWithText(text(R.string.common_delete)).assertDoesNotExist()
        val description = "${text(R.string.connections_actions_title)} · ${target.serviceId} · ${target.identifier}"
        rule.onNodeWithContentDescription(description).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.common_delete)).performClick()
        rule.onNodeWithText(rule.activity.getString(R.string.connections_delete_message,
            target.serviceId, target.identifier)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithContentDescription(description).assertExists()
        rule.onNode(hasSetTextAction()).assertTextContains("member5")
        rule.runOnIdle { assertEquals(0, mutations) }
    }

    @Test fun changedRecordCannotBeDeletedByAnOldConfirmation() {
        show()
        open(true)
        val old = callback(true)
        rule.runOnIdle {
            records = listOf(login.copy(displayName = "Replacement", lastUsedEpochMillis = 2))
            old()
            assertEquals(0, mutations)
        }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("Replacement").assertExists()
    }

    @Test fun invalidatedCredentialCanBeForgottenButAnAbsentOneCannot() {
        status = CredentialStatus.Invalidated
        show()
        open(false)
        val old = callback(false)
        rule.runOnIdle {
            status = CredentialStatus.None
            old()
            assertEquals(0, mutations)
        }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.connections_actions_title), substring = true)
            .performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.connections_forget_password)).assertIsNotEnabled()
    }

    @Test fun hiddenDeleteRejectsStaleConfirmation() = verify(true, "hidden")
    @Test fun hiddenForgetRejectsStaleConfirmation() = verify(false, "hidden")
    @Test fun pausedDeleteRejectsStaleConfirmation() = verify(true, "paused")
    @Test fun pausedForgetRejectsStaleConfirmation() = verify(false, "paused")
    @Test fun changedSessionRejectsDeleteBeforeRecomposition() = verify(true, "session")
    @Test fun changedSessionRejectsForgetBeforeRecomposition() = verify(false, "session")
}
