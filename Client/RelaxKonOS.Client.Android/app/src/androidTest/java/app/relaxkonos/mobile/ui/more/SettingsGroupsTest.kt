package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.input.key.Key
import androidx.test.espresso.Espresso
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.unit.Density
import app.relaxkonos.mobile.core.layout.LayoutState
import app.relaxkonos.mobile.ui.nav.MoreDestination
import app.relaxkonos.mobile.ui.nav.rememberSettingsScroll
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import app.relaxkonos.mobile.ui.nav.MobileNavigator
import app.relaxkonos.mobile.ui.nav.Routes
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class SettingsGroupsTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun appearanceGroupsKeepOneSelectionAndReadableTargetsInShortWindows() {
        val container = (rule.activity.application as RelaxKonApplication).container
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalAppContainer provides container, LocalDensity provides Density(1f, 1.6f)) {
                    Box(Modifier.requiredSize(320.dp, 360.dp)) { AppearanceScreen({}) }
                }
            }
        }
        fun label(id: Int) = rule.activity.getString(id)
        rule.onNodeWithText(label(R.string.appearance_color_mode)).assertIsDisplayed()
        val radio = SemanticsMatcher.expectValue(SemanticsProperties.Role, Role.RadioButton)
        val group = SemanticsMatcher.keyIsDefined(SemanticsProperties.SelectableGroup)
        rule.onAllNodes(group).assertCountEquals(3)
        val groups = rule.onAllNodes(group).fetchSemanticsNodes()
        val choices = rule.onAllNodes(radio and hasClickAction()).fetchSemanticsNodes()
        assertEquals(9, choices.size)
        groups.forEachIndexed { index, parent ->
            val members = choices.filter { choice ->
                generateSequence(choice.parent) { it.parent }.any { it.id == parent.id }
            }
            assertEquals(listOf(3, 4, 2)[index], members.size)
            assertEquals(1, members.count { it.config[SemanticsProperties.Selected] })
        }
        rule.onNodeWithText(label(R.string.appearance_high_contrast)).performScrollTo().assertIsToggleable()
            .assert(!hasAnyAncestor(group))
        rule.onNodeWithText(label(R.string.appearance_language_note)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(label(R.string.terminal_type_xterm)).performScrollTo().assertIsDisplayed()
            .assertHeightIsAtLeast(56.dp)
        rule.onNodeWithContentDescription(label(R.string.common_back)).assertIsDisplayed()
    }

    @Test fun appearanceUsesAvailableWidthAndKeepsBackVisibleAfterReflow() {
        val container = (rule.activity.application as RelaxKonApplication).container
        val scale = mutableStateOf(1f)
        var backs = 0
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalAppContainer provides container, LocalDensity provides Density(1f, scale.value)) {
                    Box(Modifier.requiredSize(780.dp, 480.dp)) { AppearanceScreen({ backs++ }) }
                }
            }
        }
        fun node(id: Int) = rule.onNodeWithText(rule.activity.getString(id))
        val colour = node(R.string.appearance_color_mode)
        val language = node(R.string.appearance_language)
        val left = colour.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val right = language.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        check(left.right < right.left && left.top == right.top)
        val selected = isSelectable() and isSelected()
        val before = rule.onAllNodes(selected).fetchSemanticsNodes().map { it.config[SemanticsProperties.Text] }.toSet()
        rule.runOnIdle { scale.value = 1.6f }
        language.performScrollTo().assertIsDisplayed()
        check(language.fetchSemanticsNode().boundsInRoot.left == left.left)
        node(R.string.terminal_type_xterm).performScrollTo().assertIsDisplayed()
        assertEquals(before, rule.onAllNodes(selected).fetchSemanticsNodes().map { it.config[SemanticsProperties.Text] }.toSet())
        rule.onNodeWithContentDescription(rule.activity.getString(R.string.common_back)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(1, backs) }
    }

    @Test fun citySearchReturnsTheOriginalServerIdOnlyAfterSelection() {
        val id = "America/New_York"
        var selected: String? = null
        rule.setContent {
            MaterialTheme {
                HostTimeZonePicker(listOf("UTC", id), "UTC", "UTC", "", 0L, true,
                    onSelect = { selected = it }, onDismiss = {})
            }
        }
        val search = rule.onNode(hasSetTextAction())
        search.performTextInput("new　 York UTC-04:00")
        rule.onNodeWithText(id).assertDoesNotExist()
        search.performTextReplacement("new　 York UTC-05:00")
        search.performImeAction()
        rule.runOnIdle { assertEquals(null, selected) }
        rule.onNodeWithText(id).assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(id, selected) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun zonePickerClearsFiltersBeforeDismissalWithoutSelecting() {
        val zones = (0..79).map { "Asia/City" + it.toString().padStart(2, '0') }
        var dismissed = false
        rule.setContent {
            MaterialTheme {
                HostTimeZonePicker(zones, zones.first(), zones.last(), "", 0L, true,
                    onSelect = { error("Filtering must not select a time zone") }, onDismiss = { dismissed = true })
            }
        }
        val search = rule.onNode(hasSetTextAction())
        rule.onNode(hasScrollToIndexAction()).performScrollToIndex(65)
        search.performTextInput("missing")
        rule.onNodeWithText(rule.activity.getString(R.string.host_settings_zone_no_match)).assertIsDisplayed()
        search.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        search.assertIsFocused().performTextInput("City03")
        rule.onNodeWithText(zones[3]).assertIsDisplayed()
        search.performKeyInput { pressKey(Key.Escape) }
        search.assertIsFocused()
        rule.onNodeWithText(zones[64]).assertIsDisplayed()
        search.performTextInput("City05")
        search.performImeAction()
        Espresso.pressBack()
        search.assertIsNotFocused()
        rule.onNodeWithText(zones[64]).assertIsDisplayed()
        rule.runOnIdle { assertEquals(false, dismissed) }
        Espresso.pressBack()
        rule.runOnIdle { assertEquals(true, dismissed) }
    }

    @Test fun shortZonePickerKeepsSearchResultsAndCancelReachable() {
        val zones = listOf("America/New_York", "Asia/Singapore", "Europe/Paris")
        var selected: String? = null
        var dismissed = false
        val height = mutableStateOf(224)
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1.5f)) {
                MaterialTheme {
                    HostTimeZonePicker(zones, "UTC", "UTC", "", 0L, true,
                        onSelect = { selected = it }, onDismiss = { dismissed = true },
                        modifier = Modifier.requiredSize(420.dp, height.value.dp))
                }
            }
        }
        val search = rule.onNode(hasSetTextAction())
        val cancel = rule.activity.getString(R.string.common_cancel)
        search.assertIsDisplayed().performTextInput("missing")
        search.performImeAction()
        rule.onNodeWithText(rule.activity.getString(R.string.host_settings_zone_no_match)).assertIsDisplayed()
        search.performTextReplacement("Singapore")
        search.performImeAction()
        val city = rule.onNodeWithText("Asia/Singapore")
        city.assertIsDisplayed()
        rule.onNodeWithContentDescription(rule.activity.getString(R.string.catalog_clear_search)).assertIsDisplayed()
        rule.onNodeWithText(cancel).assertIsDisplayed()
        rule.runOnIdle { height.value = 600 }
        search.assertTextContains("Singapore")
        rule.onNodeWithText(cancel).assertIsDisplayed()
        rule.runOnIdle { height.value = 224 }
        city.assertIsDisplayed().performTouchInput { click() }
        rule.runOnIdle { assertEquals("Asia/Singapore", selected); assertEquals(false, dismissed) }
        rule.onNodeWithText(cancel).assertIsDisplayed().performTouchInput { click() }
        rule.runOnIdle { assertEquals(true, dismissed) }
    }

    @Test fun zoneSearchStartsAtBestMatchAndClearingRestoresDirectory() {
        val zones = (0..79).map { "Asia/City" + it.toString().padStart(2, '0') }
        var selected: String? = null
        rule.setContent {
            MaterialTheme {
                HostTimeZonePicker(zones, zones.first(), zones.last(), "", 0L, true,
                    onSelect = { selected = it }, onDismiss = {})
            }
        }
        val search = rule.onNode(hasSetTextAction())
        val list = rule.onNode(hasScrollToIndexAction())
        list.performScrollToIndex(65)
        rule.onNodeWithText(zones[64]).assertIsDisplayed()
        search.performTextInput("City")
        search.performImeAction()
        rule.onNodeWithText(zones.first()).assertIsDisplayed()
        list.performScrollToIndex(50)
        search.performTextReplacement("Asia/")
        rule.onNodeWithText(zones.first()).assertIsDisplayed()
        rule.onNodeWithContentDescription(rule.activity.getString(R.string.catalog_clear_search)).performClick()
        search.assertIsFocused()
        rule.onNodeWithText(zones[64]).assertIsDisplayed()
        rule.runOnIdle { assertEquals(null, selected) }
        search.performTextInput("Ｃｉｔｙ０３　asia")
        rule.onNodeWithText(zones[3]).performClick()
        rule.runOnIdle { assertEquals(zones[3], selected) }
    }

    @Test fun compactDirectoryRestoresTheLastRowAcrossDetailsAndTabsUntilLoginChanges() {
        val navigator = MobileNavigator(Routes.MORE)
        val login = mutableStateOf("first")
        val container = (rule.activity.application as RelaxKonApplication).container
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalAppContainer provides container, LocalDensity provides Density(1f, 1.3f)) {
                    val scroll = rememberSettingsScroll(login.value)
                    Box(Modifier.requiredSize(360.dp, 320.dp)) {
                        if (navigator.currentDestination == Routes.MORE) {
                            MoreDestination(navigator, LayoutState.Compact, scroll, {}, {}, {}, {})
                        }
                    }
                }
            }
        }
        val title = rule.onNodeWithText(rule.activity.getString(R.string.nav_more))
        val about = rule.onNode(hasText(rule.activity.getString(R.string.more_about)) and hasClickAction())
        about.performScrollTo().assertIsDisplayed()
        title.assertIsNotDisplayed()
        val rowTop = about.fetchSemanticsNode().boundsInRoot.top
        about.performClick()
        rule.onNodeWithContentDescription(rule.activity.getString(R.string.common_back)).performClick()
        rule.runOnIdle { assertEquals(Routes.MORE, navigator.route) }
        about.assertIsDisplayed()
        assertEquals(rowTop, about.fetchSemanticsNode().boundsInRoot.top, 2f)
        rule.runOnIdle { navigator.select(Routes.HOME) }
        about.assertDoesNotExist()
        rule.runOnIdle { navigator.select(Routes.MORE) }
        about.assertIsDisplayed()
        assertEquals(rowTop, about.fetchSemanticsNode().boundsInRoot.top, 2f)
        rule.runOnIdle { login.value = "second" }
        title.assertIsDisplayed()
        about.assertIsNotDisplayed()
    }

    @Test fun expandingSettingsRevealsCurrentCategoryWithoutLockingManualScroll() {
        val navigator = MobileNavigator(Routes.MORE)
        navigator.openSettings(Routes.MORE_ABOUT)
        val expanded = mutableStateOf(false)
        val container = (rule.activity.application as RelaxKonApplication).container
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalAppContainer provides container, LocalDensity provides Density(0.9f, 1.3f)) {
                    Box(Modifier.requiredSize(if (expanded.value) 1080.dp else 390.dp, 380.dp)) {
                        MoreDestination(navigator, if (expanded.value) LayoutState.Expanded else LayoutState.Compact,
                            rememberScrollState(), {}, {}, {}, {})
                    }
                }
            }
        }
        fun entry(id: Int) = rule.onNode(hasText(rule.activity.getString(id)) and hasClickAction())
        val about = entry(R.string.more_about)
        val appearance = entry(R.string.more_appearance)
        rule.onNodeWithContentDescription(rule.activity.getString(R.string.common_back)).assertIsDisplayed()
        rule.runOnIdle { expanded.value = true }
        about.assertIsSelected().assertIsDisplayed()
        appearance.performScrollTo().assertIsDisplayed()
        about.assertIsNotDisplayed()
        appearance.performClick()
        appearance.assertIsSelected()
        rule.runOnIdle { navigator.openSettings(Routes.MORE_ABOUT) }
        about.assertIsSelected().assertIsDisplayed()
        rule.runOnIdle { navigator.openSettings(Routes.MORE_APPEARANCE) }
        appearance.assertIsSelected().assertIsDisplayed()
    }

    @Test fun settingsSearchSurvivesChangingBetweenTabsAndDirectory() {
        val navigator = MobileNavigator(Routes.MORE).apply { openSettings(Routes.MORE_HELP) }
        val expanded = mutableStateOf(false)
        val container = (rule.activity.application as RelaxKonApplication).container
        rule.setContent {
            MaterialTheme {
                val pixels = androidx.compose.ui.platform.LocalWindowInfo.current.containerSize
                val density = minOf(LocalDensity.current.density, pixels.width / 1080f, pixels.height / 720f)
                CompositionLocalProvider(LocalAppContainer provides container, LocalDensity provides Density(density)) {
                    Box(Modifier.width(if (expanded.value) 1080.dp else 390.dp).fillMaxHeight()) {
                        MoreDestination(navigator, if (expanded.value) LayoutState.Expanded else LayoutState.Compact,
                            settingsScroll = rememberScrollState(), onSignOut = {}, onSwitchLogin = {},
                            clearTaskTarget = {}, onOpenManagedProxy = {})
                    }
                }
            }
        }
        val field = rule.onNode(hasSetTextAction() and hasText(rule.activity.getString(R.string.help_search)))
        field.performClick().performTextInput("Docker")
        fun resize() {
            for (wide in listOf(true, false)) {
                rule.runOnIdle { expanded.value = wide }
                field.assert(hasText("Docker")).assertIsDisplayed()
                rule.runOnIdle { assertEquals(Routes.MORE_HELP, navigator.route) }
            }
        }
        resize()
        field.performImeAction()
        resize()
        val back = rule.onNodeWithContentDescription(rule.activity.getString(R.string.common_back))
        back.performClick()
        rule.runOnIdle { assertEquals(Routes.MORE_HELP, navigator.route) }
        field.assert(hasText(""))
        back.performClick()
        rule.runOnIdle { assertEquals(Routes.MORE, navigator.route) }
    }

    @Test fun expandedSettingsUsesOneDirectoryAndCompactKeepsTabs() {
        val navigator = MobileNavigator(Routes.MORE)
        val expanded = mutableStateOf(true)
        val container = (rule.activity.application as RelaxKonApplication).container
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalAppContainer provides container, LocalDensity provides Density(0.9f, 1.3f)) {
                    Box(Modifier.requiredSize(if (expanded.value) 1080.dp else 390.dp, 720.dp)) {
                        MoreDestination(navigator, if (expanded.value) LayoutState.Expanded else LayoutState.Compact,
                            settingsScroll = rememberScrollState(), onSignOut = {}, onSwitchLogin = {}, clearTaskTarget = {}, onOpenManagedProxy = {})
                    }
                }
            }
        }
        fun label(id: Int) = rule.activity.getString(id)
        fun entry(id: Int) = rule.onNode(hasText(label(id)) and hasClickAction())
        entry(R.string.more_appearance).performScrollTo().performClick()
        entry(R.string.more_appearance).assertIsSelected()
        rule.onNodeWithText(label(R.string.appearance_color_mode)).performScrollTo().assertIsDisplayed()
        val directory = entry(R.string.more_appearance).fetchSemanticsNode().boundsInRoot
        val detail = rule.onNodeWithText(label(R.string.appearance_color_mode)).fetchSemanticsNode().boundsInRoot
        check(directory.right <= detail.left) { "Settings detail overlaps the directory" }
        rule.onAllNodesWithText(label(R.string.help_title)).assertCountEquals(1)
        entry(R.string.more_about).performScrollTo().performClick()
        entry(R.string.more_about).assertIsSelected()
        rule.onNodeWithText(label(R.string.about_client_platform_value)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.common_back)).assertDoesNotExist()
        rule.runOnIdle { expanded.value = false }
        rule.onNodeWithContentDescription(label(R.string.common_back)).assertIsDisplayed()
        entry(R.string.more_appearance).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(Routes.MORE_APPEARANCE, navigator.route) }
        rule.runOnIdle { expanded.value = true }
        entry(R.string.more_appearance).performScrollTo().assertIsSelected()
        rule.onNodeWithText(label(R.string.appearance_color_mode)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { expanded.value = false }
        rule.onNodeWithContentDescription(label(R.string.common_back)).performClick()
        rule.runOnIdle { assertEquals(Routes.MORE, navigator.route) }
    }

    @Test fun selectionTracksDetailsAndProxyFollowsCapability() {
        val navigator = MobileNavigator(Routes.MORE)
        val proxy = mutableStateOf(false)
        rule.setContent {
            MaterialTheme {
                Column(Modifier.width(320.dp).verticalScroll(rememberScrollState())) {
                    SettingsGroups(navigator.route, proxy.value, navigator::openSettings)
                }
            }
        }
        fun row(id: Int) = rule.onNodeWithText(rule.activity.getString(id))
        row(R.string.proxy_title).assertDoesNotExist()
        row(R.string.more_appearance).performScrollTo().assertIsNotSelected().performClick()
        rule.runOnIdle { assertEquals(Routes.MORE_APPEARANCE, navigator.route) }
        row(R.string.more_appearance).assertIsSelected()
        row(R.string.host_settings_title).performScrollTo().performClick()
        rule.runOnIdle { navigator.openSettings(Routes.MORE_SERVER_HTTPS); proxy.value = true }
        row(R.string.more_appearance).assertIsNotSelected()
        row(R.string.host_settings_title).performScrollTo().assertIsSelected()
        rule.runOnIdle { navigator.pop(); assertEquals(Routes.MORE_HOST_SETTINGS, navigator.route) }
        row(R.string.host_settings_title).assertIsSelected()
        row(R.string.proxy_title).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(Routes.MORE_NETWORK, navigator.route) }
        row(R.string.proxy_title).assertIsSelected()
        row(R.string.more_about).performScrollTo().performClick()
        rule.runOnIdle {
            assertEquals(Routes.MORE_ABOUT, navigator.route)
            navigator.pop()
            assertEquals(Routes.MORE, navigator.route)
        }
        row(R.string.more_about).assertIsNotSelected()
    }
}
