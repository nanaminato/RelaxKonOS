package app.relaxkonos.mobile.ui.manage.monitor

import app.relaxkonos.mobile.ui.common.verifySearchAccessibility
import android.graphics.Bitmap
import android.text.format.Formatter
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.graphics.toArgb
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.lifecycle.ViewModelStore
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.SystemRepository
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class MonitorFeedbackFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var inputMode: androidx.compose.ui.input.InputModeManager
    private lateinit var model: MonitorViewModel
    private lateinit var session: AuthSession
    private var failed = true
    private var denied = false
    private var reads = 0
    private var connections = 0
    private var info = PerformanceInfo(CpuInfo("review-cpu", 1, 2, null, null, null, null, null, null),
        MemoryInfo(1024, null), emptyList(), emptyList(), emptyList(),
        PerformanceCapabilities(false, false, false, false, false, false, false, false))
    private var sample = PerformanceSnapshot(1, "2026-10-01T00:00:00Z",
        CpuRealtimeMetrics(25.0, null, null, null, null, emptyList(), null, null, null, null),
        MemoryRealtimeMetrics(1024, 256, 768, null, null, null, null),
        emptyList(), emptyList(), emptyList(), 100, PerformanceHealth(false, null, null))
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    private fun login() = runBlocking {
        session.login(ServerConnectionIdentityRules.direct("https://monitor-review.invalid"), "review", "test".toCharArray()) {}
    }
    private lateinit var emitSample: (PerformanceSnapshot) -> Unit
    private val compact = androidx.compose.runtime.mutableStateOf(false)
    private lateinit var restoration: androidx.compose.ui.test.junit4.StateRestorationTester
    private fun show(live: Boolean = false, streamSamples: Boolean = false, wide: Boolean = false, metrics: Boolean = true, onBack: (() -> Unit)? = null) {
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", if (metrics) setOf(ServerCapabilities.METRICS) else emptySet()),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun performanceInfo(serverUrl: String, accessToken: String) = ApiResult.Success(info)
            override suspend fun networkAddresses(serverUrl: String, accessToken: String) = ApiResult.Success(emptyList<NetworkAddress>())
            override suspend fun performanceHistory(serverUrl: String, accessToken: String) = ApiResult.Success(emptyList<PerformanceSnapshot>())
            override suspend fun performanceSnapshot(serverUrl: String, accessToken: String): ApiResult<PerformanceSnapshot> {
                reads++
                if (denied) return ApiResult.Problem(403, "forbidden", null)
                if (failed) error("private metrics provider detail")
                return ApiResult.Success(sample)
            }
        }
        session = AuthSession(gateway); login()
        rule.runOnUiThread {
            model = MonitorViewModel(session, SystemRepository(gateway, session), PerformanceConnectionFactory { _, _, emit, _ ->
                emitSample = emit
                connections++
                object : PerformanceConnection {
                    override suspend fun connect() { if (!live) error("isolated offline transport") }
                    private var stream: kotlinx.coroutines.Job? = null
                    override suspend fun subscribe() {
                        if (streamSamples) stream = model.viewModelScope.launch {
                            var sequence = sample.sequence
                            while (true) {
                                emit(sample.copy(sequence = ++sequence))
                                delay(1_000)
                            }
                        }
                    }
                    override suspend fun disconnect() { stream?.cancel() }
                }
            })
            store.put("monitor", model)
        }
        restoration = androidx.compose.ui.test.junit4.StateRestorationTester(rule)
        restoration.setContent { MaterialTheme {
            inputMode = androidx.compose.ui.platform.LocalInputModeManager.current
            val density = LocalDensity.current
            val layoutDensity = if (wide) Density(1f, 1f) else Density(density.density, 1.6f)
            CompositionLocalProvider(LocalDensity provides layoutDensity) {
                Box(Modifier.safeDrawingPadding().requiredSize(if (wide && !compact.value) 960.dp else 360.dp, 640.dp)) {
                    if (onBack != null) BackHandler { onBack() }
                    MonitorContent(model, onBack)
                }
            }
        } }
        rule.runOnIdle { model.observe() }
    }
    @After fun cleanup() { rule.runOnUiThread { store.clear() } }
    private fun screenshot(name: String) {
        rule.waitForIdle()
        File(context.getExternalFilesDir(null), name).outputStream().use {
            InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot().compress(Bitmap.CompressFormat.PNG, 100, it)
        }
    }
    @Test fun trendSkipsSamplerErrorsAndPairsSimultaneousReadingsBySequence() {
        val read = text(R.string.monitor_read)
        val write = text(R.string.monitor_write)
        val samples = listOf(sample.copy(health = sample.health.copy(error = "failed")),
            sample.copy(sequence = 2), sample.copy(sequence = 3))
        rule.setContent {
            MaterialTheme {
                TrendChart(samples, { if (it.sequence == 1L) 999999.0 else it.sequence * 1024.0 },
                    { if (it.sequence == 2L) null else 128.0 }, read, write, true)
            }
        }
        rule.onNodeWithContentDescription(context.getString(R.string.monitor_trend_description, 2)).assertIsDisplayed()
        fun rate(bytes: Long) = context.getString(R.string.monitor_rate, Formatter.formatFileSize(context, bytes))
        rule.onNodeWithText(context.getString(R.string.monitor_trend_peak, read, rate(3072))).performClick()
        rule.onNodeWithText("$write · " + rate(128)).assertIsDisplayed()
    }

    @Test fun switchingPeaksShowsTheOtherSeriesAtTheSelectedSecond() {
        val read = text(R.string.monitor_read)
        val write = text(R.string.monitor_write)
        val later = sample.copy(sequence = 2, timestamp = "2026-10-01T00:00:01Z")
        val samples = androidx.compose.runtime.mutableStateOf(listOf(sample, later))
        rule.setContent {
            MaterialTheme {
                TrendChart(samples.value, { if (it == sample) 4096.0 else 512.0 },
                    { if (it == sample) 128.0 else 8192.0 }, read, write, true)
            }
        }
        fun rate(bytes: Long) = context.getString(R.string.monitor_rate, Formatter.formatFileSize(context, bytes))
        fun time(snapshot: PerformanceSnapshot) = context.getString(R.string.monitor_sample_time,
            java.text.DateFormat.getTimeInstance(java.text.DateFormat.MEDIUM)
                .format(java.util.Date(IsoInstant.requireEpochMillis(snapshot.timestamp))))
        val first = rule.onNodeWithText(context.getString(R.string.monitor_trend_peak, read, rate(4096)))
        first.performClick().assertIsOn()
        rule.onNodeWithText(time(sample)).assertIsDisplayed()
        rule.onNodeWithText("$write · " + rate(128)).assertIsDisplayed()
        val second = rule.onNodeWithText(context.getString(R.string.monitor_trend_peak, write, rate(8192)))
        second.performClick().assertIsOn()
        first.assertIsOff()
        rule.onNodeWithText(time(later)).assertIsDisplayed()
        rule.onNodeWithText("$read · " + rate(512)).assertIsDisplayed()
        rule.runOnIdle { samples.value = listOf(sample) }
        rule.onNodeWithText(time(later)).assertDoesNotExist()
        rule.onNodeWithText(time(sample)).assertIsDisplayed()
        rule.onNodeWithText("$read · " + rate(4096)).assertIsDisplayed()
    }

    @Test fun verticalDragOverTrendScrollsDetailsWithoutSelectingASample() {
        lateinit var scroll: androidx.compose.foundation.ScrollState
        val read = text(R.string.monitor_read)
        rule.setContent {
            MaterialTheme {
                scroll = rememberScrollState()
                Column(Modifier.verticalScroll(scroll)) {
                    TrendChart(listOf(sample), { 0.0 }, null, read, null, true)
                    Spacer(Modifier.height(1200.dp))
                }
            }
        }
        val chart = rule.onNodeWithContentDescription(context.getString(R.string.monitor_trend_description, 1))
        chart.performTouchInput { swipeUp() }
        rule.runOnIdle { assertTrue(scroll.value > 0) }
        rule.onNodeWithText("$read · ", substring = true).assertDoesNotExist()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun trendKeyboardAndAccessibilityShareTheCursor() {
        val last = sample.copy(sequence = 2, timestamp = "2026-10-01T00:00:30Z")
        rule.setContent {
            MaterialTheme {
                TrendChart(listOf(sample, last), { if (it.sequence == 1L) null else 50.0 },
                    { 20.0 }, "CPU", "GPU", false)
            }
        }
        val chart = rule.onNodeWithContentDescription(context.getString(R.string.monitor_trend_description, 2))
        val state = androidx.compose.ui.semantics.SemanticsProperties.StateDescription
        fun actions() = chart.fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.CustomActions]
        fun invoke(label: Int) {
            val action = actions().single { it.label == text(label) }
            rule.runOnIdle { check(action.action()) }
        }
        chart.performSemanticsAction(androidx.compose.ui.semantics.SemanticsActions.RequestFocus)
        chart.performKeyInput { pressKey(Key.DirectionLeft) }
        val latest = chart.fetchSemanticsNode().config[state]
        check("CPU" in latest && "GPU" in latest && "50" in latest)
        check(actions().none { it.label == text(R.string.monitor_next_sample) })
        invoke(R.string.monitor_previous_sample)
        check(text(R.string.monitor_no_reading) in chart.fetchSemanticsNode().config[state])
        invoke(R.string.monitor_next_sample)
        check(chart.fetchSemanticsNode().config[state] == latest)
        invoke(R.string.monitor_clear_sample)
        check(!chart.fetchSemanticsNode().config.contains(state))
        chart.performKeyInput { pressKey(Key.DirectionRight) }
        check(text(R.string.monitor_no_reading) in chart.fetchSemanticsNode().config[state])
        chart.performKeyInput { pressKey(Key.MoveEnd) }
        check(chart.fetchSemanticsNode().config[state] == latest)
        chart.performKeyInput { pressKey(Key.MoveHome) }
        check(text(R.string.monitor_no_reading) in chart.fetchSemanticsNode().config[state])
        chart.performKeyInput { pressKey(Key.Spacebar) }
        check(!chart.fetchSemanticsNode().config.contains(state))
    }

    @Test fun draggingTrendTracksTheSelectedSnapshotAcrossRefreshAndEviction() {
        val gap = sample.copy(sequence = 2, timestamp = "2026-10-01T00:00:30Z")
        val last = sample.copy(sequence = 3, timestamp = "2026-10-01T00:01:00Z")
        val samples = androidx.compose.runtime.mutableStateOf(listOf(sample, gap, last))
        val read = text(R.string.monitor_read)
        val write = text(R.string.monitor_write)
        rule.setContent {
            MaterialTheme {
                TrendChart(samples.value, { when (it.sequence) { 1L -> 0.0; 2L -> null; else -> 512.0 } },
                    { if (it.sequence == 2L) null else 128.0 }, read, write, true)
            }
        }
        val chart = rule.onNodeWithContentDescription(context.getString(R.string.monitor_trend_description, 2))
        val missing = rule.onNodeWithText("$read · " + text(R.string.monitor_no_reading))
        chart.performTouchInput { click(center) }
        missing.assertIsDisplayed()
        chart.performTouchInput { swipe(center, centerLeft) }
        val zero = rule.onNodeWithText("$read · " + context.getString(R.string.monitor_rate, Formatter.formatFileSize(context, 0)))
        zero.assertIsDisplayed()
        rule.onNodeWithText("$write · " + context.getString(R.string.monitor_rate, Formatter.formatFileSize(context, 128))).assertIsDisplayed()
        chart.performTouchInput { click(center) }
        missing.assertIsDisplayed()
        rule.runOnIdle { samples.value = listOf(gap, last, last.copy(sequence = 4, timestamp = "2026-10-01T00:01:01Z")) }
        missing.assertIsDisplayed()
        rule.runOnIdle { samples.value = samples.value.drop(1) }
        missing.assertDoesNotExist()
        chart.performTouchInput { click(centerRight) }
        chart.performTouchInput { click(centerRight) }
        rule.onNodeWithText("$read · ", substring = true).assertDoesNotExist()
    }

    @Test fun rateChartSeparatesZeroFromMissingAndKeepsTheLatestPointInsideThePlot() {
        val read = text(R.string.monitor_read)
        val write = text(R.string.monitor_write)
        val samples = androidx.compose.runtime.mutableStateOf(listOf(sample))
        var primary = 0
        rule.setContent {
            MaterialTheme {
                primary = MaterialTheme.colorScheme.primary.toArgb()
                CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                    Box(Modifier.requiredSize(320.dp, 640.dp)) {
                        TrendChart(samples.value, { 0.0 }, { Double.NaN }, read, write, true)
                    }
                }
            }
        }
        fun rate(bytes: Long) = context.getString(R.string.monitor_rate, Formatter.formatFileSize(context, bytes))
        rule.onNodeWithText(context.getString(R.string.monitor_trend_peak, read, rate(0))).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.monitor_trend_peak, write, text(R.string.monitor_unknown))).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.monitor_trend_scale, rate(1))).assertIsDisplayed()
        val chart = rule.onNodeWithContentDescription(context.getString(R.string.monitor_trend_description, 1))
        val pixels = chart.captureToImage().toPixelMap()
        assertEquals(primary, pixels[pixels.width - 3, pixels.height - 3].toArgb())
        val firstLegend = rule.onNodeWithText(context.getString(R.string.monitor_trend_peak, read, rate(0)))
        rule.onNodeWithText(context.getString(R.string.monitor_trend_peak, write, text(R.string.monitor_unknown))).assertHasNoClickAction()
        firstLegend.performClick().assertIsOn()
        val missing = rule.onNodeWithText("$write · " + text(R.string.monitor_unknown))
        missing.assertIsDisplayed()
        firstLegend.performClick().assertIsOff()
        missing.assertDoesNotExist()
        rule.runOnIdle { samples.value = emptyList() }
        chart.assertDoesNotExist()
        rule.onNodeWithText(text(R.string.monitor_trend_empty)).assertIsDisplayed()
    }

    @Test fun invalidUtilizationDoesNotShowFullBars() {
        failed = false
        sample = sample.copy(cpu = sample.cpu.copy(totalPercent = 125.0),
            memory = sample.memory.copy(usedBytes = 2048))
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNodeWithText(text(R.string.home_label_cpu)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.home_label_memory)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.monitor_unknown)).assertIsDisplayed()
        rule.onAllNodes(SemanticsMatcher.keyIsDefined(androidx.compose.ui.semantics.SemanticsProperties.ProgressBarRangeInfo),
            useUnmergedTree = true).assertCountEquals(0)
    }

    @Test fun liveTransportDoesNotMarkUnhealthySamplesAsLive() {
        failed = false
        show(live = true)
        rule.waitUntil(5_000) { model.state.value.snapshot != null && connections > 0 }
        fun send(sequence: Long, health: PerformanceHealth) {
            rule.runOnIdle {
                emitSample(sample.copy(sequence = sequence, timestamp = "2026-10-01T00:0${sequence}:00Z", health = health))
            }
            rule.waitUntil(5_000) { model.state.value.snapshot?.sequence == sequence }
        }
        fun timestamp(id: Int, value: String) = context.getString(id,
            java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.MEDIUM, java.text.DateFormat.SHORT)
                .format(java.util.Date(IsoInstant.requireEpochMillis(value))))
        send(2, PerformanceHealth(false, sample.timestamp, "private sampler detail"))
        rule.onNodeWithText(text(R.string.monitor_live)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.monitor_connected)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.monitor_sampler_error)).assertIsDisplayed()
        val cpuValue = rule.onNodeWithText(context.getString(R.string.home_value_percent, 25.0))
        cpuValue.assertDoesNotExist()
        rule.onAllNodes(SemanticsMatcher.keyIsDefined(androidx.compose.ui.semantics.SemanticsProperties.ProgressBarRangeInfo),
            useUnmergedTree = true).assertCountEquals(0)
        rule.onNodeWithText("private sampler detail", substring = true).assertDoesNotExist()
        rule.onNodeWithText(timestamp(R.string.monitor_last_success, sample.timestamp)).assertIsDisplayed()
        send(3, PerformanceHealth(true, null, null))
        rule.onNodeWithText(text(R.string.monitor_live)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.monitor_sample_stale)).assertIsDisplayed()
        cpuValue.assertDoesNotExist()
        rule.onNodeWithText(timestamp(R.string.monitor_last_report, "2026-10-01T00:03:00Z")).assertIsDisplayed()
        send(4, PerformanceHealth(false, null, null))
        rule.onNodeWithText(text(R.string.monitor_live)).assertIsDisplayed()
        cpuValue.assertIsDisplayed()
        rule.onNodeWithText(text(R.string.monitor_sample_stale)).assertDoesNotExist()
        rule.onNodeWithText(timestamp(R.string.monitor_sample_time, "2026-10-01T00:04:00Z")).assertIsDisplayed()
    }

    @Test fun lateFrameCannotRewindLiveCpuReadings() {
        failed = false
        show(live = true)
        rule.waitUntil(5_000) { model.state.value.snapshot != null }
        fun send(sequence: Long, timestamp: String, value: Double) = rule.runOnIdle {
            emitSample(sample.copy(sequence = sequence, timestamp = timestamp, cpu = sample.cpu.copy(totalPercent = value)))
        }
        send(2, "2026-10-01T00:00:02Z", 40.0)
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Live }
        send(3, "2026-10-01T08:00:01+08:00", 91.0)
        rule.waitForIdle()
        rule.onNodeWithText(context.getString(R.string.home_value_percent, 40.0)).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.home_value_percent, 91.0)).assertDoesNotExist()
        send(4, "2026-10-01T08:00:04+08:00", 60.0)
        rule.waitUntil(5_000) { model.state.value.snapshot?.sequence == 4L }
        rule.onNodeWithText(context.getString(R.string.home_value_percent, 60.0)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(listOf(1L, 2L, 4L), model.state.value.history.map { it.sequence }) }
    }

    @Test fun unsupportedHostShowsOnlyCapabilityGuidanceAndNeverRetries() {
        show(metrics = false)
        rule.onNodeWithText(text(R.string.error_capability_missing)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_loading)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.manage_monitor_empty)).assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.common_refresh)).assertDoesNotExist()
        rule.runOnIdle { model.retry() }
        rule.runOnIdle {
            assertEquals(0, reads)
            assertEquals(0, connections)
            assertEquals(PerformanceState(), model.state.value)
        }
    }

    @OptIn(androidx.compose.ui.test.ExperimentalTestApi::class)
    @Test fun keyboardRefreshIgnoresModifiersAndKeepsResourceQuery() {
        failed = false
        // Offline fallback reconnects automatically, independently of keyboard input.
        show(live = true, streamSamples = true)
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Live }
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("cpu")
        val before = rule.runOnIdle { connections }
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F5) } }
        rule.runOnIdle { assertEquals(before, connections) }
        field.performKeyInput { pressKey(Key.F5) }
        rule.waitUntil(5_000) { connections == before + 1 && model.state.value.phase == PerformancePhase.Live }
        field.assertTextContains("cpu")
    }

    @Test fun failedSnapshotCanRetryAndOpenDetailsThenReturnAtLargeFont() {
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Failed }
        rule.onNodeWithText("private metrics provider detail", substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_retry)).assertIsDisplayed()
        screenshot("monitor-read-failure.png")
        // Allow success only as the user retries, before automatic polling can consume it.
        rule.onNodeWithText(text(R.string.common_retry)).performSemanticsAction(
            androidx.compose.ui.semantics.SemanticsActions.OnClick
        ) { click ->
            failed = false
            assertTrue(click())
        }
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot && model.state.value.problem == null }
        rule.onNodeWithText(text(R.string.home_label_cpu)).performClick()
        rule.runOnIdle { assertEquals(PerformanceKind.Cpu, model.selected?.kind); assertTrue(reads >= 2) }
        rule.onNode(hasScrollAction()).performScrollToNode(hasText(text(R.string.monitor_details)))
        rule.onNodeWithText(text(R.string.monitor_details)).assertIsDisplayed()
        rule.onNodeWithText("review-cpu").performScrollTo().assertIsDisplayed()
        screenshot("monitor-cpu-details-large-font.png")
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        rule.runOnIdle { assertNull(model.selected) }
        rule.onNodeWithText(text(R.string.home_label_memory)).assertIsDisplayed()
    }
    @Test fun revokedMonitoringClearsDetailsAndKeepsRecoveryVisibleAfterDismissal() {
        failed = false
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNodeWithText(text(R.string.home_label_cpu)).performClick()
        rule.runOnIdle { denied = true }
        rule.waitUntil(8_000) { model.state.value.accessDenied && model.selected == null }
        rule.runOnIdle {
            assertNull(model.state.value.info)
            assertNull(model.state.value.snapshot)
            assertTrue(model.state.value.history.isEmpty())
            model.dismissProblem()
        }
        rule.onNodeWithText(text(R.string.monitor_access_denied)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.home_label_cpu)).assertDoesNotExist()
        rule.runOnIdle { denied = false; model.retry() }
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNodeWithText(text(R.string.home_label_cpu)).assertIsDisplayed()
    }

    @Test fun splitPaneOpensEachResourceAtTheTop() {
        failed = false
        var exits = 0
        show(wide = true, onBack = { exits++ })
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        val cpu = text(R.string.home_label_cpu)
        val memory = text(R.string.home_label_memory)
        rule.onAllNodes(hasScrollAction()).assertCountEquals(2)
        rule.onAllNodes(hasScrollAction())[1].performScrollToNode(hasText(text(R.string.monitor_per_cpu_unavailable)))
        rule.onNodeWithText(text(R.string.monitor_per_cpu_unavailable)).assertIsDisplayed()
        rule.onAllNodesWithText(cpu).assertCountEquals(1)
        rule.onNodeWithText(memory).performClick()
        rule.runOnIdle { assertEquals(PerformanceKind.Memory, model.selected?.kind) }
        rule.onAllNodesWithText(memory).assertCountEquals(2)[1].assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        rule.runOnIdle {
            assertEquals(1, exits)
            assertEquals(PerformanceKind.Memory, model.selected?.kind)
            rule.activity.onBackPressedDispatcher.onBackPressed()
            assertEquals(2, exits)
            assertEquals(PerformanceKind.Memory, model.selected?.kind)
        }
    }

    @Test fun resourceCountTracksLiveMatchesWithoutReplacingTheQuery() {
        failed = false
        val volume = FilesystemUsage("/mnt/archive", 1024, 512, 512, 50.0)
        sample = sample.copy(filesystems = listOf(volume))
        show(live = true)
        rule.waitUntil(5_000) { model.state.value.snapshot != null }
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        val description = androidx.compose.ui.semantics.SemanticsProperties.StateDescription
        fun count(matches: Int, total: Int) = SemanticsMatcher.expectValue(
            description, context.getString(R.string.monitor_match_count, matches, total))
        rule.verifySearchAccessibility("/mnt",
            context.getString(R.string.monitor_match_count, 0, 3),
            context.getString(R.string.monitor_match_count, 1, 3))
        field.performTextInput("/mnt")
        field.assert(count(1, 3))
        rule.runOnIdle {
            emitSample(sample.copy(sequence = 2, timestamp = "2026-10-01T00:00:02Z",
                filesystems = listOf(volume, volume.copy(id = "/mnt/backup"))))
        }
        rule.waitUntil(5_000) { model.state.value.snapshot?.sequence == 2L }
        field.assertTextContains("/mnt").assert(count(2, 4))
        rule.runOnIdle {
            emitSample(sample.copy(sequence = 3, timestamp = "2026-10-01T00:00:03Z", filesystems = emptyList()))
        }
        rule.waitUntil(5_000) { model.state.value.snapshot?.sequence == 3L }
        field.assertTextContains("/mnt").assert(count(0, 2))
        rule.onNodeWithText(text(R.string.manage_search_empty)).assertIsDisplayed()
        field.performTextReplacement("　")
        field.assert(SemanticsMatcher.keyNotDefined(description))
    }

    @Test fun removingAnUnnamedResourceReturnsToTheListWithoutReopeningIt() {
        failed = false
        val device = FilesystemUsage("/mnt/archive", 1024, 512, 512, 50.0)
        sample = sample.copy(filesystems = listOf(device))
        show(live = true)
        rule.waitUntil(5_000) { model.state.value.snapshot != null }
        val tile = rule.onNodeWithText(device.id)
        rule.onNode(hasScrollAction()).performScrollToNode(hasText(device.id))
        tile.performClick()
        rule.runOnIdle {
            assertEquals(device.id, model.selected?.id)
            emitSample(sample.copy(sequence = 2, timestamp = "2026-10-01T00:00:02Z", filesystems = emptyList(),
                health = PerformanceHealth(false, sample.timestamp, "failed")))
        }
        rule.waitUntil(5_000) { model.state.value.snapshot?.sequence == 2L }
        tile.assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(device.id, model.selected?.id)
            emitSample(sample.copy(sequence = 3, timestamp = "2026-10-01T00:00:03Z", filesystems = emptyList()))
        }
        rule.waitUntil(5_000) { model.state.value.snapshot?.sequence == 3L && model.selected == null }
        rule.onNodeWithContentDescription(text(R.string.common_back)).assertDoesNotExist()
        rule.runOnIdle { emitSample(sample.copy(sequence = 4, timestamp = "2026-10-01T00:00:04Z")) }
        rule.waitUntil(5_000) { model.state.value.snapshot?.sequence == 4L }
        rule.onNode(hasScrollAction()).performScrollToNode(hasText(device.id))
        tile.assertIsDisplayed()
        rule.runOnIdle { assertNull(model.selected) }
    }

    @Test fun narrowingWhileFilteringKeepsResultsUntilTheUserChoosesOne() {
        failed = false
        show(wide = true)
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        val memory = text(R.string.home_label_memory)
        val cpu = text(R.string.home_label_cpu)
        rule.onNodeWithText(memory).performClick()
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("cpu")
        rule.runOnIdle { compact.value = true }
        field.assertIsDisplayed().assertTextContains("cpu")
        rule.onNodeWithText(memory).assertDoesNotExist()
        rule.onNodeWithText(cpu).assertIsDisplayed()
        field.performTextReplacement("missing")
        rule.runOnIdle { compact.value = false }
        rule.onNodeWithText(text(R.string.manage_search_empty)).assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performClick()
        rule.onAllNodesWithText(memory).assertCountEquals(2)
        rule.runOnIdle { compact.value = true }
        field.performTextInput("cpu")
        rule.onNodeWithText(cpu).performClick()
        field.assertDoesNotExist()
        val back = rule.onNodeWithContentDescription(text(R.string.common_back))
        back.performClick()
        field.assertTextContains("cpu")
        back.performClick()
        field.assertDoesNotExist()
        rule.onNodeWithText(memory).assertIsDisplayed()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun splitKeyboardKeepsFocusOnResourceList() {
        failed = false
        show(wide = true)
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.runOnIdle { inputMode.requestInputMode(androidx.compose.ui.input.InputMode.Keyboard) }
        val memory = rule.onNode(hasText(text(R.string.home_label_memory)) and hasClickAction())
        memory.performSemanticsAction(androidx.compose.ui.semantics.SemanticsActions.RequestFocus)
        memory.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        rule.onAllNodesWithText(text(R.string.home_label_memory)).assertCountEquals(2)
        memory.assertIsFocused().performKeyInput { pressKey(Key.DirectionUp) }
        rule.onNode(hasText(text(R.string.home_label_cpu)) and hasClickAction()).assertIsFocused()
    }

    @Test fun splitPaneSearchPreviewsMatchesAndRestoresExplicitSelection() {
        failed = false
        show(wide = true)
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        val memory = text(R.string.home_label_memory)
        val cpu = text(R.string.home_label_cpu)
        rule.onNodeWithText(memory).performClick()
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("cpu")
        rule.onAllNodesWithText(cpu).assertCountEquals(2)
        rule.onNodeWithText(memory).assertDoesNotExist()
        field.performTextReplacement("missing")
        rule.onNodeWithText(cpu).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.manage_search_empty)).assertExists()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        field.assertDoesNotExist()
        rule.onAllNodesWithText(memory).assertCountEquals(2)
    }

    @Test fun duplicateResourcesKeepIdentityAcrossFilteringAndDetails() {
        failed = false
        info = info.copy(
            filesystems = listOf(FilesystemInfo("fs1", "Data", "/north"), FilesystemInfo("fs2", "Data", "/south")),
            networks = listOf(NetworkInterfaceInfo("nic1", "Ethernet", null, emptyList()),
                NetworkInterfaceInfo("nic2", "Ethernet", null, emptyList())),
        )
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNode(hasScrollAction()).performScrollToNode(hasText("/south"))
        rule.onNodeWithText("/south").assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("ＤＡＴＡ /south")
        rule.onNodeWithText("/north").assertDoesNotExist()
        rule.onAllNodesWithText("/south").assertCountEquals(1)
        rule.onNodeWithText("/south").performClick()
        rule.runOnIdle { assertEquals("fs2", model.selected?.id) }
        rule.onNodeWithText("/south").assertIsDisplayed()
        rule.onNode(hasScrollAction()).performScrollToNode(hasText(text(R.string.monitor_total)))
        rule.onNodeWithText(text(R.string.monitor_mount)).assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        field.performTextReplacement("ＮＩＣ２")
        rule.onNodeWithText("nic1").assertDoesNotExist()
        rule.onNodeWithText("nic2").performClick()
        rule.runOnIdle { assertEquals("nic2", model.selected?.id) }
        field.assertDoesNotExist()
        rule.onNodeWithText("nic2").assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        field.assertTextContains("ＮＩＣ２")
    }

    @Test fun duplicateMountsUseDeviceIdsInsteadOfAmbiguousPaths() {
        val devices = listOf("a", "b").map { PerformanceResource(PerformanceKind.Filesystem, it, "Data") }
        val labels = resourceIdentities(devices, mapOf("a" to "/data", "b" to "/data"))
        assertEquals(listOf("a", "b"), devices.map { labels[it.key] })
    }

    @Test fun resourceSearchMatchesPathsAndResetsOnLogin() {
        failed = false
        info = info.copy(filesystems = listOf(FilesystemInfo("fs16", "Volume 16", "/data/archive")))
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("volume 16")
        rule.onNodeWithText("/data/archive").assertDoesNotExist()
        rule.onNodeWithText("fs16").assertDoesNotExist()
        field.performTextReplacement("ＶＯＬＵＭＥ　／ＤＡＴＡ ＦＳ１６")
        rule.onNodeWithText("/data/archive").assertIsDisplayed()
        rule.onNodeWithText("fs16").assertIsDisplayed()
        rule.runOnIdle { assertNull(model.selected) }
        field.performTextReplacement("volume  /DATA")
        rule.onNodeWithText("fs16").assertDoesNotExist()
        restoration.emulateSavedInstanceStateRestore()
        rule.onNodeWithText("/data/archive").assertIsDisplayed()
        field.assertTextContains("volume  /DATA")
        rule.onNodeWithText("Volume 16").performScrollTo().performClick()
        rule.runOnIdle { assertEquals("fs16", model.selected?.id) }
        restoration.emulateSavedInstanceStateRestore()
        field.assertDoesNotExist()
        rule.onNodeWithText("Volume 16").assertExists()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        field.assertTextContains("volume  /DATA")
        field.performTextReplacement("missing")
        rule.onNodeWithText(text(R.string.manage_search_empty)).assertExists()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performClick()
        field.performTextInput("fs16")
        rule.onNodeWithText("Volume 16").assertExists()
        rule.runOnIdle { login() }
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot && reads >= 2 }
        field.assertDoesNotExist()
        rule.onNodeWithText(text(R.string.home_label_cpu)).assertExists()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun clearingResourceSearchReturnsToTheBrowsedVolume() {
        failed = false
        info = info.copy(filesystems = (1..24).map { FilesystemInfo("fs$it", "Volume $it", "/data/$it") })
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNode(hasScrollAction()).performScrollToNode(hasText("Volume 16"))
        rule.onNodeWithText("Volume 16").performScrollTo().assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("missing")
        rule.onNodeWithText(text(R.string.manage_search_empty)).assertExists()
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput("fs2")
        field.assertTextContains("fs2")
        field.performImeAction()
        rule.onNodeWithText("Volume 2").assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performClick()
        field.assertIsFocused()
        field.performKeyInput { pressKey(Key.Escape) }
        rule.onNodeWithText("Volume 16").assertIsDisplayed()
        field.assertDoesNotExist()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun searchKeysReachOffscreenResourcesWithoutOpeningDetails() {
        failed = false
        info = info.copy(filesystems = (1..18).map { FilesystemInfo("fs$it", "Volume $it", "/data/$it") })
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.runOnIdle { inputMode.requestInputMode(androidx.compose.ui.input.InputMode.Keyboard) }
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Volume")
        field.performKeyInput { pressKey(Key.DirectionUp) }
        rule.onNodeWithText("Volume 18").assertIsDisplayed().assertIsFocused()
            .performKeyInput { pressKey(Key.DirectionDown) }
        field.assertIsFocused().assertTextContains("Volume").performImeAction()
        rule.onNodeWithText("Volume 1").assertIsDisplayed().assertIsFocused()
            .performKeyInput { pressKey(Key.DirectionUp) }
        field.assertIsFocused().performKeyInput { pressKey(Key.DirectionDown) }
        rule.onNodeWithText("Volume 1").assertIsFocused().performKeyInput { pressKey(Key.DirectionUp) }
        field.performTextReplacement("not-a-volume")
        field.performImeAction()
        field.assertIsFocused()
        rule.runOnIdle { assertEquals(null, model.selected) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardReturnsToFilteredResourceWithoutClosingSearch() {
        failed = false
        info = info.copy(filesystems = (1..8).map { FilesystemInfo("fs$it", "Volume $it", "/data/$it") })
        show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.runOnIdle { inputMode.requestInputMode(androidx.compose.ui.input.InputMode.Keyboard) }
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("Volume")
        val volume = rule.onNodeWithText("Volume 6")
        rule.onNode(hasScrollAction() and hasScrollToIndexAction()).performScrollToNode(hasText("Volume 6"))
        volume.performScrollTo().performSemanticsAction(androidx.compose.ui.semantics.SemanticsActions.RequestFocus)
        volume.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        rule.runOnIdle { assertEquals("fs6", model.selected?.id) }
        field.assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performKeyInput { pressKey(Key.Escape) }
        field.assertTextContains("Volume").assertIsNotFocused()
        volume.assertIsFocused()
        rule.runOnIdle { assertEquals(null, model.selected) }
    }

    @Test fun returningFromDetailsKeepsTheScrolledResourceUntilLoginChanges() {
        failed = false
        info = info.copy(filesystems = (1..18).map { FilesystemInfo("fs$it", "Volume $it", "/data/$it") })
        var exits = 0
        show(onBack = { exits++ })
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        val volume = rule.onNodeWithText("Volume 16")
        rule.onNode(hasScrollAction()).performScrollToNode(hasText("Volume 16"))
        volume.performScrollTo().assertIsDisplayed()
        val before = volume.fetchSemanticsNode().boundsInRoot.top
        volume.performClick()
        rule.runOnIdle { assertEquals("fs16", model.selected?.id) }
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        volume.assertIsDisplayed()
        assertEquals(before, volume.fetchSemanticsNode().boundsInRoot.top, 2f)
        volume.performClick()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        volume.assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(0, exits)
            assertNull(model.selected)
            rule.activity.onBackPressedDispatcher.onBackPressed()
            assertEquals(1, exits)
            login()
        }
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot && reads >= 2 }
        rule.onNodeWithText(text(R.string.home_label_cpu)).assertIsDisplayed()
        volume.assertDoesNotExist()
    }

    @Test fun newLoginClearsSelectionAndLeavingClearsFactsAndRejectsRetry() {
        failed = false; show()
        rule.waitUntil(5_000) { model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNodeWithText(text(R.string.home_label_cpu)).performClick()
        rule.runOnIdle { login() }
        rule.waitUntil(5_000) { model.selected == null && model.state.value.phase == PerformancePhase.Snapshot }
        rule.onNodeWithText(text(R.string.home_label_cpu)).performClick()
        rule.runOnIdle {
            assertEquals(PerformanceKind.Cpu, model.selected?.kind)
            model.stopObserving()
            val beforeReads = reads; val beforeConnections = connections
            model.retry()
            assertEquals(beforeReads, reads); assertEquals(beforeConnections, connections)
            assertEquals(PerformanceState(), model.state.value)
        }
        rule.onNodeWithText(text(R.string.home_label_cpu)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.monitor_details)).assertDoesNotExist()
    }
}
