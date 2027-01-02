package app.relaxkonos.mobile.ui.home

import app.relaxkonos.mobile.core.auth.SessionState
import android.graphics.Bitmap
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.InputModeManager
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.ui.common.mobileApplications
import app.relaxkonos.mobile.ui.nav.Routes
import app.relaxkonos.mobile.ui.nav.MobileNavigator
import app.relaxkonos.mobile.ui.nav.rememberDesktopState
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class HomeFeedbackFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: HomeViewModel
    private lateinit var session: AuthSession
    private val recent = RecentOperationJournal { (session.state.value as? SessionState.Active)?.sessionInstanceId }
    private var failRead = false
    private var cancelRead = false
    private var reads = 0
    private var pendingRead: kotlinx.coroutines.CompletableDeferred<Unit>? = null
    private var sample = PerformanceSnapshot(1, "2026-10-01T00:00:00Z",
        CpuRealtimeMetrics(12.5, null, null, null, null, emptyList(), null, null, null, null),
        MemoryRealtimeMetrics(1024, 256, 768, null, null, null, null),
        emptyList(), emptyList(), emptyList(), 100, PerformanceHealth(false, null, null))
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    private fun percent(value: Double) = context.getString(R.string.home_value_percent, value)
    private fun login() = runBlocking {
        session.login(ServerConnectionIdentityRules.direct("https://home-review.invalid"), "review", "test".toCharArray()) {}
    }
    private var opened: String? = null
    private val applicationsAvailable = androidx.compose.runtime.mutableStateOf(true)
    private lateinit var inputMode: InputModeManager
    private val navigator = MobileNavigator(Routes.HOME)
    private fun show(
        fontScale: Float = 1.6f,
        heightDp: Int = 640,
        restoration: androidx.compose.ui.test.junit4.StateRestorationTester? = null,
    ) {
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.METRICS, ServerCapabilities.FILES, ServerCapabilities.DOCKER, ServerCapabilities.WEB_SERVER, ServerCapabilities.APPLICATION_DEPLOYMENTS, ServerCapabilities.TUNNELS, ServerCapabilities.PROXY, ServerCapabilities.TERMINAL, ServerCapabilities.CERTIFICATES, ServerCapabilities.FIREWALL, ServerCapabilities.GUARDIAN)),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun performanceSnapshot(serverUrl: String, accessToken: String): ApiResult<PerformanceSnapshot> {
                reads++
                pendingRead?.await()
                if (cancelRead) throw CancellationException("isolated cancelled read")
                if (failRead) error("private home metrics detail")
                return ApiResult.Success(sample)
            }
        }
        session = AuthSession(gateway); login()
        rule.runOnUiThread {
            model = HomeViewModel(session, SystemRepository(gateway, session), recent) { "review connection" }
            store.put("home", model)
        }
        val content: @androidx.compose.runtime.Composable () -> Unit = { RelaxKonOSTheme(ColorMode.Light, false) {
            inputMode = LocalInputModeManager.current
            val owner by session.state.collectAsStateWithLifecycle()
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, fontScale)) {
                Box(Modifier.safeDrawingPadding().requiredSize(360.dp, heightDp.dp)) {
                    (owner as? SessionState.Active)?.let { active ->
                        val desktop = rememberDesktopState(active.sessionInstanceId)
                        if (navigator.route == Routes.HOME) desktop.SaveableStateProvider("home-" + active.sessionInstanceId) {
                            HomeContent(model, active, {}, applications = if (!applicationsAvailable.value) emptyList() else mobileApplications(active.capabilities, active.privilegedOperations) { route ->
                                opened = route
                                navigator.push(route)
                            })
                        }
                    }
                }
            }
        } }
        if (restoration == null) rule.setContent(content) else restoration.setContent(content)
    }
    @After fun cleanup() { rule.runOnUiThread { store.clear() } }
    private fun refresh() = rule.onNodeWithContentDescription(text(R.string.common_refresh)).performScrollTo().performClick()
    private fun assertSample(value: Double) = rule.onNodeWithText(percent(value)).performScrollTo().assertIsDisplayed()
    private fun assertMetricLayout(stacked: Boolean) {
        val cpu = rule.onNodeWithText(text(R.string.home_label_cpu)).performScrollTo().fetchSemanticsNode().boundsInRoot
        val memory = rule.onNodeWithText(text(R.string.home_label_memory)).fetchSemanticsNode().boundsInRoot
        if (stacked) {
            org.junit.Assert.assertTrue(memory.top > cpu.bottom && memory.left == cpu.left)
        } else {
            org.junit.Assert.assertTrue(memory.top == cpu.top && memory.left > cpu.right)
        }
    }
    private fun screenshot(name: String) {
        rule.waitForIdle()
        InstrumentationRegistry.getInstrumentation().uiAutomation.waitForIdle(500, 5_000)
        File(context.getExternalFilesDir(null), name).outputStream().use {
            InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot().compress(Bitmap.CompressFormat.PNG, 100, it)
        }
    }
    @Test fun pendingRefreshLabelsPreviousReadingsAndPreventsDuplicateRequests() {
        show()
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val response = kotlinx.coroutines.CompletableDeferred<Unit>()
        rule.runOnIdle {
            pendingRead = response
            sample = sample.copy(sequence = 2, cpu = sample.cpu.copy(totalPercent = 50.0))
        }
        refresh()
        rule.waitUntil(5_000) { reads == 2 && model.loading }
        val status = rule.onNodeWithText(text(R.string.home_metrics_refreshing))
        status.performScrollTo().assertIsDisplayed()
        assertSample(12.5)
        rule.onNodeWithContentDescription(text(R.string.common_refresh)).assertIsNotEnabled()
        screenshot("home-refreshing-large-font.png")
        rule.runOnIdle { model.refresh(); response.complete(Unit) }
        rule.waitUntil(5_000) { !model.loading && model.snapshot?.cpuPercent == 50.0 }
        rule.runOnIdle { check(reads == 2) }
        status.assertDoesNotExist()
        rule.onNodeWithText(percent(12.5)).assertDoesNotExist()
        assertSample(50.0)
        rule.onNodeWithContentDescription(text(R.string.common_refresh)).assertIsEnabled()
    }
    @Test fun failedRefreshClearsOldMetricsAndRetryRestoresVisibleReadings() {
        show(); rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        assertSample(12.5)
        rule.runOnIdle { failRead = true }; refresh()
        rule.waitUntil(5_000) { model.message != null && !model.loading }
        rule.runOnIdle { assertNull(model.snapshot) }
        rule.onNodeWithText("private home metrics detail", substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_retry)).assertIsDisplayed()
        rule.runOnIdle { failRead = false }
        rule.onNodeWithText(text(R.string.common_retry)).performClick()
        rule.waitUntil(5_000) { reads == 3 && model.message == null && !model.loading }
        rule.onNodeWithText(text(R.string.common_retry)).assertDoesNotExist()
        assertSample(12.5); screenshot("home-retry-large-font.png")
    }
    private fun recentAction(label: Int) = rule.onNode(SemanticsMatcher("Recent operation: " + text(label)) {
        it.config.getOrNull(SemanticsActions.OnClick)?.label == text(label)
    })

    @OptIn(ExperimentalTestApi::class)
    @Test fun longRecentTargetExpandsLocallyAndDoesNotCarryOverToAnotherLogin() {
        show(fontScale = 1.8f)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val path = "/workspace/" + "archive/".repeat(18) + "invoice.pdf"
        fun record(target: String) = rule.runOnIdle {
            val owner = (session.state.value as SessionState.Active).sessionInstanceId
            recent.record(owner, RecentOperationKind.Upload, target, 1700000000000L)
        }
        val expand = recentAction(R.string.common_expand)
        val collapse = recentAction(R.string.common_collapse)
        record("short.pdf")
        rule.onNodeWithText("short.pdf").performScrollTo().assertIsDisplayed().assertHasNoClickAction()
        expand.assertDoesNotExist()
        record(path)
        val target = rule.onNodeWithText(path)
        val compactHeight = target.fetchSemanticsNode().size.height
        expand.performScrollTo().performClick()
        collapse.performScrollTo().assertIsDisplayed()
        assertTrue(target.fetchSemanticsNode().size.height > compactHeight)
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        collapse.performSemanticsAction(SemanticsActions.RequestFocus)
        collapse.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        expand.assertIsFocused()
        assertEquals(compactHeight, target.fetchSemanticsNode().size.height)
        expand.performScrollTo().performClick()
        rule.runOnIdle { assertEquals(1, reads); login() }
        rule.waitUntil(5_000) { reads == 2 && !model.loading }
        target.assertDoesNotExist()
        record(path)
        expand.performScrollTo().assertIsDisplayed()
        collapse.assertDoesNotExist()
    }

    @Test fun expandedRecentTargetFollowsTheRecordAcrossInsertionAndRestoration() {
        val restoration = androidx.compose.ui.test.junit4.StateRestorationTester(rule)
        show(restoration = restoration)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val path = "/workspace/" + "archive/".repeat(14) + "invoice.pdf"
        val owner = (session.state.value as SessionState.Active).sessionInstanceId
        fun upload() = rule.runOnIdle { recent.record(owner, RecentOperationKind.Upload, path, 1700000000000L) }
        upload()
        val targets = rule.onAllNodesWithText(path)
        val compact = targets[0].fetchSemanticsNode().size.height
        recentAction(R.string.common_expand).performScrollTo().performClick()
        upload()
        fun checkRows() {
            targets.assertCountEquals(2)
            assertEquals(compact, targets[0].fetchSemanticsNode().size.height)
            assertTrue(targets[1].fetchSemanticsNode().size.height > compact)
        }
        checkRows()
        restoration.emulateSavedInstanceStateRestore()
        checkRows()
        recentAction(R.string.common_collapse).performScrollTo().performClick()
        assertEquals(compact, targets[1].fetchSemanticsNode().size.height)
    }

    @Test fun sameAccountNewLoginHidesPreviousTargetsAndRejectsLateCompletion() {
        show()
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val previous = (session.state.value as SessionState.Active).sessionInstanceId
        rule.runOnIdle { recent.record(previous, RecentOperationKind.Upload, "previous.txt") }
        rule.onNodeWithText("previous.txt").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { login() }
        rule.waitUntil(5_000) { reads == 2 && !model.loading }
        rule.onNodeWithText("previous.txt").assertDoesNotExist()
        val current = (session.state.value as SessionState.Active).sessionInstanceId
        rule.runOnIdle {
            recent.record(current, RecentOperationKind.Rename, "current.txt")
            recent.record(previous, RecentOperationKind.Download, "late.txt")
        }
        rule.onNodeWithText("late.txt").assertDoesNotExist()
        rule.onNodeWithText("current.txt").performScrollTo().assertIsDisplayed()
    }
    @Test fun sameAddressNewLoginAutomaticallyLoadsNewMetricsWithoutManualRefresh() {
        show(); rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        assertSample(12.5)
        rule.runOnIdle { sample = sample.copy(sequence = 2, cpu = sample.cpu.copy(totalPercent = 50.0)); login() }
        rule.waitUntil(5_000) { reads == 2 && model.snapshot?.cpuPercent == 50.0 && !model.loading }
        rule.onNodeWithText(percent(12.5)).assertDoesNotExist(); assertSample(50.0)
    }
    @Test fun cancelledReadLeavesRefreshReachableAndCanRecover() {
        cancelRead = true; show()
        rule.waitUntil(5_000) { reads == 1 && !model.loading }
        rule.runOnIdle { assertNull(model.snapshot); assertNull(model.message); cancelRead = false }
        rule.onNodeWithContentDescription(text(R.string.common_refresh)).performScrollTo().assertIsEnabled()
        refresh(); rule.waitUntil(5_000) { reads == 2 && model.snapshot != null && !model.loading }
        assertSample(12.5)
    }
    @Test fun earlierSnapshotKeepsTheReadingUntilANewerSampleArrives() {
        show(2f, heightDp = 320)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        rule.runOnIdle {
            sample = sample.copy(sequence = 2, timestamp = "2026-10-01T07:59:59+08:00",
                cpu = sample.cpu.copy(totalPercent = 88.0))
        }
        refresh()
        rule.waitUntil(5_000) { reads == 2 && !model.loading }
        rule.onNodeWithText(text(R.string.home_metrics_older)).performScrollTo().assertIsDisplayed()
        assertSample(12.5)
        rule.onNodeWithText(percent(88.0)).assertDoesNotExist()
        rule.runOnIdle { sample = sample.copy(sequence = 0, timestamp = "2026-10-01T08:00:01+08:00") }
        refresh()
        rule.waitUntil(5_000) { reads == 3 && !model.loading }
        assertSample(88.0)
        rule.onNodeWithText(text(R.string.home_metrics_older)).assertDoesNotExist()
    }

    private fun usageValues() = rule.onAllNodes(SemanticsMatcher.keyIsDefined(SemanticsProperties.ProgressBarRangeInfo))
        .fetchSemanticsNodes().map { it.config[SemanticsProperties.ProgressBarRangeInfo].current }

    @Test fun longDiskListCollapsesAtTheEndAndRevealsFirstDisk() {
        sample = sample.copy(filesystems = List(12) { FilesystemUsage("/data/$it", 1024, 0, 1024, 0.0) })
        show(1.6f, heightDp = 320)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val all = rule.onNodeWithText(context.getString(R.string.home_disks_all, 12))
        all.performScrollTo().performClick()
        val last = rule.onNodeWithText("/data/11 · ", substring = true)
        val collapse = rule.onNodeWithText(text(R.string.home_disks_first))
        collapse.performScrollTo().assertIsDisplayed()
        last.assertIsDisplayed()
        assertTrue(last.fetchSemanticsNode().boundsInRoot.bottom <= collapse.fetchSemanticsNode().boundsInRoot.top)
        collapse.performClick()
        last.assertDoesNotExist()
        rule.onNodeWithText("/data/0 · ", substring = true).assertIsDisplayed()
        all.assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, reads) }
    }

    @Test fun diskSummaryExpandsWithoutRefetchingAndTracksCurrentSample() {
        val first = FilesystemUsage("/data", 1024, 512, 512, 50.0)
        sample = sample.copy(filesystems = listOf(first, FilesystemUsage("/backup", 0, 0, 0, 0.0)))
        show(2f, heightDp = 420)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val all = context.getString(R.string.home_disks_all, 2)
        assertEquals(listOf(0.125f, 0.25f, 0.5f), usageValues())
        val backup = "/backup · " + text(R.string.home_metric_unavailable)
        rule.onNodeWithText(backup).assertDoesNotExist()
        rule.onNodeWithText(all).performScrollTo().performClick()
        rule.onNodeWithText(backup).performScrollTo().assertIsDisplayed()
        assertEquals(listOf(0.125f, 0.25f, 0.5f), usageValues())
        rule.onNodeWithText(text(R.string.home_disks_first)).performScrollTo().performClick()
        rule.onNodeWithText(backup).assertDoesNotExist()
        rule.onNodeWithText(all).performScrollTo().performClick()
        rule.runOnIdle {
            check(reads == 1)
            sample = sample.copy(sequence = 2, filesystems = listOf(first))
        }
        refresh()
        rule.waitUntil(5_000) { reads == 2 && !model.loading }
        rule.onNodeWithText(backup).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.home_disks_first)).assertDoesNotExist()
        rule.onNodeWithText(all).assertDoesNotExist()
        rule.onNodeWithText("/data · ", substring = true).performScrollTo().assertIsDisplayed()
    }

    @Test fun missingCapacityAndStaleTimeAreNotPresentedAsZeroReadings() {
        sample = sample.copy(
            memory = sample.memory.copy(totalBytes = 0, usedBytes = 0),
            filesystems = listOf(FilesystemUsage("/data", 0, 0, 0, 0.0)),
            health = PerformanceHealth(true, null, null),
        )
        show(2f)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        assertMetricLayout(stacked = true)
        assertTrue(usageValues().isEmpty())
        val unavailable = text(R.string.home_metric_unavailable)
        rule.onNodeWithText(text(R.string.monitor_sample_stale)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(percent(12.5)).assertDoesNotExist()
        rule.onAllNodesWithText(unavailable).assertCountEquals(2)
        rule.onNodeWithText("/data · $unavailable").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(percent(0.0)).assertDoesNotExist()
        rule.runOnIdle {
            sample = sample.copy(sequence = 2,
                health = PerformanceHealth(false, null, null))
        }
        refresh()
        rule.waitUntil(5_000) { reads == 2 && !model.loading }
        assertSample(12.5)
        rule.onNodeWithText(unavailable).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("/data · $unavailable").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(percent(0.0)).assertDoesNotExist()
        rule.runOnIdle { sample = sample.copy(sequence = 3, memory = sample.memory.copy(totalBytes = 1024)) }
        refresh()
        rule.waitUntil(5_000) { reads == 3 && !model.loading }
        assertSample(0.0)
        assertEquals(listOf(0.125f, 0f), usageValues())
        rule.onNodeWithText(text(R.string.monitor_sample_stale)).assertDoesNotExist()
    }

    @Test fun samplerFailureHidesAllDynamicValuesUntilHealthyAtTheSameTimestamp() {
        val healthy = sample.copy(filesystems = listOf(FilesystemUsage("/data", 1024, 512, 512, 50.0)))
        sample = healthy.copy(health = PerformanceHealth(false, "2026-09-30T23:59:00Z", "private sampler detail"))
        show()
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        rule.onNodeWithText(text(R.string.monitor_sampler_error)).performScrollTo().assertIsDisplayed()
        val last = java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT)
            .format(java.util.Date(requireNotNull(sample.lastSampleMillis)))
        rule.onNodeWithText(context.getString(R.string.monitor_last_success, last)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("private sampler detail", substring = true).assertDoesNotExist()
        rule.onNodeWithText(percent(12.5)).assertDoesNotExist()
        rule.onNodeWithText(percent(25.0)).assertDoesNotExist()
        val disk = rule.onNodeWithText("/data · " + text(R.string.home_metric_unavailable))
        disk.performScrollTo().assertIsDisplayed()
        rule.runOnIdle { sample = healthy }
        refresh()
        rule.waitUntil(5_000) { reads == 2 && !model.loading }
        rule.onNodeWithText(text(R.string.monitor_sampler_error)).assertDoesNotExist()
        disk.assertDoesNotExist()
        assertSample(12.5)
        assertSample(25.0)
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardReturnWaitsForApplicationsAndRespectsNewHomeFocus() {
        show(1f, heightDp = 320)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val tile = rule.onNodeWithText(text(R.string.docker_title))
        val header = rule.onNodeWithContentDescription(text(R.string.desktop_switch_server))
        rule.runOnIdle { inputMode.requestInputMode(InputMode.Keyboard) }
        fun visitDocker() {
            tile.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
            tile.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
            tile.assertDoesNotExist()
            rule.runOnIdle {
                assertEquals(Routes.MANAGE_DOCKER, navigator.route)
                applicationsAvailable.value = false
                check(navigator.pop())
            }
            header.assertExists()
            tile.assertDoesNotExist()
        }
        visitDocker()
        rule.runOnIdle { applicationsAvailable.value = true }
        tile.assertIsFocused().assertIsDisplayed()
        visitDocker()
        header.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
        header.assertIsFocused()
        rule.runOnIdle { applicationsAvailable.value = true }
        header.assertIsFocused().assertIsDisplayed()
        tile.assertIsNotFocused()
        rule.runOnIdle { assertEquals(Routes.HOME, navigator.route) }
    }

    @Test fun returningToHomeRestoresPositionAndRefreshesOnlyForCurrentLogin() {
        show(2f, heightDp = 320)
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        val header = rule.onNodeWithContentDescription(text(R.string.desktop_switch_server))
        val tile = rule.onNodeWithText(text(R.string.docker_title))
        tile.performScrollTo().assertIsDisplayed()
        header.assertIsNotDisplayed()
        val before = tile.fetchSemanticsNode().boundsInRoot.top
        tile.performClick()
        tile.assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(Routes.MANAGE_DOCKER, navigator.route)
            sample = sample.copy(sequence = 2, cpu = sample.cpu.copy(totalPercent = 50.0))
            assertEquals(true, navigator.pop())
        }
        rule.waitUntil(5_000) { reads == 2 && !model.loading }
        tile.assertIsDisplayed()
        assertEquals(before, tile.fetchSemanticsNode().boundsInRoot.top, 2f)
        rule.onNodeWithText(percent(50.0)).assertExists()
        rule.runOnIdle { navigator.select(Routes.MANAGE) }
        tile.assertDoesNotExist()
        rule.runOnIdle { navigator.select(Routes.HOME) }
        tile.assertIsDisplayed()
        header.assertIsNotDisplayed()
        rule.runOnIdle { login() }
        rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        header.assertIsDisplayed()
    }

    @Test fun desktopRendersRealMetricsAndOpensDocker() {
        show(1f); rule.waitUntil(5_000) { model.snapshot != null && !model.loading }
        assertMetricLayout(stacked = false)
        rule.onNodeWithText(text(R.string.docker_title)).performScrollTo().assertIsDisplayed()
        screenshot("application-desktop-home.png")
        rule.onNodeWithText(text(R.string.docker_title)).performClick()
        rule.runOnIdle { assertEquals(Routes.MANAGE_DOCKER, opened) }
    }

}
