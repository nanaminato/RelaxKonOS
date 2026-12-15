package app.relaxkonos.mobile.ui.files

import android.os.SystemClock
import android.graphics.Rect
import android.view.InputDevice
import android.view.MotionEvent

import androidx.compose.material3.MaterialTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.FileBatchAction
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.ui.common.ConfirmDangerousDialog
import app.relaxkonos.mobile.ui.common.UiMessage
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class FileMutationDialogTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    @Test fun reopeningPasteDiscardsEditsAndRejectsOldButtons() {
        val approvals = FileApprovals()
        val item = RemoteEntry("/source/document", "document", false, 1L, null, null)
        val target = FileBatchTarget(listOf(item), FileBatchAction.Move)
        val submitted = mutableListOf<String>()
        fun open() = approvals.open(target, false, "login", "/dest")
        open()
        rule.setContent { MaterialTheme {
            FileApprovalDialog(approvals, true) { expected, destination ->
                if (approvals.consume(expected, "login", "/dest", destination)) submitted.add(destination)
            }
        } }
        fun action(id: Int) = requireNotNull(rule.onNode(hasText(text(id)) and hasClickAction())
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        rule.onNode(hasSetTextAction()).performTextReplacement("/edited")
        val oldConfirm = action(R.string.files_action_move)
        val oldCancel = action(R.string.common_cancel)
        rule.runOnIdle {
            oldCancel()
            assertNull(approvals.current)
            open()
        }
        rule.onNode(hasSetTextAction()).assertTextContains("/dest")
        val confirm = action(R.string.files_action_move)
        rule.runOnIdle {
            val fresh = requireNotNull(approvals.current)
            oldConfirm()
            oldCancel()
            assertSame(fresh, approvals.current)
            assertTrue(submitted.isEmpty())
            confirm()
            confirm()
            assertEquals(listOf("/dest"), submitted)
            assertNull(approvals.current)
        }
    }

    @Test fun approvalChecksLoginDirectoryTargetAndDestinationBeforeConsumption() {
        val approvals = FileApprovals()
        fun open(name: String, action: FileBatchAction): FileApproval {
            val item = RemoteEntry("/source/$name", name, false, 1L, null, null)
            approvals.open(FileBatchTarget(listOf(item), action), true, "login", "/source")
            return requireNotNull(approvals.current)
        }
        val old = open("first", FileBatchAction.Delete)
        val current = open("second", FileBatchAction.Delete)
        assertFalse(approvals.consume(old, "login", "/source", ""))
        assertFalse(approvals.consume(current, "other", "/source", ""))
        assertFalse(approvals.consume(current, "login", "/other", ""))
        assertTrue(approvals.consume(current, "login", "/source", ""))
        assertFalse(approvals.consume(current, "login", "/source", ""))
        val copy = open("first", FileBatchAction.Copy)
        assertFalse(approvals.consume(copy, "login", "/source", "/source/first"))
        assertTrue(approvals.consume(copy, "login", "/source", "/source/second"))
    }

    @Test fun reopeningRenameResetsTheSameFileAndRejectsOldActions() =
        checkReopenedName(RemoteEntry("/source/report.txt", "report.txt", false, 1L, null, null))

    @Test fun reopeningCreateResetsTheSameDirectoryAndRejectsOldActions() = checkReopenedName(null)

    private fun checkReopenedName(entry: RemoteEntry?) {
        fun request() = FileNameRequest("login", "/source", entry)
        val current = mutableStateOf<FileNameRequest?>(request())
        val submitted = mutableListOf<String>()
        rule.setContent { MaterialTheme {
            current.value?.let { request ->
                FileNameRequestDialog(request, true, false, null,
                    { if (current.value === it) current.value = null },
                    { expected, name -> if (expected.accepts(current.value, "login", "/source", name)) submitted.add(name) })
            }
        } }
        val field = rule.onNode(hasSetTextAction())
        field.performTextReplacement("abandoned")
        val button = if (entry == null) rule.onNodeWithText(text(R.string.common_create)) else renameButton()
        fun SemanticsNodeInteraction.clickAction() = requireNotNull(fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        val oldConfirm = button.clickAction()
        val oldCancel = rule.onNodeWithText(text(R.string.common_cancel)).clickAction()
        val fresh = request()
        rule.runOnIdle {
            oldCancel()
            assertNull(current.value)
            current.value = fresh
        }
        button.assertIsNotEnabled()
        if (entry != null) field.assertTextContains(entry.name)
        field.performTextReplacement("accepted")
        rule.runOnIdle {
            oldConfirm()
            oldCancel()
            assertSame(fresh, current.value)
            assertFalse(fresh.accepts(fresh, "other", "/source", "accepted"))
            assertFalse(fresh.accepts(fresh, "login", "/elsewhere", "accepted"))
            assertTrue(submitted.isEmpty())
        }
        button.performClick()
        rule.runOnIdle { assertEquals(listOf("accepted"), submitted) }
    }

    private fun renameButton() = rule.onNode(hasText(text(R.string.files_action_rename)) and hasClickAction())

    @OptIn(ExperimentalTestApi::class)
    @Test fun hardwareEnterSubmitsOnceWithoutModifiers() {
        val submitted = mutableListOf<String>()
        val entry = RemoteEntry("/tmp/old.txt", "old.txt", false, 0, null, null)
        rule.setContent { MaterialTheme { RenameDialog(entry, true, {}, { submitted.add(it) }) } }
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        field.performTextReplacement("Projects")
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

    @Test fun renameSelectsStemAndResetsSelectionWhenTargetChanges() {
        fun file(name: String, directory: Boolean = false) = RemoteEntry("/tmp/$name", name, directory, 0, null, null)
        val entry = mutableStateOf(file("archive.tar.gz"))
        val submitted = mutableListOf<String>()
        rule.setContent { MaterialTheme { RenameDialog(entry.value, true, {}, { submitted.add(it) }) } }
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().performImeAction()
        rule.runOnIdle { assertTrue(submitted.isEmpty()) }
        field.performTextInput("backup")
        field.performImeAction()
        rule.runOnIdle { assertEquals(listOf("backup.gz"), submitted) }
        for (target in listOf(file(".env"), file("folder.v2", true), file("README"))) {
            rule.runOnIdle { entry.value = target }
            field.assertIsFocused().performTextInput("changed")
            field.assertTextContains("changed")
        }
    }

    @Test fun directoryNameShowsInvalidInputAndGuardsKeyboardSubmission() {
        val allowed = mutableStateOf(true)
        val submitted = mutableListOf<String>()
        rule.setContent { MaterialTheme { NewDirectoryDialog("/tmp", allowed.value, {}, { submitted.add(it) }) } }
        val field = rule.onNode(hasSetTextAction())
        for (invalid in listOf("..", "a/b", "  ")) {
            field.assertIsFocused().performTextReplacement(invalid)
            rule.onNodeWithText(text(R.string.files_invalid_name)).assertExists()
            field.performImeAction()
        }
        rule.runOnIdle { allowed.value = false }
        field.performTextReplacement("notes")
        field.performImeAction()
        rule.runOnIdle { assertTrue(submitted.isEmpty()); allowed.value = true }
        field.performImeAction()
        rule.runOnIdle { assertEquals(listOf("notes"), submitted) }
    }

    @Test fun createBusyThenRefusalKeepsNameAndAllowsCorrection() = nameFailureContract(false)
    @Test fun renameBusyThenRefusalKeepsNameAndAllowsCorrection() = nameFailureContract(true)

    private fun nameFailureContract(rename: Boolean) {
        val busy = mutableStateOf(false)
        val error = mutableStateOf<UiMessage?>(null)
        var closed = false
        var submitted: String? = null
        rule.setContent { MaterialTheme {
            if (rename) RenameDialog(RemoteEntry("/tmp/original", "original", false, 0, null, null),
                !busy.value, { closed = true }, { submitted = it }, busy.value, error.value)
            else NewDirectoryDialog("/tmp", !busy.value, { closed = true }, { submitted = it }, busy.value, error.value)
        } }
        val field = rule.onNodeWithText(text(R.string.files_label_name))
        val confirm = if (rename) renameButton() else rule.onNodeWithText(text(R.string.common_create))
        field.performTextReplacement("review name")
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { busy.value = true }
        field.assertIsNotEnabled()
        val progress = rule.onNodeWithText(text(if (rename) R.string.files_renaming else R.string.files_creating))
        progress.assertIsDisplayed().assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsNotEnabled()
        Espresso.pressBack()
        rule.runOnIdle { assertFalse(closed); assertNull(submitted); busy.value = false; error.value = UiMessage(R.string.error_generic) }
        progress.assertDoesNotExist()
        rule.onNodeWithText("review name").assertExists()
        rule.onNodeWithText(text(R.string.error_generic)).assertIsDisplayed()
        field.performTextReplacement("corrected name")
        Espresso.closeSoftKeyboard()
        confirm.performClick()
        rule.runOnIdle { assertEquals("corrected name", submitted); assertFalse(closed) }
    }

    @Test fun filteredTransferRetainsSourceScopeWhileReviewingLongList() {
        val entries = List(500) { RemoteEntry("/source/report-$it.txt", "report-$it.txt", false, 0, null, null) }
        val visible = entries.dropLast(1).toMutableList()
        val approvals = FileApprovals()
        rule.setContent { MaterialTheme {
            FileApprovalDialog(approvals, true) { _, _ -> error("Unexpected transfer") }
        } }
        for (move in listOf(false, true)) {
            val selection = FileSelection().apply { toggle(); selectVisible(entries) }
            val target = requireNotNull(selection.capture(entries, visible, move))
            visible.add(entries.last())
            rule.runOnIdle { approvals.open(target, false, "login", "/dest") }
            val summary = InstrumentationRegistry.getInstrumentation().targetContext
                .getString(R.string.files_filtered_sources, entries.size, 1)
            val list = rule.onNode(hasScrollToIndexAction())
            list.performScrollToNode(hasText(summary))
            rule.onNodeWithText(summary).assertIsDisplayed()
            val last = text(R.string.files_filtered_source) + "\n" + entries.last().path
            rule.onNodeWithText(last).assertDoesNotExist()
            list.performScrollToIndex(entries.size + 3)
            rule.onNodeWithText(last).assertIsDisplayed()
            val field = rule.onNode(hasSetTextAction()).assertIsDisplayed().assertTextContains("/dest")
            assertTrue(field.getUnclippedBoundsInRoot().bottom <= rule.onNodeWithText(last).getUnclippedBoundsInRoot().top)
            field.performTextReplacement("/revised")
            Espresso.closeSoftKeyboard()
            list.performScrollToIndex(0)
            field.assertTextContains("/revised")
            rule.onNodeWithText(text(R.string.common_cancel)).performClick()
            rule.runOnIdle { assertNull(approvals.current) }
            visible.removeAt(visible.lastIndex)
        }
    }

    @Test fun shortTransferReviewScrollsTheFieldAwayAndRestoresEdits() {
        val entries = List(50) { RemoteEntry("/source/$it", "$it", false, 0, null, null) }
        val target = FileBatchTarget(entries, FileBatchAction.Copy)
        val directory = mutableStateOf("/dest")
        rule.setContent {
            val density = androidx.compose.ui.platform.LocalDensity.current
            androidx.compose.runtime.CompositionLocalProvider(
                androidx.compose.ui.platform.LocalDensity provides androidx.compose.ui.unit.Density(density.density, 1.6f)
            ) {
                MaterialTheme {
                    Box(Modifier.size(280.dp, 180.dp)) {
                        FileTransferReview(target, directory.value, null, { directory.value = it }, {})
                    }
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextReplacement("/revised")
        Espresso.closeSoftKeyboard()
        val list = rule.onNode(hasScrollToIndexAction())
        list.performScrollToIndex(entries.size + 3)
        rule.onNodeWithText(entries.last().path).assertIsDisplayed()
        field.assertIsNotDisplayed()
        list.performScrollToIndex(0)
        field.assertIsDisplayed().assertTextContains("/revised")
    }

    @Test fun pasteExplainsInvalidDestinationsBeforeSubmittingTheCorrectedDirectory() {
        val entries = (1..40).map { RemoteEntry("/source/item-$it", "item-$it", true, null, null, null) }
        val target = FileBatchTarget(entries, FileBatchAction.Move)
        var submitted: String? = null
        rule.setContent { MaterialTheme {
            FileBatchConfirmation(target, "/source", true, {}, { submitted = it })
        } }
        val field = rule.onNode(hasSetTextAction())
        val confirm = rule.onNode(hasText(text(R.string.files_action_move)) and hasClickAction())
        field.assertIsDisplayed()
        confirm.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.files_destination_same)).assertIsDisplayed()
        field.performTextReplacement("relative")
        rule.onNodeWithText(text(R.string.files_destination_absolute)).assertExists()
        confirm.assertIsNotEnabled()
        field.performTextReplacement("/source/item-40/inside")
        rule.onNodeWithText(text(R.string.files_invalid_destination)).assertExists()
        confirm.assertIsNotEnabled()
        field.performTextReplacement("/source/item-400")
        rule.onNodeWithText(text(R.string.files_invalid_destination)).assertDoesNotExist()
        rule.onNode(hasScrollToIndexAction()).performScrollToNode(hasText(entries.last().path))
        rule.onNodeWithText(entries.last().path).assertIsDisplayed()
        rule.runOnIdle { assertNull(submitted) }
        confirm.assertIsEnabled().performClick()
        rule.runOnIdle { assertEquals("/source/item-400", submitted) }
    }

    @Test fun filteredDeleteKeepsItsOriginalScopeAndLabelsOnlyExcludedPaths() {
        val shown = RemoteEntry("/source/report-a.txt", "report-a.txt", false, 0, null, null)
        val hidden = shown.copy(path = "/source/report-b.txt", name = "report-b.txt")
        val visible = mutableListOf(shown)
        val target = FileBatchTarget.fromSelection(listOf(shown, hidden), visible, FileBatchAction.Delete)
        visible.add(hidden)
        val approvals = FileApprovals()
        approvals.open(target, false, "login", "/source")
        rule.setContent {
            MaterialTheme { FileApprovalDialog(approvals, true) { _, _ -> error("Unexpected deletion") } }
        }
        val summary = InstrumentationRegistry.getInstrumentation().targetContext
            .getString(R.string.files_delete_filtered_count, 1)
        rule.onNodeWithText(summary + "\n" + text(R.string.files_delete_message)).assertIsDisplayed()
        rule.onNodeWithText(shown.path).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.files_filtered_target) + "\n" + hidden.path).assertIsDisplayed()
        rule.runOnIdle { assertEquals(listOf(shown, hidden), approvals.current?.target?.entries) }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle {
            assertNull(approvals.current)
            approvals.open(FileBatchTarget.fromSelection(target.entries, visible, FileBatchAction.Delete), false, "login", "/source")
        }
        rule.onNodeWithText(text(R.string.files_delete_message)).assertIsDisplayed()
        rule.onNodeWithText(hidden.path).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.files_filtered_target), substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
    }

    @Test fun longDeleteListKeepsWarningAndCancellationVisible() {
        val entries = List(500) { RemoteEntry("/source/$it/" + "目录".repeat(30) + "/item", "item", it == 0, 0, null, null) }
        val approvals = FileApprovals()
        approvals.open(FileBatchTarget(entries, FileBatchAction.Delete), false, "login", "/source")
        rule.setContent {
            val density = androidx.compose.ui.platform.LocalDensity.current
            androidx.compose.runtime.CompositionLocalProvider(
                androidx.compose.ui.platform.LocalDensity provides androidx.compose.ui.unit.Density(density.density, 1.5f)
            ) {
                MaterialTheme { FileApprovalDialog(approvals, false) { _, _ -> error("Unexpected deletion") } }
            }
        }
        val count = InstrumentationRegistry.getInstrumentation().targetContext.resources
            .getQuantityString(R.plurals.files_delete_title, entries.size, entries.size)
        rule.onNodeWithText(count).assertIsDisplayed()
        rule.onNodeWithText(entries.first().path).assertIsDisplayed()
        rule.onNode(hasScrollToIndexAction()).performScrollToIndex(entries.lastIndex)
        rule.onNodeWithText(entries.last().path).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.files_delete_directory_message)).assertIsDisplayed()
        rule.onNode(hasText(text(R.string.common_delete)) and hasClickAction()).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertNull(approvals.current) }
    }

    @Test fun singleDeleteShowsOnlyTheFileWarningAndConsumesApprovalOnce() {
        val entry = RemoteEntry("/docs/a.txt", "a.txt", false, 12, null, null)
        val approvals = FileApprovals()
        approvals.open(FileBatchTarget(listOf(entry), FileBatchAction.Delete), true, "login", "/docs")
        var requests = 0
        rule.setContent { MaterialTheme {
            FileApprovalDialog(approvals, true) { expected, path ->
                if (approvals.consume(expected, "login", "/docs", path)) requests++
            }
        } }
        rule.onNodeWithText(entry.path).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.files_delete_message)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.files_delete_directory_message)).assertDoesNotExist()
        val confirm = requireNotNull(rule.onNode(hasText(text(R.string.common_delete)) and hasClickAction())
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        rule.runOnIdle {
            confirm()
            confirm()
            assertEquals(1, requests)
        }
    }

    @Test fun batchDeleteDoesNotRequireDestinationAndUsesExplicitAction() {
        val entry = RemoteEntry("/source", "source", false, 0, null, null)
        var confirmed = false
        rule.setContent { MaterialTheme {
            FileBatchConfirmation(FileBatchTarget(listOf(entry), FileBatchAction.Delete), "", true, {}, { confirmed = true })
        } }
        rule.onNode(hasSetTextAction()).assertDoesNotExist()
        rule.onNodeWithText(entry.path).assertIsDisplayed()
        rule.onNode(hasText(text(R.string.common_delete)) and hasClickAction()).assertIsEnabled().performClick()
        rule.runOnIdle { assertTrue(confirmed) }
    }

    @Test fun directoryCopyBlocksInvalidPathsAndPreservesDestination() = transferContract(false)
    @Test fun directoryMoveBlocksInvalidPathsAndPreservesDestination() = transferContract(true)

    private fun transferContract(move: Boolean) {
        val allowed = mutableStateOf(true)
        var submitted: String? = null
        val path = "/tmp/" + "long-directory/".repeat(30) + "source"
        val entry = RemoteEntry(path, "source", true, null, null, null)
        rule.setContent { MaterialTheme {
            TransferDialog(entry, move, allowed.value, {}, { submitted = it })
        } }
        val field = rule.onNodeWithText(text(R.string.files_destination_path))
        val confirm = rule.onNode(hasText(text(if (move) R.string.files_action_move else R.string.files_action_copy)) and hasClickAction())
        confirm.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.files_destination_same)).assertExists()
        field.performScrollTo().performTextReplacement("relative/path")
        rule.onNodeWithText(text(R.string.files_destination_absolute)).assertExists()
        confirm.assertIsNotEnabled()
        field.performTextReplacement("$path/child")
        rule.onNodeWithText(text(R.string.files_invalid_destination)).assertExists()
        confirm.assertIsNotEnabled()
        field.performTextReplacement("/tmp/target/source")
        confirm.assertIsEnabled()
        rule.runOnIdle { allowed.value = false }
        confirm.assertIsNotEnabled()
        rule.onNodeWithText("/tmp/target/source").assertExists()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsDisplayed().assertIsEnabled()
        rule.runOnIdle { allowed.value = true }
        confirm.assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals("/tmp/target/source", submitted) }
    }

    @Test fun longRenamePathKeepsChangedNameAndActionsAccessible() {
        var submitted: String? = null
        val entry = RemoteEntry("/tmp/" + "long-directory/".repeat(30) + "original", "original", false, 0, null, null)
        rule.setContent { MaterialTheme {
            RenameDialog(entry, true, {}, { submitted = it })
        } }
        rule.onNodeWithText(text(R.string.files_label_name)).performScrollTo().performTextReplacement("renamed")
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsDisplayed()
        renameButton().assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals("renamed", submitted) }
    }

    @Test fun longParentKeepsNameAndActionsAccessibleWithKeyboard() {
        var submitted: String? = null
        val path = "/tmp/" + "long-directory/".repeat(30)
        rule.setContent { MaterialTheme {
            NewDirectoryDialog(path, true, {}, { submitted = it })
        } }
        rule.onNodeWithText(text(R.string.files_label_name)).performScrollTo().performTextInput("review")
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_create)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals("review", submitted) }
    }

    @Test fun permissionBusyBlocksEditingAndBackThenAllowsCancelAfterRecovery() {
        val busy = mutableStateOf(true)
        var closed = false
        var saved = false
        rule.setContent { MaterialTheme {
            FilePermissionEditor("/tmp/review", true, "4755", true, busy.value, true, null,
                {}, {}, { saved = true }, { closed = true })
        } }
        rule.onNodeWithText(text(R.string.files_permissions_octal)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.files_permissions_recursive)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsNotEnabled()
        Espresso.pressBack()
        rule.runOnIdle { assertFalse(closed); assertFalse(saved); busy.value = false }
        rule.onNodeWithText("4755").assertExists()
        rule.onNodeWithText(text(R.string.files_permissions_recursive)).assertIsOn()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertTrue(closed); assertFalse(saved) }
    }

    @Test fun permissionFailureKeepsInputAndRecursiveScopeAndAllowsCorrection() {
        val input = mutableStateOf("4755")
        val recursive = mutableStateOf(true)
        val failure = mutableStateOf<UiMessage?>(null)
        var saved: Pair<String, Boolean>? = null
        rule.setContent { MaterialTheme {
            FilePermissionEditor("/tmp/review", true, input.value, recursive.value, false, true, failure.value,
                { input.value = it }, { recursive.value = it }, { saved = input.value to recursive.value }, {})
        } }
        rule.runOnIdle { failure.value = UiMessage(R.string.files_read_failed) }
        rule.onNodeWithText(text(R.string.files_read_failed)).assertExists()
        rule.onNodeWithText("4755").assertExists()
        rule.onNodeWithText(text(R.string.files_permissions_recursive)).assertIsOn()
        rule.onNodeWithText(text(R.string.files_permissions_octal)).performTextReplacement("888")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.files_permissions_octal)).performTextReplacement("0750")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        rule.runOnIdle { assertEquals("0750" to true, saved) }
    }

    @Test fun createKeepsInputWhileWriteIsPausedAndResumesWithoutReset() {
        val allowed = mutableStateOf(true)
        var submitted: String? = null
        rule.setContent { MaterialTheme {
            NewDirectoryDialog("/tmp", allowed.value, {}, { submitted = it })
        } }
        rule.onNodeWithText(text(R.string.files_label_name)).performTextInput("review folder")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.common_create)).assertIsEnabled()
        rule.runOnIdle { allowed.value = false }
        rule.onNodeWithText(text(R.string.common_create)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsEnabled()
        rule.onNodeWithText("review folder").assertExists()
        rule.runOnIdle { assertNull(submitted); allowed.value = true }
        rule.onNodeWithText(text(R.string.common_create)).performClick()
        rule.runOnIdle { assertEquals("review folder", submitted) }
    }

    @Test fun renameKeepsChangedNameAndAllowsCancelWhileWriteIsPaused() {
        val allowed = mutableStateOf(true)
        var dismissed = false
        var submitted = false
        val entry = RemoteEntry("/tmp/original", "original", false, 0, null, null)
        rule.setContent { MaterialTheme {
            RenameDialog(entry, allowed.value, { dismissed = true }, { submitted = true })
        } }
        renameButton().assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.files_label_name)).performTextReplacement("renamed")
        Espresso.closeSoftKeyboard()
        renameButton().assertIsEnabled()
        rule.runOnIdle { allowed.value = false }
        renameButton().assertIsNotEnabled()
        rule.onNodeWithText("renamed").assertExists()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertTrue(dismissed); assertFalse(submitted) }
    }

    @Test fun disabledDeleteConfirmationStillAllowsCancel() {
        var dismissed = false
        var submitted = false
        rule.setContent { MaterialTheme {
            ConfirmDangerousDialog("Delete", "/tmp/review", "Confirm",
                { submitted = true }, { dismissed = true }, confirmEnabled = false)
        } }
        rule.onNodeWithText("Confirm").assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertTrue(dismissed); assertFalse(submitted) }
    }

    @Test fun busyDeleteConfirmationBlocksBackUntilOperationFinishes() {
        val busy = mutableStateOf(true)
        var dismissed = 0
        var submitted = 0
        rule.setContent { MaterialTheme {
            ConfirmDangerousDialog("Delete", "/tmp/review", "Confirm",
                { submitted++ }, { dismissed++ }, busy = busy.value)
        } }
        rule.onNodeWithText("Confirm").assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsNotEnabled()
        Espresso.pressBackUnconditionally()
        rule.onNodeWithText("/tmp/review").assertExists()
        rule.runOnIdle { assertEquals(0, dismissed); assertEquals(0, submitted); busy.value = false }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, dismissed); assertEquals(0, submitted) }
    }

    @Test fun busyDeleteConfirmationBlocksOutsideTouchUntilOperationFinishes() {
        val busy = mutableStateOf(true)
        val dismissed = java.util.concurrent.atomic.AtomicInteger()
        var submitted = 0
        rule.setContent { MaterialTheme {
            androidx.compose.material3.Text("Review parent")
            ConfirmDangerousDialog("Delete", "/tmp/review", "Confirm",
                { submitted++ }, { dismissed.incrementAndGet() }, busy = busy.value)
        } }
        rule.onNodeWithText("/tmp/review").assertIsDisplayed()
        fun touchOutside() {
            val instrumentation = InstrumentationRegistry.getInstrumentation()
            instrumentation.waitForIdleSync()
            val bounds = Rect()
            Espresso.onView(androidx.test.espresso.matcher.ViewMatchers.isRoot())
                .inRoot(androidx.test.espresso.matcher.RootMatchers.isDialog())
                .check { view, failure ->
                    if (failure != null) throw failure
                    val location = IntArray(2)
                    view.getLocationOnScreen(location)
                    bounds.set(location[0], location[1], location[0] + view.width, location[1] + view.height)
                }
            assertTrue("Confirmation must have space above it: $bounds", bounds.top > 24)
            val x = bounds.exactCenterX()
            val y = bounds.top - 24f
            val downTime = SystemClock.uptimeMillis()
            listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP).forEach { action ->
                val event = MotionEvent.obtain(downTime, SystemClock.uptimeMillis(), action, x, y, 0)
                try {
                    event.source = InputDevice.SOURCE_TOUCHSCREEN
                    assertTrue(instrumentation.uiAutomation.injectInputEvent(event, true))
                } finally { event.recycle() }
            }
            rule.waitForIdle()
        }
        touchOutside()
        rule.runOnIdle { assertEquals(0, dismissed.get()); assertEquals(0, submitted); busy.value = false }
        rule.onNodeWithText("Confirm").assertIsEnabled()
        touchOutside()
        rule.waitUntil(5_000) { dismissed.get() == 1 }
        rule.runOnIdle { assertEquals(1, dismissed.get()); assertEquals(0, submitted) }
    }
}
