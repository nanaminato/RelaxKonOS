package app.relaxkonos.mobile.ui.manage.docker

import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.test.espresso.Espresso
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.DockerStackPreview
import app.relaxkonos.mobile.ui.common.UiMessage
import app.relaxkonos.mobile.ui.common.StatusTone
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class DockerConfirmationLifecycleTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val active = mutableStateOf(true)
    private val requested = mutableStateOf(true)
    private var changes = 0
    @Volatile private var foreground = true
    private fun text(id: Int) = rule.activity.getString(id)
    private fun observe() {
        rule.activityRule.scenario.onActivity { activity ->
            activity.lifecycle.addObserver(LifecycleEventObserver { owner, _ ->
                foreground = owner.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
            })
        }
    }
    private fun pauseAndResume() {
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.waitUntil(5_000) { !foreground }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            rule.waitUntil(5_000) { foreground }
        } finally { rule.mainClock.autoAdvance = true }
    }
    private fun showRemoval() {
        observe()
        val action = text(R.string.common_delete)
        rule.setContent { MaterialTheme {
            if (requested.value) DockerActionConfirmation("Delete review-stack?", action, active.value,
                onConfirm = { changes++; requested.value = false }, onDismiss = { requested.value = false })
        } }
        rule.onNodeWithText("Delete review-stack?").assertIsDisplayed()
    }
    @Test fun hiddenDeletionRequiresAnotherRequestBeforeApproval() {
        showRemoval()
        rule.runOnIdle { active.value = false }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { active.value = true; assertFalse(requested.value); assertEquals(0, changes) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { requested.value = true }
        rule.onNodeWithText(text(R.string.common_delete)).performClick()
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { assertEquals(1, changes) }
    }
    @Test fun pausedDeletionIsWithdrawnWithoutCompositionFrames() {
        showRemoval(); pauseAndResume()
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { assertFalse(requested.value); assertEquals(0, changes); requested.value = true }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(0, changes) }
    }
    @Test fun longDraftRevealsPreviewThenFailureWithoutLosingInput() {
        val yaml = "services:\n" + "  # draft line\n".repeat(100)
        val preview = mutableStateOf<DockerStackPreview?>(null)
        val message = mutableStateOf<UiMessage?>(null)
        val version = "abcdef123456"
        var attempts = 0
        rule.setContent { MaterialTheme {
            DockerComposer(yaml, preview.value, false, { _, _ ->
                if (++attempts == 1) {
                    preview.value = DockerStackPreview("demo", version, emptyList(), List(180) { "volume-$it" }, emptyList())
                    message.value = UiMessage(R.string.docker_stack_preview_ready, listOf(0, 180, 0), tone = StatusTone.Success)
                } else {
                    preview.value = null
                    message.value = UiMessage(R.string.error_connectivity)
                }
            }, {}, {}, { _, _ -> error("Unexpected deployment") }, message = message.value)
        } }
        val name = rule.onAllNodes(hasSetTextAction())[0]
        name.performTextInput("demo")
        val action = rule.onNodeWithText(text(R.string.docker_preview))
        action.performClick()
        rule.onNodeWithText(rule.activity.getString(R.string.docker_stack_preview_version, version)).assertIsDisplayed()
        rule.onNodeWithText(rule.activity.getString(R.string.docker_stack_preview_ready, 0, 180, 0)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_edit)).performClick()
        rule.onNodeWithText(yaml).assertIsFocused().assertIsDisplayed()
        assertEquals(1, attempts)
        action.performClick()
        rule.onNodeWithText(text(R.string.error_connectivity)).assertIsDisplayed()
        rule.onNodeWithText("demo").assertExists()
        rule.onNodeWithText(yaml).assertExists()
        assertEquals(2, attempts)
    }

    @Test fun pausedDiscardConfirmationPreservesComposerDraft() {
        observe()
        rule.setContent { MaterialTheme {
            DockerComposer("services:\n  app: {}\n", null, false, { _, _ -> }, {},
                { changes++ }, { _, _ -> changes++ })
        } }
        rule.onNodeWithText(text(R.string.docker_stack_name)).performTextInput("review-draft")
        Espresso.closeSoftKeyboard()
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertIsDisplayed()
        pauseAndResume()
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertDoesNotExist()
        rule.onNodeWithText("review-draft").assertExists()
        Espresso.pressBack()
        rule.onNodeWithText(text(R.string.ui_discard_draft_title)).assertIsDisplayed()
        rule.onAllNodesWithText(text(R.string.common_cancel)).onLast().performClick()
        rule.runOnIdle { assertEquals(0, changes) }
    }
}
