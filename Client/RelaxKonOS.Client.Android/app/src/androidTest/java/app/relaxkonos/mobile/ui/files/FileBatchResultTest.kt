package app.relaxkonos.mobile.ui.files

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.data.FileBatchFailure
import app.relaxkonos.mobile.data.FileBatchReport
import app.relaxkonos.mobile.data.FileBatchCompletion
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class FileBatchResultTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    private fun heading(id: Int, count: Int) = rule.onNodeWithText(
        InstrumentationRegistry.getInstrumentation().targetContext.getString(id, count))

    @Test fun mixedReportPrioritizesUnknownAndKeepsFailureSeparateFromSkippedAndCompleted() {
        val report = FileBatchReport(5, listOf(FileBatchCompletion("/src/a", "/done/a"), FileBatchCompletion("/src/b", "/done/b")), listOf(
            FileBatchFailure("/failed", "/dest/conflict", ApiResult.Problem(409, "conflict", "private trace"), false),
            FileBatchFailure("/unknown", "/dest/custom.pdf", ApiResult.Transport("private details"), true),
        ), listOf("/skipped"))
        rule.setContent { MaterialTheme { FileBatchResultDialog(report, {}, {}) } }
        fun top(path: String) = rule.onNodeWithText(path).fetchSemanticsNode().positionInRoot.y
        org.junit.Assert.assertTrue(top("/unknown") < top("/dest/custom.pdf") &&
            top("/dest/custom.pdf") < top("/failed") && top("/failed") < top("/dest/conflict") &&
            top("/dest/conflict") < top("/skipped") &&
            top("/skipped") < top("/done/a") && top("/done/a") < top("/done/b"))
        heading(R.string.files_batch_unknown, 1).assertIsDisplayed()
        heading(R.string.files_batch_failed, 1).assertExists()
        heading(R.string.files_batch_skipped, 1).assertExists()
        heading(R.string.files_batch_completed, 2).assertExists()
        rule.onNodeWithText("private", substring = true).assertDoesNotExist()
    }

    @Test fun successfulReportOmitsWarningsAndEmptyGroups() {
        val report = FileBatchReport(1, listOf(FileBatchCompletion("/old", "/complete")), emptyList(), emptyList())
        rule.setContent { MaterialTheme { FileBatchResultDialog(report, {}, {}) } }
        heading(R.string.files_batch_completed, 1).assertIsDisplayed()
        rule.onNodeWithText("/complete").assertIsDisplayed()
        rule.onNodeWithText("/old").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.files_mutation_unknown)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.files_batch_partial_hint)).assertDoesNotExist()
        heading(R.string.files_batch_failed, 0).assertDoesNotExist()
        heading(R.string.files_batch_skipped, 0).assertDoesNotExist()
    }

    @Test fun largeFontLongReportKeepsUnknownWarningAndExplicitCloseAndRefreshAccessible() {
        val completed = (1..15).map { "/review/" + "long-directory/".repeat(12) + "completed-$it" }
        val failure = "/review/unknown"
        val skipped = "/review/skipped"
        val report = FileBatchReport(17, completed.map { FileBatchCompletion(it, it) },
            listOf(FileBatchFailure(failure, null, ApiResult.Transport("private transport details"), true)), listOf(skipped))
        val open = mutableStateOf(true)
        var refreshes = 0
        var closes = 0
        rule.setContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.5f)) { MaterialTheme {
                Text("Parent file browser")
                if (open.value) FileBatchResultDialog(report, { closes++; open.value = false }, { refreshes++ })
            } }
        }
        rule.onNodeWithText(text(R.string.files_batch_result)).assertIsDisplayed()
        rule.onNodeWithText("private transport details", substring = true).assertDoesNotExist()
        rule.onNodeWithText(failure).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.files_destination_path)).assertDoesNotExist()
        rule.onNodeWithText(completed.last()).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(skipped, substring = true).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.files_mutation_unknown)).performScrollTo().assertIsDisplayed()
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(0, closes); assertEquals(0, refreshes) }
        rule.onNodeWithText(text(R.string.common_refresh)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(1, refreshes); assertEquals(0, closes) }
        rule.onNodeWithText(text(R.string.files_batch_result)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_close)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(1, closes); assertEquals(1, refreshes) }
        rule.onNodeWithText(text(R.string.files_batch_result)).assertDoesNotExist()
        rule.onNodeWithText("Parent file browser").assertIsDisplayed()
    }
}
