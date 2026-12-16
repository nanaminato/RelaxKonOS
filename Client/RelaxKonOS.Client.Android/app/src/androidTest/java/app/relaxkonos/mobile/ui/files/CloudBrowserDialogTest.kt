package app.relaxkonos.mobile.ui.files

import app.relaxkonos.mobile.ui.common.verifySearchAccessibility
import android.text.format.Formatter
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.CloudConnection
import app.relaxkonos.mobile.core.net.CloudDirectory
import app.relaxkonos.mobile.core.net.CloudEntry
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class CloudBrowserDialogTest {
    @get:Rule val rule = createComposeRule()
    private fun label(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private fun click(text: String) {
        rule.onNode(hasScrollToIndexAction()).performScrollToNode(hasText(text))
        rule.onNodeWithText(text).performClick()
        rule.waitForIdle()
    }

    @Test fun longFilesShowTypeAndKnownSizeWithoutChangingTheDownloadTarget() {
        val stem = "Quarterly report ".repeat(12)
        val pdf = CloudEntry("pdf-id", stem + ".pdf", false, 2048)
        val sheet = CloudEntry("sheet-id", stem + ".xlsx", false, null)
        val size = Formatter.formatFileSize(InstrumentationRegistry.getInstrumentation().targetContext, 2048)
        var opened: CloudEntry? = null
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, true) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    Column(Modifier.width(280.dp).verticalScroll(rememberScrollState())) {
                        CloudEntryRow(pdf, true) { opened = pdf }
                        CloudEntryRow(sheet, true) { opened = sheet }
                        CloudEntryRow(CloudEntry("dir", "Reports.v2", true, 2048), false) { error("Busy") }
                    }
                }
            }
        }
        val action = label(R.string.cloud_download)
        rule.onNode(hasText(pdf.name) and hasText("PDF · $size") and hasText(action)).performScrollTo().assertIsDisplayed()
        for (details in listOf("PDF · $size", "XLSX", action)) {
            val layouts = mutableListOf<TextLayoutResult>()
            rule.onAllNodesWithText(details, useUnmergedTree = true)[0]
                .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
            val layout = layouts.single()
            assertEquals(details.length, layout.getLineEnd(layout.lineCount - 1))
            for (line in 0 until layout.lineCount) {
                assertEquals(false, layout.isLineEllipsized(line))
                check(layout.getLineLeft(line) >= -1 && layout.getLineRight(line) <= layout.size.width + 1)
                check(layout.getLineBottom(line) <= layout.size.height + 1)
            }
        }
        rule.onNode(hasText(sheet.name) and hasText("XLSX") and hasText(action)).performScrollTo().performClick()
        rule.onNode(hasText("Reports.v2") and hasText(label(R.string.cloud_folder))).performScrollTo()
            .assertIsNotEnabled().assertHasNoClickAction()
        rule.runOnIdle { assertEquals(sheet, opened) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardShortcutsReachTheWholeCloudDialogAndCancelBeforeClearing() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(false)
        var reads = 0
        var cancelled = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, { error("Unexpected exit") },
                    fetch = { _, cursor ->
                        reads++
                        if (cursor == null) CloudDirectory(listOf(CloudEntry("item", "Report", false, 1)), "next")
                        else try { kotlinx.coroutines.awaitCancellation() } finally { cancelled++ }
                    }, upload = { error("Unexpected upload") }, download = { error("Unexpected download") })
            }
        }
        val close = rule.onNodeWithText(label(R.string.cloud_close))
        val cancel = rule.onNodeWithText(label(R.string.cloud_cancel_read))
        val field = rule.onNode(hasSetTextAction())
        val next = rule.onNodeWithContentDescription(label(R.string.cloud_next_page))
        close.performSemanticsAction(SemanticsActions.RequestFocus)
        close.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().performTextInput("Rep")
        // The field is read-only during a fetch and does not expose SetText until it finishes.
        val loadingField = rule.onNodeWithText(label(R.string.cloud_filter_page))
        for (target in listOf(close, loadingField, cancel)) {
            next.performClick()
            cancel.assertIsDisplayed()
            target.performSemanticsAction(SemanticsActions.RequestFocus)
            target.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
            cancel.assertDoesNotExist()
            field.assertTextContains("Rep")
            next.assertIsEnabled()
            rule.onNodeWithText("Report").assertIsDisplayed()
        }
        field.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        field.assertTextContains("")
        field.performKeyInput { pressKey(Key.Escape) }
        field.assertDoesNotExist()
        next.performClick()
        cancel.performSemanticsAction(SemanticsActions.RequestFocus)
        cancel.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        close.assertIsFocused()
        next.assertIsEnabled()
        val row = rule.onNodeWithText("Report")
        row.performSemanticsAction(SemanticsActions.RequestFocus)
        row.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused()
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { assertEquals(5, reads); assertEquals(4, cancelled) }
    }

    @Test fun cancellingPageKeepsFilterAndIgnoresLateResultsDuringRetry() {
        val reads = List(3) { CompletableDeferred<CloudDirectory>() }
        val cursors = mutableListOf<String?>()
        fun listing(name: String) = CloudDirectory(listOf(CloudEntry(name, name, false, 1)), null)
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, { error("Unexpected exit") },
                    fetch = { _, cursor ->
                        cursors.add(cursor)
                        if (cursor == null) listing("Report original").copy(nextCursor = "opaque")
                        else {
                            val response = reads[cursors.size - 2]
                            withContext(NonCancellable) { response.await() }
                        }
                    }, upload = { error("Unexpected upload") }, download = { error("Unexpected download") })
            }
        }
        rule.onNodeWithContentDescription(label(R.string.cloud_filter_page)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Report")
        field.performImeAction()
        val next = rule.onNodeWithContentDescription(label(R.string.cloud_next_page))
        val cancel = rule.onNodeWithText(label(R.string.cloud_cancel_read))
        next.performClick()
        cancel.assertIsDisplayed().performClick()
        field.assertTextContains("Report")
        next.assertIsEnabled().performClick()
        cancel.assertIsDisplayed()
        Espresso.pressBack()
        cancel.assertDoesNotExist()
        field.assertTextContains("Report")
        next.assertIsEnabled().performClick()
        rule.runOnIdle {
            reads[1].complete(listing("Report obsolete"))
            reads[0].complete(listing("Report late"))
        }
        cancel.assertIsDisplayed()
        rule.onNodeWithText("Report original").assertIsDisplayed()
        rule.runOnIdle { reads[2].complete(listing("Report newest")) }
        rule.onNodeWithText("Report newest").assertIsDisplayed()
        cancel.assertDoesNotExist()
        field.assertTextContains("Report")
        rule.runOnIdle { assertEquals(listOf(null, "opaque", "opaque", "opaque"), cursors) }
        Espresso.closeSoftKeyboard()
    }

    @Test fun emptyPageKeepsPagingAndSearchReportsOnlyTheLoadedPage() {
        val calls = mutableListOf<String?>()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        fun count(n: Int, total: Int) = SemanticsMatcher.expectValue(
            SemanticsProperties.StateDescription, context.getString(R.string.cloud_filter_count, n, total),
        )
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, { error("Unexpected exit") },
                    fetch = { _, cursor ->
                        calls.add(cursor)
                        if (cursor == null) CloudDirectory(emptyList(), "next")
                        else CloudDirectory(listOf(CloudEntry("item", "Report.pdf", false, 12)), null)
                    }, upload = { error("Unexpected upload") }, download = { error("Unexpected download") })
            }
        }
        rule.onNodeWithText(label(R.string.cloud_empty_page)).assertIsDisplayed()
        rule.onNodeWithText(label(R.string.cloud_empty)).assertDoesNotExist()
        rule.onNodeWithContentDescription(label(R.string.cloud_filter_page)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("missing")
        field.assert(count(0, 0))
        rule.onNodeWithContentDescription(label(R.string.cloud_next_page)).performClick()
        field.assert(count(0, 1)).performClick().performImeAction()
        field.performTextInput("Ｒｅｐ")
        field.assertTextContains("Ｒｅｐ").assert(count(1, 1)).performImeAction()
        rule.onNodeWithText("Report.pdf").assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.catalog_clear_search)).performClick()
        field.assert(SemanticsMatcher.keyNotDefined(SemanticsProperties.StateDescription))
        rule.verifySearchAccessibility("Ｒｅｐ",
            context.getString(R.string.cloud_filter_count, 0, 1),
            context.getString(R.string.cloud_filter_count, 1, 1))
        rule.runOnIdle { assertEquals(listOf(null, "next"), calls) }
    }

    @Test fun filterFollowsPagingAndReturnsToTheParentQueryWithoutFetchingOnInput() {
        val calls = mutableListOf<Pair<String, String?>>()
        val target = CloudEntry("opaque-file", "Report 2025.pdf", false, 12)
        var opened: CloudEntry? = null
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, { error("Unexpected exit") },
                    fetch = { ref, cursor ->
                        calls.add(ref to cursor)
                        when {
                            ref == "folder" -> CloudDirectory(listOf(CloudEntry("other", "Child", false, 4)), null)
                            cursor == null -> CloudDirectory(listOf(CloudEntry("one", "Old.txt", false, 1)), "opaque+")
                            else -> CloudDirectory(listOf(CloudEntry("folder", "Report 2025", true, null), target), null)
                        }
                    }, upload = { error("Unexpected upload") }, download = { opened = it })
            }
        }
        rule.onNodeWithContentDescription(label(R.string.cloud_filter_page)).performClick()
        val field = rule.onNode(hasSetTextAction())
        val query = "２０２５　rePORT"
        field.assertIsFocused().performTextInput(query)
        rule.onNodeWithText("Old.txt").assertDoesNotExist()
        rule.onNodeWithText(label(R.string.cloud_no_page_matches)).assertIsDisplayed()
        rule.onNodeWithText(label(R.string.cloud_empty)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(1, calls.size) }
        rule.onNodeWithContentDescription(label(R.string.cloud_next_page)).performClick()
        field.assertTextContains(query)
        click("Report 2025")
        field.assertDoesNotExist()
        rule.onNodeWithText("Child").assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.cloud_parent)).performClick()
        field.assertTextContains(query)
        click(target.name)
        rule.runOnIdle {
            assertEquals(target, opened)
            assertEquals(listOf("" to null, "" to "opaque+", "folder" to null, "" to "opaque+"), calls)
        }
        rule.onNodeWithContentDescription(label(R.string.cloud_end_filter)).performClick()
        field.assertDoesNotExist()
    }

    @Test fun retryAndPreviousUseTheCurrentFilterWithoutReplayingOldText() {
        val cursors = mutableListOf<String?>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, true) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, {},
                    fetch = { _, cursor ->
                        cursors.add(cursor)
                        when {
                            cursor == null -> CloudDirectory(listOf(CloudEntry("a", "First.txt", false, 1)), "next")
                            cursors.size == 2 -> null
                            else -> CloudDirectory(listOf(CloudEntry("b", "Second.txt", false, 1)), null)
                        }
                    }, upload = { error("Unexpected upload") }, download = { error("Unexpected download") })
            }
        }
        rule.onNodeWithContentDescription(label(R.string.cloud_filter_page)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("first")
        rule.onNodeWithContentDescription(label(R.string.cloud_next_page)).performClick()
        field.performTextReplacement("second")
        rule.onNodeWithText(label(R.string.cloud_read_retry)).performClick()
        field.assertTextContains("second")
        rule.onNodeWithText("Second.txt").assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.cloud_end_filter)).performClick()
        rule.onNodeWithContentDescription(label(R.string.cloud_previous_page)).performClick()
        field.assertDoesNotExist()
        rule.onNodeWithText("First.txt").assertIsDisplayed()
        rule.runOnIdle { assertEquals(listOf(null, "next", "next", null), cursors) }
    }

    @Test fun filterKeepsFocusAndSelectionAcrossHeightChanges() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(false)
        val height = mutableStateOf(640.dp)
        var reads = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, {},
                    fetch = { _, _ ->
                        reads++
                        CloudDirectory(List(24) { CloudEntry("$it", "Work $it", false, 1) }, "next")
                    }, upload = { error("Unexpected upload") }, download = { error("Unexpected download") },
                    modifier = Modifier.heightIn(max = height.value))
            }
        }
        rule.onNodeWithContentDescription(label(R.string.cloud_filter_page)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Work 17")
        field.performTextInputSelection(TextRange(5, 7))
        rule.runOnIdle { height.value = 300.dp }
        field.assertIsDisplayed().assertIsFocused().performTextInput("8")
        field.assertTextContains("Work 8")
        field.performTextInputSelection(TextRange(0, 4))
        rule.runOnIdle { height.value = 640.dp }
        field.assertIsDisplayed().assertIsFocused().performTextInput("report")
        field.assertTextContains("report 8")
        val close = rule.onNodeWithText(label(R.string.cloud_close))
        close.performSemanticsAction(SemanticsActions.RequestFocus)
        close.assertIsFocused()
        rule.runOnIdle { height.value = 300.dp }
        close.assertIsFocused()
        field.assertIsNotFocused().assertTextContains("report 8")
        rule.runOnIdle { assertEquals(1, reads) }
    }

    @Test fun shortCloudDialogKeepsResultsAndRetryReachableWithLargeText() {
        var attempts = 0
        val downloaded = mutableListOf<String>()
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                RelaxKonOSTheme(ColorMode.Light, false) {
                    CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, {},
                        fetch = { _, cursor ->
                            if (cursor == null) CloudDirectory(List(25) { CloudEntry("$it", "Work $it", false, 1) }, "next")
                            else if (++attempts == 1) null
                            else CloudDirectory(listOf(CloudEntry("last", "Work 25", false, 1)), null)
                        }, upload = { error("Unexpected upload") }, download = { downloaded.add(it.reference) },
                        modifier = Modifier.heightIn(max = 340.dp))
                }
            }
        }
        val list = rule.onNode(hasScrollToIndexAction())
        list.performScrollToIndex(25)
        rule.onNodeWithContentDescription(label(R.string.cloud_filter_page)).performClick()
        rule.onNode(hasSetTextAction()).assertIsFocused().assertIsDisplayed().performTextInput("Work")
        list.performScrollToNode(hasText("Work 24"))
        rule.onNodeWithText("Work 24").assertIsDisplayed()
        val next = label(R.string.cloud_next_page)
        list.performScrollToIndex(0)
        fun activate(node: SemanticsNodeInteraction) {
            if (!node.isDisplayed()) node.performScrollTo()
            node.assertIsDisplayed().performClick()
        }
        activate(rule.onNodeWithContentDescription(next))
        list.performScrollToIndex(25)
        rule.onNodeWithText("Work 24").assertIsDisplayed()
        list.performScrollToIndex(0)
        activate(rule.onNodeWithText(label(R.string.cloud_read_retry)))
        list.performScrollToNode(hasText("Work 25"))
        rule.onNodeWithText("Work 25").assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(listOf("last"), downloaded) }
    }

    @Test fun failedPageRetriesSameCursorAndBackRestoresTheParentPage() {
        val calls = mutableListOf<Pair<String, String?>>()
        var exits = 0
        var downloads = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, { exits++ },
                    fetch = { ref, cursor ->
                        calls.add(ref to cursor)
                        when {
                            ref == "folder/opaque" -> CloudDirectory(emptyList(), null)
                            cursor == null -> CloudDirectory(listOf(CloudEntry("a", "one.txt", false, 1)), "x+y/=")
                            calls.size == 2 -> null
                            else -> CloudDirectory(listOf(CloudEntry("folder/opaque", "Reports", true, null)), null)
                        }
                    }, upload = { error("Read-only") }, download = { downloads++ })
            }
        }
        rule.onNodeWithText(label(R.string.cloud_upload)).assertDoesNotExist()
        val previous = rule.onNodeWithContentDescription(label(R.string.cloud_previous_page))
        val next = rule.onNodeWithContentDescription(label(R.string.cloud_next_page))
        fun page(number: Int) = rule.onNodeWithText(InstrumentationRegistry.getInstrumentation().targetContext
            .getString(R.string.cloud_page_number, number))
        previous.assertIsNotEnabled()
        next.assertIsDisplayed().performClick()
        page(1).assertIsDisplayed()
        rule.onNodeWithText("one.txt").assertIsDisplayed()
        rule.onNodeWithText(label(R.string.cloud_read_retry)).performClick()
        page(2).assertIsDisplayed()
        next.assertIsNotEnabled()
        click("Reports")
        previous.assertDoesNotExist()
        rule.onNodeWithText(label(R.string.cloud_empty)).assertIsDisplayed()
        Espresso.closeSoftKeyboard()
        Espresso.pressBack()
        // Reports is also the child dialog title. Wait for the restored parent page itself.
        rule.waitUntil(5_000) { page(2).isDisplayed() }
        rule.onNodeWithText("Reports").assertIsDisplayed()
        page(2).assertIsDisplayed()
        previous.assertIsDisplayed().performClick()
        rule.onNodeWithText("one.txt").assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(listOf("" to null, "" to "x+y/=", "" to "x+y/=", "folder/opaque" to null,
                "" to "x+y/=", "" to null), calls)
            assertEquals(0, exits)
            assertEquals(0, downloads)
        }
    }

    @Test fun previousPageRestoresPositionOnlyForEquivalentFilters() {
        val calls = mutableListOf<String?>()
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, {},
                    fetch = { _, cursor ->
                        calls.add(cursor)
                        CloudDirectory(List(60) {
                            CloudEntry("id$it", "Report ${cursor ?: "first"}-$it.txt", false, 1)
                        }, if (cursor == null) "second" else null)
                    }, upload = { error("Unexpected upload") }, download = { error("Unexpected download") })
            }
        }
        rule.onNodeWithContentDescription(label(R.string.cloud_filter_page)).performClick()
        val field = rule.onNode(hasSetTextAction())
        val list = rule.onNode(hasScrollToIndexAction())
        val next = rule.onNodeWithContentDescription(label(R.string.cloud_next_page))
        val previous = rule.onNodeWithContentDescription(label(R.string.cloud_previous_page))
        field.performTextInput("Report txt")
        list.performScrollToIndex(41)
        val original = rule.onNodeWithText("Report first-40.txt")
        original.assertIsDisplayed()
        next.performClick()
        field.performTextReplacement("ＴＸＴ　report")
        field.performTextInputSelection(TextRange(1))
        previous.performClick()
        field.assertTextContains("ＴＸＴ　report")
        original.assertIsDisplayed()
        next.performClick()
        field.performTextReplacement("Report")
        previous.performClick()
        field.assertTextContains("Report")
        rule.onNodeWithText("Report first-0.txt").assertIsDisplayed()
        rule.runOnIdle { assertEquals(listOf(null, "second", null, "second", null), calls) }
    }

    @Test fun pagingStaysVisibleWhenTheLastEntryIsOffscreen() {
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, {},
                    fetch = { _, cursor ->
                        CloudDirectory(List(80) { CloudEntry("id$it", "${cursor ?: "first"}-$it.txt", false, 1) },
                            if (cursor == null) "second" else null)
                    }, upload = { error("Read-only") }, download = { error("Unexpected download") })
            }
        }
        rule.onNodeWithText("first-79.txt").assertDoesNotExist()
        rule.onNodeWithContentDescription(label(R.string.cloud_next_page)).assertIsDisplayed().performClick()
        rule.onNodeWithText("second-0.txt").assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.cloud_previous_page)).assertIsDisplayed().performClick()
        rule.onNodeWithText("first-0.txt").assertIsDisplayed()
    }

    @Test fun ancestorJumpRestoresOpaquePageAndScrollWithoutVisitingIntermediateFolders() {
        val calls = mutableListOf<Pair<String, String?>>()
        val parents = rule.onNodeWithContentDescription(label(R.string.files_parent_folders))
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("three", "Team", "s3", false), false, null, {},
                    fetch = { ref, cursor ->
                        calls.add(ref to cursor)
                        when (ref) {
                            "" -> CloudDirectory(listOf(CloudEntry("proj:17", "Projects", true, null)), null)
                            "proj:17" -> if (cursor == null) CloudDirectory(emptyList(), "a+b/=")
                                else CloudDirectory(List(50) { CloudEntry("key:$it", "Group $it", true, null) }, null)
                            "key:36" -> CloudDirectory(listOf(CloudEntry("sub:8", "Archive", true, null)), null)
                            "sub:8" -> CloudDirectory(List(50) { CloudEntry("note:$it", "note$it.txt", false, 1) }, null)
                            else -> error("Unexpected folder")
                        }
                    }, upload = { error("Read-only") }, download = { error("Unexpected download") })
            }
        }
        click("Projects")
        parents.assertDoesNotExist()
        rule.onNodeWithContentDescription(label(R.string.cloud_next_page)).performClick()
        click("Group 36")
        click("Archive")
        rule.onNode(hasScrollToIndexAction()).performScrollToNode(hasText("note45.txt"))
        rule.onNodeWithContentDescription(label(R.string.cloud_parent)).assertIsDisplayed()
        parents.assertIsDisplayed().performClick()
        rule.onNodeWithText("Projects").performClick()
        rule.onNodeWithText("Group 36").assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.cloud_previous_page)).assertIsEnabled()
        rule.runOnIdle {
            assertEquals(listOf("" to null, "proj:17" to null, "proj:17" to "a+b/=", "key:36" to null,
                "sub:8" to null, "proj:17" to "a+b/="), calls)
        }
    }

    @Test fun returningToLongDirectoryRestoresScrollAndTransferTargets() {
        val entries = (1..40).map { CloudEntry("id$it", "Folder $it", true, null) }
        var uploaded: String? = null
        var downloaded: String? = null
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, true) {
                CloudDirectoryDialog(CloudConnection("two", "Personal", "webdav", true), false, null, {},
                    fetch = { ref, _ -> CloudDirectory(if (ref.isEmpty()) entries else
                        listOf(CloudEntry("opaque", "note.txt", false, 2)), null) },
                    upload = { uploaded = it }, download = { downloaded = it.reference })
            }
        }
        click("Folder 36")
        click(label(R.string.cloud_upload))
        click("note.txt")
        rule.onNodeWithContentDescription(label(R.string.cloud_parent)).performClick()
        rule.onNodeWithText("Folder 36").assertIsDisplayed()
        rule.runOnIdle {
            assertEquals("id36", uploaded)
            assertEquals("opaque", downloaded)
        }
    }
}
