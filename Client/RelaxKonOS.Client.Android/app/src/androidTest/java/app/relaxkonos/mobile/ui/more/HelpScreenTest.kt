package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.nav.Routes
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class HelpScreenTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private fun label(id: Int) = rule.activity.getString(id)

    @Test fun searchOnlyOffersAvailableFeaturesAndRequiresExplicitActivation() {
        val capabilities = mutableStateOf<Set<String>?>(null)
        val routes = mutableListOf<String>()
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.4f)) {
                    Box(Modifier.requiredSize(320.dp, 520.dp)) {
                        HelpContent(null, {}, capabilities = capabilities.value) { routes.add(it.route) }
                    }
                }
            }
        }
        rule.onNodeWithText(label(R.string.help_sign_in)).assertExists()
        val search = rule.onNode(hasSetTextAction())
        val files = hasText(label(R.string.nav_files)) and hasText(label(R.string.help_files)) and hasClickAction()
        search.performTextInput(label(R.string.nav_files))
        rule.onNode(files).assertDoesNotExist()
        rule.runOnIdle { capabilities.value = setOf(ServerCapabilities.FILES) }
        search.performImeAction()
        rule.onAllNodes(files).assertCountEquals(1)
        rule.runOnIdle { assertEquals(emptyList<String>(), routes) }
        rule.onNode(files).performScrollTo().performClick()
        rule.runOnIdle {
            assertEquals(listOf(Routes.FILES), routes)
            capabilities.value = emptySet()
        }
        rule.onNode(files).assertDoesNotExist()
        search.performTextReplacement("no-match-987654")
        rule.onNodeWithText(label(R.string.help_no_match)).assertIsDisplayed()
    }

    @Test fun clearingBodySearchReturnsToThePreviousGuide() {
        rule.setContent { MaterialTheme { HelpContent(null, {}, capabilities = null) {} } }
        val guides = rule.onNodeWithText(label(R.string.help_guides_title))
        guides.performScrollTo().assertIsDisplayed()
        val search = rule.onNode(hasSetTextAction())
        search.performTextInput("  ssh  ")
        search.performImeAction()
        rule.onNodeWithText(label(R.string.help_connect_title)).assertIsDisplayed()
        guides.assertDoesNotExist()
        rule.onNodeWithText(label(R.string.catalog_clear_search)).performClick()
        search.assertIsFocused()
        guides.assertIsDisplayed()
    }
}
