package app.relaxkonos.mobile.ui.servercenter

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.Density
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.data.InMemoryUsageMemoryStorage
import app.relaxkonos.mobile.data.UsageMemoryStore
import app.relaxkonos.mobile.servercenter.SshFileEntry
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class SshBundlePickerTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    @Test fun idlePickerStopsAndClosesWhenAccountChanges() {
        val owner = SessionState.Active("test-server", "https://test", "alice", "main", emptySet(),
            "linux", ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "test-workspace")
        val session = mutableStateOf<SessionState>(owner)
        val memory = UsageMemoryStore(InMemoryUsageMemoryStorage()).capture(owner) {
            session.value as? SessionState.Active
        }
        val events = mutableListOf<String>()
        rule.setContent {
            SshBundlePickerSessionGuard(session.value, memory, { events += "stop" }, { events += "dismiss" })
        }
        rule.runOnIdle { assertTrue(events.isEmpty()); session.value = owner.copy(userName = "bob") }
        rule.waitForIdle()
        rule.runOnIdle { assertEquals(listOf("stop", "dismiss"), events) }
    }

    @Test fun signedOutPickerStopsOnLoginWithoutRecapturingOwner() {
        val session = mutableStateOf<SessionState>(SessionState.SignedOut)
        val memory = UsageMemoryStore(InMemoryUsageMemoryStorage()).capture(null) {
            session.value as? SessionState.Active
        }
        var stopped = false
        var dismissed = false
        rule.setContent {
            SshBundlePickerSessionGuard(session.value, memory, { stopped = true }, { dismissed = true })
        }
        rule.runOnIdle {
            assertFalse(stopped); assertFalse(dismissed)
            session.value = SessionState.Active("test-server", "https://test", "alice", "main", emptySet(),
                "linux", ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "test-workspace")
        }
        rule.waitForIdle()
        rule.runOnIdle { assertTrue(stopped); assertTrue(dismissed); assertFalse(memory.isCurrent) }
    }

    @Test fun longPathCanBeReadAndClosedWithoutLosingPackageSelection() {
        val path = "/srv/long-directory/".repeat(40)
        val bundle = SshFileEntry(path + "package.ZIP", "package.ZIP", false, false)
        val ignored = SshFileEntry(path + "ignored.txt", "ignored.txt", false, false)
        val link = SshFileEntry(path + "linked.zip", "linked.zip", false, true)
        var selected: SshFileEntry? = null
        var closed = false
        rule.setContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.5f)) {
                MaterialTheme { SshBundlePickerContent(
                    SshFilesUiState(path = path, connected = true, entries = listOf(bundle, ignored, link)),
                    { closed = true }, {}, {}, { selected = it }) }
            }
        }
        rule.onNodeWithText(path).assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.files_label_path)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_close)).assertIsDisplayed().performClick()
        rule.onNodeWithText("ignored.txt").assertDoesNotExist()
        rule.onNodeWithText("linked.zip").assertDoesNotExist()
        rule.onNodeWithText("package.ZIP").performScrollTo().assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(bundle, selected); assertFalse(closed) }
    }

    @Test fun filteredBundlesFollowNaturalOrderBelowFoldersAndSelectTheirOriginalPath() {
        val entries = listOf("part10.zip", "part2.zip", "part20").map {
            SshFileEntry("/$it", it, it == "part20", false)
        }
        var selected: String? = null
        rule.setContent {
            MaterialTheme {
                SshBundlePickerContent(SshFilesUiState(connected = true, entries = entries), {},
                    onUp = {}, onRetry = {}, onOpen = { selected = it.path })
            }
        }
        rule.onNode(hasSetTextAction()).performTextReplacement("ＰＡＲＴ")
        fun top(name: String) = rule.onNodeWithText(name).fetchSemanticsNode().boundsInRoot.top
        assertTrue(top("part20") < top("part2.zip") && top("part2.zip") < top("part10.zip"))
        rule.onNodeWithText("part2.zip").performClick()
        rule.runOnIdle { assertEquals("/part2.zip", selected) }
    }

    @Test fun returningToBundleParentRestoresFolderByPathAfterInsertion() {
        fun folders(start: Int) = (start..179).map { SshFileEntry("/item-$it", "item-$it", true, false) }
        val state = mutableStateOf(SshFilesUiState(path = "/", connected = true, entries = folders(100)))
        rule.setContent {
            MaterialTheme {
                SshBundlePickerContent(state.value, { error("Unexpected dismissal") },
                    onUp = { state.value = state.value.copy(path = "/", entries = folders(50)) },
                    onRetry = {},
                    onOpen = { state.value = state.value.copy(path = it.path, entries = emptyList()) })
            }
        }
        rule.onNode(hasScrollToIndexAction()).performScrollToIndex(55)
        rule.onNodeWithText("item-155").performClick()
        rule.runOnIdle { assertTrue(state.value.path == "/item-155") }
        rule.onNodeWithContentDescription(text(R.string.files_action_up)).performClick()
        rule.onNodeWithText("item-155").assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun searchingBundlesResetsOnNavigationAndBackReturnsToParent() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        val folder = SshFileEntry("/releases", "releases", true, false)
        val bundle = SshFileEntry("/releases/app.ZIP", "app.ZIP", false, false)
        val state = mutableStateOf(SshFilesUiState(path = "/", connected = true, entries = listOf(folder)))
        val selected = mutableListOf<String>()
        var closed = false
        rule.setContent {
            MaterialTheme {
                SshBundlePickerContent(state.value, { closed = true },
                    onUp = { state.value = state.value.copy(path = "/", entries = listOf(folder)) },
                    onRetry = {},
                    onOpen = {
                        if (it.isDirectory) state.value = state.value.copy(path = it.path, entries = listOf(bundle))
                        else selected.add(it.path)
                    })
            }
        }
        fun search(value: String) = rule.onNode(hasSetTextAction()).performTextReplacement(value)
        search("missing")
        rule.onNodeWithText(text(R.string.files_search_empty)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performTouchInput { click() }
        rule.onNode(hasSetTextAction()).assertIsNotFocused()
        rule.runOnIdle {
            assertTrue(selected.isEmpty())
            state.value = state.value.copy(entries = listOf(
                SshFileEntry("/shortcut.zip", "shortcut.zip", false, true),
                SshFileEntry("/notes.txt", "notes.txt", false, false),
            ))
        }
        search("missing")
        rule.onNodeWithText(text(R.string.ssh_bundle_folder_empty)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).assertDoesNotExist()
        rule.runOnIdle { state.value = state.value.copy(entries = listOf(folder)) }
        InstrumentationRegistry.getInstrumentation().setInTouchMode(false)
        val field = rule.onNode(hasSetTextAction())
        field.requestFocus().performKeyInput { pressKey(Key.DirectionDown) }
        field.assertIsFocused()
        search("REL")
        field.performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNodeWithText(folder.name).assertIsFocused()
        rule.runOnIdle { assertTrue(selected.isEmpty()) }
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        rule.onNodeWithText(folder.name).performClick()
        rule.onNodeWithText(bundle.name).assertIsDisplayed()
        search("app releases")
        rule.onNodeWithText(text(R.string.files_search_empty)).assertIsDisplayed()
        search(".zip　APP")
        rule.onNodeWithText(bundle.name).performClick()
        androidx.test.espresso.Espresso.closeSoftKeyboard()
        androidx.test.espresso.Espresso.pressBack()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).assertDoesNotExist()
        rule.onNodeWithText(bundle.name).assertIsDisplayed()
        androidx.test.espresso.Espresso.pressBack()
        rule.onNodeWithText(folder.name).assertIsDisplayed()
        rule.runOnIdle { assertFalse(closed); assertEquals(listOf(bundle.path), selected) }
    }

    @Test fun failedReadOffersRetryAndBusyReadCannotSelectStalePackage() {
        val bundle = SshFileEntry("/tmp/package.zip", "package.zip", false, false)
        val state = mutableStateOf(SshFilesUiState(path = "/tmp", connected = true,
            entries = listOf(bundle), problem = "connection-failed"))
        var retries = 0
        var opened = 0
        var closed = false
        rule.setContent { MaterialTheme {
            SshBundlePickerContent(state.value, { closed = true }, {}, { retries++ }, { opened++ })
        } }
        rule.onNodeWithText("package.zip").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_retry)).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(1, retries); state.value = state.value.copy(busy = true) }
        rule.onNodeWithText(text(R.string.common_retry)).assertIsNotEnabled()
        rule.onNodeWithContentDescription(text(R.string.files_action_up)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(0, opened); assertTrue(closed) }
    }
}
