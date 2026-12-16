package app.relaxkonos.mobile.ui.connect

import app.relaxkonos.mobile.ui.common.verifySearchAccessibility
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.unit.dp
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.Density
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import app.relaxkonos.mobile.core.auth.CredentialStatus
import app.relaxkonos.mobile.security.model.SavedLogin
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ConnectionListReviewTest {
    @Test fun pairedDeviceRemovalConfirmsRetriesAndKeepsPasswordLogin() {
        val serviceId = "https://paired.invalid"
        val devices = mutableStateOf(listOf(serviceId))
        val login = SavedLogin(serviceId, "alice", 1L, "Password record")
        var attempts = 0
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(listOf(login), devices.value, { CredentialStatus.None }, {}, {}, {}, {}, {},
                onDeleteOwnerDevice = {
                    assertEquals(serviceId, it)
                    attempts++
                    if (attempts == 1) throw IllegalStateException("private key diagnostic")
                    devices.value = emptyList()
                }) }
        } }
        rule.onNodeWithText(text(R.string.connections_remove_device)).performClick()
        rule.runOnIdle { assertEquals(0, attempts) }
        rule.onAllNodesWithText(text(R.string.connections_remove_device)).filter(hasClickAction()).onLast().performClick()
        rule.onNodeWithText(text(R.string.connections_mutation_failed)).assertExists()
        rule.onNodeWithText("private key diagnostic").assertDoesNotExist()
        rule.onAllNodesWithText(text(R.string.connections_remove_device)).filter(hasClickAction()).onLast().performClick()
        rule.onNodeWithText(text(R.string.connections_windows_device)).assertDoesNotExist()
        rule.onNodeWithText("Password record").assertExists()
        rule.runOnIdle { assertEquals(2, attempts) }
    }

    @Test fun failedDeletionKeepsConfirmationAndCanRetryWithoutExposingException() {
        val login = SavedLogin("https://test.invalid", "alice", 1L, "Review record")
        var attempts = 0
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(listOf(login), emptyList(), { CredentialStatus.None }, {}, {}, {}, {
                attempts++
                if (attempts == 1) throw IllegalStateException("private storage diagnostic")
            }, {}, onDeleteOwnerDevice = {}) }
        } }
        rule.onNodeWithContentDescription(text(R.string.connections_actions_title), substring = true).performClick()
        rule.onAllNodesWithText(text(R.string.common_delete)).filter(hasClickAction()).onLast().performClick()
        rule.onAllNodesWithText(text(R.string.common_delete)).filter(hasClickAction()).onLast().performClick()
        rule.onNodeWithText(text(R.string.connections_mutation_failed)).assertExists()
        rule.onNodeWithText("private storage diagnostic").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsEnabled()
        rule.onAllNodesWithText(text(R.string.common_delete)).filter(hasClickAction()).onLast().performClick()
        rule.onNodeWithText(text(R.string.connections_delete_title)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(2, attempts) }
    }
    @Test fun removedRecordDismissesConfirmationAndDoesNotReopenWhenRestored() {
        val login = SavedLogin("https://test.invalid", "alice", 1L, "Review record")
        val logins = mutableStateOf(listOf(login))
        var deleted = 0
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(logins.value, emptyList(), { CredentialStatus.None }, {}, {}, {}, { deleted++ }, {}, onDeleteOwnerDevice = {}) }
        } }
        rule.onNodeWithContentDescription(text(R.string.connections_actions_title), substring = true).performClick()
        rule.onAllNodesWithText(text(R.string.common_delete)).filter(hasClickAction()).onLast().performClick()
        rule.onNodeWithText(text(R.string.connections_delete_title)).assertExists()
        rule.runOnIdle { logins.value = emptyList() }
        rule.onNodeWithText(text(R.string.connections_delete_title)).assertDoesNotExist()
        rule.runOnIdle { logins.value = listOf(login) }
        rule.onNodeWithText(text(R.string.connections_delete_title)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, deleted) }
    }
    @Test fun absentCredentialDisablesForgetAndAChangedConfirmationCanStillBeCancelled() {
        val login = SavedLogin("https://test.invalid", "alice", 1L, "Review record")
        val status = mutableStateOf(CredentialStatus.None)
        var forgotten = 0
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(listOf(login), emptyList(), { status.value }, {}, {}, { forgotten++ }, {}, {}, onDeleteOwnerDevice = {}) }
        } }
        rule.onNodeWithContentDescription(text(R.string.connections_actions_title), substring = true).performClick()
        rule.onAllNodesWithText(text(R.string.connections_forget_password)).filter(hasClickAction()).onLast().assertIsNotEnabled()
        rule.runOnIdle { status.value = CredentialStatus.Unavailable }
        rule.onAllNodesWithText(text(R.string.connections_forget_password)).filter(hasClickAction()).onLast().assertIsEnabled().performClick()
        rule.runOnIdle { status.value = CredentialStatus.None }
        rule.onAllNodesWithText(text(R.string.connections_forget_password)).filter(hasClickAction()).onLast().assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsEnabled().performClick()
        rule.runOnIdle { assertEquals(0, forgotten) }
    }
    @Test fun swipeShowsTheSameAccountMenuWithoutSelectingOrDeleting() {
        val login = SavedLogin("https://test.invalid", "alice", 1L, "Review record")
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(listOf(login), emptyList(), { CredentialStatus.None },
                { error("Unexpected login") }, {}, { error("Unexpected forget") }, { error("Unexpected delete") }, {},
                onDeleteOwnerDevice = {}) }
        } }
        val identity = "${login.serviceId}\n${login.identifier}"
        val menu = rule.onNodeWithContentDescription("${text(R.string.connections_actions_title)} · ${login.serviceId} · ${login.identifier}")
        rule.onNodeWithText("Review record").performScrollTo().performTouchInput { swipeLeft() }
        rule.onNodeWithText(identity).assertIsDisplayed()
        rule.onNode(isPopup()).assertExists()
        rule.onNode(hasText(text(R.string.connections_forget_password)) and hasClickAction())
            .assertIsNotEnabled()
        InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(android.view.KeyEvent.KEYCODE_BACK)
        rule.onNodeWithText(identity).assertDoesNotExist()
        menu.performClick()
        rule.onNodeWithText(identity).assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun searchCombinesNameHostAndAccountWithoutSelectingOrChangingCredentials() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(false)
        val records = (1..5).map { SavedLogin("https://team.invalid", "user$it", it.toLong(), "Office $it") }
        var selected: SavedLogin? = null
        var writes = 0
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(records, listOf("https://paired.invalid"), { CredentialStatus.None },
                { selected = it }, { error("Unexpected pairing") }, { writes++ }, { writes++ }, {}, { writes++ }) }
        } }
        val search = rule.onNode(hasSetTextAction())
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        fun count(value: Int) = SemanticsMatcher.expectValue(
            SemanticsProperties.StateDescription, context.getString(R.string.connections_match_count, value, 6),
        )
        val noCount = SemanticsMatcher.keyNotDefined(SemanticsProperties.StateDescription)
        rule.verifySearchAccessibility("ｐａｉｒｅｄ",
            context.getString(R.string.connections_match_count, 0, 6),
            context.getString(R.string.connections_match_count, 1, 6))
        search.assert(noCount).performTextInput("ｐａｉｒｅｄ")
        search.assert(count(1))
        rule.onNodeWithText("https://paired.invalid").assertExists()
        rule.onNodeWithText("Office 1").assertDoesNotExist()
        search.performTextReplacement("absent")
        search.assert(count(0)).performImeAction()
        rule.onNodeWithText(text(R.string.connections_no_matches)).assertExists()
        search.performTextInput("invalid")
        search.assertTextContains("invalid").assert(count(6))
        rule.runOnIdle { assertNull(selected); assertEquals(0, writes) }
        search.performTextReplacement("absent")
        val clear = rule.onNodeWithContentDescription(text(R.string.catalog_clear_search))
        clear.performSemanticsAction(SemanticsActions.RequestFocus)
        clear.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        rule.onNodeWithText("Office 1").assertExists()
        search.assertIsFocused().assert(noCount).performTextInput("ＵＳＥＲ５　team  office")
        search.assertTextContains("ＵＳＥＲ５　team  office").performImeAction()
        rule.onNodeWithText("Office 1").assertDoesNotExist()
        rule.onNodeWithText("https://paired.invalid").assertDoesNotExist()
        rule.runOnIdle { assertNull(selected); assertEquals(0, writes) }
        rule.onNodeWithText("Office 5").performScrollTo().performClick()
        rule.runOnIdle { assertEquals(records.last(), selected); assertEquals(0, writes) }
    }

    @Test fun backClearsSearchBeforeClosingWithoutConnecting() {
        val records = List(6) { SavedLogin("https://test.invalid", "user-$it", 1L, "Record $it") }
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val container = (instrumentation.targetContext.applicationContext as RelaxKonApplication).container
        var dismissals = 0
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(records, emptyList(), { CredentialStatus.None },
                { error("Unexpected connection") }, { error("Unexpected pairing") },
                { error("Unexpected forget") }, { error("Unexpected delete") }, { dismissals++ },
                { error("Unexpected unpair") }) }
        } }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("absent")
        field.performImeAction()
        rule.onNodeWithText(text(R.string.connections_no_matches)).assertExists()
        instrumentation.sendKeyDownUpSync(android.view.KeyEvent.KEYCODE_BACK)
        rule.waitUntil(5000) { rule.onAllNodesWithText("Record 0").fetchSemanticsNodes().isNotEmpty() }
        field.assertIsNotFocused()
        rule.runOnIdle { assertEquals(0, dismissals) }
        instrumentation.sendKeyDownUpSync(android.view.KeyEvent.KEYCODE_BACK)
        rule.waitUntil(5000) { dismissals == 1 }
    }

    @Test fun filteringFromTheLastRecordKeepsSearchVisibleAndRestoresTheList() {
        val records = List(25) { SavedLogin("https://test.invalid", "user-$it", 1L, "Record $it") }
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(records, emptyList(), { CredentialStatus.None },
                { error("Unexpected login") }, {}, {}, {}, {}, onDeleteOwnerDevice = {}) }
        } }
        val last = rule.onNodeWithText("Record 24")
        last.performScrollTo().assertIsDisplayed()
        val search = rule.onNode(hasSetTextAction())
        search.assertIsDisplayed().performTextInput("user-1")
        rule.onNodeWithText("Record 1").assertIsDisplayed()
        rule.onNodeWithText("Record 19").performScrollTo().assertIsDisplayed()
        search.performTextReplacement(" ＵＳＥＲ-1　user-1 ")
        rule.onNodeWithText("Record 19").assertIsDisplayed()
        search.assertIsDisplayed().performTextReplacement("record 13")
        rule.onNodeWithText("Record 13").assertIsDisplayed()
        last.assertDoesNotExist()
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performTouchInput { click() }
        search.assertIsNotFocused().assertIsDisplayed().assertTextContains("")
        last.assertIsDisplayed()
    }

    @Test fun shortDialogScrollsBetweenLargeTextSearchAndAccounts() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        val records = List(8) { SavedLogin("https://test.invalid", "user-$it", 1L, "Record $it") }
        rule.setContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.5f)) {
                MaterialTheme {
                    Box(Modifier.requiredSize(300.dp, 150.dp)) {
                        ConnectionDirectory(records, emptyList()) { _, accounts ->
                            accounts.forEach { Text(it.displayName.orEmpty()) }
                        }
                    }
                }
            }
        }
        val search = rule.onNode(hasSetTextAction())
        val last = rule.onNodeWithText("Record 7")
        last.performScrollTo().assertIsDisplayed()
        search.assertIsNotDisplayed()
        val previousPosition = last.fetchSemanticsNode().positionInRoot.y
        // Set the filter without moving focus, which would scroll the field into view first.
        search.performSemanticsAction(SemanticsActions.SetText) {
            it(androidx.compose.ui.text.AnnotatedString("user-1"))
        }
        last.assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search))
            .performScrollTo().performTouchInput { click() }
        search.assertIsNotFocused().assertTextContains("")
        assertEquals(previousPosition, last.fetchSemanticsNode().positionInRoot.y, 1f)
        last.assertIsDisplayed()
        search.performScrollTo().assertIsDisplayed().performTextInput("user-7")
        rule.onNodeWithText("Record 0").assertDoesNotExist()
        search.performImeAction()
        last.assertIsDisplayed()
        rule.onNodeWithText(text(R.string.connections_platform_trademarks)).performScrollTo().assertIsDisplayed()
        search.performScrollTo().assertIsDisplayed().assertTextContains("user-7")
        search.performTextReplacement("absent")
        search.performImeAction()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performTouchInput { click() }
        search.assertIsNotFocused()
        rule.onNodeWithText("Record 0").performScrollTo().assertIsDisplayed()
    }

    @Test fun manyRecordsCanScrollToAndSelectTheLastAccount() {
        val logins = (0 until 25).map { SavedLogin("https://test.invalid", "user-$it", 1L, "Record $it") }
        var selected: SavedLogin? = null
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides container) {
            MaterialTheme { ConnectionListScreen(logins, emptyList(), { CredentialStatus.None },
                { selected = it }, {}, {}, {}, {}, onDeleteOwnerDevice = {}) }
        } }
        rule.onNodeWithText("Record 24").performScrollTo().assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(logins.last(), selected) }
    }
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    @Test fun longAddressAndAccountRemainCompleteWhenOnlyThePortDiffers() {
        val host = "https://" + "example-".repeat(5) + "server.invalid"
        val user = "operations-team-member"
        val first = SavedLogin("$host:5000", user, 1L, "Office")
        val second = first.copy(serviceId = "$host:5001")
        var selected: SavedLogin? = null
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.5f), LocalAppContainer provides container) {
                MaterialTheme { ConnectionListScreen(listOf(first, second), emptyList(), { CredentialStatus.None },
                    { selected = it }, {}, { error("unexpected change") }, { error("unexpected deletion") }, {}, onDeleteOwnerDevice = {}) }
            }
        }
        for (record in listOf(first, second)) {
            val identity = "$user\n${record.serviceId}"
            val layouts = mutableListOf<androidx.compose.ui.text.TextLayoutResult>()
            rule.onNodeWithText(identity, useUnmergedTree = true).performScrollTo()
                .performSemanticsAction(androidx.compose.ui.semantics.SemanticsActions.GetTextLayoutResult) { it(layouts) }
            val layout = layouts.single()
            assertTrue(layout.lineCount > 2)
            assertFalse(layout.hasVisualOverflow)
            assertFalse(layout.isLineEllipsized(layout.lineCount - 1))
            assertEquals(identity.length, layout.getLineEnd(layout.lineCount - 1))
        }
        rule.runOnIdle { assertNull(selected) }
        rule.onNodeWithText("$user\n${second.serviceId}").performClick()
        rule.runOnIdle { assertEquals(second, selected) }
    }

    @Test fun longNameActionsRemainReachableAndConfirmationAddressesOnlyTheSelectedAccount() {
        val first = SavedLogin("https://test.invalid", "alice", 1L, "Long server name ".repeat(50))
        val second = first.copy(identifier = "bob", displayName = "Other account")
        val forgotten = mutableListOf<SavedLogin>()
        val deleted = mutableListOf<SavedLogin>()
        var selected = 0
        val container = (InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication).container
        rule.setContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.5f), LocalAppContainer provides container) {
                MaterialTheme { ConnectionListScreen(listOf(first, second), emptyList(), { CredentialStatus.SavedByFingerprint },
                    { selected++ }, {}, { forgotten += it }, { deleted += it }, {}, onDeleteOwnerDevice = {}) }
            }
        }
        rule.onAllNodesWithContentDescription(text(R.string.connections_actions_title), substring = true).onFirst().performClick()
        rule.onAllNodesWithText(text(R.string.connections_forget_password)).filter(hasClickAction()).onLast()
            .performScrollTo().assertIsDisplayed().performClick()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.onNodeWithText(context.getString(R.string.connections_forget_message, first.serviceId, first.identifier)).assertExists()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertTrue(forgotten.isEmpty()); assertTrue(deleted.isEmpty()) }
        rule.onAllNodesWithContentDescription(text(R.string.connections_actions_title), substring = true).onFirst().performClick()
        rule.onAllNodesWithText(text(R.string.common_delete)).filter(hasClickAction()).onLast()
            .performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(context.getString(R.string.connections_delete_message, first.serviceId, first.identifier)).assertExists()
        rule.onAllNodesWithText(text(R.string.common_delete)).filter(hasClickAction()).onLast().performClick()
        rule.runOnIdle { assertEquals(listOf(first), deleted); assertTrue(forgotten.isEmpty()); assertEquals(0, selected) }
    }
}
