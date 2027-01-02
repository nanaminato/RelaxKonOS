package app.relaxkonos.mobile.ui.terminal

import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class TerminalSettingsRecoveryTest {
    @get:Rule val rule = createComposeRule()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val p = TerminalPresentation()
    private val owner = SessionState.Active("server", "https://settings-review.invalid", "review", "work", emptySet(), "linux",
        ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111")
    private lateinit var controller: TerminalSettingsController
    private var saveAccepted = false
    private var cancelRead = false
    private var writes = 0
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun node(id: Int) = rule.onNodeWithText(context.getString(id))
    private fun show() {
        rule.runOnUiThread {
            controller = TerminalSettingsController(p, scope, { owner },
                { if (cancelRead) throw CancellationException("private settings detail") else ApiResult.Success(TerminalSettings.Default) },
                { _, _, value ->
                    writes++
                    if (!saveAccepted) throw CancellationException("private write detail")
                    ApiResult.Success(value)
                })
            controller.bindOwner(owner); controller.read(owner)
        }
        rule.setContent { MaterialTheme { TerminalAppearanceDialog(p, { controller.read(owner) }, { controller.save(owner, it) }) } }
        rule.waitUntil(5_000) { p.settingsVerified && !p.settingsBusy }
    }
    @After fun cleanup() { rule.runOnUiThread { scope.cancel() } }
    @Test fun invalidFieldsExplainDisabledSaveAndPresetsRepairColors() {
        show()
        fun replace(id: Int, value: String) {
            node(id).performScrollTo().performTextReplacement(value)
        }
        fun error(id: Int) {
            node(id).performScrollTo().assertIsDisplayed()
            node(R.string.common_save).assertIsNotEnabled()
        }
        replace(R.string.terminal_font_family, "  ")
        error(R.string.terminal_family_error)
        replace(R.string.terminal_font_family, "Mono")
        replace(R.string.terminal_font_size, "41")
        error(R.string.terminal_size_error)
        replace(R.string.terminal_font_size, "16")
        val campbell = rule.onNodeWithText("Campbell")
        campbell.assertIsSelected()
        for (field in listOf(R.string.terminal_background, R.string.terminal_foreground, R.string.terminal_cursor_color)) {
            replace(field, "#12")
            error(R.string.terminal_color_error)
            campbell.performScrollTo().assertIsNotSelected().performClick()
            campbell.assertIsSelected()
            node(R.string.terminal_color_error).assertDoesNotExist()
            node(R.string.common_save).assertIsEnabled()
        }
        rule.onNodeWithText("Mono").assertExists()
        rule.onNodeWithText("16").assertExists()
        rule.runOnIdle { assertEquals(0, writes) }
    }

    @Test fun cancelledReadDisablesSaveUntilActualRefresh() {
        show()
        rule.runOnIdle { cancelRead = true; controller.read(owner) }
        rule.waitUntil(5_000) { !p.settingsBusy && !p.settingsVerified }
        node(R.string.common_save).assertIsNotEnabled()
        node(R.string.terminal_settings_unavailable).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("private settings detail", substring = true).assertDoesNotExist()
        rule.runOnIdle { cancelRead = false }
        node(R.string.common_refresh).performScrollTo().performClick()
        rule.waitUntil(5_000) { p.settingsVerified && !p.settingsBusy }
        node(R.string.common_save).assertIsEnabled()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun saveFeedbackAppearsAboveTheDraftAndClearsOnEdit() {
        saveAccepted = true
        show()
        node(R.string.terminal_cursor_color).performScrollTo().performTextReplacement("#abcdef")
        node(R.string.common_save).performClick()
        rule.waitUntil(5_000) { writes == 1 && !p.settingsBusy }
        node(R.string.terminal_settings_saved).assertIsDisplayed()
        rule.runOnIdle { assertEquals("#ABCDEF", p.settings.cursorColor) }
        node(R.string.terminal_font_family).performScrollTo().performTextReplacement("Other")
        node(R.string.terminal_settings_saved).assertDoesNotExist()
        rule.runOnIdle { assertEquals(1, writes) }
    }
    @Test fun cancelledSaveShowsUnknownAndRefreshDoesNotReplayWrite() {
        show()
        node(R.string.terminal_cursor_color).performScrollTo()
        node(R.string.common_save).performClick()
        rule.waitUntil(5_000) { !p.settingsBusy && !p.settingsVerified }
        node(R.string.common_save).assertIsNotEnabled()
        node(R.string.terminal_settings_unknown).assertIsDisplayed()
        node(R.string.common_refresh).performScrollTo().performClick()
        rule.waitUntil(5_000) { p.settingsVerified && !p.settingsBusy }
        rule.runOnIdle { assertEquals(1, writes) }
        node(R.string.common_save).assertIsEnabled()
    }
}
