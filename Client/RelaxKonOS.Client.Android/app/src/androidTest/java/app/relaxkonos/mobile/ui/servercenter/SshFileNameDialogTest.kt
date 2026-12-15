package app.relaxkonos.mobile.ui.servercenter

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.servercenter.SshFileEntry
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class SshFileNameDialogTest {
    @get:Rule val rule = createComposeRule()
    @OptIn(ExperimentalTestApi::class)
    @Test fun hardwareEnterSubmitsOnceWithoutModifiers() {
        val submitted = mutableListOf<String>()
        val value = mutableStateOf("Projects")
        val busy = mutableStateOf(false)
        rule.setContent { MaterialTheme {
            NameDialog("Create", value.value, { value.value = it }, { submitted.add(value.value) }, {},
                busy.value, false, null)
        } }
        val field = rule.onNode(hasSetTextAction())
        rule.runOnIdle { busy.value = true }
        rule.onNodeWithText("Projects").assertIsNotEnabled()
        rule.runOnIdle { busy.value = false }
        field.assertIsFocused()
        field.performKeyInput {
            withKeyDown(Key.ShiftLeft) { pressKey(Key.Enter) }
            withKeyDown(Key.CtrlLeft) { pressKey(Key.NumPadEnter) }
            keyDown(Key.Enter)
            advanceEventTime(850)
            keyUp(Key.Enter)
        }
        rule.runOnIdle { assertEquals(listOf("Projects"), submitted) }
        field.performKeyInput { pressKey(Key.NumPadEnter) }
        rule.runOnIdle { assertEquals(listOf("Projects", "Projects"), submitted) }
    }

    @Test fun renameSelectsStemAndOnlySubmitsAChangedSafeName() {
        val entry = SshFileEntry("/archive.tar.gz", "archive.tar.gz", false, false)
        val value = mutableStateOf(entry.name)
        val submitted = mutableListOf<String>()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.setContent { MaterialTheme {
            NameDialog("Rename", value.value, { value.value = it }, { submitted.add(value.value) }, {},
                false, false, null, entry)
        } }
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().performImeAction()
        field.performTextInput("backup")
        field.performImeAction()
        field.performTextReplacement("../invalid")
        rule.onNodeWithText(context.getString(R.string.ssh_files_invalid_name)).assertExists()
        field.performImeAction()
        rule.runOnIdle { assertEquals(listOf("backup.gz"), submitted) }
    }

    @Test fun originalSpacesRequireAnEditAndOnlyChangedTrimmedNamesHaveAPreview() {
        val entry = SshFileEntry("/ notes.txt ", " notes.txt ", false, false)
        val value = mutableStateOf(entry.name)
        var submissions = 0
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.setContent { MaterialTheme {
            NameDialog("Name", value.value, { value.value = it }, { submissions++ }, {},
                false, false, null, entry)
        } }
        val field = rule.onNode(hasSetTextAction())
        val save = rule.onNodeWithText(context.getString(R.string.ssh_files_rename))
        val preview = rule.onNodeWithText(context.getString(R.string.ssh_files_effective_name, "new name.txt"))
        save.assertIsNotEnabled()
        field.performImeAction()
        rule.runOnIdle { assertEquals(0, submissions) }
        field.performTextReplacement("　new name.txt ")
        preview.assertExists()
        save.assertIsEnabled()
        field.performTextReplacement("new name.txt")
        preview.assertDoesNotExist()
        field.performTextReplacement(" bad/name ")
        save.assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.ssh_files_effective_name, "bad/name")).assertDoesNotExist()
        field.performTextReplacement("notes.txt")
        field.performImeAction()
        rule.runOnIdle { assertEquals(1, submissions) }
    }

    @Test fun pausedEditorDoesNotAnnounceARenameInProgress() {
        val entry = SshFileEntry("/original.txt", "original.txt", false, false)
        val active = mutableStateOf(false)
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.setContent { MaterialTheme {
            NameDialog("Name", "edited.txt", {}, { fail() }, { fail() }, true, false, null, entry,
                active = active.value)
        } }
        val progress = rule.onNodeWithText(context.getString(R.string.files_renaming))
        progress.assertDoesNotExist()
        rule.onNodeWithText(context.getString(R.string.ssh_files_rename)).assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.common_cancel)).assertIsNotEnabled()
        rule.runOnIdle { active.value = true }
        progress.assertIsDisplayed().assertIsNotEnabled()
    }

    @Test fun restoredDraftPlacesCursorAfterTheEditedName() {
        val entry = SshFileEntry("/original.txt", "original.txt", false, false)
        val value = mutableStateOf("edited")
        rule.setContent { MaterialTheme {
            NameDialog("Rename", value.value, { value.value = it }, {}, {}, false, false, null, entry)
        } }
        rule.onNode(hasSetTextAction()).performTextInput(".txt")
        rule.runOnIdle { assertEquals("edited.txt", value.value) }
    }

    @Test fun busyAndUnknownPreserveDraftAndRecoveryAllowsCorrection() {
        val busy = mutableStateOf(true)
        val unknown = mutableStateOf(false)
        val value = mutableStateOf("review")
        var closed = 0
        var submitted = 0
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.setContent { MaterialTheme {
            NameDialog("Review name", value.value, { value.value = it }, { submitted++ }, { closed++ }, busy.value, unknown.value, null)
        } }
        val save = rule.onNodeWithText(context.getString(R.string.common_create))
        val progress = rule.onNodeWithText(context.getString(R.string.files_creating))
        progress.assertIsDisplayed().assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.common_cancel)).assertIsNotEnabled()
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(0, closed); busy.value = false; unknown.value = true }
        progress.assertDoesNotExist()
        save.assertIsNotEnabled()
        rule.onNodeWithText("review").assertExists().assertIsNotEnabled()
        rule.onNodeWithText(context.getString(R.string.common_cancel)).assertIsEnabled()
        rule.runOnIdle { unknown.value = false }
        rule.onNode(hasSetTextAction()).performTextReplacement("../invalid")
        save.assertIsNotEnabled()
        rule.onNode(hasSetTextAction()).performTextReplacement("corrected")
        Espresso.closeSoftKeyboard()
        save.assertIsEnabled().performClick()
        rule.runOnIdle { assertEquals("corrected", value.value); assertEquals(1, submitted); assertEquals(0, closed) }
    }
}
