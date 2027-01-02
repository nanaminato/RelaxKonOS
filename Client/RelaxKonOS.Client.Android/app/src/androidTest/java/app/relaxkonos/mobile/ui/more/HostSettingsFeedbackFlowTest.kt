package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import android.graphics.Bitmap
import androidx.compose.foundation.layout.*
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.nav.MobileNavigator
import app.relaxkonos.mobile.ui.nav.Routes
import app.relaxkonos.mobile.ui.nav.ShellNavigation
import app.relaxkonos.mobile.ui.nav.SettingsPanes
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import java.io.File
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class HostSettingsFeedbackFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private lateinit var editor: HostSettingsEditor
    private var cancelRead = false
    private val expanded = mutableStateOf(true)
    private var switches = 0
    private var signOuts = 0
    private var writes = 0
    private var queries = 0
    private var backNavigations = 0
    private var httpsNavigations = 0
    private val active = mutableStateOf(true)
    private var readGate: CompletableDeferred<Unit>? = null
    private var readCancelled = false
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    private val target = HostSettingsTarget("host/time", "hostMachine", null)
    private val revision = "A".repeat(64)
    private var facts = HostTimeSettings("UTC", listOf("UTC", "Asia/Tokyo"), revision,
        "2026-10-01T00:00:00Z", "review", target, HostSettingsCapability("available", null), "immediate")
    private val plan = HostSettingsPlan("ca57b835-8242-47bb-8a2b-c3a5f4658a6b", target, revision,
        "2099-10-01T00:00:00Z", listOf(HostSettingsDifference("host.time.zone", "UTC", "Asia/Tokyo")),
        "hostTimeChange", "host/time", "immediate", "")
    private val categories = SettingsNavigationGuard()
    private var outerBacks = 0
    private val navigator = MobileNavigator(Routes.MORE).apply { openSettings(Routes.MORE_HOST_SETTINGS) }
    private fun show(pane: Boolean = false, shellWidth: Int? = null, pendingIdentity: Boolean = false, reviewExit: Boolean = false) {
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.CERTIFICATES), true),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun hostTime(serverUrl: String, accessToken: String): ApiResult<HostTimeSettings> {
                if (cancelRead) throw CancellationException("private detail")
                try { readGate?.await() }
                catch (cancelled: CancellationException) { readCancelled = true; throw cancelled }
                return ApiResult.Success(facts)
            }
            override suspend fun previewHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind,
                expectedRevision: String, key: String, value: String?, scope: HostEnvironmentScope?,
                mutation: HostEnvironmentMutation?, confirmHighImpact: Boolean) = ApiResult.Success(plan)
            override suspend fun applyHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind,
                planId: String): ApiResult<HostSettingsOperation> {
                writes++; throw CancellationException("private detail")
            }
            override suspend fun hostSettingsOperation(serverUrl: String, accessToken: String, id: String): ApiResult<HostSettingsOperation> {
                queries++; assertEquals(plan.id, id)
                return ApiResult.Success(HostSettingsOperation(id, "host.time.zone", target, "applied",
                    "2026-10-01T00:00:00Z", revision, null, "immediate"))
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://settings-review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        val journal = HostSettingsJournal(object : InstallationRequestStorage {
            var bytes: ByteArray? = null
            override fun read() = bytes
            override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
        })
        if (pendingIdentity) journal.record(owner, HostSettingKind.Identity,
            plan.copy(target = target.copy(resourceId = "host/identity")))
        val repository = HostSettingsRepository(gateway, session,
            ElevationRepository(gateway, session, app.container.vault, UsageMemoryStore(InMemoryUsageMemoryStorage())), journal)
        rule.runOnUiThread {
            editor = HostSettingsEditor(owner, repository, { session.state.value === owner }, scope, ElevationAnswerProvider.Declines)
        }
        rule.setContent { MaterialTheme {
            val density = LocalDensity.current
            if (reviewExit) {
                CompositionLocalProvider(LocalAppContainer provides app.container,
                    LocalSettingsNavigationGuard provides categories, LocalDensity provides Density(0.8f, 1f)) {
                    Box(Modifier.requiredSize(if (expanded.value) 960.dp else 390.dp, 640.dp)) {
                        SettingsPanes(expanded.value, atRoot = false, directory = { area ->
                            MoreScreen(androidx.compose.foundation.rememberScrollState(), {}, { signOuts++ }, { switches++ },
                                modifier = area)
                        }) {
                            val back: () -> Unit = { backNavigations++ }
                            HostSettingsPresentation(editor, true, back.takeUnless { expanded.value }, back, {})
                        }
                    }
                }
            } else if (shellWidth != null) {
                CompositionLocalProvider(LocalDensity provides Density(0.8f, 1f)) {
                    Box(Modifier.requiredWidth(shellWidth.dp).fillMaxHeight()) {
                        ShellNavigation(owner, navigator) { _, modifier ->
                            if (navigator.route == Routes.MORE_HOST_SETTINGS) {
                                HostSettingsPresentation(editor, true, null, { navigator.pop() }, {}, modifier)
                            }
                        }
                    }
                }
            } else CompositionLocalProvider(LocalSettingsNavigationGuard provides categories, LocalDensity provides Density(density.density, 1.6f)) {
                Box(Modifier.safeDrawingPadding().requiredSize(360.dp, 640.dp)) {
                    BackHandler { outerBacks++ }
                    val back: () -> Unit = { backNavigations++ }
                    HostSettingsPresentation(editor, active.value, if (pane) null else back, back, { httpsNavigations++ })
                }
            }
        } }
        rule.waitUntil(5_000) { editor.time != null && !editor.busy }
        rule.waitUntil(5_000) {
            var focused = false
            rule.runOnUiThread { focused = rule.activity.window.decorView.hasWindowFocus() }
            focused
        }
    }
    @After fun cleanup() { rule.runOnUiThread { if (::editor.isInitialized) editor.close(); scope.cancel() } }
    private fun button(id: Int) = rule.onNode(hasText(text(id)) and hasClickAction())
    private fun acknowledge() {
        button(R.string.common_dismiss).performClick()
        rule.waitUntil(5_000) { rule.onAllNodesWithText(text(R.string.common_dismiss)).fetchSemanticsNodes().isEmpty() }
    }
    @Test fun hostObservationUsesReportedZoneAcrossMidnight() {
        facts = facts.copy(zoneId = "Asia/Tokyo", observedAt = "2026-10-01T17:15:00Z")
        show()
        val expected = java.time.LocalDateTime.of(2026, 10, 2, 2, 15).format(
            java.time.format.DateTimeFormatter.ofLocalizedDateTime(
                java.time.format.FormatStyle.MEDIUM, java.time.format.FormatStyle.SHORT
            ).withLocale(rule.activity.resources.configuration.locales[0])
        )
        rule.onNodeWithText(expected).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes) }
    }

    @Test fun repeatedImmediateReadFailureReopensFeedback() {
        show()
        rule.runOnIdle { cancelRead = true; editor.load() }
        rule.onNodeWithText(text(R.string.error_connectivity)).assertIsDisplayed()
        val dismiss = button(R.string.common_dismiss).fetchSemanticsNode()
            .config[SemanticsActions.OnClick].action!!
        rule.runOnIdle { dismiss(); editor.load() }
        rule.onNodeWithText(text(R.string.error_connectivity)).assertIsDisplayed()
        rule.runOnIdle { assertFalse(editor.busy); assertFalse(editor.canPreview); assertNull(editor.time); assertEquals(0, writes) }
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        automation.waitForIdle(500, 5_000)
        assertEquals(context.packageName, automation.rootInActiveWindow?.packageName?.toString())
        val bitmap = automation.takeScreenshot()
        try {
            File(context.getExternalFilesDir(null), "host-read-failure-large-font.png").outputStream().use {
                bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)
            }
        } finally { bitmap.recycle() }
    }
    @Test fun hiddenCategoryClearsDraftAndConfirmationAndCanReadAgain() {
        show()
        rule.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("Asia/Tokyo")
        button(R.string.server_https_title).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.leaveReview }
        rule.runOnIdle { active.value = false }
        rule.waitUntil(5_000) { !editor.resumed }
        rule.runOnIdle {
            assertNull(editor.time); assertNull(editor.environment)
            assertEquals("", editor.value); assertEquals("", editor.name)
            assertFalse(editor.leaveReview); assertFalse(editor.canPreview)
            assertFalse(editor.busy); assertEquals(0, writes)
        }
        rule.onAllNodesWithText(text(R.string.host_settings_discard)).assertCountEquals(0)
        rule.runOnIdle { active.value = true }
        rule.waitUntil(5_000) { editor.resumed && editor.time != null && !editor.busy }
        rule.runOnIdle {
            assertEquals("UTC", editor.value)
            assertEquals(0, httpsNavigations); assertEquals(0, backNavigations)
        }
    }
    @Test fun hidingCategoryCancelsPendingReadAndReturnStartsFreshRead() {
        show()
        val gate = CompletableDeferred<Unit>()
        rule.runOnIdle { readGate = gate; editor.load() }
        rule.waitUntil(5_000) { editor.busy && editor.time == null }
        rule.runOnIdle { active.value = false }
        rule.waitUntil(5_000) { readCancelled && !editor.resumed && !editor.busy }
        rule.runOnIdle { assertNull(editor.time); assertFalse(editor.canPreview); readGate = null; active.value = true }
        rule.waitUntil(5_000) { editor.resumed && editor.time != null && !editor.busy }
        rule.runOnIdle { assertEquals("UTC", editor.value); assertEquals(0, writes) }
    }
    @Test fun bottomBarConfirmsBeforeReturningToSettingsRoot() = verifyNavigation(360, R.string.nav_more, Routes.MORE)
    @Test fun railConfirmsBeforeOpeningHome() = verifyNavigation(800, R.string.nav_home, Routes.HOME)
    @Test fun drawerConfirmsBeforeOpeningCatalog() = verifyNavigation(1240, R.string.nav_manage, Routes.MANAGE)

    private fun verifyNavigation(width: Int, destination: Int, target: String) {
        show(shellWidth = width)
        rule.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("Asia/Tokyo")
        val action = rule.onNodeWithText(text(destination))
        fun select() {
            rule.waitUntil(5_000) { rule.activity.window.decorView.hasWindowFocus() }
            rule.runOnIdle { assertTrue(editor.dirty); assertFalse(editor.busy) }
            action.assertIsDisplayed().performClick()
            rule.waitUntil(5_000) { editor.leaveReview }
        }
        select()
        button(R.string.common_cancel).performClick()
        rule.runOnIdle {
            assertEquals(Routes.MORE_HOST_SETTINGS, navigator.route)
            assertEquals("Asia/Tokyo", editor.value)
        }
        select()
        rule.onNode(hasText(text(R.string.host_settings_discard)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle {
            assertEquals(target, navigator.route)
            assertEquals(0, writes)
            assertFalse(editor.dirty)
        }
    }

    @Test fun resizingPreservesTheDraftAndStillReviewsSystemBack() {
        show(reviewExit = true)
        val field = rule.onNode(hasSetTextAction())
        field.performScrollTo().performTextReplacement("Asia/Tokyo")
        for (wide in listOf(false, true, false)) {
            rule.runOnIdle { expanded.value = wide }
            field.performScrollTo().assert(hasText("Asia/Tokyo"))
            rule.runOnIdle { assertTrue(editor.dirty); assertEquals(0, writes) }
        }
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        button(R.string.common_cancel).performClick()
        rule.runOnIdle {
            assertEquals("Asia/Tokyo", editor.value)
            assertEquals(0, backNavigations)
            assertEquals(0, writes)
        }
    }

    @Test fun sessionExitReviewsUnsavedSettingsOnce() {
        show(reviewExit = true)
        fun confirm(id: Int) = rule.onNode(hasText(text(id)) and hasClickAction() and hasAnyAncestor(isDialog()))
        button(R.string.more_switch_login).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(1, switches) }
        rule.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("Asia/Tokyo")
        button(R.string.more_switch_login).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.more_switch_discard)).assertExists()
        confirm(R.string.common_cancel).performClick()
        rule.runOnIdle {
            assertEquals(1, switches)
            assertEquals("Asia/Tokyo", editor.value)
        }
        button(R.string.more_sign_out).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.more_sign_out_discard)).assertExists()
        val submit = confirm(R.string.more_sign_out).fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.runOnIdle {
            submit()
            submit()
            assertEquals(1, signOuts)
            assertEquals(0, writes)
        }
    }

    @Test fun categoryChangeWaitsForConfirmationAndReleasesTheHiddenEditor() {
        show(pane = true)
        val visited = mutableListOf<String>()
        rule.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("Asia/Tokyo")
        rule.runOnIdle { categories.changeCategory { visited.add("appearance") } }
        button(R.string.common_cancel).performClick()
        rule.runOnIdle {
            assertTrue(visited.isEmpty())
            assertEquals("Asia/Tokyo", editor.value)
            categories.changeCategory { visited.add("about"); active.value = false }
        }
        rule.onNode(hasText(text(R.string.host_settings_discard)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle {
            assertFalse(editor.dirty)
            assertEquals(0, writes)
            categories.changeCategory { visited.add("help") }
            assertEquals(listOf("about", "help"), visited)
        }
    }

    @Test fun paneSystemBackReviewsDraftWithoutShowingAnotherBackButton() {
        show(pane = true)
        rule.onNodeWithContentDescription(text(R.string.common_back)).assertDoesNotExist()
        rule.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("Asia/Tokyo")
        fun back() = rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        back()
        button(R.string.common_cancel).performClick()
        rule.runOnIdle {
            assertEquals("Asia/Tokyo", editor.value)
            assertEquals(0, backNavigations)
            assertEquals(0, outerBacks)
        }
        back()
        rule.onNode(hasText(text(R.string.host_settings_discard)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle {
            assertFalse(editor.dirty)
            assertEquals(1, backNavigations)
            assertEquals(0, outerBacks)
            assertEquals(0, writes)
            active.value = false
        }
        back()
        rule.runOnIdle {
            assertEquals(1, outerBacks)
            assertEquals(1, backNavigations)
        }
    }

    @Test fun discardConfirmationKeepsTheRequestedHttpsDestination() {
        show()
        rule.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("Asia/Tokyo")
        button(R.string.server_https_title).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.leaveReview }
        button(R.string.common_cancel).performClick()
        rule.runOnIdle {
            assertEquals("Asia/Tokyo", editor.value)
            assertEquals(0, backNavigations); assertEquals(0, httpsNavigations)
        }
        button(R.string.server_https_title).performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.host_settings_discard)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle {
            assertEquals(1, httpsNavigations); assertEquals(0, backNavigations)
            assertFalse(editor.dirty); assertEquals(0, writes)
        }
    }
    @Test fun cancelledRefreshClearsOldFactsAndRefreshCanRecover() {
        show()
        rule.runOnIdle { cancelRead = true }
        button(R.string.common_refresh).performScrollTo().performClick()
        rule.waitUntil(5_000) { !editor.busy && editor.error != null }
        rule.onNodeWithText(text(R.string.error_connectivity)).assertIsDisplayed()
        acknowledge()
        rule.runOnIdle { assertNull(editor.time); assertFalse(editor.canPreview); cancelRead = false }
        button(R.string.common_refresh).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.time != null && !editor.busy }
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun unresolvedIdentityCanBeCheckedFromTimeSettings() {
        show(pendingIdentity = true)
        rule.onNodeWithText("host/identity").performScrollTo().assertIsDisplayed()
        button(R.string.host_settings_query).performScrollTo().assertIsEnabled()
        button(R.string.host_settings_rollback).assertDoesNotExist()
    }

    @Test fun cancelledApplyProvidesOriginalQueryAndDoesNotResubmit() {
        show()
        rule.onNode(hasSetTextAction()).performScrollTo().performTextReplacement("Asia/Tokyo")
        button(R.string.host_settings_preview).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.plan != null }
        button(R.string.host_settings_apply).assertIsDisplayed().performClick()
        rule.waitUntil(5_000) { !editor.busy && editor.error != null }
        rule.onNodeWithText(text(R.string.host_settings_unknown)).assertIsDisplayed()
        rule.onNodeWithText("private detail", substring = true).assertDoesNotExist()
        acknowledge()
        button(R.string.host_settings_preview).performScrollTo().assertIsNotEnabled()
        rule.onNodeWithText(plan.id).performScrollTo().assertIsDisplayed()
        button(R.string.host_settings_query).performScrollTo().performClick()
        rule.waitUntil(5_000) { queries == 1 && !editor.busy }
        rule.runOnIdle { assertEquals(1, writes); assertFalse(editor.references.single().unresolved) }
        rule.onNodeWithText(text(R.string.host_settings_updated)).performScrollTo().assertIsDisplayed()
        button(R.string.host_settings_rollback).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.host_settings_rollback_note)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, writes) }
    }
}
