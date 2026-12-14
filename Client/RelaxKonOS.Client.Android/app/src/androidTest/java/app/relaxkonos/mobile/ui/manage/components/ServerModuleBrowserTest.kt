package app.relaxkonos.mobile.ui.manage.components

import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ServerModuleFact
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ServerModuleBrowserTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private fun module(id: String, pending: Boolean) = ServerModuleFact(
        id, "service", true, true, pending, "revision", "generation", "1.0", null, null, null,
        emptyList(), emptyList(), null, null, allowedActions = setOf("Wake"),
    )

    @Test fun wideCatalogKeepsListAndSelectedDetailsSeparate() {
        val rows = listOf(module("first", false), module("second", true))
        val detail = mutableStateOf<String?>("second")
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f)) {
                MaterialTheme {
                    ServerModuleBrowser(rows, false, emptySet(), detail.value, { detail.value = it },
                        {}, Modifier.size(800.dp, 500.dp), controls = {}, actions = {})
                }
            }
        }
        rule.onAllNodesWithText("second").assertCountEquals(2)
        rule.onNode(hasSetTextAction()).performTextReplacement("first")
        rule.onAllNodes(hasText("first") and !hasSetTextAction()).assertCountEquals(2)
        rule.onNodeWithText("second").assertDoesNotExist()
        rule.runOnIdle { assertNull(detail.value) }
    }

    @Test fun searchLeavesDetailsAndClearsBothFiltersWithoutChangingSelection() {
        val rows = listOf(module("test.files", false), module("test.monitor", true))
        val detail = mutableStateOf<String?>("test.monitor")
        val selection = mutableStateOf(emptySet<String>())
        rule.setContent {
            MaterialTheme {
                ServerModuleBrowser(rows, false, selection.value, detail.value, { detail.value = it },
                    { selection.value = it }, Modifier.size(320.dp, 320.dp),
                    controls = { Text("controls") }, actions = { Text("actions") })
            }
        }
        rule.onNodeWithText("test.files").assertDoesNotExist()
        rule.onNodeWithText("actions").assertDoesNotExist()
        val search = rule.onNode(hasSetTextAction())
        search.performTextReplacement("FILES　test")
        rule.runOnIdle { assertNull(detail.value) }
        rule.onNodeWithText("test.files").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.server_modules_pending)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.server_modules_no_matches)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performClick()
        rule.onNodeWithText("test.files").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("test.monitor").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertTrue(selection.value.isEmpty()); selection.value = setOf("test.monitor") }
        search.performTextReplacement("files")
        rule.onNodeWithText("actions").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("test.monitor", substring = true).performScrollTo().assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(setOf("test.monitor"), selection.value)
            selection.value += "removed"
        }
        rule.onNodeWithText("actions").assertDoesNotExist()
    }
}
