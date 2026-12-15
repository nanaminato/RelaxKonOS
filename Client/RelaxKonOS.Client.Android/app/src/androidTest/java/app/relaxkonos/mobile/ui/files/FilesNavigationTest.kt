package app.relaxkonos.mobile.ui.files

import app.relaxkonos.mobile.ui.common.directoryShortcut
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.verticalScroll
import app.relaxkonos.mobile.ui.nav.FilePanes
import app.relaxkonos.mobile.ui.nav.MobileNavigator
import app.relaxkonos.mobile.ui.nav.Routes
import androidx.compose.foundation.clickable
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.performKeyInput
import androidx.compose.ui.test.pressKey
import androidx.compose.ui.test.withKeyDown
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.hasScrollToIndexAction
import app.relaxkonos.mobile.ui.common.FileSearchFocus
import app.relaxkonos.mobile.ui.common.NoFileMatches
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.assertHeightIsAtLeast
import app.relaxkonos.mobile.ui.common.FileBrowserLayout
import androidx.compose.foundation.layout.height
import androidx.compose.ui.test.assertHasNoClickAction
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsNotSelected
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.servercenter.SshFileEntry
import app.relaxkonos.mobile.ui.servercenter.SshFilesUiState
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotFocused
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.click
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.style.TextOverflow
import app.relaxkonos.mobile.ui.common.DirectoryButton
import app.relaxkonos.mobile.ui.common.DirectoryToolbar
import androidx.compose.ui.test.assertWidthIsAtLeast
import app.relaxkonos.mobile.ui.servercenter.SshDirectoryEditor
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performScrollToIndex
import androidx.compose.ui.test.performTextInput
import app.relaxkonos.mobile.ui.common.UiMessage
import app.relaxkonos.mobile.ui.common.FileSearchField
import app.relaxkonos.mobile.ui.common.rememberFileListState
import app.relaxkonos.mobile.ui.common.rememberFolderReturn
import app.relaxkonos.mobile.ui.common.FolderReturnHistory
import androidx.activity.compose.BackHandler
import androidx.compose.material3.Text
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.onNodeWithTag
import app.relaxkonos.mobile.data.FileBatchAction
import app.relaxkonos.mobile.data.FileSort
import app.relaxkonos.mobile.ui.common.FileMenuToggle
import app.relaxkonos.mobile.ui.common.FileSortButton
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.semantics.SemanticsProperties
import app.relaxkonos.mobile.data.UploadResumeEntry
import app.relaxkonos.mobile.data.UploadFailure
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.hasProgressBarRangeInfo
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.data.UploadStage
import app.relaxkonos.mobile.data.UploadState
import androidx.test.espresso.Espresso
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class FilesNavigationTest {
    @get:Rule val rule = createComposeRule()

    @OptIn(ExperimentalTestApi::class)
    @Test fun addressShortcutsRespectBusyStateAndEscapeReturnsToTheFileRow() {
        var ups = 0
        val visits = mutableListOf<String>()
        val enabled = mutableStateOf(false)
        val open = mutableStateOf(false)
        lateinit var mode: InputModeManager
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.directoryShortcut(
                    enabled.value, up = { ups++ },
                    back = { visits.add("back") }, forward = { visits.add("forward") },
                ) { open.value = true }) {
                    Text("file.txt", Modifier.clickable { error("File opened") })
                }
                if (open.value) FileLocationDialog("/home", true, { error("Unexpected navigation") }, { open.value = false })
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val row = rule.onNodeWithText("file.txt")
        row.performSemanticsAction(SemanticsActions.RequestFocus)
        val field = rule.onNode(hasSetTextAction())
        row.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.L) } }
        field.assertDoesNotExist()
        row.performKeyInput { withKeyDown(Key.AltLeft) { pressKey(Key.DirectionUp) } }
        row.performKeyInput { withKeyDown(Key.AltLeft) { pressKey(Key.DirectionLeft) } }
        rule.runOnIdle { assertEquals(0, ups); assertEquals(emptyList<String>(), visits); enabled.value = true }
        row.performSemanticsAction(SemanticsActions.RequestFocus)
        row.performKeyInput { withKeyDown(Key.AltLeft) { pressKey(Key.DirectionUp) } }
        rule.runOnIdle { assertEquals(1, ups) }
        row.performKeyInput {
            withKeyDown(Key.AltLeft) {
                keyDown(Key.DirectionLeft)
                advanceEventTime(800)
                keyUp(Key.DirectionLeft)
                pressKey(Key.DirectionRight)
            }
        }
        rule.runOnIdle { assertEquals(listOf("back", "forward"), visits) }
        for ((modifier, key) in listOf(Key.CtrlLeft to Key.L, Key.AltLeft to Key.D)) {
            row.assertIsFocused().performKeyInput { withKeyDown(modifier) { pressKey(key) } }
            field.assertIsFocused().performTextInput("/draft")
            field.performKeyInput { pressKey(Key.Escape) }
            field.assertDoesNotExist()
            row.assertIsFocused()
        }
    }

    @Test fun wideFilePaneExposesHistoryWithoutCrowdingThePath() {
        val width = mutableStateOf(320.dp)
        val index = mutableStateOf(1)
        val ssh = mutableStateOf(false)
        val busy = mutableStateOf(false)
        val actions = mutableListOf<String>()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                FileBrowserLayout("/", true, modifier = Modifier.requiredSize(width.value, 300.dp),
                    controls = { inline ->
                        DirectoryToolbar(
                            path = "/folder", inlineHistory = inline, enabled = !busy.value,
                            onAddress = { actions.add("address") }, onUp = { actions.add("up") },
                            onAncestor = { actions.add(it) },
                            onRefresh = { actions.add("refresh") },
                            onBack = if (index.value > 0) ({ index.value-- }) else null,
                            onForward = if (index.value < 1) ({ index.value++ }) else null,
                            compactBack = ssh.value,
                        )
                    }, entries = { Text("entry", it) })
            }
        }
        val back = rule.onNodeWithContentDescription(context.getString(R.string.files_back))
        val forward = rule.onNodeWithContentDescription(context.getString(R.string.files_forward))
        back.assertDoesNotExist()
        forward.assertDoesNotExist()
        rule.runOnIdle { width.value = 560.dp }
        rule.onNodeWithText("/folder").assertWidthIsAtLeast(264.dp)
        forward.assertIsNotEnabled()
        back.assertIsEnabled().assertWidthIsAtLeast(48.dp).assertHeightIsAtLeast(48.dp).performClick()
        back.assertIsNotEnabled()
        forward.assertIsEnabled().performClick()
        rule.runOnIdle { assertEquals(1, index.value); width.value = 320.dp }
        forward.assertDoesNotExist()
        back.assertDoesNotExist()
        rule.runOnIdle { ssh.value = true }
        back.assertIsEnabled()
        forward.assertDoesNotExist()
        val up = rule.onNodeWithContentDescription(context.getString(R.string.files_action_up))
        val refresh = rule.onNodeWithContentDescription(context.getString(R.string.common_refresh))
        val address = rule.onNodeWithText("/folder")
        up.assertWidthIsAtLeast(48.dp).performClick()
        address.assertWidthIsAtLeast(120.dp).performClick()
        refresh.assertHeightIsAtLeast(48.dp).performClick()
        rule.runOnIdle {
            assertEquals(listOf("up", "address", "refresh"), actions)
            busy.value = true
            width.value = 560.dp
        }
        listOf(back, forward, up, address, refresh).forEach { it.assertIsNotEnabled() }
        rule.onNodeWithText("entry").assertIsDisplayed()
    }

    @Test fun longPressUpJumpsToAnAncestorAndTracksTheOpenDirectory() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val path = mutableStateOf("/home/demo/files")
        val busy = mutableStateOf(false)
        val visits = mutableListOf<String>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                DirectoryToolbar(path.value, inlineHistory = false, enabled = !busy.value,
                    onAddress = { error("Unexpected address edit") }, onUp = { visits.add("up") },
                    onAncestor = { visits.add(it) }, onRefresh = null, onBack = null, onForward = null)
            }
        }
        val up = rule.onNodeWithContentDescription(context.getString(R.string.files_action_up))
        up.performTouchInput { longClick() }
        rule.onNodeWithText("/home").performClick()
        up.performClick()
        rule.runOnIdle {
            assertEquals(listOf("/home", "up"), visits)
            path.value = "C:\\work\\reports"
        }
        up.performTouchInput { longClick() }
        rule.onNodeWithText("C:\\work").assertIsDisplayed()
        rule.onNodeWithText("C:\\").performClick()
        up.performTouchInput { longClick() }
        rule.runOnIdle { busy.value = true }
        rule.onNodeWithText("C:\\work").assertDoesNotExist()
        up.assertIsNotEnabled()
        rule.runOnIdle { assertEquals(listOf("/home", "up", "C:\\"), visits) }
    }

    @Test fun parentsUseTheOpenFolderAndPreserveDriveRoots() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val visits = mutableListOf<String>()
        val ssh = mutableStateOf(false)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                if (ssh.value) {
                    Column(Modifier.width(320.dp)) {
                        SshDirectoryEditor("/home/demo/files", busy = false, canForward = false,
                            onNavigate = { visits.add(it) }, onForward = {}, onDismiss = {})
                    }
                } else FileLocationDialog("C:\\work\\reports", true, { visits.add(it); null }, { ssh.value = true })
            }
        }
        val parents = rule.onNodeWithContentDescription(context.getString(R.string.files_parent_folders))
        rule.onNode(hasSetTextAction()).performTextInput("draft")
        parents.performClick()
        rule.onNodeWithText("C:\\work").assertIsDisplayed()
        rule.onNodeWithText("C:\\").performClick()
        rule.waitUntil(5_000) { ssh.value }
        parents.performClick()
        rule.onNodeWithText("/home").performClick()
        rule.runOnIdle { assertEquals(listOf("C:\\", "/home"), visits) }
    }

    @Test fun directoryDialogSelectsCurrentPathAndAcceptsWindowsAndRootNavigation() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val visits = mutableListOf<String>()
        val enabled = mutableStateOf(true)
        val open = mutableStateOf(true)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                if (open.value) FileLocationDialog("/shared/photos", enabled.value, { visits.add(it); null }, { open.value = false })
            }
        }
        fun field() = rule.onNode(hasSetTextAction())
        field().assertIsFocused().performTextInput("C:\\Users\\Public")
        field().performImeAction()
        rule.runOnIdle {
            assertEquals(listOf("C:\\Users\\Public"), visits)
            assertEquals(false, open.value)
        }
        field().assertDoesNotExist()
        rule.runOnIdle { open.value = true }
        field().performTextReplacement("")
        rule.onNodeWithText(context.getString(R.string.files_location_go)).performClick()
        rule.runOnIdle { assertEquals("", visits.last()) }
        field().assertDoesNotExist()
        rule.runOnIdle { open.value = true; enabled.value = false }
        rule.onNodeWithText("/shared/photos").assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.files_location_go)).assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.remote_path_browse)).assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(2, visits.size); assertEquals(false, open.value) }
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun addressFailureAllowsCorrectionAndEscapeCancelsRetry() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val open = mutableStateOf(true)
        val cancelled = kotlinx.coroutines.CompletableDeferred<Unit>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                if (open.value) FileLocationDialog("/home", true, { target ->
                    if (target == "/missing") UiMessage(R.string.files_read_failed)
                    else try { kotlinx.coroutines.awaitCancellation() } finally { cancelled.complete(Unit) }
                }, { open.value = false })
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextReplacement("/missing")
        field.performImeAction()
        rule.onNodeWithText(context.getString(R.string.files_read_failed)).assertExists()
        field.performTextReplacement("/corrected")
        field.performImeAction()
        rule.onNodeWithText(context.getString(R.string.files_location_go)).assertIsNotEnabled()
        rule.onNodeWithText("/corrected").performKeyInput { pressKey(Key.Escape) }
        rule.onNodeWithText("/corrected").assertDoesNotExist()
        rule.runOnIdle { assertEquals(true, cancelled.isCompleted) }
    }

    @Test fun invalidDirectoryStaysEditableAndImeGoSubmitsOnlyCorrectedAddress() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val visits = mutableListOf<String>()
        var dismissed = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, false) {
                Column(Modifier.width(320.dp)) {
                    SshDirectoryEditor("/", busy = false, canForward = false,
                        onNavigate = { visits.add(it) }, onForward = {}, onDismiss = { dismissed++ })
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        rule.onNodeWithContentDescription(context.getString(R.string.files_parent_folders)).assertDoesNotExist()
        val error = rule.onNodeWithText(context.getString(R.string.ssh_files_invalid_path))
        field.performTextReplacement("archive")
        error.assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.ssh_files_go)).assertIsNotEnabled()
        field.performImeAction()
        rule.runOnIdle { assertEquals(0, dismissed); assertEquals(0, visits.size) }
        rule.onNode(hasSetTextAction() and hasText("archive")).performTextReplacement("/archive/")
        error.assertDoesNotExist()
        field.performImeAction()
        rule.runOnIdle { assertEquals(0, dismissed); assertEquals(listOf("/archive"), visits) }
        field.assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun longDirectoryKeepsItsTailAndDismissedAddressIsDiscarded() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val path = "/projects/archive/reports/2026/december"
        val editing = mutableStateOf(false)
        val visits = mutableListOf<String>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    Column(Modifier.width(320.dp)) {
                        DirectoryButton(path, enabled = true, modifier = Modifier.width(160.dp)) { editing.value = true }
                        if (editing.value) SshDirectoryEditor(path, busy = false, canForward = false,
                            onNavigate = { visits.add(it) }, onForward = {}, onDismiss = { editing.value = false })
                    }
                }
            }
        }
        val layouts = mutableListOf<TextLayoutResult>()
        rule.onNodeWithText(path, useUnmergedTree = true)
            .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
        assertEquals(TextOverflow.StartEllipsis, layouts.single().layoutInput.overflow)
        assertEquals(true, layouts.single().isLineEllipsized(0))
        fun edit() {
            rule.onNodeWithText(path).performClick()
            rule.onNode(hasSetTextAction() and hasText(path)).assertIsFocused().performTextInput("/other")
            rule.onNode(hasSetTextAction() and hasText("/other")).assertIsFocused()
        }
        edit()
        rule.onNode(hasSetTextAction()).performKeyInput { pressKey(Key.Escape) }
        rule.onNode(hasSetTextAction()).assertDoesNotExist()
        rule.runOnIdle { assertEquals(emptyList<String>(), visits) }
        edit()
        rule.onNodeWithText(context.getString(R.string.common_cancel)).performClick()
        edit()
        // Android gives the IME first refusal on Back. Test the editor with the keyboard dismissed.
        Espresso.closeSoftKeyboard()
        rule.waitForIdle()
        Espresso.pressBack()
        // Back is dispatched by the activity outside the Compose test clock.
        rule.waitUntil(timeoutMillis = 5_000) { !editing.value }
        rule.onNode(hasSetTextAction()).assertDoesNotExist()
        edit()
        rule.onNodeWithText(context.getString(R.string.ssh_files_go)).performClick()
        rule.runOnIdle { assertEquals(listOf("/other"), visits) }
    }

    @Test fun selectedFileNamesRevealTheirSuffixInBothBrowsers() {
        val name = "quarterly-report-".repeat(4) + "final-17.pdf"
        val selecting = mutableStateOf(false)
        val checked = mutableStateOf(false)
        val ssh = mutableStateOf(false)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    Box(Modifier.width(320.dp)) {
                        val toggle = { checked.value = !checked.value }
                        if (ssh.value) {
                            app.relaxkonos.mobile.ui.servercenter.SshFileRow(
                                SshFileEntry("/$name", name, false, false), selecting.value, checked.value,
                                showingDetails = true, busy = false, onOpen = toggle,
                            ) { Text("menu") }
                        } else {
                            FileEntryRow(
                                RemoteEntry("/$name", name, false, null, null, null), selecting.value, checked.value,
                                limitReached = false, showingDetails = true, batchRunning = false, mutationBusy = false,
                                onOpen = toggle, onDetails = { error("Unexpected navigation") },
                            ) { Text("menu") }
                        }
                    }
                }
            }
        }
        val row = rule.onNodeWithText(name)
        fun checkName(full: Boolean) {
            val layouts = mutableListOf<androidx.compose.ui.text.TextLayoutResult>()
            rule.onNodeWithText(name, useUnmergedTree = true)
                .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
            val layout = layouts.single()
            assertEquals(!full, layout.hasVisualOverflow)
            if (full) assertEquals(name.length, layout.getLineEnd(layout.lineCount - 1))
            else assertEquals(2, layout.lineCount)
        }
        for (isSsh in listOf(false, true)) {
            rule.runOnIdle { ssh.value = isSsh; selecting.value = false }
            row.assertIsSelected()
            checkName(true)
            rule.runOnIdle { selecting.value = true }
            row.assertIsOff()
            checkName(false)
            row.performClick().assertIsOn()
            checkName(true)
            row.performClick().assertIsOff()
            checkName(false)
        }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun multiSelectHasOneKeyboardCheckboxPerFileInBothBrowsers() {
        val ssh = mutableStateOf(false)
        val checked = mutableStateOf(false)
        val busy = mutableStateOf(false)
        lateinit var mode: InputModeManager
        var toggles = 0
        val toggle = { toggles++; checked.value = !checked.value }
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Dark, true) {
                if (ssh.value) {
                    app.relaxkonos.mobile.ui.servercenter.SshFileRow(
                        SshFileEntry("/item", "item", false, false), true, checked.value, false, busy.value, toggle,
                    ) {}
                } else {
                    FileEntryRow(RemoteEntry("/item", "item", false, null, null, null),
                        true, checked.value, false, false, busy.value, false, toggle, { error("Unexpected details") }) {}
                }
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val row = rule.onNodeWithText("item")
        for (remote in listOf(false, true)) {
            rule.runOnIdle { ssh.value = remote; checked.value = false; busy.value = false; toggles = 0 }
            rule.onAllNodes(SemanticsMatcher.expectValue(SemanticsProperties.Role, androidx.compose.ui.semantics.Role.Checkbox),
                useUnmergedTree = true).assertCountEquals(1)
            row.assertIsOff().performSemanticsAction(SemanticsActions.RequestFocus)
            row.performKeyInput { pressKey(Key.Spacebar) }
            row.assertIsOn()
            rule.runOnIdle { assertEquals(1, toggles); busy.value = true }
            row.assertIsOn().assertIsNotEnabled().assertHasNoClickAction()
            rule.runOnIdle { busy.value = false }
            row.performClick().assertIsOff()
            rule.runOnIdle { assertEquals(2, toggles) }
        }
    }

    @Test fun rowSelectionReflectsChecksAndRootOpensPropertiesDirectly() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val file = RemoteEntry("/file", "file", false, null, null, null)
        val entry = mutableStateOf(file)
        val selection = mutableStateOf(false)
        val checked = mutableStateOf(false)
        val running = mutableStateOf(false)
        var visits = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                FileEntryRow(
                    entry.value, selection.value, checked.value, limitReached = false, showingDetails = true,
                    batchRunning = running.value, mutationBusy = false,
                    onOpen = { checked.value = !checked.value }, onDetails = { visits++ },
                ) { Text("menu") }
            }
        }
        val row = rule.onNodeWithText(file.name)
        row.assertIsSelected()
        rule.onNodeWithText("menu").assertIsDisplayed()
        rule.runOnIdle { selection.value = true }
        row.assertIsOff().performClick()
        row.assertIsOn()
        rule.runOnIdle { running.value = true }
        row.assertIsOn().assertIsNotEnabled().assertHasNoClickAction()
        rule.runOnIdle { running.value = false; checked.value = false }
        for (root in listOf(file.copy(path = "/", isDirectory = true), file.copy(isDrive = true))) {
            rule.runOnIdle { entry.value = root; selection.value = true }
            row.assertHasNoClickAction()
            rule.runOnIdle { selection.value = false }
            rule.onNodeWithText("menu").assertDoesNotExist()
            rule.onNodeWithContentDescription(context.getString(R.string.files_detail_title)).performClick()
        }
        rule.runOnIdle { assertEquals(2, visits) }
    }

    @Test fun detailActionsWrapAndOnlyOfferSupportedOperations() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        fun label(id: Int) = rule.onNodeWithText(context.getString(id))
        val file = RemoteEntry("/file", "file", false, null, null, null)
        val entry = mutableStateOf(file)
        val busy = mutableStateOf(true)
        val calls = mutableListOf<String>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                    Box(Modifier.width(280.dp)) {
                        FileDetailActions(entry.value, !busy.value, !busy.value,
                            { calls.add("download") }, { calls.add("rename") },
                            { calls.add(if (it) "move" else "copy") }, { calls.add("delete") })
                    }
                }
            }
        }
        val actions = listOf(R.string.files_action_download, R.string.files_action_rename,
            R.string.files_action_copy, R.string.files_action_move, R.string.common_delete)
        actions.forEach { label(it).assertIsNotEnabled() }
        rule.runOnIdle { busy.value = false }
        actions.forEach { label(it).assertIsDisplayed().performClick() }
        rule.runOnIdle {
            assertEquals(listOf("download", "rename", "copy", "move", "delete"), calls)
            entry.value = file.copy(isDirectory = true)
        }
        label(R.string.files_action_download).assertDoesNotExist()
        label(R.string.files_action_rename).assertIsDisplayed()
        for (root in listOf(file.copy(path = "/", isDirectory = true), file.copy(isDrive = true))) {
            rule.runOnIdle { entry.value = root }
            actions.forEach { label(it).assertDoesNotExist() }
        }
    }

    @Test fun propertyFeedbackSeparatesLoadingAuthorizationAndRetry() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        fun label(id: Int) = rule.onNodeWithText(context.getString(id))
        val loading = mutableStateOf(true)
        val elevation = mutableStateOf(false)
        val calls = mutableListOf<Boolean>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                    Column(Modifier.width(320.dp)) {
                        FilePropertiesFeedback(loading.value, elevation.value, UiMessage(R.string.files_preview_elevation)) {
                            calls.add(it)
                        }
                    }
                }
            }
        }
        label(R.string.common_loading).assertIsDisplayed()
        label(R.string.common_retry).assertDoesNotExist()
        label(R.string.files_detail_unavailable).assertDoesNotExist()
        rule.runOnIdle { loading.value = false; elevation.value = true }
        label(R.string.files_properties_elevation).assertIsDisplayed()
        label(R.string.files_preview_authorize).assertDoesNotExist()
        label(R.string.files_properties_authorize).assertIsDisplayed().performClick()
        rule.runOnIdle { elevation.value = false }
        label(R.string.files_preview_elevation).assertIsDisplayed()
        label(R.string.files_detail_unavailable).assertDoesNotExist()
        label(R.string.common_retry).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(listOf(true, false), calls) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun directoryShortcutsReplaceAndClearSearchFromAFileRow() {
        val query = mutableStateOf("old")
        val selecting = mutableStateOf(false)
        val busy = mutableStateOf(false)
        val search = FileSearchFocus()
        lateinit var mode: InputModeManager
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                val keys = Modifier.fileSelectionEscape(selecting.value, busy.value) { selecting.value = false }
                Column(search.shortcuts(keys, query.value) { query.value = it }) {
                    FileSearchField(query.value, { query.value = it }, "Files", search = search)
                    Text("file.txt", Modifier.clickable { error("File opened") })
                }
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val row = rule.onNodeWithText("file.txt")
        val field = rule.onNode(hasSetTextAction())
        row.performSemanticsAction(SemanticsActions.RequestFocus)
        row.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().performTextInput("new")
        rule.runOnIdle {
            assertEquals("new", query.value)
            selecting.value = true
            busy.value = true
        }
        row.performSemanticsAction(SemanticsActions.RequestFocus)
        row.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        rule.runOnIdle {
            assertTrue(selecting.value)
            assertEquals("new", query.value)
            busy.value = false
        }
        row.assertIsFocused().performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.Escape) } }
        rule.runOnIdle { assertTrue(selecting.value) }
        row.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        rule.runOnIdle {
            assertFalse(selecting.value)
            assertEquals("new", query.value)
        }
        row.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        field.assertIsFocused()
        rule.runOnIdle { assertEquals("", query.value) }
    }

    @Test fun freshNameResultUsesSortedPositionAndIgnoresOtherSessions() {
        val entries = (1..120).map { RemoteEntry("/home/file$it", "file$it", false, null, null, null) }
        val query = mutableStateOf("")
        val pending = mutableStateOf<FileNameResult?>(null)
        val consumed = mutableListOf<String>()
        fun result(login: String = "first") = FileNameResult(login, "/home", "/home/file20", "file20",
            false, UiMessage(R.string.files_renamed, listOf("file20")))
        check(!result().matches(entries[19].copy(isDirectory = true)))
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                val visible = FileBrowserPolicy.visible(entries, query.value, false, FileSort.Name, true)
                val list = rememberFileListState("/home", query.value, "first")
                RevealFileNameResult(pending.value, "first", "/home", visible, list) {
                    consumed.add(it.path)
                    pending.value = null
                }
                LazyColumn(Modifier.height(140.dp), state = list) {
                    items(visible.size) { index -> Text(visible[index].name, Modifier.height(48.dp)) }
                }
            }
        }
        rule.runOnIdle { pending.value = result("previous") }
        rule.onNodeWithText("file120").assertIsDisplayed()
        rule.runOnIdle { assertEquals(emptyList<String>(), consumed); pending.value = result() }
        rule.onNodeWithText("file20").assertIsDisplayed()
        rule.runOnIdle { query.value = "file119"; pending.value = result() }
        rule.onNodeWithText("file119").assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(listOf("/home/file20"), consumed)
            assertEquals(R.string.files_result_hidden, requireNotNull(pending.value).hiddenFeedback.resId)
            query.value = "file2"
        }
        rule.onNodeWithText("file20").assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(listOf("/home/file20", "/home/file20"), consumed)
            query.value = ""
        }
        rule.runOnIdle { assertEquals(2, consumed.size) }
        rule.onNode(hasScrollToIndexAction()).performScrollToIndex(0)
        rule.runOnIdle { query.value = "file119"; pending.value = result() }
        rule.onNodeWithText("file119").assertIsDisplayed()
        rule.runOnIdle { query.value = "" }
        rule.onNodeWithText("file20").assertIsDisplayed()
        rule.runOnIdle { assertEquals(3, consumed.size) }
    }

    @Test fun compactDetailsAndSplitPaneKeepIndependentReadingPositions() {
        val navigator = MobileNavigator(Routes.FILES)
        val expanded = mutableStateOf(false)
        val selected = mutableStateOf<String?>(null)
        val selecting = mutableStateOf(false)
        val session = mutableStateOf("first")
        val query = mutableStateOf("")
        val directory = mutableStateOf("/home")
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                val pixels = androidx.compose.ui.platform.LocalWindowInfo.current.containerSize
                val density = minOf(LocalDensity.current.density, pixels.width / 960f, pixels.height / 600f)
                CompositionLocalProvider(LocalDensity provides Density(density)) {
                    androidx.activity.compose.BackHandler(enabled = !navigator.isAtDestinationRoot) { navigator.pop() }
                    Column(Modifier.requiredSize(if (expanded.value) 960.dp else 340.dp, if (expanded.value) 600.dp else 240.dp)) {
                        FilePanes(navigator, expanded.value, session.value, directory.value, query.value, selected.value, selecting.value,
                            list = { modifier, state, open ->
                                LazyColumn(modifier.testTag("list"), state = state) {
                                    items(80) { index ->
                                        androidx.compose.material3.TextButton(onClick = {
                                            selected.value = "/home/$index"
                                            open()
                                        }) { Text("file-$index") }
                                    }
                                }
                            },
                            detail = { modifier, state, back ->
                                Column(modifier) {
                                    if (back != null) androidx.compose.material3.TextButton(onClick = back) { Text("Back") }
                                    Column(Modifier.weight(1f).testTag("properties").verticalScroll(state)) {
                                        repeat(30) { Text("property-$it", Modifier.height(48.dp)) }
                                    }
                                }
                            })
                    }
                }
            }
        }
        val list = rule.onNodeWithTag("list")
        list.performScrollToIndex(16)
        rule.runOnIdle { query.value = "file" }
        list.performScrollToIndex(42)
        rule.onNodeWithText("file-42").performClick()
        list.assertDoesNotExist()
        rule.onNodeWithText("property-29").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { expanded.value = true }
        list.assertWidthIsAtLeast(479.dp)
        rule.onNodeWithText("property-29").assertIsDisplayed()
        rule.onNodeWithText("file-42").assertIsDisplayed()
        rule.onNodeWithText("file-43").performClick()
        rule.onNodeWithText("property-0").assertIsDisplayed()
        rule.runOnIdle { expanded.value = false }
        rule.onNodeWithText("Back").performClick()
        rule.onNodeWithText("file-42").assertIsDisplayed()
        rule.runOnIdle {
            assertTrue(navigator.isAtDestinationRoot)
            expanded.value = true
        }
        rule.runOnIdle { expanded.value = false }
        rule.onNodeWithText("file-42").assertIsDisplayed()
        rule.runOnIdle { expanded.value = true }
        rule.onNodeWithText("file-44").performClick()
        rule.onNodeWithText("property-18").performScrollTo().assertIsDisplayed()
        // Compare the same row relative to the top of the reader, not the bottom of a taller pane.
        fun rowOffset() = rule.onNodeWithText("property-7").assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top -
            rule.onNodeWithTag("properties").fetchSemanticsNode().boundsInRoot.top
        val offset = rowOffset()
        rule.runOnIdle {
            assertTrue(navigator.isAtDestinationRoot)
            expanded.value = false
        }
        assertEquals(offset, rowOffset(), 1f)
        rule.runOnIdle { assertEquals(Routes.FILES_DETAIL, navigator.route) }
        Espresso.pressBack()
        rule.onNodeWithText("file-42").assertIsDisplayed()
        rule.runOnIdle {
            assertTrue(navigator.isAtDestinationRoot)
            expanded.value = true
        }
        rule.onNodeWithText("file-43").performClick()
        rule.runOnIdle { selecting.value = true }
        rule.runOnIdle { expanded.value = false }
        rule.onNodeWithText("file-42").assertIsDisplayed()
        rule.runOnIdle {
            assertTrue(navigator.isAtDestinationRoot)
            selecting.value = false
            query.value = ""
        }
        rule.onNodeWithText("file-16").assertIsDisplayed().performClick()
        rule.runOnIdle {
            directory.value = "/home/16"
            selected.value = null
        }
        rule.onNodeWithText("file-0").assertIsDisplayed()
        rule.runOnIdle { assertEquals(Routes.FILES, navigator.route) }
        list.performScrollToIndex(35)
        rule.runOnIdle { session.value = "second" }
        rule.onNodeWithText("file-0").assertIsDisplayed()
    }

    @Test fun folderHistoryConsumesEachParentOnceAndClearsOnLogout() {
        val history = FolderReturnHistory()
        history.enter("/", "/home")
        history.enter("/home", "/home/first")
        history.enter("/home", "/home/second")
        assertEquals("/home/second", history.take("/home"))
        assertEquals(null, history.take("/home"))
        history.clear()
        assertEquals(null, history.take("/"))
    }

    @Test fun folderReturnWaitsForFreshListingAndNeverCrossesSessions() {
        val path = mutableStateOf("/home")
        val session = mutableStateOf("first")
        val ready = mutableStateOf(true)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                val parent = path.value
                val list = rememberFileListState(parent, "", session.value)
                val rememberFolder = rememberFolderReturn(parent, ready.value, list, session.value) { child ->
                    if (child == "$parent/60") 60 else -1
                }
                LazyColumn(Modifier.height(140.dp).testTag("entries"), state = list) {
                    items(80) { index ->
                        val child = "$parent/$index"
                        Text(child, Modifier.height(48.dp).clickable { rememberFolder(child); path.value = child })
                    }
                }
            }
        }
        val list = rule.onNodeWithTag("entries")
        list.performScrollToIndex(60)
        rule.onNodeWithText("/home/60").performClick()
        rule.onNodeWithText("/home/60/0").assertIsDisplayed()
        rule.runOnIdle { ready.value = false; path.value = "/home" }
        rule.onNodeWithText("/home/0").assertIsDisplayed()
        rule.runOnIdle { ready.value = true }
        rule.onNodeWithText("/home/60").assertIsDisplayed().performClick()
        rule.onNodeWithText("/home/60/0").assertIsDisplayed()
        rule.runOnIdle { session.value = "second"; path.value = "/home" }
        rule.onNodeWithText("/home/0").assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun fileSearchReturnsToFirstRowAndKeepsTypingFocusWhenCleared() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        val query = mutableStateOf("")
        val path = mutableStateOf("/home")
        val host = mutableStateOf("first")
        val search = FileSearchFocus()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.width(300.dp)) {
                    FileSearchField(query.value, { query.value = it }, "Files", focusOnOpen = true, search = search,
                        noMatches = query.value == "missing")
                    if (query.value == "missing") NoFileMatches(onClear = { refocus -> search.clear(refocus) { query.value = it } })
                    LazyColumn(Modifier.height(120.dp).testTag("entries"),
                        state = rememberFileListState(path.value, query.value, host.value)) {
                        items(80, key = { it }) { Text("file-$it", Modifier.height(48.dp)) }
                    }
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        val entries = rule.onNodeWithTag("entries")
        field.assertIsFocused()
        entries.performScrollToIndex(40)
        field.performTextReplacement("　 ")
        rule.onNodeWithText("file-40").assertIsDisplayed()
        field.performTextReplacement("file")
        field.performImeAction()
        rule.onNodeWithText("file-0").assertIsDisplayed()
        entries.performScrollToIndex(20)
        field.performTextReplacement("　ＦＩＬＥ  ")
        rule.onNodeWithText("file-20").assertIsDisplayed()
        rule.runOnIdle { assertEquals("　ＦＩＬＥ  ", query.value) }
        field.performTextReplacement("file name")
        rule.onNodeWithText("file-0").assertIsDisplayed()
        entries.performScrollToIndex(25)
        field.performTextReplacement("NAME　file name")
        rule.onNodeWithText("file-25").assertIsDisplayed()
        rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search)).performClick()
        field.assertIsFocused()
        rule.runOnIdle { assertEquals("", query.value) }
        rule.onNodeWithText("file-40").assertIsDisplayed()
        field.performTextInput("missing")
        field.performImeAction()
        field.assertIsFocused().performTextInput("file")
        rule.runOnIdle { assertEquals("file", query.value) }
        field.performTextReplacement("missing")
        field.performKeyInput { pressKey(Key.Enter) }
        field.performTextInput("file")
        rule.runOnIdle { assertEquals("file", query.value) }
        field.performTextReplacement("missing")
        rule.onNodeWithText(context.getString(R.string.catalog_clear_search)).performTouchInput { click() }
        field.assertIsNotFocused()
        rule.onNodeWithText("file-40").assertIsDisplayed()
        rule.runOnIdle { host.value = "second" }
        rule.onNodeWithText("file-0").assertIsDisplayed()
        entries.performScrollToIndex(40)
        rule.runOnIdle { path.value = "/tmp" }
        rule.onNodeWithText("file-0").assertIsDisplayed()
    }

    private fun capture(name: String) {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val bitmap = rule.onNodeWithTag("transfer").captureToImage().asAndroidBitmap()
        java.io.File(context.getExternalFilesDir(null), name).outputStream().use {
            bitmap.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)
        }
    }

    @Test fun narrowUploadFailureOffersBothActionsForTheCorrectEntry() {
        val entry = UploadResumeEntry("test", "id", "/", "long-document-name.txt", "test", "source", 25, 100, 1)
        val state = UploadState(entry.fileName, UploadStage.Uploading, 25, 0, 100, uploadId = entry.uploadId,
            loginId = "login", failure = UploadFailure.Network)
        var resumed: UploadResumeEntry? = null
        var discarded: UploadResumeEntry? = null
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                    Box(Modifier.width(320.dp).testTag("transfer")) {
                        FileUploadProgress("login", state, listOf(entry), false, {}, { resumed = it }, { discarded = it }, {}, {})
                    }
                }
            }
        }
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        capture("upload-actions.png")
        rule.onNodeWithText(context.getString(R.string.files_upload_resume)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(entry, resumed); assertEquals(null, discarded) }
        rule.onNodeWithText(context.getString(R.string.files_upload_discard)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(null, discarded) }
        rule.onNodeWithText(context.getString(R.string.files_upload_discard_body, entry.fileName, "/")).assertExists()
        rule.onNodeWithText(context.getString(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(null, discarded) }
        val label = context.getString(R.string.files_upload_discard)
        rule.onNodeWithText(label).performClick()
        rule.onNode(hasText(label) and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle { assertEquals(entry, discarded) }
    }

    @Test fun directoryAndSshSearchUseTheSameNaturalNameOrder() {
        val names = listOf("part10.txt", "part3.txt", "part2.txt", "other.txt", "part01.txt")
        val files = names.map { RemoteEntry("/$it", it, it == "part3.txt", null, null, null) }
        val ssh = SshFilesUiState(search = "PART .txt", entries = files.map {
            SshFileEntry(it.path, it.name, it.isDirectory, false)
        })
        for (descending in listOf(false, true)) {
            val sorted = listOf("part01.txt", "part2.txt", "part10.txt")
            val expected = listOf("part3.txt") + if (descending) sorted.reversed() else sorted
            assertEquals(expected, FileBrowserPolicy.visible(files, "PART .txt", false, FileSort.Name, descending).map { it.name })
            assertEquals(expected, ssh.copy(descending = descending).visibleEntries.map { it.name })
        }
    }

    @Test fun sortMenuAnnouncesCurrentOrderAndKeepsFieldAndDirectionIndependent() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        fun label(id: Int) = context.getString(id)
        val sort = mutableStateOf(FileSort.Name)
        val descending = mutableStateOf(false)
        val enabled = mutableStateOf(true)
        val cache = mutableStateOf(false)
        var changes = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    Column(Modifier.width(260.dp)) {
                        FileSortButton(sort.value, descending.value, enabled.value) { field, reverse ->
                            changes++
                            sort.value = field
                            descending.value = reverse
                        }
                        FileMenuToggle(label(R.string.files_cache_enabled), cache.value) { cache.value = !cache.value }
                    }
                }
            }
        }
        val button = rule.onNodeWithContentDescription(label(R.string.files_sort))
        button.performClick()
        rule.onNodeWithText(label(R.string.files_sort_name)).assertIsSelected()
        rule.onNodeWithText(label(R.string.files_sort_ascending)).assertIsSelected()
        rule.onNodeWithText(label(R.string.files_sort_size)).assertIsNotSelected().performClick()
        button.performClick()
        rule.onNodeWithText(label(R.string.files_sort_size)).assertIsSelected()
        rule.onNodeWithText(label(R.string.files_sort_descending)).performClick()
        val summary = label(R.string.files_sort_size) + " · " + label(R.string.files_sort_descending)
        button.assert(SemanticsMatcher.expectValue(SemanticsProperties.StateDescription, summary)).performClick()
        rule.onNodeWithText(label(R.string.files_sort_descending)).assertIsSelected().performClick()
        rule.runOnIdle { assertEquals(2, changes) }
        button.performClick()
        rule.runOnIdle { enabled.value = false }
        button.assertIsNotEnabled()
        rule.onNodeWithText(label(R.string.files_sort_name)).assertDoesNotExist()
        val option = rule.onNodeWithText(label(R.string.files_cache_enabled))
        option.assertIsOff().performClick()
        option.assertIsOn()
    }

    @Test fun copyAndCutReturnToBrowsingOnlyAfterCapturingTheSelection() {
        val file = RemoteEntry("/file", "file", false, null, null, null)
        val selection = FileSelection()
        for (move in listOf(false, true)) {
            selection.toggle()
            selection.check(file)
            assertEquals(null, selection.capture(emptyList(), emptyList(), move))
            assertEquals(true, selection.active)
            assertEquals(setOf(file.path), selection.paths)
            val target = requireNotNull(selection.capture(listOf(file), listOf(file), move))
            assertEquals(if (move) FileBatchAction.Move else FileBatchAction.Copy, target.action)
            assertEquals(listOf(file), target.entries)
            assertEquals(false, selection.active)
            assertEquals(emptySet<String>(), selection.paths)
            assertEquals(null, selection.capture(listOf(file), listOf(file), move))
        }
    }

    @Test fun fullSelectionAllowsSwappingFilesAndCountsHiddenChecks() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val limit = FileBrowserPolicy.MAX_BATCH
        val entries = (1..limit + 1).map { RemoteEntry("/$it", "file-$it", false, null, null, null) }
        val visible = listOf(entries.first(), entries.last())
        val selection = FileSelection().apply { toggle(); selectVisible(entries) }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                androidx.compose.foundation.layout.Column {
                    FileSelectionActions(selection.paths, visible, true, false,
                        { selection.selectVisible(visible) }, selection::clearChecks, selection::toggle, {}, {})
                    visible.forEach { entry ->
                        FileEntryRow(entry, true, entry.path in selection.paths, selection.paths.size >= limit,
                            false, false, false, { selection.check(entry) }, { error("Unexpected details") }) {}
                    }
                }
            }
        }
        val summary = context.getString(R.string.files_selection_filtered, limit, limit - 1)
        val warning = rule.onNodeWithText(context.getString(R.string.files_selection_limit, summary))
        val first = rule.onNodeWithText(entries.first().name)
        val last = rule.onNodeWithText(entries.last().name)
        warning.assertIsDisplayed()
        last.assertIsOff().assertIsNotEnabled().assertHasNoClickAction()
        first.assertIsOn().assertIsEnabled().performClick()
        warning.assertDoesNotExist()
        last.assertIsEnabled().performClick().assertIsOn()
        first.assertIsOff().assertIsNotEnabled()
        warning.assertIsDisplayed()
        rule.runOnIdle { assertEquals(entries.drop(1).map { it.path }.toSet(), selection.paths) }
    }

    @Test fun filteredSelectionReportsUnseenFilesAndProtectsEmptyResults() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val first = RemoteEntry("/first", "first", false, null, null, null)
        val second = first.copy(path = "/second", name = "second")
        val selection = FileSelection().apply { toggle(); check(first); check(second) }
        val visible = mutableStateOf(listOf(first))
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                androidx.compose.foundation.layout.Column {
                    FileSelectionActions(selection.paths, visible.value, true, false,
                        { selection.selectVisible(visible.value) }, selection::clearChecks, selection::toggle, {}, {})
                }
            }
        }
        val restrict = rule.onNodeWithText(context.getString(R.string.files_select_only_visible))
        rule.onNodeWithText(context.getString(R.string.files_selection_filtered, 2, 1)).assertIsDisplayed()
        rule.runOnIdle { visible.value = emptyList() }
        rule.onNodeWithText(context.getString(R.string.files_selection_filtered, 2, 2)).assertIsDisplayed()
        restrict.assertIsNotEnabled()
        rule.runOnIdle {
            assertEquals(setOf(first.path, second.path), selection.paths)
            visible.value = listOf(second)
        }
        restrict.performClick()
        rule.runOnIdle { assertEquals(setOf(second.path), selection.paths) }
        restrict.assertDoesNotExist()
        val clear = rule.onNodeWithText(context.getString(R.string.files_clear_checks))
        clear.performClick()
        rule.runOnIdle {
            assertTrue(selection.active)
            assertTrue(selection.paths.isEmpty())
            assertEquals(listOf(second), visible.value)
            visible.value = listOf(first.copy(path = "/", isDirectory = true)) +
                (1..FileBrowserPolicy.MAX_BATCH + 1).map { first.copy(path = "/$it") }
        }
        rule.onNodeWithText(context.getString(R.string.files_select_first_visible, FileBrowserPolicy.MAX_BATCH)).performClick()
        rule.runOnIdle { assertEquals((1..FileBrowserPolicy.MAX_BATCH).map { "/$it" }.toSet(), selection.paths) }
        clear.performClick()
        rule.runOnIdle { assertTrue(selection.paths.isEmpty()); assertTrue(selection.active) }
    }

    @Test fun narrowSelectionAndClipboardExposeActionsWithoutHorizontalScrolling() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val count = mutableStateOf(0)
        val action = mutableStateOf(FileBatchAction.Copy)
        val file = RemoteEntry("/file", "file", false, null, null, null)
        val calls = mutableListOf<String>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                    FileBrowserLayout("/", browsing = true, modifier = Modifier.requiredSize(280.dp, 360.dp),
                        controls = {
                            FileSelectionActions(if (count.value == 0) emptySet() else setOf(file.path), listOf(file), true, false, { count.value = 1 }, { count.value = 0 }, { count.value = 0 },
                                { move -> action.value = if (move) FileBatchAction.Move else FileBatchAction.Copy },
                                { calls.add("delete") })
                            FileClipboardActions(FileBatchTarget(listOf(file), action.value), true, true,
                                { calls.add("paste") }, { calls.add("clear") })
                        }) { Text("Directory", it) }
                }
            }
        }
        fun click(label: Int) = rule.onNodeWithText(context.getString(label)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(context.getString(R.string.files_cut)).assertDoesNotExist()
        click(R.string.files_select_visible)
        click(R.string.files_cut)
        rule.onNodeWithText(context.getString(R.string.files_clipboard_move, 1)).performScrollTo().assertIsDisplayed()
        click(R.string.files_action_copy)
        rule.onNodeWithText(context.getString(R.string.files_clipboard_copy, 1)).performScrollTo().assertIsDisplayed()
        click(R.string.common_delete)
        click(R.string.files_paste)
        click(R.string.files_clipboard_clear)
        click(R.string.files_selection_done)
        rule.runOnIdle {
            assertEquals(0, count.value)
            assertEquals(listOf("delete", "paste", "clear"), calls)
        }
    }

    @Test fun pendingUploadsRemainReachableWithoutPushingFilesOffScreen() {
        val pending = (1..4).map {
            UploadResumeEntry("test", "$it", "/Projects/$it", "report-$it.txt", "test", "source", 25, 100, 1)
        }
        var resumed: UploadResumeEntry? = null
        val path = mutableStateOf("/home")
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    FileBrowserLayout(path.value, browsing = true, modifier = Modifier.requiredSize(320.dp, 300.dp),
                        controls = {
                            Text("Folder", Modifier.height(48.dp))
                            FileResumableUploads("login", pending, { resumed = it }, {})
                        }) { modifier ->
                        LazyColumn(modifier.testTag("files"), state = rememberFileListState(path.value, "")) {
                            items(60) { Text("Record $it", Modifier.height(48.dp)) }
                        }
                    }
                }
            }
        }
        rule.onNodeWithTag("files").assertHeightIsAtLeast(100.dp).performScrollToIndex(30)
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.onAllNodesWithText(context.getString(R.string.files_upload_resume))[3]
            .performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText("Record 30").assertIsDisplayed()
        rule.runOnIdle { assertEquals(pending.last(), resumed); path.value = "/next" }
        rule.onNodeWithText("Folder").assertIsDisplayed()
        rule.onNodeWithText("Record 0").assertIsDisplayed()
    }

    @Test fun sameNameUploadConfirmationNeverMovesToAnotherEntryOrLogin() {
        val first = UploadResumeEntry("test", "a", "/Projects/Alpha", "report.txt", "test", "source", 25, 100, 1)
        val second = first.copy(uploadId = "b", targetDirectoryPath = "/Projects/Beta")
        val pending = mutableStateOf(listOf(first, second))
        val login = mutableStateOf("one")
        val discarded = mutableListOf<UploadResumeEntry>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                    Box(Modifier.width(320.dp).testTag("transfer")) {
                        FileResumableUploads(login.value, pending.value, {}, { discarded.add(it) })
                    }
                }
            }
        }
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val label = context.getString(R.string.files_upload_discard)
        val title = context.getString(R.string.files_upload_discard_title)
        capture("upload-pending.png")
        rule.onAllNodesWithText(label)[0].performClick()
        rule.onNodeWithText(context.getString(R.string.files_upload_discard_body, first.fileName, first.targetDirectoryPath)).assertExists()
        rule.runOnIdle { pending.value = listOf(second) }
        rule.onNodeWithText(title).assertDoesNotExist()
        rule.onNodeWithText(label).performClick()
        rule.runOnIdle { login.value = "two" }
        rule.onNodeWithText(title).assertDoesNotExist()
        rule.runOnIdle { assertEquals(emptyList<UploadResumeEntry>(), discarded) }
    }

    @Test fun interruptedUploadWithoutResumeRecordDoesNotPromiseSavedProgress() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val state = UploadState("sample.txt", UploadStage.Preparing, 0, 0, null,
            loginId = "login", failure = UploadFailure.Network)
        rule.setContent {
            FileUploadProgress("login", state, emptyList(), false, {}, {}, {}, {}, {})
        }
        rule.onNodeWithText(context.getString(R.string.files_upload_interrupted)).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.files_upload_failed_network)).assertDoesNotExist()
        rule.onNodeWithText(context.getString(R.string.files_upload_resume)).assertDoesNotExist()
        rule.onNodeWithText(context.getString(R.string.common_dismiss)).assertIsDisplayed()
    }

    @Test fun shortDestinationKeepsFilesAndBothTransferActionsReachable() {
        val entry = UploadResumeEntry("test", "id", "/", "report.txt", "test", "source", 25, 100, 1)
        val state = UploadState(entry.fileName, UploadStage.Uploading, 25, 0, 100, uploadId = entry.uploadId,
            loginId = "login", failure = UploadFailure.Network)
        val busy = mutableStateOf(true)
        var stops = 0
        var resumed: UploadResumeEntry? = null
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    FilesDestinationLayout(
                        modifier = Modifier.requiredSize(320.dp, 300.dp),
                        feedback = {
                            if (busy.value) {
                                Text("Message", Modifier.height(120.dp))
                                Text("End of message")
                            }
                        },
                        transfers = {
                            if (busy.value) {
                                FileBatchProgress("/long/path", 1, 4, false, { stops++ })
                                FileUploadProgress("login", state, listOf(entry), false, {}, { resumed = it }, {}, {}, {})
                            }
                        },
                    ) {
                        LazyColumn(Modifier.fillMaxSize().testTag("files")) {
                            items(60) { Text("Record $it", Modifier.height(48.dp)) }
                        }
                    }
                }
            }
        }
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.onNodeWithTag("files").assertHeightIsAtLeast(119.dp).performScrollToIndex(20)
        rule.onNodeWithText("End of message").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.files_upload_resume)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(context.getString(R.string.files_batch_stop)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText("Record 20").assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, stops); assertEquals(entry, resumed); busy.value = false }
        rule.onNodeWithTag("files").assertHeightIsAtLeast(299.dp)
        rule.onNodeWithText("Record 20").assertIsDisplayed()
    }

    @Test fun narrowBatchKeepsProgressAndStopReachableWhenCollapsed() {
        val device = InstrumentationRegistry.getInstrumentation()
        fun label(id: Int) = device.targetContext.getString(id)
        val path = "/documents/" + "long-name-".repeat(18) + "plan.txt"
        val stopping = mutableStateOf(false)
        var stops = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.8f)) {
                    Box(Modifier.width(320.dp).testTag("transfer")) {
                        FileBatchProgress(path, 1, 4, stopping.value, { stops++; stopping.value = true })
                    }
                }
            }
        }
        rule.onNodeWithText(path).assertIsDisplayed()
        capture("batch-expanded.png")
        val collapse = label(R.string.common_collapse)
        val expand = label(R.string.common_expand)
        val stop = label(R.string.files_batch_stop)
        rule.onNodeWithContentDescription(collapse).performClick()
        rule.onNodeWithText(path).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.files_batch_stop_hint)).assertDoesNotExist()
        rule.onNode(hasProgressBarRangeInfo(ProgressBarRangeInfo(0.25f, 0f..1f))).assertIsDisplayed()
        capture("batch-collapsed.png")
        rule.onNodeWithText(stop).assertIsDisplayed().performClick()
        rule.onNodeWithText(stop).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.files_batch_stopping_title)).assertIsDisplayed()
        rule.onNodeWithContentDescription(expand).performClick()
        rule.onNodeWithText(label(R.string.files_batch_stopping)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, stops) }
    }

    @Test fun progressShowsPercentOnlyDuringMeasuredTransfer() {
        val transfer = mutableStateOf(UploadState("sample.txt", UploadStage.Uploading, 25, 0, 100, loginId = "login"))
        rule.setContent {
            FileUploadProgress("login", transfer.value, emptyList(), false, {}, {}, {}, {}, {})
        }
        rule.onNodeWithText("25%", substring = true).assertIsDisplayed()
        rule.runOnIdle { transfer.value = transfer.value.copy(confirmedBytes = 99_999_999, totalBytes = 100_000_000) }
        rule.onNodeWithText("99%", substring = true).assertIsDisplayed()
        rule.runOnIdle { transfer.value = transfer.value.copy(confirmedBytes = 25, totalBytes = 0) }
        rule.onNodeWithText("%", substring = true).assertDoesNotExist()
        rule.runOnIdle { transfer.value = transfer.value.copy(totalBytes = 100, resynchronising = true) }
        rule.onNodeWithText("%", substring = true).assertDoesNotExist()
        rule.runOnIdle { transfer.value = transfer.value.copy(resynchronising = false, totalBytes = null) }
        rule.onNodeWithText(android.text.format.Formatter.formatFileSize(InstrumentationRegistry.getInstrumentation().targetContext, 25L)).assertIsDisplayed()
        rule.onNodeWithText("%", substring = true).assertDoesNotExist()
        rule.runOnIdle { transfer.value = transfer.value.copy(stage = UploadStage.Committing, totalBytes = 25) }
        rule.onNodeWithText("%", substring = true).assertDoesNotExist()
    }

    @Test fun switchingLoginHidesOldProgressAndCancelUntilANewTransferStarts() {
        val login = mutableStateOf("first")
        val transfer = mutableStateOf(UploadState("private.txt", UploadStage.Uploading, 10, 0, 100, loginId = "first"))
        val cancel = InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.common_cancel)
        var cancellations = 0
        rule.setContent {
            FileUploadProgress(login.value, transfer.value, emptyList(), false, {}, {}, {}, {}, { cancellations++ })
        }
        rule.onNodeWithText("private.txt").assertIsDisplayed()
        rule.onNodeWithText(cancel).assertIsDisplayed()
        rule.runOnIdle { login.value = "next" }
        rule.onNodeWithText("private.txt").assertDoesNotExist()
        rule.onNodeWithText(cancel).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(0, cancellations)
            transfer.value = transfer.value.copy(fileName = "new.txt", loginId = login.value)
        }
        rule.onNodeWithText("new.txt").assertIsDisplayed()
        rule.onNodeWithText(cancel).performClick()
        rule.runOnIdle { assertEquals(1, cancellations) }
    }

    @Test fun selectionConsumesBackBeforeDirectoryNavigationAndAtRoot() {
        val selecting = mutableStateOf(true)
        val busy = mutableStateOf(true)
        val canGoUp = mutableStateOf(true)
        var selectionsClosed = 0
        var ups = 0
        var exits = 0
        rule.setContent {
            BackHandler { exits++ }
            FilesDirectoryBackHandler(canGoUp.value, busy.value, selecting.value, "",
                { selectionsClosed++; selecting.value = false }, {}, { ups++; canGoUp.value = false })
            Text("Selected files")
        }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(0, selectionsClosed); assertEquals(0, ups); busy.value = false }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, selectionsClosed); assertEquals(0, ups); assertEquals(0, exits) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); selecting.value = true }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(2, selectionsClosed); assertEquals(0, exits) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, exits) }
    }

    @Test fun backClearsSearchAndRestoresDirectoryBeforeLeavingEvenAtRoot() {
        val query = mutableStateOf("")
        val selecting = mutableStateOf(false)
        val busy = mutableStateOf(false)
        val canGoUp = mutableStateOf(true)
        var exits = 0
        var ups = 0
        rule.setContent {
            BackHandler { exits++ }
            FilesDirectoryBackHandler(canGoUp.value, busy.value, selecting.value, query.value,
                { selecting.value = false }, { query.value = "" }, { ups++; canGoUp.value = false })
            Column {
                FileSearchField(query.value, { query.value = it }, "Files")
                LazyColumn(Modifier.height(120.dp).testTag("directory"),
                    state = rememberFileListState("/home", query.value)) {
                    items(80, key = { it }) { Text("file-$it", Modifier.height(48.dp)) }
                }
            }
        }
        rule.onNodeWithTag("directory").performScrollToIndex(40)
        rule.runOnIdle { query.value = "file"; selecting.value = true; busy.value = true }
        rule.onNodeWithText("file-0").assertIsDisplayed()
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(true, selecting.value); busy.value = false }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(false, selecting.value); assertEquals("file", query.value) }
        Espresso.pressBackUnconditionally()
        rule.onNodeWithText("file-40").assertIsDisplayed()
        rule.runOnIdle { assertEquals("", query.value); assertEquals(0, ups) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); query.value = "missing" }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals("", query.value); assertEquals(0, exits); assertEquals(1, ups) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, exits) }
    }

    @Test fun systemBackRespectsMutationThenGoesUpAndFallsThroughAtRoot() {
        val canGoUp = mutableStateOf(true)
        val busy = mutableStateOf(true)
        var ups = 0
        var exits = 0
        rule.setContent {
            BackHandler { exits++ }
            FilesDirectoryBackHandler(canGoUp.value, busy.value, false, "", {}, {}) { ups++; canGoUp.value = false }
            Text("File browser")
        }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(0, ups); assertEquals(0, exits); busy.value = false }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); assertEquals(0, exits) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); assertEquals(1, exits); busy.value = true }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); assertEquals(1, exits) }
    }
}
