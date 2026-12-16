package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.semantics.SemanticsActions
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

    @OptIn(ExperimentalTestApi::class)
    @Test fun fullWidthQueryMovesToTheFeatureBeforeExplicitActivation() {
        lateinit var mode: InputModeManager
        val opened = mutableListOf<String>()
        rule.setContent {
            mode = LocalInputModeManager.current
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.5f)) {
                    Box(Modifier.requiredSize(320.dp, 420.dp)) {
                        HelpContent(null, {}, capabilities = setOf(ServerCapabilities.DOCKER)) { opened.add(it.route) }
                    }
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        fun count(n: Int) = SemanticsMatcher.expectValue(androidx.compose.ui.semantics.SemanticsProperties.StateDescription,
            rule.activity.getString(R.string.help_match_count, n))
        field.assert(SemanticsMatcher.keyNotDefined(androidx.compose.ui.semantics.SemanticsProperties.StateDescription))
        field.performTextInput("no-result-7842")
        field.assert(count(0))
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        field.performImeAction()
        field.assertIsFocused().performTextInput(label(R.string.help_tasks_title))
        val total = MobileFeatureCatalog.entries.count { it.available(setOf(ServerCapabilities.DOCKER)) }
        field.assert(count(total)).assertTextContains(label(R.string.help_tasks_title)).performKeyInput {
            keyDown(Key.ShiftLeft)
            keyDown(Key.NumPadEnter)
        }
        field.assertIsFocused().performKeyInput {
            keyUp(Key.NumPadEnter)
            keyUp(Key.ShiftLeft)
        }
        rule.onNode(hasText(label(R.string.more_diagnostics)) and hasClickAction())
            .assertIsFocused().assertIsDisplayed().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().performTextInput("Ｄｏｃｋｅｒ")
        field.assertTextContains("Ｄｏｃｋｅｒ").performKeyInput { pressKey(Key.DirectionDown) }
        val task = rule.onNode(hasText(label(R.string.docker_title)) and
            hasText(label(R.string.docker_subtitle)) and hasClickAction())
        task.assertIsFocused().assertIsDisplayed().assertHeightIsAtLeast(56.dp)
        rule.runOnIdle { assertEquals(emptyList<String>(), opened) }
        task.performKeyInput { pressKey(Key.Enter) }
        rule.runOnIdle { assertEquals(listOf(Routes.MANAGE_DOCKER), opened) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun matchingFeaturePrecedesSetupGuideAndReturnsFocusWhenUnavailable() {
        val capabilities = mutableStateOf<Set<String>?>(emptySet())
        val opened = mutableListOf<String>()
        rule.setContent {
            MaterialTheme {
                HelpContent(null, { error("Unexpected navigation") }, capabilities = capabilities.value) {
                    opened.add(it.route)
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        val title = label(R.string.more_connections)
        val guide = label(R.string.help_connect_title)
        val prefix = title.take(2)
        check(guide.contains(prefix, ignoreCase = true))
        field.performTextInput(prefix)
        val task = rule.onNode(hasText(title) and hasClickAction())
        val article = rule.onNodeWithText(guide)
        check(task.fetchSemanticsNode().positionInRoot.y < article.fetchSemanticsNode().positionInRoot.y)
        field.performKeyInput { pressKey(Key.DirectionDown) }
        task.assertIsFocused().assertIsDisplayed()
        rule.runOnIdle { capabilities.value = null }
        task.assertDoesNotExist()
        field.assertIsFocused().assertTextContains(prefix)
        article.assertIsDisplayed()
        rule.runOnIdle { assertEquals(emptyList<String>(), opened) }
    }

    @Test fun installSearchRetainsServerCenterAndPackageHelpStaysSeparate() {
        var opened = 0
        rule.setContent {
            MaterialTheme {
                HelpContent(null, { opened++ }, capabilities = null) { error("Unexpected feature launch") }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        val action = rule.onNodeWithText(label(R.string.server_center_open))
        action.assertExists()
        field.performTextInput("ＺＩＰ")
        rule.onNodeWithText(label(R.string.help_install_title)).assertExists()
        rule.onNodeWithText(label(R.string.help_connect_title)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.help_packages_title)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, opened) }
        action.performScrollTo().performClick()
        field.performTextReplacement(".roapp")
        rule.onNodeWithText(label(R.string.help_packages_title)).assertExists()
        rule.onNodeWithText(label(R.string.help_install_title)).assertDoesNotExist()
        action.assertDoesNotExist()
        rule.runOnIdle { assertEquals(1, opened) }
    }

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

    @OptIn(ExperimentalTestApi::class)
    @Test fun shortWindowKeepsResultsReachableAndSupportsKeyboardSearch() {
        lateinit var inputMode: InputModeManager
        rule.setContent {
            inputMode = LocalInputModeManager.current
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.5f)) {
                    Box(Modifier.requiredSize(460.dp, 128.dp)) {
                        HelpContent({}, {}, capabilities = setOf(ServerCapabilities.FILES)) { error("Unexpected navigation") }
                    }
                }
            }
        }
        rule.onNodeWithText(label(R.string.help_guides_title)).performScrollTo().assertIsDisplayed()
        val files = rule.onNode(hasText(label(R.string.help_files)) and hasClickAction())
        files.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        files.performSemanticsAction(SemanticsActions.RequestFocus)
        files.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().assertIsDisplayed().performTextInput("missing-123456")
        field.performImeAction()
        rule.onNodeWithText(label(R.string.help_no_match)).assertIsDisplayed()
        field.assertIsFocused().assertIsDisplayed()
        val clear = rule.onNodeWithText(label(R.string.catalog_clear_search))
        clear.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
        clear.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        field.assertIsFocused().assertIsDisplayed()
        rule.onNodeWithText(label(R.string.help_no_match)).assertDoesNotExist()
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput(label(R.string.nav_files))
        field.performImeAction()
        files.performScrollTo().assertIsDisplayed()
        files.performSemanticsAction(SemanticsActions.RequestFocus)
        files.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsDisplayed().assertIsFocused().performTextInput("missing-654321")
        field.assertTextContains("missing-654321")
        field.performKeyInput { pressKey(Key.Escape) }
        field.assertIsFocused().assertIsDisplayed()
        files.performScrollTo().assertIsDisplayed()
    }

    @Test fun shortTouchSearchClearsFromResultsWithoutReopeningKeyboard() {
        androidx.test.platform.app.InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.5f)) {
                    Box(Modifier.requiredSize(460.dp, 160.dp)) {
                        HelpContent({}, {}, capabilities = null) { error("Unexpected navigation") }
                    }
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTouchInput { click() }.performTextInput("absent-123")
        field.performImeAction()
        rule.onNodeWithText(label(R.string.help_no_match)).assertIsDisplayed()
        rule.onNodeWithText(label(R.string.catalog_clear_search)).assertIsDisplayed().performTouchInput { click() }
        field.assertIsNotFocused()
        rule.onNodeWithText(label(R.string.help_no_match)).assertDoesNotExist()
        rule.onNodeWithText(label(R.string.help_guides_title)).performScrollTo().assertIsDisplayed()
    }

    @Test fun backRestoresReadingPositionBeforeLeavingMultiTermSearch() {
        var exits = 0
        rule.setContent {
            androidx.activity.compose.BackHandler { exits++ }
            MaterialTheme {
                Box(Modifier.requiredSize(320.dp, 480.dp)) {
                    HelpContent(null, {}, capabilities = null) { error("Unexpected navigation") }
                }
            }
        }
        val guides = rule.onNodeWithText(label(R.string.help_guides_title))
        guides.performScrollTo().assertIsDisplayed()
        val search = rule.onNode(hasSetTextAction())
        search.performTextInput("sSh　 " + label(R.string.help_connect_title))
        search.performImeAction()
        rule.onNodeWithText(label(R.string.help_connect_title)).assertIsDisplayed()
        guides.assertDoesNotExist()
        search.performTextReplacement("SSH Docker " + label(R.string.help_connect_title))
        rule.onNodeWithText(label(R.string.help_no_match)).assertIsDisplayed()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        guides.assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(0, exits)
            rule.activity.onBackPressedDispatcher.onBackPressed()
            assertEquals(1, exits)
        }
    }

    @Test fun headerBackRestoresGuideBeforeExiting() {
        var exits = 0
        rule.setContent {
            MaterialTheme {
                Box(Modifier.requiredSize(320.dp, 480.dp)) {
                    HelpContent({ exits++ }, {}, capabilities = null) { error("Unexpected navigation") }
                }
            }
        }
        val guide = rule.onNodeWithText(label(R.string.help_guides_title))
        guide.performScrollTo()
        val field = rule.onNode(hasSetTextAction())
        field.performTextReplacement("no-match-987654")
        guide.assertDoesNotExist()
        val back = rule.onNodeWithContentDescription(label(R.string.common_back))
        back.performClick()
        field.assertIsNotFocused().assertTextContains("")
        guide.assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, exits) }
        back.performClick()
        rule.runOnIdle { assertEquals(1, exits) }
    }

    @Test fun bodySearchOpensTheMatchingCommandWithoutLosingTheReadingPosition() {
        rule.setContent {
            MaterialTheme {
                Box(Modifier.requiredSize(320.dp, 420.dp)) {
                    HelpContent(null, {}, capabilities = null) { error("No launch") }
                }
            }
        }
        val search = rule.onNode(hasSetTextAction())
        val install = rule.onNodeWithText(label(R.string.help_docker_install))
        val source = rule.onNodeWithText(label(R.string.help_guide_source))
        val back = rule.onNodeWithContentDescription(label(R.string.common_back))
        install.performScrollTo().performClick()
        source.performScrollTo().assertIsDisplayed()
        back.performClick()
        val query = "ＤＯＣＫＥＲ　ＳＹＳＴＥＭＣＴＬ"
        search.performTextReplacement(query)
        search.performImeAction()
        rule.onNodeWithText(label(R.string.help_docker_uninstall)).assertDoesNotExist()
        install.performScrollTo().performClick()
        rule.onNodeWithText("sudo systemctl enable --now docker").assertIsDisplayed()
        back.performClick()
        search.assertTextContains(query)
        search.performTextClearance()
        install.performScrollTo().performClick()
        source.assertIsDisplayed()
    }

    @Test fun offlineDockerGuidesKeepSeparateReadingPositionsAndSearch() {
        for (folder in listOf("zh-CN", "en", "ja-JP")) {
            for (guide in DockerGuide.entries) {
                rule.activity.assets.open("guides/$folder/docker/${guide.file}").bufferedReader().use {
                    check(it.readLine().startsWith("# "))
                }
            }
        }
        rule.setContent {
            MaterialTheme {
                Box(Modifier.requiredSize(320.dp, 480.dp)) {
                    HelpContent(null, { error("No server required") }, capabilities = null) { error("No launch") }
                }
            }
        }
        val search = rule.onNode(hasSetTextAction())
        search.performTextInput("Docker")
        search.performImeAction()
        val install = rule.onNodeWithText(label(R.string.help_docker_install))
        val uninstall = rule.onNodeWithText(label(R.string.help_docker_uninstall))
        val source = rule.onNodeWithText(label(R.string.help_guide_source))
        install.performScrollTo().performClick()
        rule.onNodeWithText("Linux").performScrollTo().assertIsDisplayed()
        source.performScrollTo().assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.common_back)).performClick()
        search.assertTextContains("Docker")
        uninstall.performScrollTo().performClick()
        source.assertIsNotDisplayed()
        source.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        install.performScrollTo().performClick()
        source.assertIsDisplayed()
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
        rule.onNodeWithContentDescription(label(R.string.catalog_clear_search)).performClick()
        search.assertIsFocused()
        guides.assertIsDisplayed()
    }
}
