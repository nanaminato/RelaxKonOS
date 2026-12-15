package app.relaxkonos.mobile.ui.terminal

import app.relaxkonos.mobile.ui.servercenter.SshTerminalContent
import app.relaxkonos.mobile.servercenter.SshTerminalUiState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.SideEffect
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.assertHeightIsAtLeast
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.performKeyInput
import androidx.compose.ui.test.performTextInputSelection
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.test.pressKey
import androidx.compose.ui.test.withKeyDown
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import androidx.test.espresso.Espresso.closeSoftKeyboard
import app.relaxkonos.mobile.R
import java.util.concurrent.atomic.AtomicInteger

class SshTerminalKeyboardLayoutTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val state = SshTerminalUiState(hostId = "host", connected = true, output = "user:~$ prompt-visible")
    private val sent = mutableListOf<String>()

    @Composable
    private fun TestContent(hostId: String, label: String, initial: SshTerminalUiState,
        reconnect: () -> Unit, send: (String) -> Unit, resize: (Int, Int) -> Unit, close: () -> Unit,
        modifier: Modifier = Modifier, imeInsets: WindowInsets = WindowInsets.ime) {
        var state by remember { mutableStateOf(initial.copy(sessionId = "first")) }
        SshTerminalContent(hostId, label, state, reconnect, send, resize, close,
            { state = state.copy(draft = it) },
            { state = state.copy(fontSize = it) }, emptyList(), true, {}, {}, {}, readState = { state }, modifier = modifier, imeInsets = imeInsets)
    }

    private fun show(width: Dp, height: Dp, keyboard: Dp, consumed: Dp = 0.dp, scale: Float = 1f) {
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides terminalFixtureDensity(width, height, scale)) {
                MaterialTheme {
                    Box(Modifier.size(width, height).testTag("window")) {
                        val padding = PaddingValues(bottom = consumed)
                        TestContent("host", "user@192.168.1.5:22", state, {}, { sent += it }, { _, _ -> }, {},
                            Modifier.padding(padding).consumeWindowInsets(padding), WindowInsets(bottom = keyboard))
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

    private fun assertReadableEditor() {
        val editor = rule.onNode(hasSetTextAction())
        editor.assertIsDisplayed().assertHeightIsAtLeast(56.dp)
        editor.performTextInput("echo 手机输入")
        closeSoftKeyboard()
        rule.onNodeWithText("echo 手机输入").assertIsDisplayed()
        rule.onNodeWithTag("ssh-terminal-output").assertIsDisplayed()
        val window = rule.onNodeWithTag("window").fetchSemanticsNode().boundsInRoot
        assertTrue(editor.fetchSemanticsNode().boundsInRoot.bottom <= window.bottom)
    }

    @Test fun phoneInputAndPromptStayAboveKeyboard() {
        show(360.dp, 640.dp, 330.dp, consumed = 24.dp)
        assertReadableEditor()
        rule.onNodeWithText("A+").assertDoesNotExist()
        rule.onNodeWithTag("terminal-topbar").assertIsDisplayed()
        rule.onNode(hasSetTextAction()).performImeAction()
        rule.runOnIdle { assertEquals(listOf("echo 手机输入\r"), sent) }
        rule.onNode(hasSetTextAction()).assertIsDisplayed()
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun enterSendsOnceAndMultilineStillRequiresConfirmation() {
        show(360.dp, 640.dp, 0.dp)
        val editor = rule.onNode(hasSetTextAction())
        editor.performClick().performTextInput("echo first")
        editor.performKeyInput {
            keyDown(Key.Enter)
            advanceEventTime(850)
            keyUp(Key.Enter)
        }
        rule.runOnIdle { assertEquals(listOf("echo first\r"), sent) }
        editor.performTextInput("line one -- line two")
        editor.performTextInputSelection(TextRange(8, 12))
        editor.performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.Enter) } }
        rule.runOnIdle { assertEquals(listOf("echo first\r"), sent) }
        rule.onNodeWithText("line one\nline two").assertExists()
        editor.performKeyInput { pressKey(Key.NumPadEnter) }
        rule.runOnIdle { assertEquals(listOf("echo first\r"), sent) }
        rule.onNodeWithText(rule.activity.getString(R.string.terminal_paste_title)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, sent.size) }
        rule.onNodeWithText(rule.activity.getString(R.string.common_cancel)).performClick()
        rule.onNodeWithText("line one\nline two").assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, sent.size) }
    }

    @Test fun tabletParentConsumedImeDoesNotApplyItTwice() {
        show(960.dp, 600.dp, 330.dp, consumed = 330.dp)
        assertReadableEditor()
    }

    @Test fun largeFontsAndShortHeightKeepTheEditorReadable() {
        show(360.dp, 500.dp, 300.dp, scale = 1.5f)
        assertReadableEditor()
        rule.onNodeWithText("Ctrl").assertDoesNotExist()
    }

    @Test fun keyboardChangesKeepDraftAndDoNotSendOrReconnect() {
        val keyboard = mutableStateOf(0.dp)
        val reconnects = mutableListOf<Unit>()
        rule.setContent {
            MaterialTheme {
                Box(Modifier.size(360.dp, 640.dp)) {
                    TestContent("host", "user@host:22", state, { reconnects += Unit }, { sent += it }, { _, _ -> }, {},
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
        // The collapsed bar is the phone default; font controls live in the session actions menu.
        rule.onNodeWithTag("terminal-topbar").assertIsDisplayed()
        rule.onNodeWithContentDescription(rule.activity.getString(R.string.terminal_session_actions)).performClick()
        rule.onNodeWithText(rule.activity.getString(R.string.terminal_font_larger)).assertIsDisplayed()
        rule.runOnIdle { assertTrue(sent.isEmpty()); assertTrue(reconnects.isEmpty()) }
    }

    @Test fun systemKeyboardKeepsInputVisibleAndImeSendUsesTheSameTerminal() {
        rule.runOnUiThread {
            androidx.core.view.WindowCompat.setDecorFitsSystemWindows(rule.activity.window, false)
            rule.activity.window.setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
        }
        val keyboardBottom = AtomicInteger()
        rule.setContent {
            val bottom = WindowInsets.ime.getBottom(LocalDensity.current)
            SideEffect { keyboardBottom.set(bottom) }
            MaterialTheme {
                Box(Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.systemBars)) {
                    TestContent("host", "user@192.168.1.5:22", state, {}, { sent += it }, { _, _ -> }, {})
                }
            }
        }
        rule.waitUntil(15_000) {
            var focused = false
            rule.runOnUiThread { focused = rule.activity.window.decorView.hasWindowFocus() }
            focused
        }
        val editor = rule.onNode(hasSetTextAction())
        editor.performClick()
        fun captureKeyboardEvidence() {
            val instrumentation = androidx.test.platform.app.InstrumentationRegistry.getInstrumentation()
            val bitmap = instrumentation.uiAutomation.takeScreenshot() ?: return
            val evidence = java.io.File(instrumentation.targetContext.getExternalFilesDir(null), "ssh-terminal-real-keyboard.png")
            evidence.outputStream().use { bitmap.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it) }
            bitmap.recycle()
        }
        try { rule.waitUntil(30_000) { keyboardBottom.get() > 0 } }
        catch (error: Throwable) {
            captureKeyboardEvidence()
            var platformIme = -1
            var platformVisible = false
            rule.runOnUiThread {
                val insets = androidx.core.view.ViewCompat.getRootWindowInsets(rule.activity.window.decorView)
                platformIme = insets?.getInsets(androidx.core.view.WindowInsetsCompat.Type.ime())?.bottom ?: -1
                platformVisible = insets?.isVisible(androidx.core.view.WindowInsetsCompat.Type.ime()) == true
            }
            throw AssertionError("IME not visible in time: Compose=${keyboardBottom.get()}, platform=$platformIme, visible=$platformVisible", error)
        }
        editor.performTextInput("echo 手机输入")
        captureKeyboardEvidence()
        rule.onNodeWithText("echo 手机输入").assertIsDisplayed()
        editor.assertIsDisplayed().assertHeightIsAtLeast(56.dp)
        val window = rule.onRoot().fetchSemanticsNode().boundsInRoot
        assertTrue(editor.fetchSemanticsNode().boundsInRoot.bottom <= window.bottom - keyboardBottom.get())
        editor.performImeAction()
        rule.runOnIdle { assertEquals(listOf("echo 手机输入\r"), sent) }
        rule.onNodeWithTag("ssh-terminal-output").assertIsDisplayed()
        editor.assertIsDisplayed()
    }
}
