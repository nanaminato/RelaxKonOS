package app.relaxkonos.mobile.ui.terminal

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.assertHeightIsAtLeast
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performKeyInput
import androidx.compose.ui.test.pressKey
import androidx.compose.ui.test.withKeyDown
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.core.net.TerminalSessionSummary
import org.junit.Assert.assertTrue
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.espresso.Espresso.closeSoftKeyboard
import android.graphics.Bitmap
import java.io.File
import java.util.concurrent.atomic.AtomicInteger

/** Exercises the actual terminal UI under deterministic keyboard and shell inset budgets. */
class TerminalKeyboardLayoutTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val owner = SessionState.Active("server", "https://host:5090", "nana", "studio", emptySet(), "linux", ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111")
    private val state = ServerTerminalState(
        connected = true, sessionId = "first", output = "nana@server:~$ ps\nprompt-visible",
        sessions = listOf("first", "second").map { id -> TerminalSessionSummary().also { it.sessionId = id } },
    )
    private fun secondSessionLabel() = InstrumentationRegistry.getInstrumentation().targetContext
        .getString(R.string.terminal_session_name, 2)

    private fun show(width: Dp, height: Dp, keyboard: Dp, consumedBottom: Dp = 0.dp, scale: Float = 1f) {
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides terminalFixtureDensity(width, height, scale)) {
                MaterialTheme {
                    Box(Modifier.size(width, height).testTag("window")) {
                        val shellPadding = PaddingValues(bottom = consumedBottom)
                        ServerTerminalContent(owner, state, {}, {}, { true }, { _, _ -> }, {}, {},
                            modifier = Modifier.padding(shellPadding).consumeWindowInsets(shellPadding),
                            imeInsets = WindowInsets(bottom = keyboard))
                    }
                }
            }
        }
        if (width >= 840.dp) {
            val window = rule.onNodeWithTag("window")
            window.assertTerminalViewport(width, height)
            if (keyboard > 0.dp) {
                window.assertAboveKeyboard(rule.onNode(hasSetTextAction()), keyboard)
            }
        }
    }

    private fun showTablet(scale: () -> Float = { 1f }, content: @androidx.compose.runtime.Composable () -> Unit) {
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides terminalFixtureDensity(960.dp, 600.dp, scale())) {
                MaterialTheme {
                    Box(Modifier.size(960.dp, 600.dp).testTag("window")) { content() }
                }
            }
        }
        rule.onNodeWithTag("window").assertTerminalViewport(960.dp, 600.dp)
    }

    private fun assertReadableEditorAndOutput() {
        val editor = rule.onNode(hasSetTextAction())
        editor.assertIsDisplayed().assertHeightIsAtLeast(56.dp)
        editor.performTextInput("echo 手机输入")
        closeSoftKeyboard()
        rule.onNodeWithText("echo 手机输入").assertIsDisplayed()
        rule.onNodeWithText(state.output).assertIsDisplayed()
        val bounds = editor.fetchSemanticsNode().boundsInRoot
        val window = rule.onNodeWithTag("window").fetchSemanticsNode().boundsInRoot
        assertTrue("editor stays inside the visible window", bounds.bottom <= window.bottom)
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun heldEnterAndNumpadEnterSubmitOneLinePerPress() {
        val sent = mutableListOf<String>()
        showTablet {
            ServerTerminalContent(owner, state, {}, {}, { sent.add(it) }, { _, _ -> }, {}, {},
                imeInsets = WindowInsets(0))
        }
        val editor = rule.onNode(hasSetTextAction())
        editor.performClick().performTextInput("echo first")
        editor.performKeyInput {
            keyDown(Key.Enter)
            advanceEventTime(850)
            keyUp(Key.Enter)
        }
        editor.performTextInput("echo second")
        editor.performKeyInput { pressKey(Key.NumPadEnter) }
        rule.runOnIdle { assertEquals(listOf("echo first\r", "echo second\r"), sent) }
    }

    @Test fun phoneEditorStaysAboveKeyboardWithNavigationInsetConsumed() {
        show(360.dp, 640.dp, 330.dp, consumedBottom = 24.dp)
        assertReadableEditorAndOutput()
        rule.onNodeWithText("A+").assertDoesNotExist()
    }

    @Test fun tabletLandscapeKeepsEditorHeightAndTerminalOutput() {
        show(960.dp, 600.dp, 330.dp)
        assertReadableEditorAndOutput()
    }

    @Test fun tallViewportStillFoldsManagementControlsWhileTyping() {
        show(360.dp, 900.dp, 330.dp)
        assertReadableEditorAndOutput()
        rule.onNodeWithText("A+").assertDoesNotExist()
        rule.onNodeWithText(secondSessionLabel(), substring = true).assertDoesNotExist()
    }

    @Test fun parentThatAlreadyAvoidedKeyboardDoesNotApplyImeInsetTwice() {
        show(960.dp, 600.dp, 330.dp, consumedBottom = 330.dp)
        assertReadableEditorAndOutput()
    }

    @Test fun largeSystemFontAndShortViewportStillKeepTextReadable() {
        show(360.dp, 500.dp, 300.dp, scale = 1.5f)
        assertReadableEditorAndOutput()
        rule.onNodeWithText("Ctrl").assertDoesNotExist()
    }

    @Test fun keyboardClosedRestoresSessionAndFontControls() {
        show(360.dp, 640.dp, 0.dp)
        assertReadableEditorAndOutput()
        // Phones keep the 48dp bar by default; font and session controls live in its menu.
        rule.onNodeWithTag("terminal-topbar").assertIsDisplayed()
        rule.onNodeWithContentDescription(InstrumentationRegistry.getInstrumentation().targetContext
            .getString(R.string.terminal_session_actions)).performClick()
        rule.onNodeWithText(InstrumentationRegistry.getInstrumentation().targetContext
            .getString(R.string.terminal_font_larger)).assertIsDisplayed()
        rule.onNodeWithText(secondSessionLabel(), substring = true).assertIsDisplayed()
    }

    @Test fun keyboardShowAndHidePreserveTheUnsentDraft() {
        val keyboard = mutableStateOf(0.dp)
        rule.setContent {
            MaterialTheme {
                Box(Modifier.size(360.dp, 640.dp)) {
                    ServerTerminalContent(owner, state, {}, {}, { true }, { _, _ -> }, {}, {},
                        imeInsets = WindowInsets(bottom = keyboard.value))
                }
            }
        }
        rule.onNode(hasSetTextAction()).performTextInput("unsent draft")
        rule.runOnIdle { keyboard.value = 330.dp }
        rule.onNodeWithText("unsent draft").assertIsDisplayed()
        rule.onNode(hasSetTextAction()).assertHeightIsAtLeast(56.dp)
        rule.runOnIdle { keyboard.value = 0.dp }
        closeSoftKeyboard()
        rule.onNodeWithText("unsent draft").assertIsDisplayed()
        rule.onNodeWithTag("terminal-topbar").assertIsDisplayed()
    }

    @Test fun actualSystemKeyboardKeepsDraftAndCursorAboveIme() {
        rule.runOnUiThread { rule.activity.window.setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE) }
        val keyboardBottom = AtomicInteger()
        rule.setContent {
            val imeBottom = WindowInsets.ime.getBottom(LocalDensity.current)
            SideEffect { keyboardBottom.set(imeBottom) }
            MaterialTheme {
                Box(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.systemBars)) {
                    ServerTerminalContent(owner, state, {}, {}, { true }, { _, _ -> }, {}, {})
                }
            }
        }
        val editor = rule.onNode(hasSetTextAction())
        editor.performClick()
        rule.waitUntil(10_000) { keyboardBottom.get() > 0 }
        editor.performTextInput("echo 手机输入")
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val evidence = File(instrumentation.targetContext.getExternalFilesDir(null), "terminal-real-keyboard.png")
        evidence.outputStream().use { stream ->
            instrumentation.uiAutomation.takeScreenshot().compress(Bitmap.CompressFormat.PNG, 100, stream)
        }
        editor.assertIsDisplayed().assertHeightIsAtLeast(56.dp)
        rule.onNodeWithText("echo 手机输入").assertIsDisplayed()
        val root = rule.onRoot().fetchSemanticsNode().boundsInRoot
        assertTrue("editor must stay above the real IME", editor.fetchSemanticsNode().boundsInRoot.bottom <= root.bottom - keyboardBottom.get())
        rule.onNodeWithText(state.output).assertIsDisplayed()
    }

    @Test fun wideViewportUsesSessionSidebarAndLeavesEditorInTheTerminalColumn() {
        show(960.dp, 600.dp, 0.dp)
        val sidebar = rule.onNodeWithTag("terminal-session-sidebar").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val output = rule.onNodeWithTag("terminal-output").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val editor = rule.onNode(hasSetTextAction()).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        assertTrue(output.left >= sidebar.right)
        assertTrue(editor.left >= sidebar.right)
    }

    @Test fun fontAndKeyboardConstraintsCollapseSidebarWithoutLosingDraft() {
        val scale = mutableStateOf(1f)
        val keyboard = mutableStateOf(0.dp)
        showTablet(scale = { scale.value }) {
            ServerTerminalContent(owner, state, {}, {}, { true }, { _, _ -> }, {}, {}, imeInsets = WindowInsets(bottom = keyboard.value))
        }
        rule.onNode(hasSetTextAction()).performTextInput("keep draft")
        rule.onNodeWithTag("terminal-session-sidebar").assertIsDisplayed()
        rule.runOnIdle { scale.value = 1.5f; keyboard.value = 330.dp }
        rule.onNodeWithTag("terminal-session-sidebar").assertDoesNotExist()
        rule.onNodeWithText("keep draft").assertIsDisplayed()
        rule.onNode(hasSetTextAction()).assertHeightIsAtLeast(56.dp)
    }

    @Test fun sessionSwitchRestoresDraftAndCancelsAReviewedPasteToThePreviousSession() {
        val selected = mutableStateOf("first")
        val presentation = TerminalPresentation().apply { bindOwner(owner) }
        showTablet {
            ServerTerminalContent(owner, state.copy(sessionId = selected.value), {}, { selected.value = it ?: "new" }, { true }, { _, _ -> }, {}, {},
                imeInsets = WindowInsets(0), presentation = presentation)
        }
        rule.onNode(hasSetTextAction()).performTextInput("first draft")
        rule.runOnIdle { presentation.preparePaste("echo first\necho second") }
        rule.runOnIdle { selected.value = "second" }
        rule.waitForIdle()
        rule.runOnIdle { assertEquals(null, presentation.pasteReview) }
        rule.onNode(hasSetTextAction()).performTextInput("second draft")
        rule.runOnIdle { selected.value = "first" }
        rule.onNodeWithText("first draft").assertIsDisplayed()
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun pendingSearchKeepsTypingUntilAConfirmedMissIsSubmitted() {
        val p = TerminalPresentation()
        val count = mutableStateOf<Int?>(null)
        rule.setContent {
            MaterialTheme { TerminalSearch(p, count.value) }
        }
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().performTextInput("part")
        field.performImeAction()
        field.performTextInput("ial")
        rule.runOnIdle {
            assertEquals("partial", p.search)
            count.value = 0
        }
        field.performTextInput("!")
        rule.runOnIdle { assertEquals("partial!", p.search) }
        field.performKeyInput { pressKey(Key.F3) }
        field.performTextInput("new")
        rule.runOnIdle { assertEquals("new", p.search) }
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun findSurvivesKeyboardAndNeverSendsTheCommandDraft() {
        val transcript = TerminalTranscript()
        val plain = transcript.append("item one item two".toByteArray())
        val p = TerminalPresentation().apply { bindOwner(owner) }
        val writes = AtomicInteger()
        val keyboard = mutableStateOf(0.dp)
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.setContent {
            MaterialTheme {
                Box(Modifier.size(360.dp, 640.dp)) {
                    ServerTerminalContent(owner, state.copy(output = plain, frame = transcript.frame), {}, {},
                        { writes.incrementAndGet(); true }, { _, _ -> }, {}, {},
                        imeInsets = WindowInsets(bottom = keyboard.value), presentation = p)
                }
            }
        }
        rule.onNodeWithTag("terminal-output").assertIsDisplayed()
        rule.runOnIdle { p.edit("unsent") }
        rule.onNodeWithText(context.getString(R.string.terminal_search)).performClick()
        rule.runOnIdle { keyboard.value = 280.dp }
        val search = rule.onNode(hasSetTextAction())
        search.assertIsFocused().assertIsDisplayed().performTextInput("item")
        rule.onNodeWithContentDescription(context.getString(R.string.terminal_previous_match)).performClick()
        rule.runOnIdle { assertEquals(1, p.searchIndex) }
        rule.onNodeWithContentDescription(context.getString(R.string.terminal_next_match)).performClick()
        rule.runOnIdle { assertEquals(0, p.searchIndex) }
        search.performImeAction()
        rule.runOnIdle { assertEquals(1, p.searchIndex) }
        rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search))
            .assertIsDisplayed().performClick()
        rule.runOnIdle {
            assertEquals("", p.search)
            assertEquals(0, p.searchIndex)
            assertEquals(0, writes.get())
        }
        search.assertIsFocused().performTextInput("absent")
        search.performImeAction()
        rule.onNodeWithText(context.getString(R.string.terminal_no_matches)).assertIsDisplayed()
        search.performTextInput("item")
        rule.runOnIdle { assertEquals("item", p.search) }
        search.performKeyInput { pressKey(Key.Escape) }
        rule.onNodeWithText("unsent").assertIsDisplayed()
        rule.runOnIdle { assertEquals("", p.search); assertEquals(0, writes.get()) }
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun findKeysWorkAcrossTheToolbarWithoutWritingToTheTerminal() {
        val transcript = TerminalTranscript()
        val plain = transcript.append("item one item two item three".toByteArray())
        val p = TerminalPresentation().apply { bindOwner(owner) }
        val writes = AtomicInteger()
        lateinit var mode: InputModeManager
        rule.setContent {
            mode = LocalInputModeManager.current
            MaterialTheme {
                ServerTerminalContent(owner, state.copy(output = plain, frame = transcript.frame), {}, {},
                    { writes.incrementAndGet(); true }, { _, _ -> }, {}, {},
                    imeInsets = WindowInsets(0), presentation = p)
            }
        }
        val editor = rule.onNode(hasSetTextAction())
        editor.performClick().performTextInput("draft")
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        editor.performKeyInput { withKeyDown(Key.CtrlLeft) { withKeyDown(Key.ShiftLeft) { pressKey(Key.F) } } }
        editor.assertIsFocused().performTextInput("item")
        editor.performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.F3) } }
        rule.runOnIdle { assertEquals(2, p.searchIndex) }
        val next = rule.onNodeWithContentDescription(rule.activity.getString(R.string.terminal_next_match))
        next.performSemanticsAction(SemanticsActions.RequestFocus)
        next.assertIsFocused().performKeyInput { pressKey(Key.F3) }
        rule.runOnIdle { assertEquals(0, p.searchIndex) }
        next.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        rule.onNodeWithText("draft").assertIsFocused()
        rule.runOnIdle { assertEquals(0, writes.get()) }
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun keyboardFindReturnsFocusOnlyToTheOriginalSession() {
        val selected = mutableStateOf("first")
        val p = TerminalPresentation().apply { bindOwner(owner) }
        val writes = AtomicInteger()
        rule.setContent {
            MaterialTheme {
                ServerTerminalContent(owner, state.copy(sessionId = selected.value), {}, {},
                    { writes.incrementAndGet(); true }, { _, _ -> }, {}, {},
                    imeInsets = WindowInsets(0), presentation = p)
            }
        }
        val editor = rule.onNode(hasSetTextAction())
        fun find() {
            editor.assertIsFocused().performKeyInput {
                withKeyDown(Key.CtrlLeft) { withKeyDown(Key.ShiftLeft) { pressKey(Key.F) } }
            }
            rule.runOnIdle { assertTrue(p.searchOpen) }
            editor.assertIsFocused().performTextInput("private")
        }
        editor.performClick().performTextInput("draft")
        find()
        editor.performKeyInput { pressKey(Key.Escape) }
        rule.onNodeWithText("draft").assertIsFocused()
        find()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        rule.onNodeWithText("draft").assertIsFocused()
        find()
        rule.runOnIdle { selected.value = "second" }
        rule.waitForIdle()
        rule.runOnIdle {
            assertTrue(!p.searchOpen)
            assertEquals("", p.search)
            assertEquals("", p.input)
            selected.value = "first"
        }
        rule.onNodeWithText("draft").assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes.get()) }
    }

    @Test fun compactMenuFindWorksWithKeyboardAndCollapsedInput() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val keyboard = mutableStateOf(280.dp)
        val collapsed = mutableStateOf(false)
        val writes = AtomicInteger()
        val p = TerminalPresentation().apply { bindOwner(owner) }
        rule.setContent {
            MaterialTheme {
                Box(Modifier.size(360.dp, 640.dp)) {
                    ServerTerminalContent(owner, state, {}, {}, { writes.incrementAndGet(); true }, { _, _ -> }, {}, {},
                        imeInsets = WindowInsets(bottom = keyboard.value), inputCollapsed = collapsed.value, presentation = p)
                }
            }
        }
        rule.runOnIdle { p.edit("draft") }
        fun findAndClose() {
            val find = rule.onNodeWithText(context.getString(R.string.terminal_search))
            find.assertDoesNotExist()
            rule.onNodeWithContentDescription(context.getString(R.string.terminal_session_actions)).performClick()
            find.performClick()
            rule.onNode(hasSetTextAction()).assertIsFocused().performTextInput("missing")
            rule.onNodeWithText(context.getString(R.string.terminal_no_matches)).assertIsDisplayed()
            rule.onNodeWithContentDescription(context.getString(R.string.terminal_next_match)).assertIsNotEnabled()
            rule.onNodeWithContentDescription(context.getString(R.string.common_close)).performClick()
        }
        findAndClose()
        rule.onNodeWithText("draft").assertIsDisplayed()
        rule.runOnIdle { keyboard.value = 0.dp; collapsed.value = true }
        findAndClose()
        rule.onNodeWithTag("terminal-input-collapsed").assertIsDisplayed()
        rule.runOnIdle { assertEquals("draft", p.input); assertEquals(0, writes.get()) }
    }

    @Test fun ansiAndWideOutputUsesRenderedTextAndSearchWithoutSendingInput() {
        val transcript = TerminalTranscript()
        val plain = transcript.append("\u001b[31m红色\u001b[0m 日本語 😀\u001b[?25l".toByteArray())
        val presentation = TerminalPresentation().apply { bindOwner(owner) }
        val writes = AtomicInteger()
        showTablet {
            ServerTerminalContent(owner, state.copy(output = plain, frame = transcript.frame), {}, {}, { writes.incrementAndGet(); true }, { _, _ -> }, {}, {},
                imeInsets = WindowInsets(0), presentation = presentation)
        }
        rule.onNodeWithTag("terminal-output").assertIsDisplayed()
        rule.runOnIdle { presentation.searchOpen = true; presentation.search = "日本語" }
        rule.onNodeWithText(transcript.frame.text).assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes.get()) }
    }
}
