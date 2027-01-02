package app.relaxkonos.mobile.ui.editor

import android.accessibilityservice.AccessibilityServiceInfo
import android.graphics.Bitmap
import android.graphics.Rect
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import android.view.accessibility.AccessibilityWindowInfo
import androidx.activity.ComponentActivity
import androidx.compose.material3.Text
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.unit.dp
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelStore
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.filters.SdkSuppress
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.TextEditorRepository
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.runBlocking
import java.io.File
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class TextEditorFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private val file = RemoteTextFile("/review.txt", "original", "a".repeat(64), "utf-8", false, "none")
    private var readFile = file
    private val receipt = CompletableDeferred<ApiResult<RemoteTextFile>>()
    private var writes = 0
    private var savedCallbacks = 0
    private lateinit var editor: TextEditorViewModel
    private val closed = mutableStateOf(false)
    private val darkTheme = mutableStateOf(false)

    private fun showEditor(existingFile: Boolean = true, source: RemoteTextFile = file) {
        readFile = source
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", emptySet()),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun textFile(serverUrl: String, accessToken: String, path: String) = ApiResult.Success(readFile)
            override suspend fun saveTextFile(serverUrl: String, accessToken: String, file: RemoteTextFile, content: String): ApiResult<RemoteTextFile> {
                writes++
                return receipt.await()
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://editor-review.invalid"), "review", "test".toCharArray()) {} }
        rule.runOnUiThread {
            rule.activity.window.setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
            editor = TextEditorViewModel(session, TextEditorRepository(gateway, session))
            store.put("editor", editor)
            editor.start(session.state.value as SessionState.Active, source.path.takeIf { existingFile })
        }
        rule.setContent { RelaxKonOSTheme(colorMode = if (darkTheme.value) ColorMode.Dark else ColorMode.Light, highContrast = false) {
            if (closed.value) Text("Parent page")
            else TextEditorContent(editor, source.path.takeIf { existingFile }, { savedCallbacks++ }, { closed.value = true })
        } }
        rule.waitUntil(5_000) { !editor.busy && (!existingFile || editor.baseline != null) }
    }

    @After fun cleanup() { rule.runOnUiThread { store.clear() } }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardAndTouchNavigateThenReplaceOnlyTheChosenOccurrence() {
        showEditor()
        val source = "one ONE one"
        val body = rule.onNode(hasSetTextAction() and hasText("original"))
        body.performTextReplacement(source)
        Espresso.closeSoftKeyboard()
        val field = rule.onNode(hasSetTextAction() and hasText(source))
        field.performTextInputSelection(TextRange(0, 3))
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        rule.onNode(hasSetTextAction() and hasText("one")).assertExists()
        rule.onNodeWithText("1 / 2").assertExists()
        rule.onNodeWithText(text(R.string.editor_find_previous)).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(TextRange(8, 11), editor.value.selection) }
        field.performKeyInput { pressKey(Key.F3) }
        rule.runOnIdle { assertEquals(TextRange(0, 3), editor.value.selection) }
        field.performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.F3) } }
        rule.runOnIdle { assertEquals(TextRange(8, 11), editor.value.selection) }
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.H) } }
        rule.onNodeWithText("2 / 2").assertExists()
        rule.onNodeWithText(text(R.string.editor_replace)).performTextInput("two")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.editor_replace_selected)).performScrollTo().performClick()
        rule.runOnIdle {
            assertEquals("one ONE two", editor.value.text)
            assertEquals(TextRange(11), editor.value.selection)
            assertEquals(0, writes)
        }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun missingRepeatSearchKeepsQueryAndDocumentSelectionSeparate() {
        showEditor()
        val field = rule.onNode(hasSetTextAction() and hasText("original"))
        field.performTextInputSelection(TextRange(0, 3))
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        rule.onNodeWithText(text(R.string.editor_replace)).performTextInput("saved")
        rule.onNodeWithText(text(R.string.editor_find)).performClick().performImeAction()
        field.performTextReplacement("changed")
        val edited = rule.onNode(hasSetTextAction() and hasText("changed"))
        edited.performTextInputSelection(TextRange(1, 4))
        edited.performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.F3) } }
        val find = rule.onNode(hasSetTextAction() and hasText("ori")).assertIsFocused()
        assertEquals(TextRange(0, 3), find.fetchSemanticsNode().config[SemanticsProperties.TextSelectionRange])
        rule.onNodeWithText(text(R.string.editor_no_matches)).assertExists()
        rule.onNode(hasSetTextAction() and hasText("saved")).assertExists()
        rule.runOnIdle {
            assertEquals(TextRange(1, 4), editor.value.selection)
            assertEquals("changed", editor.value.text)
        }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun findFieldNavigatesWithoutEditingOrClosingOnMiss() {
        showEditor()
        val source = "one two one three one"
        rule.onNode(hasSetTextAction() and hasText("original")).performTextReplacement(source)
        val field = rule.onNode(hasSetTextAction() and hasText(source))
        field.performTextInputSelection(TextRange(0, 3))
        fun openFind() {
            field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
            rule.onNode(hasSetTextAction() and hasText("one")).assertIsFocused()
        }
        openFind()
        val find = rule.onNodeWithText(text(R.string.editor_find))
        find.performTextReplacement("absent")
        find.performImeAction()
        find.assertIsFocused()
        rule.onNodeWithText(text(R.string.editor_no_matches)).assertExists()
        assertEquals(TextRange(0, 6), find.fetchSemanticsNode().config[SemanticsProperties.TextSelectionRange])
        find.performTextInput("one")
        find.performImeAction()
        rule.runOnIdle { assertEquals(TextRange(8, 11), editor.value.selection) }
        openFind()
        find.performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.Enter) } }
        rule.runOnIdle { assertEquals(TextRange(0, 3), editor.value.selection) }
        openFind()
        find.performKeyInput { pressKey(Key.Enter) }
        rule.runOnIdle {
            assertEquals(TextRange(8, 11), editor.value.selection)
            assertEquals(source, editor.value.text)
            assertEquals(0, writes)
        }
    }

    @Test fun replaceAllShowsNonOverlappingCountAndUpdatesAfterEditing() {
        showEditor()
        rule.onNode(hasSetTextAction() and hasText("original")).performTextReplacement("aaaaa")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.editor_search_replace)).performClick()
        rule.onNodeWithText(text(R.string.editor_find)).performTextInput("aa")
        rule.onNodeWithText(text(R.string.editor_replace)).performTextInput("x")
        Espresso.closeSoftKeyboard()
        val count = rule.onNodeWithText(rule.activity.getString(R.string.editor_match_count, 2))
        count.performScrollTo().assertIsDisplayed()
        val all = rule.onNodeWithText(text(R.string.editor_replace_all))
        all.performScrollTo().performClick()
        count.assertDoesNotExist()
        all.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.editor_no_matches)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals("xxa", editor.value.text); assertEquals(0, writes) }
    }

    @Test fun longPathStartsAtFilenameAndScrollsWithoutDisplacingDraft() {
        val path = "/" + "nested-folder/".repeat(48) + "review.txt"
        showEditor(source = file.copy(path = path))
        val title = rule.onNodeWithText(path)
        val viewport = rule.onNode(SemanticsMatcher.keyIsDefined(SemanticsProperties.HorizontalScrollAxisRange)
            and hasAnyDescendant(hasText(path)))
        val axis = viewport.fetchSemanticsNode().config[SemanticsProperties.HorizontalScrollAxisRange]
        assertTrue(axis.reverseScrolling && axis.value() == 0f && axis.maxValue() > 0f)
        val body = rule.onNode(hasSetTextAction() and hasText("original"))
        body.assertIsDisplayed().assertHeightIsAtLeast(56.dp)
        val before = body.getUnclippedBoundsInRoot()
        viewport.performTouchInput { swipeRight() }
        rule.waitUntil(5_000) { axis.value() > 0f }
        title.assertIsDisplayed()
        assertEquals(before, body.getUnclippedBoundsInRoot())
        rule.onNodeWithText(text(R.string.editor_save)).assertIsDisplayed()
        rule.runOnIdle { assertEquals("original", editor.value.text); assertEquals(0, writes) }
    }

    @Test fun longPathKeepsDraftAndSaveAboveActualKeyboard() {
        val path = "/" + "nested-folder/".repeat(48) + "review.txt"
        showEditor(source = file.copy(path = path))
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val info = automation.serviceInfo
        val originalFlags = info.flags
        info.flags = info.flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
        automation.serviceInfo = info
        try {
            rule.onNodeWithText("original").performClick().performTextReplacement("long path draft")
            rule.waitUntil(10_000) { automation.windows.any { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD } }
            rule.waitForIdle()
            val viewport = rule.onNode(SemanticsMatcher.keyIsDefined(SemanticsProperties.HorizontalScrollAxisRange)
                and hasAnyDescendant(hasText(path)))
            val draft = rule.onNodeWithText("long path draft")
            val save = rule.onNode(hasClickAction() and hasText(text(R.string.editor_save)))
            val before = screenBounds(draft.assertIsFocused().assertHeightIsAtLeast(56.dp))
            val evidence = File(InstrumentationRegistry.getInstrumentation().targetContext.getExternalFilesDir(null),
                "editor-long-path-keyboard.png")
            evidence.outputStream().use { automation.takeScreenshot().compress(Bitmap.CompressFormat.PNG, 100, it) }
            viewport.performTouchInput { swipeRight() }
            rule.waitForIdle()
            val keyboard = automation.windows.single { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD }
            val ime = Rect().also(keyboard::getBoundsInScreen)
            val button = screenBounds(save.assertIsEnabled())
            assertEquals(before, screenBounds(draft.assertIsFocused()))
            assertTrue("Draft $before and Save $button must clear keyboard $ime",
                !button.isEmpty && before.bottom <= button.top && button.bottom <= ime.top)
            rule.runOnIdle { assertEquals(0, writes) }
            tapCenter(automation, button)
            rule.waitUntil(5_000) { writes == 1 }
            receipt.complete(ApiResult.Success(file.copy(path = path, content = "long path draft", version = "b".repeat(64))))
            rule.waitUntil(5_000) { savedCallbacks == 1 }
            rule.runOnIdle { assertEquals(path, editor.baseline?.path); assertEquals(1, writes) }
        } finally {
            info.flags = originalFlags
            automation.serviceInfo = info
        }
    }

    private fun requestSaveAndClose() {
        showEditor()
        rule.onNode(hasSetTextAction() and hasText("original")).performTextReplacement("pending draft")
        Espresso.closeSoftKeyboard()
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.editor_save_close)).performClick()
        rule.waitUntil(5_000) { writes == 1 }
        rule.runOnIdle { assertEquals(false, closed.value); assertEquals(0, savedCallbacks) }
    }

    @Test fun saveAndCloseWaitsForReceipt() {
        requestSaveAndClose()
        receipt.complete(ApiResult.Success(file.copy(content = "pending draft", version = "b".repeat(64))))
        rule.waitUntil(5_000) { closed.value }
        rule.runOnIdle { assertEquals(1, savedCallbacks); assertEquals(1, writes); assertEquals("", editor.value.text) }
    }

    @Test fun uncertainSaveKeepsEditorOpen() {
        requestSaveAndClose()
        receipt.complete(ApiResult.Transport(null))
        rule.waitUntil(5_000) { editor.unknown && !editor.busy }
        rule.runOnIdle {
            assertEquals(false, closed.value)
            assertEquals("pending draft", editor.value.text)
            assertEquals(0, savedCallbacks)
        }
    }

    @Test fun unsavedCloseCanReturnToDraftOrExplicitlyDiscard() {
        showEditor()
        rule.onNode(hasSetTextAction() and hasText("original")).performTextReplacement("retained draft")
        Espresso.closeSoftKeyboard()
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.editor_save_before_close)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.editor_continue_editing)).performClick()
        rule.onNodeWithText(text(R.string.editor_save_before_close)).assertDoesNotExist()
        rule.onNodeWithText("retained draft").assertIsDisplayed()
        // The activity underneath the editor cannot take focus while the editor dialog is open.
        Espresso.onView(androidx.test.espresso.matcher.ViewMatchers.isRoot())
            .inRoot(androidx.test.espresso.matcher.RootMatchers.isDialog())
            .perform(androidx.test.espresso.action.ViewActions.pressBack())
        rule.onNodeWithText(text(R.string.editor_discard_changes)).performClick()
        rule.onNodeWithText("Parent page").assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes); assertEquals(0, savedCallbacks); assertEquals("", editor.value.text) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardSaveRespectsCleanDocumentAndSaveAsRequiresConfirmation() {
        showEditor()
        val body = rule.onNode(hasSetTextAction() and hasText("original"))
        body.performClick().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.S) } }
        rule.runOnIdle { assertFalse(editor.busy); assertEquals(0, writes) }
        body.performKeyInput { withKeyDown(Key.CtrlLeft) { withKeyDown(Key.ShiftLeft) { pressKey(Key.S) } } }
        rule.onNodeWithText(text(R.string.editor_destination)).assertIsFocused().performTextInput("   ")
        rule.onNode(hasClickAction() and hasText(text(R.string.editor_save_as)) and
            hasAnyAncestor(isDialog() and hasAnyDescendant(hasText(text(R.string.common_cancel)))))
            .assertIsNotEnabled()
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(0, writes) }
        body.performTextReplacement("saved draft")
        rule.onNodeWithText("saved draft").performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.S) } }
        rule.waitUntil(5_000) { writes == 1 }
        receipt.complete(ApiResult.Success(file.copy(content = "saved draft", version = "b".repeat(64))))
        rule.waitUntil(5_000) { savedCallbacks == 1 }
        rule.runOnIdle { assertFalse(editor.dirty); assertEquals(1, writes) }
    }

    @Test fun refreshOnlyBlocksSavingWhenRemoteFileChanged() {
        showEditor()
        rule.onNodeWithText("original").performTextReplacement("local draft")
        rule.onNodeWithText("local draft").performTextInputSelection(TextRange(0, 5))
        Espresso.closeSoftKeyboard()
        val refresh = rule.onNodeWithText(text(R.string.common_refresh))
        val save = rule.onNodeWithText(text(R.string.editor_save))
        refresh.performClick()
        rule.waitUntil(5_000) { !editor.busy }
        rule.onNodeWithText(text(R.string.editor_conflict)).assertDoesNotExist()
        save.assertIsEnabled()
        rule.runOnIdle {
            assertEquals(TextRange(0, 5), editor.value.selection)
            readFile = file.copy(content = "other version", version = "b".repeat(64))
        }
        refresh.performClick()
        rule.waitUntil(5_000) { editor.latest != null && !editor.busy }
        rule.onNodeWithText(text(R.string.editor_conflict)).assertIsDisplayed()
        save.assertIsNotEnabled()
        rule.runOnIdle {
            assertEquals("local draft", editor.value.text)
            assertEquals(0, writes); assertEquals(0, savedCallbacks)
        }
    }

    @Test fun busySaveBlocksBackAndUnknownReceiptKeepsDraftUntilReadback() {
        showEditor()
        rule.onNode(hasSetTextAction() and hasText("original")).performTextReplacement("unconfirmed draft")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.editor_save)).performClick()
        rule.waitUntil(5_000) { editor.busy }
        rule.onNodeWithText(text(R.string.editor_save)).assertIsNotEnabled()
        rule.onNodeWithText("unconfirmed draft").assertIsNotEnabled()
        Espresso.pressBack()
        rule.runOnIdle { assertFalse(closed.value); assertEquals(1, writes); assertEquals(0, savedCallbacks) }
        receipt.complete(ApiResult.Transport(null))
        rule.waitUntil(5_000) { editor.unknown && !editor.busy }
        rule.onNodeWithText(text(R.string.editor_unknown)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText("unconfirmed draft").assertIsDisplayed()
        rule.onNodeWithText(text(R.string.editor_save)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_refresh)).performClick()
        rule.waitUntil(5_000) { editor.latest != null && !editor.busy }
        rule.runOnIdle {
            assertEquals("unconfirmed draft", editor.value.text)
            assertEquals("original", editor.latest?.content)
            assertTrue(editor.unknown); assertEquals(1, writes); assertEquals(0, savedCallbacks)
        }
    }

    @Test fun usingServerVersionRequiresExplicitDiscardAndNeverWrites() {
        showEditor()
        rule.onNodeWithText("original").performTextReplacement("local draft")
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { readFile = file.copy(content = "remote edit", version = "b".repeat(64)) }
        rule.onNodeWithText(text(R.string.common_refresh)).performClick()
        rule.waitUntil(5_000) { editor.latest != null && !editor.busy }
        val useServer = rule.onNodeWithText(text(R.string.editor_discard_draft))
        useServer.performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.editor_confirm_use_server)).assertIsDisplayed()
        rule.onNode(hasText(file.path) and hasAnyAncestor(hasAnyDescendant(hasText(text(R.string.editor_confirm_use_server))))).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle {
            assertEquals("local draft", editor.value.text)
            assertEquals("remote edit", editor.latest?.content)
        }
        useServer.performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.editor_discard_changes)).performClick()
        rule.onNodeWithText(text(R.string.editor_conflict)).assertDoesNotExist()
        rule.onNodeWithText("remote edit").assertIsDisplayed()
        rule.runOnIdle {
            assertFalse(editor.dirty); assertNull(editor.latest)
            assertEquals(0, writes); assertEquals(0, savedCallbacks)
        }
    }

    @Test fun saveConflictShowsComparisonAndRetainsDraftWithoutGenericFailureModal() {
        showEditor()
        rule.onNode(hasSetTextAction() and hasText("original")).performTextReplacement("conflicting draft")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.editor_save)).performClick()
        rule.waitUntil(5_000) { editor.busy }
        rule.runOnIdle { readFile = file.copy(content = "server revision", version = "b".repeat(64)) }
        receipt.complete(ApiResult.Problem(409, "text-file-changed", null))
        rule.waitUntil(5_000) { editor.latest != null && !editor.busy }
        rule.onNodeWithText(text(R.string.editor_failed)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.editor_conflict)).assertIsDisplayed()
        rule.onNodeWithText("conflicting draft").assertIsDisplayed()
        rule.onNodeWithText(text(R.string.editor_save)).assertIsNotEnabled()
        rule.runOnIdle { assertEquals("server revision", editor.latest?.content); assertEquals(1, writes); assertEquals(0, savedCallbacks) }
        rule.onNodeWithText(text(R.string.editor_compare_latest)).performScrollTo().performClick()
        rule.onNodeWithText("conflicting draft").assertIsDisplayed()
        rule.onNodeWithText(text(R.string.editor_save)).assertIsEnabled()
        rule.runOnIdle {
            assertNull(editor.latest); assertEquals("server revision", editor.baseline?.content)
            assertEquals("conflicting draft", editor.value.text); assertEquals(1, writes); assertEquals(0, savedCallbacks)
        }
    }

    @Test fun searchCloseRemainsAboveActualKeyboardAndReceivesSystemTouch() =
        keyboardActionContract(R.string.editor_search_replace, R.string.editor_find, R.string.common_close)

    @Test fun saveAsCancelRemainsAboveActualKeyboardAndReceivesSystemTouch() =
        keyboardActionContract(R.string.editor_save_as, R.string.editor_destination, R.string.common_cancel)

    @OptIn(ExperimentalTestApi::class)
    @Test fun newDraftSaveShortcutFocusesMissingDestination() {
        showEditor(existingFile = false)
        rule.onAllNodes(hasSetTextAction()).onFirst().performTextInput("new draft")
        rule.onNodeWithText("new draft").performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.S) } }
        rule.onNodeWithText(text(R.string.editor_destination)).assertIsFocused()
        rule.runOnIdle { assertFalse(editor.busy); assertEquals("new draft", editor.value.text) }
    }

    @Test fun newDestinationKeepsHeaderFieldAndSaveVisibleWithActualKeyboard() {
        showEditor(existingFile = false)
        rule.onAllNodes(hasSetTextAction()).onFirst().performTextInput("new draft")
        Espresso.closeSoftKeyboard()
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val info = automation.serviceInfo
        val originalFlags = info.flags
        info.flags = info.flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
        automation.serviceInfo = info
        try {
            rule.onNodeWithText(text(R.string.editor_destination)).performClick()
            rule.waitUntil(10_000) { automation.windows.any { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD } }
            rule.waitForIdle()
            val evidence = File(InstrumentationRegistry.getInstrumentation().targetContext.getExternalFilesDir(null), "editor-new-destination-keyboard.png")
            evidence.outputStream().use { automation.takeScreenshot().compress(Bitmap.CompressFormat.PNG, 100, it) }
            rule.onNodeWithText(text(R.string.editor_title)).assertIsDisplayed()
            rule.onNodeWithText(text(R.string.editor_destination)).assertIsDisplayed().performTextInput("/tmp/review-new.txt")
            rule.onNodeWithText(text(R.string.editor_save)).assertIsDisplayed().assertIsEnabled()
            rule.onNodeWithText(text(R.string.editor_destination)).assertHeightIsAtLeast(56.dp)
            val keyboard = automation.windows.single { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD }
            val keyboardBounds = Rect().also(keyboard::getBoundsInScreen)
            listOf(R.string.editor_title, R.string.editor_destination, R.string.editor_save).forEach { label ->
                val bounds = screenBounds(rule.onNodeWithText(text(label)))
                assertFalse("Editor control $label must have screen bounds", bounds.isEmpty)
                assertTrue("Editor control $label at $bounds must stay on screen above $keyboardBounds",
                    bounds.top >= 0 && bounds.bottom <= keyboardBounds.top)
            }
            rule.runOnIdle {
                assertEquals("/tmp/review-new.txt", editor.destination)
                assertEquals("new draft", editor.value.text)
                assertEquals(0, writes); assertEquals(0, savedCallbacks)
            }
            Espresso.closeSoftKeyboard()
            rule.onNodeWithText("new draft").assertIsDisplayed()
            rule.onNodeWithText("/tmp/review-new.txt").assertIsDisplayed()
        } finally {
            info.flags = originalFlags
            automation.serviceInfo = info
        }
    }

    @Test
    @SdkSuppress(minSdkVersion = 30)
    fun systemBarIconsFollowEditorSurfaceWithoutChangingDraft() {
        showEditor(existingFile = false)
        rule.onAllNodes(hasSetTextAction()).onFirst().performTextInput("theme draft")
        Espresso.closeSoftKeyboard()
        fun assertIcons(light: Boolean) {
            Espresso.onView(androidx.test.espresso.matcher.ViewMatchers.isRoot())
                .inRoot(androidx.test.espresso.matcher.RootMatchers.isDialog()).check { view, failure ->
                    if (failure != null) throw failure
                    val appearance = requireNotNull(view.windowInsetsController).systemBarsAppearance
                    assertEquals(light, appearance and android.view.WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS != 0)
                    assertEquals(light, appearance and android.view.WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS != 0)
                }
        }
        assertIcons(true)
        rule.runOnIdle { darkTheme.value = true }
        rule.onNodeWithText("theme draft").assertIsDisplayed()
        assertIcons(false)
        rule.runOnIdle { darkTheme.value = false }
        rule.onNodeWithText("theme draft").assertIsDisplayed()
        assertIcons(true)
        rule.runOnIdle { assertEquals("theme draft", editor.value.text); assertEquals(0, writes); assertEquals(0, savedCallbacks) }
    }

    private fun keyboardActionContract(tool: Int, field: Int, actionLabel: Int) {
        showEditor()
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val info = automation.serviceInfo
        val originalFlags = info.flags
        info.flags = info.flags or AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
        automation.serviceInfo = info
        try {
            rule.onNode(hasText(text(tool)) and hasClickAction()).performClick()
            rule.onNodeWithText(text(field)).performClick()
            rule.waitUntil(10_000) { automation.windows.any { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD } }
            rule.waitForIdle()
            val evidence = File(InstrumentationRegistry.getInstrumentation().targetContext.getExternalFilesDir(null), "editor-$tool-keyboard.png")
            evidence.outputStream().use { automation.takeScreenshot().compress(Bitmap.CompressFormat.PNG, 100, it) }
            val keyboard = automation.windows.single { it.type == AccessibilityWindowInfo.TYPE_INPUT_METHOD }
            val keyboardBounds = Rect().also(keyboard::getBoundsInScreen)
            val closeBounds = screenBounds(rule.onNode(hasText(text(actionLabel)) and hasClickAction()))
            assertFalse(closeBounds.isEmpty)
            assertTrue("Close $closeBounds must remain above the real keyboard $keyboardBounds", closeBounds.bottom <= keyboardBounds.top)
            tapCenter(automation, closeBounds)
            rule.onNodeWithText(text(field)).assertDoesNotExist()
            rule.onNodeWithText("original").assertIsDisplayed()
            rule.runOnIdle { assertEquals(0, writes); assertEquals(0, savedCallbacks) }
        } finally {
            info.flags = originalFlags
            automation.serviceInfo = info
        }
    }

    private fun tapCenter(automation: android.app.UiAutomation, bounds: Rect) {
        val down = SystemClock.uptimeMillis()
        listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP).forEach { action ->
            val event = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action,
                bounds.exactCenterX(), bounds.exactCenterY(), 0)
            try {
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                assertTrue(automation.injectInputEvent(event, true))
            } finally { event.recycle() }
        }
    }

    private fun screenBounds(node: SemanticsNodeInteraction): Rect {
        val bounds = node.fetchSemanticsNode().boundsInWindow
        val origin = IntArray(2)
        Espresso.onView(androidx.test.espresso.matcher.ViewMatchers.isRoot())
            .inRoot(object : org.hamcrest.TypeSafeMatcher<androidx.test.espresso.Root>() {
                override fun describeTo(description: org.hamcrest.Description) {
                    description.appendText("focused editor dialog")
                }
                override fun matchesSafely(root: androidx.test.espresso.Root) =
                    androidx.test.espresso.matcher.RootMatchers.isDialog().matches(root) && root.decorView.hasWindowFocus()
            })
            .check { view, failure ->
                if (failure != null) throw failure
                val inWindow = IntArray(2)
                view.getLocationOnScreen(origin)
                view.getLocationInWindow(inWindow)
                origin[0] -= inWindow[0]
                origin[1] -= inWindow[1]
            }
        return Rect(bounds.left.toInt() + origin[0], bounds.top.toInt() + origin[1],
            bounds.right.toInt() + origin[0], bounds.bottom.toInt() + origin[1])
    }
}
