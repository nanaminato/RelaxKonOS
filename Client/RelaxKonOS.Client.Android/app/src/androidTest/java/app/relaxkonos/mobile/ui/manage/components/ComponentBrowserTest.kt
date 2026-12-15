package app.relaxkonos.mobile.ui.manage.components

import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.ComponentRead
import org.junit.Rule
import org.junit.Test

class ComponentBrowserTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    @OptIn(ExperimentalTestApi::class)
    @Test fun escapeRestoresScrolledCatalog() {
        var exits = 0
        val rows = ComponentCatalog.entries.map { ComponentRead(it.id, null, null) }
        rule.setContent {
            MaterialTheme {
                ComponentBrowser(rows, Modifier.size(320.dp, 320.dp), onBack = { exits++ }, controls = {}) {
                    Text(it.componentId, Modifier.size(120.dp, 84.dp))
                }
            }
        }
        val last = rule.onNodeWithText(rows.last().componentId)
        last.performScrollTo().assertIsDisplayed()
        val search = rule.onNode(hasSetTextAction())
        search.requestFocus().performTextReplacement("missing")
        search.performKeyInput { pressKey(Key.Escape) }
        search.assertIsFocused()
        last.assertIsDisplayed()
        search.performTextReplacement("missing")
        val back = rule.onNodeWithContentDescription(text(R.string.common_back))
        back.performClick()
        search.assertIsNotFocused().assertTextContains("")
        last.assertIsDisplayed()
        rule.runOnIdle { org.junit.Assert.assertEquals(0, exits) }
        back.performClick()
        rule.runOnIdle { org.junit.Assert.assertEquals(1, exits) }
    }

    @Test fun filterUsesOneComponentAndFollowsRefresh() {
        val rows = mutableStateOf(listOf("docker", "sing-box", "nginx"))
        rule.setContent {
            MaterialTheme {
                ComponentBrowser(rows.value.map { ComponentRead(it, null, null) }, Modifier.size(320.dp, 360.dp), onBack = {},
                    controls = { Text("controls") }) { Text(it.componentId) }
            }
        }
        val search = rule.onNode(hasSetTextAction())
        search.performTextReplacement("ＢＯＸ　" + text(R.string.proxy_server_title))
        rule.onNodeWithText("sing-box").assertIsDisplayed()
        rule.onNodeWithText("docker").assertDoesNotExist()
        rule.runOnIdle { rows.value = listOf("docker", "nginx") }
        rule.onNodeWithText(text(R.string.components_no_matches)).performScrollTo().assertIsDisplayed()
        search.performTextReplacement("docker nginx")
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performClick()
        rule.onNodeWithText("docker").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("nginx").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("sing-box").assertDoesNotExist()
    }
}
