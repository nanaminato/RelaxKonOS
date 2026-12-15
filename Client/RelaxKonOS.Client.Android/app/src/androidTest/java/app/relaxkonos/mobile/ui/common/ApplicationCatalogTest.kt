package app.relaxkonos.mobile.ui.common

import androidx.activity.OnBackPressedDispatcher
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalOnBackPressedDispatcherOwner
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.graphics.asAndroidBitmap
import android.graphics.Bitmap
import androidx.test.platform.app.InstrumentationRegistry
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.nav.rememberDesktopState
import app.relaxkonos.mobile.ui.nav.MobileNavigator
import app.relaxkonos.mobile.ui.nav.Routes
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import java.io.File
import androidx.compose.material3.Surface
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density

class ApplicationCatalogTest {
    @get:Rule val rule = createComposeRule()

    @OptIn(ExperimentalTestApi::class)
    @Test fun losingFocusedResultReturnsToSearchWithoutOpeningItsReplacement() {
        lateinit var inputMode: InputModeManager
        var apps by mutableStateOf((1..3).map {
            CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        })
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(260.dp, 320.dp))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("tool")
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        field.performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNodeWithText("Tool 1").assertIsFocused()
        rule.runOnIdle { apps = apps.drop(1) }
        field.assertIsFocused().assertTextContains("tool")
        field.performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNodeWithText("Tool 2").assertIsFocused()
        rule.runOnIdle { apps = apps.map { it.copy(title = "Other") } }
        field.assertIsFocused().performTextInput("other")
        field.assertTextContains("other")
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun focusedApplicationFollowsReorderingAndResizeWithCurrentAction() {
        lateinit var inputMode: InputModeManager
        var opened = ""
        var width by mutableStateOf(260.dp)
        fun tile(id: Int, status: String) =
            CatalogApplication("$id", "Tool $id", status, DesktopIcons.navFiles) { opened = "$id $status" }
        var apps by mutableStateOf((1..6).map { tile(it, "old") })
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(width, 420.dp))
            }
        }
        rule.onNode(hasSetTextAction()).performTextInput("tool")
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        val target = rule.onNodeWithText("Tool 3")
        target.performSemanticsAction(SemanticsActions.RequestFocus)
        rule.runOnIdle { apps = ((10..36) + (0..6)).map { tile(it, "new") } }
        target.assertIsFocused().assertIsDisplayed()
        rule.onNodeWithText("Tool 10").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { apps = apps.map { it.copy(description = "updated") } }
        target.assertIsFocused().assertIsNotDisplayed()
        rule.runOnIdle { width = 180.dp }
        target.assertIsFocused().assertIsDisplayed()
        assertEquals(listOf("Tool 3", "updated"), target.fetchSemanticsNode().config[SemanticsProperties.ContentDescription])
        assertEquals("", opened)
        target.performKeyInput { pressKey(Key.Enter) }
        rule.runOnIdle { assertEquals("3 new", opened) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun largeTextTilesExposeOneNamedActionAndAdaptGridPositions() {
        val title = "サーバーのファイルとストレージの管理"
        lateinit var inputMode: InputModeManager
        val scale = mutableFloatStateOf(1f)
        var opened = 0
        var terminalOpened = 0
        rule.setContent {
            inputMode = LocalInputModeManager.current
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, scale.floatValue)) {
                RelaxKonOSTheme(ColorMode.Light, false) {
                    ApplicationTiles(listOf(
                        CatalogApplication("files", title, "Remote files", DesktopIcons.navFiles) { opened++ },
                        CatalogApplication("terminal", "Terminal", "Terminal", DesktopIcons.navTerminal) { terminalOpened++ },
                    ), Modifier.requiredWidth(280.dp))
                }
            }
        }
        fun position() = rule.onNodeWithText("Terminal").fetchSemanticsNode().config[SemanticsProperties.CollectionItemInfo]
        assertEquals(1, position().columnIndex)
        val terminal = rule.onNodeWithText("Terminal")
        val longTile = rule.onNodeWithText(title).fetchSemanticsNode().boundsInRoot
        assertEquals(longTile.height, terminal.fetchSemanticsNode().boundsInRoot.height, 1f)
        terminal.performTouchInput { click(androidx.compose.ui.geometry.Offset(center.x, height - 12f)) }
        rule.runOnIdle {
            assertEquals(1, terminalOpened)
            assertEquals(0, opened)
        }
        rule.runOnIdle { scale.floatValue = 2f }
        assertEquals(1, position().rowIndex)
        assertEquals(0, position().columnIndex)
        rule.onAllNodes(hasClickAction()).assertCountEquals(2)
        val tile = rule.onNodeWithText(title).assertHasClickAction().assertWidthIsAtLeast(48.dp).assertHeightIsAtLeast(48.dp)
        assertEquals(listOf(title, "Remote files"), tile.fetchSemanticsNode().config[SemanticsProperties.ContentDescription])
        assertEquals(listOf("Terminal"), rule.onNodeWithText("Terminal").fetchSemanticsNode().config[SemanticsProperties.ContentDescription])
        val layouts = mutableListOf<TextLayoutResult>()
        rule.onNodeWithText(title, useUnmergedTree = true).performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
        org.junit.Assert.assertTrue(layouts.single().lineCount > 1 && !layouts.single().hasVisualOverflow)
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        tile.performSemanticsAction(SemanticsActions.RequestFocus)
        tile.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        rule.runOnIdle { assertEquals(1, opened) }
    }

    @Test fun appearanceSupportsDarkHighContrastAndLargeText() {
        val mode = mutableStateOf(ColorMode.Light)
        val contrast = mutableStateOf(false)
        val fontScale = mutableFloatStateOf(1f)
        rule.setContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, fontScale.floatValue)) {
                RelaxKonOSTheme(mode.value, contrast.value) {
                    Surface(Modifier.requiredSize(360.dp, 640.dp).testTag("catalog-preview")) {
                        ApplicationCatalog(listOf(
                            CatalogApplication("docker", "Docker", "Containers and Compose", R.drawable.ic_app_docker) {},
                            CatalogApplication("files", "Files", "Remote files", DesktopIcons.navFiles) {},
                            CatalogApplication("terminal", "Terminal", "SSH sessions", DesktopIcons.navTerminal) {},
                        ), Modifier.fillMaxSize().padding(16.dp))
                    }
                }
            }
        }
        fun capture(name: String) {
            rule.onNodeWithText("Docker").assertIsDisplayed()
            val bitmap = rule.onNodeWithTag("catalog-preview").captureToImage().asAndroidBitmap()
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            val directory = File(context.getExternalFilesDir(null), "ui-verification").apply { mkdirs() }
            File(directory, "$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
        }
        capture("catalog-light")
        rule.runOnIdle { mode.value = ColorMode.Dark; contrast.value = true }
        capture("catalog-dark-high-contrast")
        rule.runOnIdle { fontScale.floatValue = 2f }
        capture("catalog-large-text")
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val label = context.getString(R.string.manage_search_applications)
        val layouts = mutableListOf<TextLayoutResult>()
        rule.onNodeWithText(label, useUnmergedTree = true)
            .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
        assertEquals(1, layouts.single().lineCount)
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Dock")
        val clear = rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search))
        clear.assertHasClickAction().assertWidthIsAtLeast(48.dp).assertHeightIsAtLeast(48.dp)
        capture("catalog-large-query")
        clear.performClick()
        field.assertIsFocused()
        clear.assertDoesNotExist()
        rule.onNodeWithText("Terminal").performScrollTo().assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun multiTermSearchRanksTitlesAndWaitsForExplicitActivation() {
        lateinit var inputMode: InputModeManager
        val opened = mutableListOf<String>()
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf(
                    CatalogApplication("storage", "Storage", "Files remote", DesktopIcons.navFiles) { opened.add("storage") },
                    CatalogApplication("files", "Remote Files", "服务器 Ｖ２．０", DesktopIcons.navFiles) { opened.add("files") },
                    CatalogApplication("local", "Local Files", "", DesktopIcons.navFiles) { error("Partial match") },
                ))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Ｆｉｌｅｓ　 REMOTE")
        field.assertTextContains("Ｆｉｌｅｓ　 REMOTE")
        rule.onNodeWithText("Local Files").assertDoesNotExist()
        rule.onNodeWithText("Storage").assertExists()
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        field.performImeAction()
        val first = rule.onNodeWithText("Remote Files")
        first.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextReplacement("服务器   Ｆｉｌｅｓ　ｖ２．０  ")
        field.performKeyInput { pressKey(Key.DirectionDown) }
        first.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.Backspace) } }
        field.assertIsFocused().assertTextContains("服务器   Ｆｉｌｅｓ　")
        field.performTextInput("v2.0")
        field.assertTextContains("服务器   Ｆｉｌｅｓ　v2.0")
        rule.onNodeWithText("Storage").assertDoesNotExist()
        field.performImeAction()
        rule.runOnIdle { org.junit.Assert.assertTrue(opened.isEmpty()) }
        first.assertIsFocused().performClick()
        rule.runOnIdle { assertEquals(listOf("files"), opened) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun multipleWordPrefixesBeatAnEmbeddedPhraseInBothOrders() {
        lateinit var inputMode: InputModeManager
        val opened = mutableListOf<String>()
        val target = "Network Administration"
        val later = "Internet－Network Admin"
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf("Internet Administrator", target, later).map { title ->
                    CatalogApplication(title, title, "", DesktopIcons.navFiles) { opened.add(title) }
                })
            }
        }
        val field = rule.onNode(hasSetTextAction())
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        for (query in listOf("ＡＤＭ　net", "net adm")) {
            field.performTextReplacement(query)
            field.assertTextContains(query).performImeAction()
            rule.onNodeWithText(target).assertIsFocused()
            val next = rule.onNodeWithText(later).fetchSemanticsNode().boundsInRoot
            val last = rule.onNodeWithText("Internet Administrator").fetchSemanticsNode().boundsInRoot
            org.junit.Assert.assertTrue(next.top < last.top || (next.top == last.top && next.left < last.left))
            rule.runOnIdle { assertEquals(emptyList<String>(), opened) }
            if (query == "net adm") rule.onNodeWithText(target).performKeyInput { pressKey(Key.Enter) }
            else rule.onNodeWithText(target).performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        }
        rule.runOnIdle { assertEquals(listOf(target), opened) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun wordStartsRankBeforeEmbeddedMatchesWithoutLaunching() {
        lateinit var inputMode: InputModeManager
        val opened = mutableListOf<String>()
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf("Intermediate", "Remote Terminal", "Intermediate－Terminal").map { title ->
                    CatalogApplication(title, title, "", DesktopIcons.navFiles) { opened.add(title) }
                })
            }
        }
        val input = rule.onNode(hasSetTextAction())
        input.performTextInput("Ｔｅｒｍ")
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        input.performImeAction()
        rule.onNodeWithText("Remote Terminal").assertIsFocused()
        fun bounds(title: String) = rule.onNodeWithText(title).fetchSemanticsNode().boundsInRoot
        val later = bounds("Intermediate－Terminal")
        val embedded = bounds("Intermediate")
        org.junit.Assert.assertTrue(later.top < embedded.top || (later.top == embedded.top && later.left < embedded.left))
        rule.runOnIdle { org.junit.Assert.assertTrue(opened.isEmpty()) }
        rule.onNodeWithText("Remote Terminal").performKeyInput { pressKey(Key.Enter) }
        rule.runOnIdle { assertEquals(listOf("Remote Terminal"), opened) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun searchPrioritizesTitlesAndDoesNotLaunchOnSubmit() {
        var opened = 0
        lateinit var inputMode: InputModeManager
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf("Storage", "My Files", "Files Plus", "Files").map { title ->
                    CatalogApplication(title, title, "Remote files", DesktopIcons.navFiles) { opened++ }
                }, Modifier.requiredSize(180.dp, 360.dp))
            }
        }
        val input = rule.onNode(hasSetTextAction())
        input.performTextInput(" files ")
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        input.performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNodeWithText("Files").assertIsFocused()
            .performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        input.assertIsFocused()
        input.performImeAction()
        input.assertIsNotFocused()
        rule.runOnIdle { assertEquals(0, opened) }
        fun position(title: String) = rule.onNodeWithText(title).fetchSemanticsNode().boundsInRoot
        val exact = position("Files")
        val prefix = position("Files Plus")
        val contains = position("My Files")
        val description = position("Storage")
        fun before(a: androidx.compose.ui.geometry.Rect, b: androidx.compose.ui.geometry.Rect) =
            a.top < b.top || (a.top == b.top && a.left < b.left)
        org.junit.Assert.assertTrue(before(exact, prefix) && before(prefix, contains) && before(contains, description))
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun emptyCatalogPreservesPendingKeyboardReturnAcrossAnotherVisit() {
        lateinit var mode: InputModeManager
        var visible by mutableStateOf(true)
        var available by mutableStateOf(true)
        var launches = 0
        rule.setContent {
            mode = LocalInputModeManager.current
            val desktop = rememberDesktopState("login")
            RelaxKonOSTheme(ColorMode.Light, false) {
                if (visible) desktop.SaveableStateProvider("catalog") {
                    val apps = if (!available) emptyList() else List(30) { index ->
                        CatalogApplication("$index", "Tool $index", "", DesktopIcons.navFiles) {
                            launches++
                            visible = false
                        }
                    }
                    ApplicationCatalog(apps, Modifier.requiredSize(260.dp, 320.dp))
                }
            }
        }
        val search = rule.onNode(hasSetTextAction())
        val last = rule.onNodeWithText("Tool 29")
        search.performTextInput("Tool")
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        last.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
        last.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        search.assertDoesNotExist()
        rule.runOnIdle { available = false; visible = true }
        val empty = rule.onNodeWithText(InstrumentationRegistry.getInstrumentation().targetContext
            .getString(R.string.catalog_no_applications))
        empty.assertIsDisplayed()
        rule.runOnIdle { visible = false }
        empty.assertDoesNotExist()
        rule.runOnIdle { available = true; visible = true }
        last.assertIsFocused().assertIsDisplayed()
        search.assertTextContains("Tool")
        rule.runOnIdle { assertEquals(1, launches) }

        last.performKeyInput { pressKey(Key.Enter) }
        search.assertDoesNotExist()
        rule.runOnIdle { available = false; visible = true }
        empty.assertIsDisplayed()
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        empty.performTouchInput { click() }
        rule.runOnIdle { assertEquals(InputMode.Touch, mode.inputMode); available = true }
        last.assertIsNotFocused()
        search.assertIsNotFocused().assertTextContains("Tool")
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        last.assertIsNotFocused()
        rule.runOnIdle { assertEquals(2, launches) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardReturnFindsTheLaunchedAppByIdOrReturnsToSearch() {
        lateinit var mode: InputModeManager
        var visible by mutableStateOf(true)
        var order by mutableStateOf((1..30).toList())
        var launches = 0
        rule.setContent {
            mode = LocalInputModeManager.current
            val desktop = rememberDesktopState("login")
            RelaxKonOSTheme(ColorMode.Dark, false) {
                if (visible) desktop.SaveableStateProvider("catalog") {
                    ApplicationCatalog(order.map { id ->
                        CatalogApplication("$id", "Tool $id", "", DesktopIcons.navFiles) {
                            check(id == 25)
                            launches++
                            visible = false
                        }
                    }, Modifier.requiredSize(260.dp, 320.dp))
                }
            }
        }
        val search = rule.onNode(hasSetTextAction())
        search.performTextInput("Tool")
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val tile = rule.onNode(hasText("Tool 25") and !hasSetTextAction())
        tile.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
        tile.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        search.assertDoesNotExist()
        rule.runOnIdle { order = order.reversed(); visible = true }
        tile.assertIsFocused().assertIsDisplayed()
        search.assertTextContains("Tool")
        tile.performKeyInput { pressKey(Key.Enter) }
        search.assertDoesNotExist()
        rule.runOnIdle { order = order - 25; visible = true }
        search.assertIsFocused().assertTextContains("Tool")
        rule.runOnIdle { order = order + 25 }
        search.performTextInput("Tool 25")
        search.assertTextContains("Tool 25")
        search.performKeyInput { pressKey(Key.DirectionDown) }
        tile.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        search.assertDoesNotExist()
        rule.runOnIdle { order = order - 25; visible = true }
        rule.onNodeWithText(InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.manage_search_empty)).assertIsDisplayed()
        search.assertIsFocused().performTextInput("Tool 1")
        search.assertTextContains("Tool 1")
        rule.runOnIdle { assertEquals(3, launches) }
    }

    @Test fun navigationRestoresBothScrollPositionsOnlyWithinTheSameLogin() {
        val navigator = MobileNavigator(Routes.MANAGE)
        var login by mutableStateOf("first-login")
        val restoration = androidx.compose.ui.test.junit4.StateRestorationTester(rule)
        restoration.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                val desktop = rememberDesktopState(login)
                if (navigator.route == Routes.MANAGE) desktop.SaveableStateProvider("catalog-" + login) {
                    ApplicationCatalog((1..40).map { index ->
                        CatalogApplication("$index", "Tool $index", "Utility", DesktopIcons.navFiles) {
                            navigator.push(Routes.MANAGE_MONITOR)
                        }
                    }, Modifier.requiredSize(260.dp, 320.dp))
                }
            }
        }
        val field = rule.onNode(hasSetTextAction())
        rule.onNodeWithText("Tool 40").performScrollTo()
        field.performTextInput("Tool")
        rule.onNodeWithText("Tool 25").performScrollTo().performClick()
        field.assertDoesNotExist()
        restoration.emulateSavedInstanceStateRestore()
        rule.runOnIdle { assertEquals(true, navigator.pop()) }
        field.assertTextContains("Tool")
        rule.onNodeWithText("Tool 25").assertIsDisplayed()
        rule.runOnIdle { navigator.select(Routes.FILES) }
        field.assertDoesNotExist()
        rule.runOnIdle { navigator.select(Routes.MANAGE) }
        field.assertTextContains("Tool")
        rule.onNodeWithText("Tool 25").assertIsDisplayed()
        field.performTextClearance()
        rule.onNodeWithText("Tool 40").assertIsDisplayed()
        field.performTextInput("private")
        rule.runOnIdle { navigator.select(Routes.HOME) }
        field.assertDoesNotExist()
        rule.runOnIdle { login = "second-login"; navigator.select(Routes.MANAGE) }
        field.assertTextContains("")
        rule.onNodeWithText("Tool 1").assertIsDisplayed()
    }

    @Test fun changingSearchReturnsToTheFirstRowButRestorationKeepsPosition() {
        val restoration = androidx.compose.ui.test.junit4.StateRestorationTester(rule)
        restoration.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog((1..40).map { index ->
                    CatalogApplication("$index", "Tool $index", "Utility", DesktopIcons.navFiles) {}
                }, Modifier.requiredSize(260.dp, 320.dp))
            }
        }
        rule.onNodeWithText("Tool 40").performScrollTo().assertIsDisplayed()
        restoration.emulateSavedInstanceStateRestore()
        rule.onNodeWithText("Tool 40").assertIsDisplayed()
        rule.onNode(hasSetTextAction()).performTextInput("Tool")
        rule.onNodeWithText("Tool 1").assertIsDisplayed()
        rule.onNodeWithText("Tool 25").performScrollTo()
        val field = rule.onNode(hasSetTextAction())
        field.performTextReplacement("　ＴＯＯＬ ")
        field.assertTextContains("　ＴＯＯＬ ")
        rule.onNodeWithText("Tool 25").assertIsDisplayed()
        field.performTextReplacement("tool utility")
        rule.onNodeWithText("Tool 1").assertIsDisplayed()
        rule.onNodeWithText("Tool 25").performScrollTo()
        field.performTextReplacement("utility tool")
        rule.onNodeWithText("Tool 1").assertIsDisplayed()
        rule.onNodeWithText("Tool 25").performScrollTo()
        restoration.emulateSavedInstanceStateRestore()
        rule.onNodeWithText("Tool 25").assertIsDisplayed()
        val clear = InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.catalog_clear_search)
        rule.onNodeWithContentDescription(clear).performClick()
        rule.onNodeWithText("Tool 40").assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun shortWindowCanScrollBetweenSearchAndLargeTextResults() {
        lateinit var inputMode: InputModeManager
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.5f)) {
                    ApplicationCatalog((1..18).map {
                        CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
                    }, Modifier.requiredSize(420.dp, 120.dp))
                }
            }
        }
        val last = rule.onNodeWithText("Tool 18")
        last.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        last.performSemanticsAction(SemanticsActions.RequestFocus)
        last.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.DirectionUp) }
        last.assertIsFocused().assertIsDisplayed().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.DirectionUp) }
        last.assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.DirectionDown) }
        field.assertIsFocused().assertIsDisplayed().performTextInput("missing")
        field.performKeyInput { pressKey(Key.DirectionUp) }
        field.assertIsFocused().assertIsDisplayed()
        field.performKeyInput { pressKey(Key.DirectionDown) }
        field.assertIsFocused().assertIsDisplayed().performImeAction()
        field.assertIsFocused().assertIsDisplayed()
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput("18")
        field.performImeAction()
        last.assertIsFocused().assertIsDisplayed().performKeyInput {
            withKeyDown(Key.CtrlLeft) { pressKey(Key.Backspace) }
        }
        field.assertIsFocused().assertIsDisplayed().assertTextContains("")
        field.performTextInput("18")
        field.performImeAction()
        last.assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.Escape) }
        field.assertIsFocused().assertIsDisplayed()
        field.performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNodeWithText("Tool 1").assertIsFocused().assertIsDisplayed()
        last.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Touch) }
        val page = rule.onNode(hasScrollAction() and !hasSetTextAction())
        val position = page.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
        val beforeSwipe = rule.runOnIdle { position.value() }
        page.performTouchInput {
            swipeDown(startY = height * 0.1f, endY = height * 0.9f, durationMillis = 300)
        }
        rule.runOnIdle { check(position.value() < beforeSwipe) { "Touch swipe did not move the directory" } }
        rule.onNodeWithText("Tool 1").performScrollTo().assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun activationRevealsAnOffscreenTileBeforeOpeningIt() {
        lateinit var mode: InputModeManager
        var launches = 0
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog((1..30).map {
                    CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) {
                        check(it == 1)
                        launches++
                    }
                }, Modifier.requiredSize(260.dp, 340.dp))
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val first = rule.onNodeWithText("Tool 1")
        first.performSemanticsAction(SemanticsActions.RequestFocus)
        val last = rule.onNodeWithText("Tool 30")
        for (key in listOf(Key.MoveHome, Key.PageUp)) {
            last.performScrollTo()
            first.assertIsFocused().assertIsNotDisplayed().performKeyInput { pressKey(key) }
            first.assertIsFocused().assertIsDisplayed()
        }
        first.performKeyInput { pressKey(Key.MoveEnd) }
        for (key in listOf(Key.MoveEnd, Key.PageDown)) {
            first.performScrollTo()
            last.assertIsFocused().assertIsNotDisplayed().performKeyInput { pressKey(key) }
            last.assertIsFocused().assertIsDisplayed()
        }
        rule.runOnIdle { assertEquals(0, launches) }
        last.performKeyInput { pressKey(Key.MoveHome) }
        for (key in listOf(Key.Enter, Key.Spacebar, Key.NumPadEnter, Key.DirectionCenter)) {
            rule.onNodeWithText("Tool 30").performScrollTo()
            first.assertIsFocused().assertIsNotDisplayed().performKeyInput { keyDown(key) }
            rule.waitForIdle()
            first.performKeyInput { keyUp(key) }
            rule.runOnIdle { assertEquals(0, launches) }
            first.assertIsFocused().assertIsDisplayed()
        }
        first.performKeyInput { pressKey(Key.Enter) }
        rule.runOnIdle { assertEquals(1, launches) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun largeTextHomeGridPagesOneVisibleRowWithoutLaunching() {
        lateinit var mode: InputModeManager
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, true) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    val scroll = rememberScrollState()
                    Column(Modifier.requiredSize(280.dp, 180.dp).verticalScroll(scroll)) {
                        Spacer(Modifier.height(96.dp))
                        ApplicationTiles((1..12).map {
                            CatalogApplication("$it", "App $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
                        }, scroll = scroll)
                    }
                }
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val first = rule.onNodeWithText("App 1")
        first.performSemanticsAction(SemanticsActions.RequestFocus)
        rule.onNodeWithText("App 12").performScrollTo()
        first.assertIsFocused().assertIsNotDisplayed().performKeyInput { pressKey(Key.Enter) }
        first.assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.PageDown) }
        rule.onNodeWithText("App 3").assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.PageUp) }
        first.assertIsFocused().assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun pageKeysMoveByVisibleRowsAndClampToTheLastTile() {
        lateinit var inputMode: InputModeManager
        var count by mutableStateOf(25)
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Dark, true) {
                CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1f)) {
                    ApplicationCatalog((1..count).map {
                        CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
                    }, Modifier.requiredSize(260.dp, 380.dp))
                }
            }
        }
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        val field = rule.onNode(hasSetTextAction())
        field.performSemanticsAction(SemanticsActions.RequestFocus)
        field.performKeyInput { pressKey(Key.DirectionUp) }
        rule.onNodeWithText("Tool 25").assertIsFocused().assertIsDisplayed()
        val second = rule.onNodeWithText("Tool 2")
        second.performSemanticsAction(SemanticsActions.RequestFocus)
        second.assertIsFocused().performKeyInput { pressKey(Key.PageDown) }
        val target = rule.onNode(isFocused()).assertIsDisplayed()
        val position = target.fetchSemanticsNode().config[SemanticsProperties.CollectionItemInfo]
        assertEquals(1, position.columnIndex)
        check(position.rowIndex in 2..3)
        target.performKeyInput { pressKey(Key.PageUp) }
        second.assertIsFocused().assertIsDisplayed()
        rule.runOnIdle { count = 31 }
        second.assertIsFocused().performKeyInput { pressKey(Key.PageDown) }
        val refreshed = rule.onNode(isFocused()).assertIsDisplayed()
        val afterRefresh = refreshed.fetchSemanticsNode().config[SemanticsProperties.CollectionItemInfo]
        assertEquals(position.rowIndex, afterRefresh.rowIndex)
        assertEquals(position.columnIndex, afterRefresh.columnIndex)
        refreshed.performKeyInput { repeat(6) { pressKey(Key.PageDown) } }
        val last = rule.onNodeWithText("Tool 31")
        last.assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.PageUp) }
        val returned = rule.onNode(isFocused()).assertIsDisplayed()
        assertEquals(1, returned.fetchSemanticsNode().config[SemanticsProperties.CollectionItemInfo].columnIndex)
        val above = rule.onNodeWithText("Tool 30")
        above.performSemanticsAction(SemanticsActions.RequestFocus)
        above.performKeyInput { pressKey(Key.DirectionDown) }
        last.assertIsFocused().performKeyInput { pressKey(Key.DirectionUp) }
        above.assertIsFocused().assertIsDisplayed()
        above.performKeyInput { pressKey(Key.MoveEnd); pressKey(Key.DirectionUp) }
        rule.onNodeWithText("Tool 28").assertIsFocused()
        rule.onNode(hasSetTextAction()).assertTextContains("")
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun downEntersTheVisiblePageOfTheCatalogAndSearchResults() {
        lateinit var inputMode: InputModeManager
        lateinit var back: OnBackPressedDispatcher
        rule.setContent {
            back = checkNotNull(LocalOnBackPressedDispatcherOwner.current).onBackPressedDispatcher
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog((1..40).map {
                    CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
                }, Modifier.requiredSize(260.dp, 320.dp))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        for (query in listOf("", "Tool")) {
            field.performSemanticsAction(SemanticsActions.RequestFocus)
            if (query.isNotEmpty()) field.performTextInput(query)
            rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
            val last = rule.onNodeWithText("Tool 40")
            last.performScrollTo().assertIsDisplayed()
            field.performKeyInput { pressKey(Key.DirectionDown) }
            rule.onNode(isFocused() and hasClickAction() and hasText("Tool ", substring = true)).assertIsDisplayed()
            last.assertIsDisplayed()
            rule.onNodeWithText("Tool 1").assertIsNotDisplayed()
        }
        field.performSemanticsAction(SemanticsActions.RequestFocus)
        field.performTextReplacement("Tool 1")
        field.performImeAction()
        rule.onNode(isFocused() and hasClickAction() and hasText("Tool 1")).assertIsDisplayed()
        rule.runOnIdle { back.onBackPressed() }
        rule.onNode(isFocused() and hasClickAction() and hasText("Tool ", substring = true)).assertIsDisplayed()
        rule.onNodeWithText("Tool 40").assertIsDisplayed()
        rule.onNodeWithText("Tool 1").assertIsNotDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun hardwareKeysJumpWithinFilteredGridWithoutLaunching() {
        lateinit var inputMode: InputModeManager
        rule.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog((1..40).map {
                    CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
                }, Modifier.requiredSize(260.dp, 320.dp))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("tool 1")
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        field.performKeyInput { pressKey(Key.DirectionDown) }
        val first = rule.onNodeWithText("Tool 1")
        val last = rule.onNodeWithText("Tool 31")
        first.assertIsFocused().performKeyInput { pressKey(Key.MoveEnd) }
        last.assertIsFocused().assertIsDisplayed().performKeyInput { pressKey(Key.MoveHome) }
        first.assertIsFocused().assertIsDisplayed()
        field.assertTextContains("tool 1")
        field.performSemanticsAction(SemanticsActions.RequestFocus)
        field.performKeyInput { pressKey(Key.DirectionUp) }
        last.assertIsFocused().performKeyInput { keyDown(Key.DirectionDown) }
        field.assertIsFocused().performKeyInput {
            advanceEventTime(800)
            keyUp(Key.DirectionDown)
        }
        field.assertIsFocused().performTextInput("31")
        field.assertTextContains("31")
        rule.onNodeWithText("Tool 1").assertDoesNotExist()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun firstRowReturnsToSearchAndBackspaceRemovesOneVisibleCharacter() {
        lateinit var mode: InputModeManager
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf(
                    CatalogApplication("term", "Terminal", "Te👩‍💻", DesktopIcons.navFiles) { error("Unexpected launch") },
                    CatalogApplication("text", "Text editor", "", DesktopIcons.navFiles) { error("Unexpected launch") },
                ), Modifier.requiredSize(320.dp, 240.dp))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Te")
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        field.performKeyInput { pressKey(Key.DirectionDown) }
        val first = rule.onNodeWithText("Terminal")
        first.assertIsFocused().performKeyInput { pressKey(Key.DirectionRight) }
        rule.onNodeWithText("Text editor").assertIsFocused().performKeyInput { pressKey(Key.DirectionUp) }
        field.assertIsFocused().performTextInput("Te👩‍💻")
        field.assertTextContains("Te👩‍💻")
        field.performKeyInput { pressKey(Key.DirectionDown) }
        first.assertIsFocused().performKeyInput { pressKey(Key.Backspace) }
        field.assertIsFocused().assertTextContains("Te")
        rule.onNodeWithText("Text editor").assertExists()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun typingOnResultAppendsToSearchAndSpaceStillActivates() {
        lateinit var mode: InputModeManager
        var launches = 0
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf(
                    CatalogApplication("term", "Terminal", "", DesktopIcons.navFiles) { launches++ },
                    CatalogApplication("text", "Text editor", "", DesktopIcons.navFiles) { error("Wrong app") },
                ), Modifier.requiredSize(280.dp, 320.dp))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Te")
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        field.performKeyInput { pressKey(Key.DirectionDown) }
        val result = rule.onNodeWithText("Terminal")
        result.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.A) } }
        field.assertIsFocused().performTextInput("T")
        field.assertTextContains("T")
        val clipboard = InstrumentationRegistry.getInstrumentation().targetContext
            .getSystemService(android.content.ClipboardManager::class.java)!!
        rule.runOnIdle {
            clipboard.setPrimaryClip(android.content.ClipData.newPlainText("Catalog test", "e"))
        }
        for (shortcut in listOf(Key.CtrlLeft to Key.V, Key.ShiftLeft to Key.Insert)) {
            field.performKeyInput { pressKey(Key.DirectionDown) }
            result.assertIsFocused().performKeyInput { withKeyDown(shortcut.first) { pressKey(shortcut.second) } }
            field.assertIsFocused().assertTextContains("Te")
            field.performKeyInput { pressKey(Key.Backspace) }
        }
        field.performTextInput("e")
        field.performKeyInput { pressKey(Key.DirectionDown) }
        result.assertIsFocused().performKeyInput { pressKey(Key.R) }
        field.assertIsFocused().assertTextContains("Ter")
        rule.onNodeWithText("Text editor").assertDoesNotExist()
        rule.runOnIdle { check(launches == 0) }
        field.performKeyInput { pressKey(Key.DirectionDown) }
        result.assertIsFocused().performKeyInput { pressKey(Key.Spacebar) }
        rule.runOnIdle { check(launches == 1) }
        field.assertTextContains("Ter")
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun restoredSearchSupportsHardwareKeyboardFromResults() {
        val restoration = androidx.compose.ui.test.junit4.StateRestorationTester(rule)
        var width by mutableStateOf(280.dp)
        lateinit var inputMode: InputModeManager
        restoration.setContent {
            inputMode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf("Files", "Terminal").map {
                    CatalogApplication(it, it, "", DesktopIcons.navFiles) { error("Unexpected launch") }
                }, Modifier.requiredSize(width, 320.dp))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Term")
        rule.runOnIdle { width = 360.dp }
        restoration.emulateSavedInstanceStateRestore()
        field.assertTextContains("Term")
        rule.onNodeWithText("Files").assertDoesNotExist()
        val result = rule.onNodeWithText("Terminal")
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        result.performSemanticsAction(SemanticsActions.RequestFocus)
        result.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().assertTextContains("Term")
        field.performTextInput("Files")
        rule.onNodeWithText("Terminal").assertDoesNotExist()
        field.assertTextContains("Files")
        rule.onNode(hasText("Files") and !hasSetTextAction()).assertIsDisplayed()
        field.performTextReplacement("Term")
        field.performImeAction()
        result.assertIsFocused()
        result.performKeyInput { pressKey(Key.Escape) }
        field.assertIsFocused()
        rule.onNodeWithText("Files").assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun backExitsSearchWithoutReopeningKeyboardThenDelegatesToNavigation() {
        lateinit var mode: InputModeManager
        lateinit var back: OnBackPressedDispatcher
        var exits = 0
        val files = CatalogApplication("files", "Files", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        var apps by mutableStateOf(listOf(files))
        rule.setContent {
            mode = LocalInputModeManager.current
            back = checkNotNull(LocalOnBackPressedDispatcherOwner.current).onBackPressedDispatcher
            BackHandler { exits++ }
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(260.dp, 240.dp))
            }
        }
        val input = rule.onNode(hasSetTextAction())
        // Compose synthetic touches alone do not switch the Android window out of keyboard mode.
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        input.performTouchInput { click() }.performTextInput("missing")
        rule.runOnIdle { assertEquals(InputMode.Touch, mode.inputMode) }
        rule.onNodeWithText("Files").assertDoesNotExist()
        rule.runOnIdle { back.onBackPressed() }
        input.assertTextContains("").assertIsNotFocused()
        rule.onNodeWithText("Files").assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, exits); back.onBackPressed() }
        rule.runOnIdle { assertEquals(1, exits) }

        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        input.performTextInput("Fil")
        input.performImeAction()
        rule.onNodeWithText("Files").assertIsFocused()
        rule.runOnIdle { back.onBackPressed() }
        input.assertTextContains("").assertIsNotFocused()
        rule.onNodeWithText("Files").assertIsDisplayed().assertIsFocused()
            .performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        input.assertIsFocused().performTextInput("missing")
        rule.runOnIdle { back.onBackPressed() }
        rule.onNodeWithText("Files").assertIsFocused()
        rule.runOnIdle { assertEquals(1, exits) }

        input.performTextInput("keep")
        rule.runOnIdle { apps = emptyList() }
        input.assertDoesNotExist()
        rule.runOnIdle { back.onBackPressed() }
        rule.runOnIdle { assertEquals(2, exits); apps = listOf(files) }
        input.assertTextContains("keep")
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardClearFromShortEmptySearchReturnsToVisibleInput() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val files = CatalogApplication("files", "Files", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        lateinit var mode: InputModeManager
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf(files), Modifier.requiredSize(280.dp, 144.dp))
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val input = rule.onNode(hasSetTextAction())
        input.performTextInput("missing")
        val clear = rule.onNodeWithText(context.getString(R.string.catalog_clear_search))
        clear.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
        clear.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        input.assertIsFocused().assertIsDisplayed().assertTextContains("")
        input.performTextInput("Fil")
        rule.onNodeWithText("Files").assertExists()
        val icon = rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search))
        icon.performSemanticsAction(SemanticsActions.RequestFocus)
        icon.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        input.assertIsFocused().assertIsDisplayed().assertTextContains("")
    }

    @Test fun shortEmptySearchClearsWithoutReopeningInputOrLosingDirectoryPosition() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val apps = List(30) { i ->
            CatalogApplication("tool$i", "Tool $i", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(280.dp, 144.dp))
            }
        }
        val input = rule.onNode(hasSetTextAction())
        val last = rule.onNodeWithText("Tool 29")
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        input.performTouchInput { click() }
        last.performScrollTo().assertIsDisplayed()
        input.performTextInput("Tool 1")
        rule.onNodeWithContentDescription(context.getString(R.string.catalog_clear_search))
            .performScrollTo().assertIsDisplayed().performTouchInput { click() }
        input.assertTextContains("").assertIsNotFocused()
        last.assertIsDisplayed()
        input.performScrollTo().performTouchInput { click() }
        last.performScrollTo().assertIsDisplayed()
        input.performTextInput("missing")
        rule.onNodeWithText(context.getString(R.string.catalog_clear_search))
            .performScrollTo().assertIsDisplayed().performTouchInput { click() }
        input.assertTextContains("").assertIsNotFocused()
        last.assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.manage_search_empty)).assertDoesNotExist()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun heldEnterDoesNotFollowAChangedSearchOrReplacementTile() {
        lateinit var mode: InputModeManager
        var width by mutableStateOf(260.dp)
        var apps by mutableStateOf((1..4).map {
            CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        })
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(width, 320.dp))
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Tool")
        field.performKeyInput { keyDown(Key.Enter) }
        rule.runOnIdle { apps = apps.drop(1) }
        field.performKeyInput { keyUp(Key.Enter) }
        field.assertIsFocused().performKeyInput { keyDown(Key.NumPadEnter) }
        field.performTextReplacement("T")
        field.performKeyInput { keyUp(Key.NumPadEnter) }
        field.assertIsFocused().assertTextContains("T").performKeyInput { keyDown(Key.Enter) }
        rule.runOnIdle { width = 340.dp }
        field.performKeyInput { keyUp(Key.Enter) }
        rule.onNodeWithText("Tool 2").assertIsFocused()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun enterReleasesIntoResultsWithoutLaunching() {
        lateinit var mode: InputModeManager
        val apps = (1..6).map {
            CatalogApplication("$it", "Tool $it", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        }
        rule.setContent {
            mode = LocalInputModeManager.current
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(260.dp, 320.dp))
            }
        }
        rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("missing")
        field.performKeyInput { pressKey(Key.NumPadEnter) }
        field.assertIsFocused().performTextInput("Tool")
        field.assertTextContains("Tool").performKeyInput { keyDown(Key.Enter) }
        field.assertIsFocused().performKeyInput { keyUp(Key.Enter) }
        rule.onNodeWithText("Tool 1").assertIsFocused().performKeyInput {
            withKeyDown(Key.CtrlLeft) { pressKey(Key.F) }
        }
        field.assertIsFocused().performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.Enter) } }
        rule.onNodeWithText("Tool 6").assertIsFocused().assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun unmatchedSubmitSelectsTheQueryButArrowsKeepTheCaret() {
        var height by mutableStateOf(320.dp)
        val files = CatalogApplication("files", "Files", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf(files), Modifier.requiredSize(260.dp, height))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        for (size in listOf(320.dp, 140.dp)) {
            rule.runOnIdle { height = size }
            field.performClick().performTextReplacement("文件")
            field.performTextInputSelection(androidx.compose.ui.text.TextRange(1))
            field.performKeyInput { pressKey(Key.DirectionDown) }
            field.assertIsFocused().performTextInput("夹")
            field.assertTextContains("文夹件").performImeAction()
            field.assertIsFocused().assertIsDisplayed().assertTextContains("文夹件")
            field.performTextInput("Fil")
            field.assertTextContains("Fil").performImeAction()
            rule.onNodeWithText("Files").assertIsFocused()
            rule.onNodeWithText("Files").performKeyInput { pressKey(Key.Escape) }
        }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun emptyDirectoryAndUnmatchedSearchHaveDistinctRecoverableStates() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val unavailable = rule.onNodeWithText(context.getString(R.string.catalog_no_applications))
        val unmatched = rule.onNodeWithText(context.getString(R.string.manage_search_empty))
        var apps by mutableStateOf(emptyList<CatalogApplication>())
        val files = CatalogApplication("files", "Files", "", DesktopIcons.navFiles) { error("Unexpected launch") }
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(260.dp, 180.dp))
            }
        }
        unavailable.performScrollTo().assertIsDisplayed()
        rule.onNode(hasSetTextAction()).assertDoesNotExist()
        unmatched.assertDoesNotExist()
        rule.runOnIdle { apps = listOf(files) }
        val input = rule.onNode(hasSetTextAction())
        input.performTextInput("Term")
        input.performImeAction()
        input.assertIsFocused().performKeyInput { pressKey(Key.DirectionDown) }
        input.assertIsFocused()
        unmatched.performScrollTo().assertIsDisplayed()
        unavailable.assertDoesNotExist()
        rule.runOnIdle { apps = emptyList() }
        unavailable.performScrollTo().assertIsDisplayed()
        unmatched.assertDoesNotExist()
        rule.runOnIdle { apps = listOf(files.copy(id = "term", title = "Terminal")) }
        rule.onNode(hasSetTextAction()).assertTextContains("Term")
        rule.onNodeWithText("Terminal").assertIsDisplayed()
    }

    @Test fun matchCountTracksAvailableAppsWithoutChangingTheQuery() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val files = CatalogApplication("files", "Files", "Remote files", DesktopIcons.navFiles) {}
        var apps by mutableStateOf(listOf(files, files.copy(id = "local", title = "Local", description = "Disk")))
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(apps, Modifier.requiredSize(320.dp, 360.dp))
            }
        }
        val field = rule.onNode(hasSetTextAction())
        val noCount = SemanticsMatcher.keyNotDefined(SemanticsProperties.StateDescription)
        fun count(n: Int, total: Int) = SemanticsMatcher.expectValue(
            SemanticsProperties.StateDescription, context.getString(R.string.catalog_match_count, n, total),
        )
        field.assert(noCount).performTextInput("Remote")
        field.assert(count(1, 2))
        rule.onNodeWithText("1", useUnmergedTree = true).assertIsDisplayed()
        rule.runOnIdle { apps = apps + files.copy(id = "ssh", title = "SSH") }
        field.assert(count(2, 3)).assertTextContains("Remote")
        field.performTextReplacement("missing")
        field.assert(count(0, 3))
        field.performTextClearance()
        field.assert(noCount)
    }

    @Test fun searchFiltersLocallyAndOnlyClickOpensAnApplication() {
        var opened = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                ApplicationCatalog(listOf(
                    CatalogApplication("docker", "Docker", "Containers", R.drawable.ic_app_docker) { opened++ },
                    CatalogApplication("files", "Files", "Remote files", DesktopIcons.navFiles) { opened++ },
                ), Modifier.requiredSize(360.dp, 640.dp))
            }
        }
        rule.onNode(hasSetTextAction()).performTextInput("REMOTE")
        rule.onNodeWithText("Files").assertIsDisplayed()
        rule.onNodeWithText("Docker").assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, opened) }
        rule.onNodeWithText("Files").performClick()
        rule.runOnIdle { assertEquals(1, opened) }
        rule.onNode(hasSetTextAction()).performTextReplacement("no-match")
        rule.onNodeWithText("Files").assertDoesNotExist()
        val clearSearch = InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.catalog_clear_search)
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        rule.onNodeWithContentDescription(clearSearch).performTouchInput { click() }
        rule.onNodeWithContentDescription(clearSearch).assertDoesNotExist()
        rule.onNode(hasSetTextAction()).assertIsNotFocused().assertTextContains("")
        rule.onNodeWithText("Docker").assertIsDisplayed()
    }
}
