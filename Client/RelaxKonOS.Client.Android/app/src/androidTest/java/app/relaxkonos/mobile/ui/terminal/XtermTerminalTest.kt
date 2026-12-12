package app.relaxkonos.mobile.ui.terminal

import app.relaxkonos.mobile.core.net.TerminalSettings
import app.relaxkonos.mobile.core.net.TerminalSettingsWire
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.test.junit4.createComposeRule
import java.util.concurrent.atomic.AtomicReference
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class XtermTerminalTest {
    @get:Rule val rule = createComposeRule()

    @Test fun workspaceColorsUpdateInPlaceWithoutResettingScrollback() {
        lateinit var view: XtermView
        val appearance = mutableStateOf<TerminalSettings?>(TerminalSettingsWire.scheme(TerminalSettings.Default, "Light"))
        val sent = mutableListOf<String>()
        val output = "keep\r\n" + "history\r\n".repeat(80)
        rule.setContent {
            AndroidView(factory = { XtermView(it).also { created ->
                view = created
                created.bridge.send = { sent += it }
            } }, modifier = Modifier.width(320.dp).height(200.dp),
                onRelease = { it.release() }, update = { it.update(output, 13f, true, appearance = appearance.value) })
        }
        fun awaitJs(condition: String) {
            rule.waitUntil(10000) {
                val answer = AtomicReference<String?>()
                rule.runOnIdle { view.evaluateJavascript("typeof terminal !== 'undefined' && ($condition)") { answer.set(it) } }
                rule.waitUntil(5000) { answer.get() != null }
                answer.get() == "true"
            }
        }
        awaitJs("terminal.buffer.active.baseY > 50 && terminal.rows < 24 && terminal.options.theme.background === '#FFFFFF' && getComputedStyle(document.body).backgroundColor === 'rgb(255, 255, 255)'")
        rule.runOnIdle {
            view.evaluateJavascript("terminal.scrollToTop(); terminal.select(0,0,4); window.beforeRows = terminal.buffer.active.length", null)
            appearance.value = TerminalSettings.Default.copy(backgroundColor = "#102030", foregroundColor = "#ABCDEF", cursorColor = "#00AA55")
        }
        awaitJs("terminal.options.theme.foreground === '#ABCDEF' && terminal.options.theme.cursor === '#00AA55' && getComputedStyle(document.querySelector('.xterm-scrollable-element')).backgroundColor === 'rgb(16, 32, 48)'")
        awaitJs("terminal.getSelection() === 'keep' && terminal.buffer.active.viewportY === 0 && terminal.buffer.active.length === window.beforeRows")
        rule.runOnIdle { appearance.value = null }
        awaitJs("terminal.options.theme.background === '#101820' && getComputedStyle(document.body).backgroundColor === 'rgb(16, 24, 32)'")
        rule.runOnIdle { assertTrue(sent.isEmpty()) }
    }

    @Test fun searchNavigatesRenderedScrollbackAndClearsWithoutWriting() {
        lateinit var view: XtermView
        val query = mutableStateOf("")
        val index = mutableStateOf(0)
        val result = AtomicReference<Pair<String, Int>>()
        val sent = mutableListOf<String>()
        val output = mutableStateOf("前缀\u001b[32m日本[.*]\u001b[0m\r\n" + "history\r\n".repeat(80) + "日本[.*]")
        rule.setContent {
            AndroidView(factory = { XtermView(it).also { created ->
                view = created
                created.bridge.send = { sent += it }
                created.bridge.reportMatches = { text, count -> result.set(text to count) }
            } }, modifier = Modifier.width(320.dp).height(200.dp),
                onRelease = { it.release() }, update = { it.update(output.value, 13f, true, query.value, index.value) })
        }
        fun checkJs(condition: String): Boolean {
            val answer = AtomicReference<String?>()
            rule.runOnIdle { view.evaluateJavascript("typeof terminal !== 'undefined' && ($condition)") { answer.set(it) } }
            rule.waitUntil(5000) { answer.get() != null }
            return answer.get() == "true"
        }
        rule.waitUntil(10000) { checkJs("terminal.buffer.active.baseY > 50 && terminal.rows < 24") }
        rule.runOnIdle { query.value = "日本[.*]" }
        rule.waitUntil(5000) { result.get() == ("日本[.*]" to 2) }
        rule.waitUntil(5000) { checkJs("terminal.getSelection() === '日本[.*]' && terminal.buffer.active.viewportY === 0") }
        rule.runOnIdle { index.value = 1 }
        rule.waitUntil(5000) { checkJs("terminal.getSelection() === '日本[.*]' && terminal.buffer.active.viewportY > 50") }
        rule.runOnIdle { query.value = "missing" }
        rule.waitUntil(5000) { result.get() == ("missing" to 0) }
        assertTrue(checkJs("!terminal.hasSelection()"))
        rule.runOnIdle { query.value = "HISTORY" }
        rule.waitUntil(5000) { result.get() == ("HISTORY" to 80) }
        val wrapped = "wrap".repeat(20) + "tail"
        rule.runOnIdle { query.value = wrapped; index.value = 0 }
        rule.waitUntil(5000) { result.get() == (wrapped to 0) }
        rule.runOnIdle { output.value += "\r\n" + wrapped }
        rule.waitUntil(5000) { result.get() == (wrapped to 1) }
        assertTrue(checkJs("terminal.getSelection() === '$wrapped'"))
        rule.runOnIdle { query.value = "historyhistory" }
        rule.waitUntil(5000) { result.get() == ("historyhistory" to 0) }
        rule.runOnIdle { query.value = "tail" }
        rule.waitUntil(5000) { result.get() == ("tail" to 1) }
        rule.runOnIdle { query.value = "" }
        rule.waitUntil(5000) { checkJs("!terminal.hasSelection()") }
        rule.runOnIdle { assertTrue(sent.isEmpty()) }
    }

    @Test fun windowsRedrawSurvivesViewportResizeAndQueryReplies() {
        lateinit var view: XtermView
        val height = mutableStateOf(300.dp)
        val sent = mutableListOf<String>()
        val sizes = mutableListOf<Pair<Int, Int>>()
        val output = mutableStateOf("Microsoft Windows\r\nC:\\>")
        rule.setContent {
            AndroidView(factory = { XtermView(it).also { created ->
                view = created
                created.bridge.send = { sent += it }
                created.bridge.resize = { cols, rows -> sizes += cols to rows }
            } }, modifier = Modifier.width(320.dp).height(height.value),
                onRelease = { it.release() }, update = { it.update(output.value, 13f, true) })
        }
        fun screen(): String {
            val result = AtomicReference<String?>()
            rule.runOnIdle { view.evaluateJavascript(
                "typeof terminal === 'undefined' ? '' : Array.from({length:terminal.rows},(_,i)=>terminal.buffer.active.getLine(terminal.buffer.active.baseY+i)?.translateToString(true)).join('\\n')",
                { result.set(it) }) }
            rule.waitUntil(5000) { result.get() != null }
            return result.get().orEmpty()
        }
        rule.waitUntil(10000) { screen().contains("Microsoft Windows") }
        val fillsViewport = AtomicReference<String?>()
        rule.runOnIdle { view.evaluateJavascript(
            "document.getElementById('terminal').clientHeight >= innerHeight - 1 && terminal.rows > 2",
            { fillsViewport.set(it) }) }
        rule.waitUntil(5000) { fillsViewport.get() != null }
        assertEquals("true", fillsViewport.get())
        fun assertScreenFits() {
            // Text can render before the 200ms fit debounce and before the next browser paint.
            // Wait for the actual screen to fit; a persistent overflow still fails this assertion.
            rule.waitUntil(5000) {
                val fits = AtomicReference<String?>()
                rule.runOnIdle { view.evaluateJavascript(
                    "(()=>{const box=document.querySelector('.xterm-screen').getBoundingClientRect();return box.bottom<=innerHeight && box.right<=innerWidth;})()",
                    { fits.set(it) }) }
                rule.waitUntil(5000) { fits.get() != null }
                fits.get() == "true"
            }
        }
        assertScreenFits()
        rule.runOnIdle { output.value += "\u001b[2J\u001b[H\u001b[32mC:\\> redraw\u001b[0m\u001b[6n" }
        rule.waitUntil(5000) { screen().contains("redraw") }
        assertFalse(screen().contains("Microsoft Windows"))
        rule.waitUntil(5000) { sent.any { it.startsWith("\u001b[") && it.endsWith("R") } }
        rule.waitUntil(5000) { sizes.isNotEmpty() }
        val before = sizes.last()
        rule.runOnIdle { height.value = 160.dp }
        rule.waitUntil(5000) { sizes.last().second < before.second }
        assertScreenFits()
        assertTrue(screen().contains("redraw"))
        rule.runOnIdle { height.value = 300.dp }
        rule.waitUntil(5000) { sizes.last() == before }
        assertScreenFits()
        assertTrue(screen().contains("redraw"))
    }
}
