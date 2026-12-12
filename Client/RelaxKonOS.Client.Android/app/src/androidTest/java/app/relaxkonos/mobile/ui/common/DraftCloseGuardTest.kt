package app.relaxkonos.mobile.ui.common

import androidx.compose.material3.*
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.activity.ComponentActivity
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.Lifecycle
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class DraftCloseGuardTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    @Test fun busyCloseIsIgnoredAndDirtyBackCanCancelOrDiscard() {
        val value = mutableStateOf("")
        val busy = mutableStateOf(false)
        var closed = false
        rule.setContent { MaterialTheme {
            DraftCloseGuard(!busy.value, value.value.isNotEmpty(), { closed = true }, "draft", "Document") { close ->
                AlertDialog(onDismissRequest = close, text = { OutlinedTextField(value.value, { value.value = it }, label = { Text("Draft") }) },
                    confirmButton = { TextButton(onClick = close) { Text("Close") } })
            }
        } }
        rule.onNodeWithText("Draft").performTextInput("edited")
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { busy.value = true }
        rule.onNodeWithText("Close").performClick()
        Espresso.pressBack()
        rule.runOnIdle { assertFalse(closed); busy.value = false }
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText("edited").assertExists()
        rule.runOnIdle { assertFalse(closed) }
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.editor_discard_changes)).performClick()
        rule.runOnIdle { assertTrue(closed) }
    }

    @Test fun reloadConfirmationBelongsToOneDraft() {
        val key = mutableStateOf(1)
        var reloaded = 0
        rule.setContent { MaterialTheme {
            DraftCloseGuard(true, true, { reloaded = key.value }, key.value, "Service", reload = true) { reload ->
                TextButton(onClick = reload) { Text("Reload") }
            }
        } }
        rule.onNodeWithText("Reload").performClick()
        rule.onNodeWithText(text(R.string.ui_discard_draft_reload).format("Service")).assertIsDisplayed()
        rule.runOnIdle { key.value = 2 }
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, reloaded) }
        rule.onNodeWithText("Reload").performClick()
        rule.onNodeWithText(text(R.string.editor_discard_changes)).performClick()
        rule.runOnIdle { assertEquals(2, reloaded) }
    }

    @Test fun reopenedPromptRejectsPreviousActionsAndConsumesDiscardOnce() {
        var leaves = 0
        rule.setContent { MaterialTheme {
            DraftCloseGuard(true, true, { leaves++ }, "draft", "Document") { close ->
                TextButton(onClick = close) { Text("Close") }
            }
        } }
        fun action(id: Int) = rule.onNodeWithText(text(id)).fetchSemanticsNode()
            .config[SemanticsActions.OnClick].action!!
        rule.onNodeWithText("Close").performClick()
        val previousCancel = action(R.string.common_cancel)
        val previousDiscard = action(R.string.editor_discard_changes)
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText("Close").performClick()
        rule.runOnIdle { previousCancel(); previousDiscard(); assertEquals(0, leaves) }
        val discard = action(R.string.editor_discard_changes)
        rule.runOnIdle { discard(); discard(); assertEquals(1, leaves) }
    }

    @Test fun backgroundWithdrawsConfirmationAndInvalidatesOldOpener() {
        var leaves = 0
        // Button semantics dispatch to the latest onClick. Retain the actual callback
        // handed to the editor to simulate an event queued before the pause.
        var queued: (() -> Unit)? = null
        rule.setContent { MaterialTheme {
            DraftCloseGuard(true, true, { leaves++ }, "draft", "Document") { close ->
                androidx.compose.runtime.SideEffect { if (queued == null) queued = close }
                TextButton(onClick = close) { Text("Close") }
            }
        } }
        rule.onNodeWithText("Close").performClick()
        val discard = rule.onNodeWithText(text(R.string.editor_discard_changes)).fetchSemanticsNode()
            .config[SemanticsActions.OnClick].action!!
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertDoesNotExist()
        rule.runOnIdle { discard(); queued!!(); assertEquals(0, leaves) }
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertDoesNotExist()
        rule.onNodeWithText("Close").performClick()
        rule.onNodeWithText(text(R.string.editor_discard_changes)).performClick()
        rule.runOnIdle { assertEquals(1, leaves) }
    }

    @Test fun unchangedDraftClosesWithoutConfirmation() {
        var closed = false
        rule.setContent { MaterialTheme {
            DraftCloseGuard(true, false, { closed = true }, "draft", "Document") { close ->
                AlertDialog(onDismissRequest = close, text = { Text("Unchanged") }, confirmButton = {})
            }
        } }
        Espresso.pressBack()
        rule.runOnIdle { assertTrue(closed) }
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertDoesNotExist()
    }
}
