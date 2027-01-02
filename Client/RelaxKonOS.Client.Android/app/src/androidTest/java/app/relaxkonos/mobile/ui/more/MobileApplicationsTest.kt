package app.relaxkonos.mobile.ui.more

import android.accessibilityservice.AccessibilityService
import android.view.accessibility.AccessibilityNodeInfo
import androidx.compose.foundation.layout.Box
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.activity.ComponentActivity
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.layout.LayoutState
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import app.relaxkonos.mobile.ui.nav.MobileNavigator
import app.relaxkonos.mobile.ui.nav.MoreDestination
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.nav.Routes
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class MobileApplicationsTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val owner = SessionState.Active(
        "server-" + "1234567890".repeat(6), "https://example.invalid", "alice", "Work",
        setOf("zz.preview", ServerCapabilities.FILES), "Linux", ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "a",
    )
    private val session = mutableStateOf<SessionState.Active?>(owner)
    private fun label(id: Int) = rule.activity.getString(id)
    private val routes = mutableListOf<String>()

    private lateinit var mode: InputModeManager
    private fun keyboardMode() = rule.runOnIdle { mode.requestInputMode(InputMode.Keyboard) }

    private fun page(openSettings: () -> Boolean = { error("Unexpected settings launch") }) {
        rule.setContent {
            MaterialTheme {
                mode = LocalInputModeManager.current
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                    MobileApplicationsContent(session.value, null, Modifier.requiredSize(320.dp, 420.dp), openSettings) {
                        routes.add(it.route)
                    }
                }
            }
        }
    }

    @Test fun androidDetailsReturnsToTheSameSettingsRow() {
        val container = (rule.activity.application as RelaxKonApplication).container
        val navigator = MobileNavigator(Routes.MORE)
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val packageName = rule.activity.packageName
        val appName = label(R.string.app_name)
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalAppContainer provides container, LocalDensity provides Density(1f, 1.6f)) {
                    Box(Modifier.requiredSize(320.dp, 420.dp)) {
                        MoreDestination(navigator, LayoutState.Compact, rememberScrollState(), {}, {}, {}, {})
                    }
                }
            }
        }
        rule.onNode(hasText(label(R.string.mobile_apps_title)) and hasClickAction()).performScrollTo().performClick()
        val open = rule.onNodeWithText(label(R.string.mobile_apps_os_open))
        open.performScrollTo().assertIsDisplayed()
        val page = rule.onNode(hasScrollAction() and hasAnyDescendant(hasText(label(R.string.mobile_apps_os_open))))
        fun offset() = page.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].value()
        val before = offset()
        check(before > 0f)
        open.performClick()
        // Compose-backed Settings can expose virtual children outside the platform text index.
        fun containsAppName(node: AccessibilityNodeInfo): Boolean =
            node.text?.toString() == appName || node.contentDescription?.toString() == appName ||
                (0 until node.childCount).any { node.getChild(it)?.let(::containsAppName) == true }
        try {
            rule.waitUntil(10000) {
                val root = automation.rootInActiveWindow ?: return@waitUntil false
                root.packageName == "com.android.settings" && containsAppName(root)
            }
        } finally {
            if (automation.rootInActiveWindow?.packageName == "com.android.settings") {
                check(automation.performGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK))
            }
        }
        rule.waitUntil(10000) { automation.rootInActiveWindow?.packageName == packageName }
        rule.runOnIdle { assertEquals(Routes.MORE_APPLICATIONS, navigator.route) }
        open.assertIsDisplayed()
        assertEquals(before, offset(), 1f)
        rule.onNodeWithText(label(R.string.mobile_apps_os_failed)).assertDoesNotExist()
    }

    @Test fun localSettingsErrorStaysInlineAndClearsOnRetry() {
        session.value = null
        var calls = 0
        page { ++calls == 2 }
        val open = rule.onNodeWithText(label(R.string.mobile_apps_os_open))
        val failure = rule.onNodeWithText(label(R.string.mobile_apps_os_failed))
        open.performScrollTo().performClick()
        failure.performScrollTo().assertIsDisplayed()
        rule.onNode(isDialog()).assertDoesNotExist()
        open.performScrollTo().performClick()
        failure.assertDoesNotExist()
        rule.onNodeWithText(label(R.string.server_information_unavailable)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(label(R.string.nav_files)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(2, calls) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun emptySearchTouchRestoresPositionAndKeyboardReturnsToField() {
        page()
        val field = rule.onNode(hasSetTextAction())
        val list = rule.onNode(hasScrollAction() and hasAnyDescendant(hasText(label(R.string.mobile_apps_os_open))))
        fun offset() = list.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].value()
        val last = rule.onNodeWithText(label(R.string.more_diagnostics))
        keyboardMode()
        last.performScrollTo().requestFocus()
        val before = offset()
        check(before > 0)
        last.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput("nonexistent-feature-123")
        field.performImeAction()
        val clear = rule.onNodeWithText(label(R.string.catalog_clear_search))
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        rule.waitUntil(5_000) { mode.inputMode == InputMode.Touch }
        clear.assertIsDisplayed().performTouchInput { click() }
        field.assertIsNotFocused()
        last.assertIsDisplayed()
        assertEquals(before, offset(), 1f)
        keyboardMode()
        last.requestFocus().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput("nonexistent-feature-123")
        field.performImeAction()
        clear.requestFocus().performKeyInput { pressKey(Key.Enter) }
        field.assertIsFocused()
        clear.assertDoesNotExist()
        rule.runOnIdle { assertEquals(emptyList<String>(), routes) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardSearchReachesBothEndsAndReplacesAnUnmatchedQuery() {
        page()
        val field = rule.onNode(hasSetTextAction())
        val last = rule.onNodeWithText(label(R.string.more_diagnostics))
        field.performScrollTo().performClick()
        keyboardMode()
        field.performKeyInput { pressKey(Key.DirectionUp) }
        last.assertIsFocused().assertIsDisplayed().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.NumPadEnter) } }
        last.assertIsFocused().assertIsDisplayed().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput("no-such-feature-7842")
        field.performKeyInput { pressKey(Key.Enter) }
        field.assertIsFocused().performTextInput(label(R.string.nav_files))
        field.assertTextContains(label(R.string.nav_files)).performKeyInput { keyDown(Key.Enter) }
        field.assertIsFocused().performKeyInput { keyUp(Key.Enter) }
        rule.onNode(hasText(label(R.string.nav_files)) and !hasSetTextAction()).assertIsFocused().assertIsDisplayed()
        rule.runOnIdle { assertEquals(emptyList<String>(), routes) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun searchShowsResultsWithoutLaunchingAndBackClearsTheQuery() {
        page()
        val field = rule.onNode(hasSetTextAction())
        val files = rule.onNode(hasText(label(R.string.nav_files)) and !hasSetTextAction())
        field.performScrollTo().performTextInput(label(R.string.nav_files))
        field.performImeAction()
        files.assertIsDisplayed()
        rule.runOnIdle { assertEquals(emptyList<String>(), routes) }
        field.performScrollTo().performClick()
        keyboardMode()
        field.performKeyInput { pressKey(Key.DirectionDown) }
        files.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().performTextInput("nonexistent-feature-123")
        field.assertTextContains("nonexistent-feature-123")
        field.performImeAction()
        rule.onNodeWithText(label(R.string.mobile_apps_no_matches)).assertIsDisplayed()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        rule.onNodeWithContentDescription(label(R.string.catalog_clear_search)).assertDoesNotExist()
        files.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(emptyList<String>(), routes) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun backRestoresBrowsingPositionAndRemovedResultReturnsToSearch() {
        page()
        val field = rule.onNode(hasSetTextAction())
        val list = rule.onNode(hasScrollAction() and hasAnyDescendant(hasText(label(R.string.mobile_apps_os_open))))
        fun offset() = list.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].value()
        val last = rule.onNodeWithText(label(R.string.more_diagnostics))
        keyboardMode()
        last.performScrollTo().requestFocus().assertIsDisplayed()
        val before = offset()
        check(before > 0)
        last.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.assertIsFocused().performTextInput(label(R.string.nav_files))
        field.performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNode(hasText(label(R.string.nav_files)) and !hasSetTextAction()).assertIsFocused()
        check(offset() < before)
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        last.assertIsFocused().assertIsDisplayed()
        assertEquals(before, offset(), 1f)
        field.performScrollTo().performClick()
        keyboardMode()
        field.performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNodeWithText(label(R.string.nav_files)).assertIsFocused()
        rule.runOnIdle { session.value = owner.copy(capabilities = setOf(ServerCapabilities.TERMINAL)) }
        field.assertIsFocused()
        rule.onNodeWithText(label(R.string.nav_terminal)).assertIsNotFocused()
        rule.runOnIdle { assertEquals(emptyList<String>(), routes) }
    }

    @Test fun searchReflectsCapabilitiesAndResetsWithSession() {
        page()
        val search = rule.onNode(hasSetTextAction())
        val files = rule.onNodeWithText(label(R.string.nav_files))
        val noCount = SemanticsMatcher.keyNotDefined(SemanticsProperties.StateDescription)
        fun count(n: Int) = SemanticsMatcher.expectValue(SemanticsProperties.StateDescription,
            rule.activity.getString(R.string.mobile_apps_match_count, n,
                MobileFeatureCatalog.entries.count { it.available(session.value!!.capabilities) }))
        search.assert(noCount).performScrollTo().performTextInput(label(R.string.help_files))
        search.assert(count(1))
        rule.onNodeWithText("1", useUnmergedTree = true).assertIsDisplayed()
        files.performScrollTo().performClick()
        rule.runOnIdle {
            assertEquals(listOf(Routes.FILES), routes)
            session.value = owner.copy(capabilities = setOf(ServerCapabilities.TERMINAL))
        }
        files.assertDoesNotExist()
        search.assert(count(0))
        rule.onNodeWithText(label(R.string.mobile_apps_no_matches)).performScrollTo().assertIsDisplayed()
        keyboardMode()
        rule.onNodeWithContentDescription(label(R.string.catalog_clear_search)).performScrollTo().performClick()
        search.assertIsFocused().performTextInput("no-match-123456")
        rule.onNodeWithText(label(R.string.nav_terminal)).assertDoesNotExist()
        rule.runOnIdle { session.value = owner.copy(sessionInstanceId = "another-login") }
        search.assert(noCount)
        files.performScrollTo().assertIsDisplayed()
        rule.onNodeWithContentDescription(label(R.string.catalog_clear_search)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(listOf(Routes.FILES), routes) }
    }

    @Test fun wideFeaturesScrollIndependentlyAndLargeTextReturnsToOneColumn() {
        val scale = mutableStateOf(1f)
        rule.setContent {
            MaterialTheme {
                CompositionLocalProvider(LocalDensity provides Density(1f, scale.value)) {
                    MobileApplicationsContent(owner, null, Modifier.requiredSize(760.dp, 420.dp), { true }) {
                        routes.add(it.route)
                    }
                }
            }
        }
        val settings = rule.onNodeWithText(label(R.string.mobile_apps_os_open))
        val search = rule.onNode(hasSetTextAction())
        val settingsBounds = settings.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        check(search.assertIsDisplayed().fetchSemanticsNode().boundsInRoot.left >= settingsBounds.right)
        rule.onNodeWithText(label(R.string.more_diagnostics)).performScrollTo().assertIsDisplayed()
        assertEquals(settingsBounds, settings.fetchSemanticsNode().boundsInRoot)
        search.performScrollTo().performTextInput("fixture-no-match")
        rule.runOnIdle { scale.value = 1.6f }
        search.performScrollTo().assertTextContains("fixture-no-match")
        rule.onNode(hasScrollAction() and hasAnyDescendant(hasText(label(R.string.mobile_apps_os_open))) and
            hasAnyDescendant(hasSetTextAction())).assertExists()
        rule.onNodeWithText(label(R.string.mobile_apps_no_matches)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(emptyList<String>(), routes) }
    }

    @Test fun availableRowsFollowLoginAndCapabilityChanges() {
        page()
        val files = rule.onNodeWithText(label(R.string.nav_files))
        val terminal = rule.onNodeWithText(label(R.string.nav_terminal))
        terminal.assertDoesNotExist()
        files.performScrollTo().assertHeightIsAtLeast(56.dp).performClick()
        rule.runOnIdle {
            assertEquals(listOf(Routes.FILES), routes)
            session.value = owner.copy(capabilities = setOf(ServerCapabilities.TERMINAL))
        }
        files.assertDoesNotExist()
        terminal.performScrollTo().performClick()
        rule.onNodeWithText(label(R.string.mobile_apps_packages_note)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(listOf(Routes.FILES, Routes.TERMINAL), routes)
            session.value = owner.copy(capabilities = setOf(ServerCapabilities.PROXY_SERVER))
        }
        val server = rule.onNodeWithText(label(R.string.proxy_server_title))
        rule.onNodeWithText(label(R.string.mihomo_title)).assertDoesNotExist()
        server.performScrollTo().assertHasClickAction().performClick()
        rule.runOnIdle {
            assertEquals(Routes.MANAGE_PROXY_SERVER, routes.last())
            session.value = owner.copy(sessionInstanceId = "new-login")
        }
        server.assertDoesNotExist()
        rule.onNodeWithText(label(R.string.mobile_apps_title)).assertIsDisplayed()
        terminal.assertDoesNotExist()
        files.performScrollTo().assertIsDisplayed()
    }
}
