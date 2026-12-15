package app.relaxkonos.mobile.ui.common

import androidx.activity.OnBackPressedDispatcher
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalOnBackPressedDispatcherOwner
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.input.key.Key
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.SideEffect
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import java.util.concurrent.atomic.AtomicInteger
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.DirectoryListing
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class RemotePathResultsTest {
    @get:Rule val rule = createComposeRule()
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val path = mutableStateOf("/home")
    private var selected: String? = null
    private fun show(kind: RemotePathKind) {
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.size(310.dp, 360.dp)) {
                    val folder = path.value
                    val listing = DirectoryListing(folder, folder, listOf(
                        RemoteEntry("$folder/photo.png", "photo.png", false, 1, null, null),
                        RemoteEntry("$folder/notes.txt", "notes.txt", false, 1, null, null),
                        RemoteEntry("$folder/Pictures", "Pictures", true, null, null, null),
                    ))
                    RemotePathResults(folder, listing, null, kind, { it.endsWith(".png") },
                        R.string.remote_path_empty, { path.value = it }, { selected = it }, {})
                }
            }
        }
    }

    @Test fun filteredFilesFollowNaturalOrderBelowFoldersAndSelectTheirOriginalPath() {
        val listing = DirectoryListing("/home", "/home", listOf("part10.png", "part2.png", "part20").map {
            RemoteEntry("/home/$it", it, it == "part20", null, null, null)
        })
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.fillMaxSize()) {
                    RemotePathResults("/home", listing, null, RemotePathKind.File, { it.endsWith(".png") },
                        R.string.remote_path_empty, {}, { selected = it }, {})
                }
            }
        }
        rule.onNode(hasSetTextAction()).performTextReplacement("ＰＡＲＴ")
        fun top(name: String) = rule.onNodeWithText(name).fetchSemanticsNode().boundsInRoot.top
        check(top("part20") < top("part2.png") && top("part2.png") < top("part10.png"))
        rule.onNodeWithText("part2.png").performClick()
        rule.runOnIdle { assertEquals("/home/part2.png", selected) }
    }

    @Test fun failedDirectoryKeepsRetryVisibleAndOnlyFreshListingCanBeConfirmed() {
        val listing = mutableStateOf<DirectoryListing?>(DirectoryListing("/old", "old", emptyList()))
        val failure = mutableStateOf<UiMessage?>(UiMessage(R.string.files_path_missing))
        var retries = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, false) {
                Column(Modifier.size(310.dp, 360.dp)) {
                    RemotePathContent("/new", listing.value, failure.value, RemotePathKind.Directory,
                        { true }, R.string.remote_path_empty, {}, { selected = it }, {
                            retries++
                            listing.value = null
                            failure.value = null
                        }, 0.dp)
                }
            }
        }
        fun confirm() = rule.onNodeWithText(context.getString(R.string.remote_path_select_directory))
        rule.onNodeWithText(context.getString(R.string.files_path_missing)).assertIsDisplayed()
        confirm().assertIsNotEnabled()
        rule.onNode(hasSetTextAction()).performTextReplacement("photos")
        rule.onNodeWithText(context.getString(R.string.common_retry)).assertIsDisplayed().performClick()
        rule.onNodeWithText(context.getString(R.string.files_path_missing)).assertDoesNotExist()
        confirm().assertIsNotEnabled()
        rule.runOnIdle {
            assertEquals(1, retries)
            assertEquals(null, selected)
            listing.value = DirectoryListing("", "", emptyList())
        }
        confirm().assertIsNotEnabled()
        rule.runOnIdle { listing.value = DirectoryListing("/new", "new", emptyList()) }
        rule.onNode(hasSetTextAction() and hasText("photos")).assertExists()
        rule.onNodeWithText(context.getString(R.string.remote_path_empty)).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.catalog_clear_search)).assertDoesNotExist()
        confirm().assertIsEnabled().performClick()
        rule.runOnIdle { assertEquals("/new", selected) }
    }

    @Test fun openingFolderDismissesSystemKeyboardAndShowsChild() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        lateinit var mode: InputModeManager
        val bottom = AtomicInteger(-1)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Dialog(onDismissRequest = {}, properties = DialogProperties(
                    usePlatformDefaultWidth = false, decorFitsSystemWindows = false,
                )) {
                    mode = LocalInputModeManager.current
                    val ime = WindowInsets.ime.getBottom(LocalDensity.current)
                    SideEffect { bottom.set(ime) }
                    Column(Modifier.fillMaxSize().safeDrawingPadding().imePadding()) {
                        val folder = path.value
                        val name = if (folder == "/home") "Pictures" else "Albums"
                        val entry = RemoteEntry("$folder/$name", name, true, null, null, null)
                        RemotePathResults(folder, DirectoryListing(folder, folder, listOf(entry)), null,
                            RemotePathKind.Directory, { true }, R.string.remote_path_empty,
                            { path.value = it }, { error("A folder tap must only navigate") }, {})
                    }
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTouchInput { click() }
        rule.waitUntil(15_000) { bottom.get() > 0 }
        rule.runOnIdle { assertEquals(InputMode.Touch, mode.inputMode) }
        field.performTextInput("absent")
        rule.onNodeWithText(context.getString(R.string.catalog_clear_search)).performScrollTo().performTouchInput { click() }
        rule.onNodeWithText(context.getString(R.string.files_search_empty)).assertDoesNotExist()
        field.assertIsNotFocused()
        rule.waitUntil(15_000) { bottom.get() == 0 }
        rule.onNodeWithText("Pictures").assertIsDisplayed()
        field.performTouchInput { click() }
        rule.waitUntil(15_000) { bottom.get() > 0 }
        field.performTextInput("pic")
        rule.onNodeWithText("Pictures").assertIsDisplayed().performTouchInput { click() }
        rule.waitUntil(15_000) { bottom.get() == 0 }
        rule.onNodeWithText("Albums").assertIsDisplayed()
        rule.runOnIdle { assertEquals("/home/Pictures", path.value) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun clearingEmptySearchRestoresScrolledFolderWithoutSelecting() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(false)
        val entries = (100..179).map { RemoteEntry("/home/item-$it", "item-$it", true, null, null, null) }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.size(310.dp, 300.dp)) {
                    RemotePathResults("/home", DirectoryListing("/home", "/home", entries), null,
                        RemotePathKind.Directory, { true }, R.string.remote_path_empty,
                        { error("Unexpected navigation") }, { error("Unexpected selection") }, {})
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        val list = rule.onNode(hasScrollToIndexAction())
        list.performScrollToIndex(40)
        rule.onNodeWithText("item-140").assertIsDisplayed()
        field.performTextInput("item")
        rule.onNodeWithText("item-100").assertIsDisplayed()
        list.performScrollToIndex(20)
        field.performTextReplacement("missing")
        rule.onNodeWithText(context.getString(R.string.files_search_empty)).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.catalog_clear_search)).performScrollTo().requestFocus()
            .performKeyInput { pressKey(Key.Enter) }
        field.assertIsFocused()
        rule.onNodeWithText("item-140").assertIsDisplayed()
    }

    @Test fun returningToParentFindsFilteredFolderAfterDelayedLoad() {
        val loading = mutableStateOf(false)
        val entries = (100..179).map { RemoteEntry("/home/item-$it", "item-$it", true, null, null, null) }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.size(310.dp, 300.dp)) {
                    val rows = if (path.value == "/home") entries else emptyList()
                    RemotePathResults(path.value, if (loading.value) null else DirectoryListing(path.value, path.value, rows),
                        null, RemotePathKind.Directory, { true }, R.string.remote_path_empty,
                        { path.value = it }, { error("Unexpected selection") }, {})
                }
            }
        }
        rule.onNode(hasSetTextAction()).performTextReplacement("item-165")
        rule.onNode(hasText("item-165") and !hasSetTextAction()).performClick()
        rule.runOnIdle {
            assertEquals("/home/item-165", path.value)
            loading.value = true
            path.value = "/home"
        }
        rule.waitForIdle()
        rule.runOnIdle { loading.value = false }
        rule.onNodeWithText("item-165").assertIsDisplayed()
        rule.onNodeWithText("item-166").assertIsDisplayed()
    }

    @Test fun backClearsPickerFilterBeforeParentNavigationAndRestoresScroll() {
        lateinit var back: OnBackPressedDispatcher
        var parents = 0
        val entries = (100..179).map { RemoteEntry("/home/item-$it", "item-$it", true, null, null, null) }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Dialog(onDismissRequest = { error("Unexpected dismissal") }) {
                    back = checkNotNull(LocalOnBackPressedDispatcherOwner.current).onBackPressedDispatcher
                    BackHandler { parents++ }
                    Column(Modifier.size(310.dp, 300.dp)) {
                        RemotePathResults("/home", DirectoryListing("/home", "/home", entries), null,
                            RemotePathKind.Directory, { true }, R.string.remote_path_empty,
                            { error("Unexpected navigation") }, { error("Unexpected selection") }, {})
                    }
                }
            }
        }
        rule.onNode(hasScrollToIndexAction()).performScrollToIndex(40)
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("missing")
        rule.onNodeWithText(context.getString(R.string.files_search_empty)).assertIsDisplayed()
        rule.runOnIdle { back.onBackPressed() }
        rule.onNodeWithText("item-140").assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, parents); back.onBackPressed() }
        rule.runOnIdle { assertEquals(1, parents) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardReplacesPickerFilterFromResultAndEscapeKeepsDirectory() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(false)
        show(RemotePathKind.File)
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("photo")
        val result = rule.onNodeWithText("photo.png")
        field.performKeyInput { pressKey(Key.DirectionDown) }
        result.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().performTextInput("Pictures")
        rule.onNode(hasText("Pictures") and !hasSetTextAction()).assertIsDisplayed()
        field.performTextReplacement("missing")
        field.performKeyInput { pressKey(Key.DirectionDown) }
        field.assertIsFocused()
        field.performKeyInput { pressKey(Key.Escape) }
        field.assertIsFocused()
        result.assertIsDisplayed()
        rule.onNodeWithText("notes.txt").assertDoesNotExist()
        rule.runOnIdle { assertEquals("/home", path.value); assertEquals(null, selected) }
    }

    @Test fun clearingNoMatchesPreservesAllowedTypes() {
        show(RemotePathKind.File)
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("notes")
        rule.onNodeWithText(context.getString(R.string.files_search_empty)).assertIsDisplayed()
        rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search)).performClick()
        field.assertIsFocused()
        rule.onNodeWithText("notes.txt").assertDoesNotExist()
        rule.onNodeWithText("Pictures").assertIsDisplayed()
        field.performTextInput(" notes　.TXT ")
        rule.onNodeWithText("notes.txt").assertDoesNotExist()
        rule.onNodeWithText(context.getString(R.string.files_search_empty)).assertIsDisplayed()
        field.performTextReplacement(" .PNG　PHOTO ")
        rule.onNodeWithText("photo.png").performClick()
        rule.runOnIdle { assertEquals("/home/photo.png", selected) }
    }

    @Test fun enteringFolderClearsFilterAndDoesNotSelectIt() {
        show(RemotePathKind.Directory)
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("   ")
        rule.onNodeWithText("Pictures").assertIsDisplayed()
        rule.onNodeWithText("photo.png").assertDoesNotExist()
        field.performTextReplacement("pic")
        rule.onNodeWithText("Pictures").performClick()
        rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search)).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals("/home/Pictures", path.value)
            assertEquals(null, selected)
        }
    }
}
