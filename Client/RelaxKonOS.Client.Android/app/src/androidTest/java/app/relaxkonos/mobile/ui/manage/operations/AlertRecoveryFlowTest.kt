package app.relaxkonos.mobile.ui.manage.operations

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import org.junit.*
import org.junit.Assert.*

class AlertRecoveryFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private lateinit var browser: EventAlertBrowser
    private var failPage = false
    private var paged = false
    private var emptyAlerts = false
    private val cursors = mutableListOf<String?>()
    private var failDetail = false
    private var writes = 0
    private var current = OperationalAlert(1, "review-alert", "deployment.operation_failed", "error", "open", "deployment.failed",
        1, 1, "applicationDeployment", "review-application", null, 0, "review-event", null, null, null)
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    @After fun cleanup() { rule.runOnUiThread { if (::browser.isInitialized) browser.stop(); scope.cancel() } }
    private val eventQueries = java.util.concurrent.CopyOnWriteArrayList<EventQuery>()
    private fun show() {
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.EVENT_ALERTS), true),
                    AuthTokens("review-access", "review-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            private val snapshot = EventAlertSummary(1, 0, 0, "error", 1)
            override suspend fun operationalEvents(serverUrl: String, accessToken: String, cursor: String?, query: EventQuery): ApiResult<OperationalEventPage> {
                eventQueries += query
                return ApiResult.Success(OperationalEventPage(snapshot, emptyList(), null))
            }
            override suspend fun alerts(serverUrl: String, accessToken: String, cursor: String?, query: AlertQuery): ApiResult<OperationalAlertPage> {
                cursors += cursor
                if (failPage) throw IllegalStateException("private page detail")
                if (emptyAlerts) return ApiResult.Success(OperationalAlertPage(snapshot, emptyList(), null))
                if (paged && cursor == null) return ApiResult.Success(OperationalAlertPage(snapshot, listOf(current), "next"))
                if (paged) return ApiResult.Success(OperationalAlertPage(snapshot, listOf(current.copy(id = "second")), null))
                return ApiResult.Success(OperationalAlertPage(snapshot, listOf(current), null))
            }
            override suspend fun alertDetail(serverUrl: String, accessToken: String, id: String): ApiResult<OperationalAlertDetail> {
                if (failDetail) throw IllegalStateException("private alert detail")
                return ApiResult.Success(OperationalAlertDetail(current, emptyList(), emptyList()))
            }
            override suspend fun mutateAlert(serverUrl: String, accessToken: String, id: String, expectedVersion: Long, action: AlertMutation,
                reason: String?, expiresAt: String?): ApiResult<OperationalAlert> {
                writes++; throw IllegalStateException("private send detail")
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://alert-review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        browser = EventAlertBrowser(EventAlertRepository(gateway, session) { error("Unexpected critical suppression") }, scope)
        rule.setContent { MaterialTheme {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.6f)) {
                Column(Modifier.safeDrawingPadding().requiredSize(360.dp, 640.dp).verticalScroll(rememberScrollState())) {
                    AlertPanelContent(owner, browser) {}
                }
            }
        } }
        rule.waitUntil(5_000) { browser.state.value.active && !browser.state.value.loading }
        rule.waitUntil(5_000) {
            InstrumentationRegistry.getInstrumentation().uiAutomation.rootInActiveWindow?.packageName?.toString() == context.packageName
        }
    }
    @OptIn(ExperimentalTestApi::class)
    @Test fun eventTypeValidatesAndClearsWithoutResettingOtherFilters() {
        show()
        val base = EventQuery(EventSeverityFilter.Error, EventSourceFilter.Docker)
        rule.runOnIdle { browser.filters(true, AlertQuery(), base) }
        rule.waitUntil(5000) { eventQueries.lastOrNull() == base && !browser.state.value.loading }
        val field = rule.onNode(hasSetTextAction() and hasText(text(R.string.event_center_type)))
        val apply = rule.onNodeWithText(text(R.string.event_center_apply))
        apply.assertDoesNotExist()
        val longType = "x".repeat(129)
        field.performScrollTo().performClick().performTextReplacement(longType)
        field.assertTextContains(longType).performImeAction()
        rule.onNodeWithText(text(R.string.event_center_type_limit)).performScrollTo().assertIsDisplayed()
        apply.assertIsNotEnabled()
        assertEquals(listOf(base), eventQueries.toList())
        field.performTextReplacement("  docker.exit  ")
        field.performImeAction()
        rule.waitUntil(5000) { eventQueries.lastOrNull() == base.copy(type = "docker.exit") && !browser.state.value.loading }
        apply.assertDoesNotExist()
        field.performClick().performImeAction()
        rule.waitForIdle()
        assertEquals(2, eventQueries.size)
        field.performTextReplacement(longType)
        field.performKeyInput { pressKey(Key.Escape) }
        field.assertTextContains("docker.exit")
        rule.onNodeWithText(text(R.string.event_center_type_limit)).assertDoesNotExist()
        field.performTextReplacement("")
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        field.assertTextContains("docker.exit")
        apply.assertDoesNotExist()
        assertEquals(listOf(base, base.copy(type = "docker.exit")), eventQueries.toList())
        field.performTextReplacement("x".repeat(128))
        apply.performScrollTo().performClick()
        rule.waitUntil(5000) { eventQueries.lastOrNull() == base.copy(type = "x".repeat(128)) && !browser.state.value.loading }
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performScrollTo().performClick()
        rule.waitUntil(5000) { eventQueries.lastOrNull() == base && !browser.state.value.loading }
        assertEquals(4, eventQueries.size)
        apply.assertDoesNotExist()
    }

    @Test fun emptyResultsOfferOnlyTheCurrentTabsFilters() {
        emptyAlerts = true
        show()
        val alerts = AlertQuery(AlertStatusFilter.Open, EventSeverityFilter.Error)
        val events = EventQuery(EventSeverityFilter.Error, EventSourceFilter.Docker, "docker.exit")
        val clear = rule.onNodeWithText(text(R.string.operations_clear_filters))
        rule.runOnIdle { browser.filters(true, alerts, events) }
        rule.waitUntil(5000) { eventQueries.lastOrNull() == events && !browser.state.value.loading }
        rule.onNodeWithText(text(R.string.operations_events_no_match)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.operations_alerts_empty)).assertDoesNotExist()
        clear.performScrollTo().performClick()
        rule.waitUntil(5000) { eventQueries.lastOrNull() == EventQuery() && !browser.state.value.loading }
        assertEquals(alerts.copy(severity = null), browser.state.value.alertQuery)
        rule.onNodeWithText(text(R.string.operations_events_empty)).performScrollTo().assertIsDisplayed()
        clear.assertDoesNotExist()

        rule.runOnIdle { browser.filters(false, alerts, events) }
        rule.waitUntil(5000) { !browser.state.value.loading }
        rule.onNodeWithText(text(R.string.operations_alerts_no_match)).performScrollTo().assertIsDisplayed()
        clear.performScrollTo().performClick()
        rule.waitUntil(5000) { browser.state.value.alertQuery == AlertQuery() && !browser.state.value.loading }
        assertEquals(events.copy(severity = null), browser.state.value.eventQuery)
        rule.onNodeWithText(text(R.string.operations_alerts_empty)).performScrollTo().assertIsDisplayed()
        clear.assertDoesNotExist()
        assertEquals(0, writes)
    }

    @Test fun dockerApiTimeoutIsDistinctFromServiceOutage() {
        current = current.copy(type = "docker.api_timeout", problemCode = "docker.api_timeout", targetKind = "dockerOverview")
        show()
        rule.onNodeWithText(text(R.string.alert_docker_unavailable)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.alert_docker_api_timeout)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.event_center_resolve)).performScrollTo().assertIsDisplayed().assertIsEnabled()
        assertEquals(0, writes)
    }

    @Test fun dockerPingTimeoutIsDistinctFromEngineInfo() {
        current = current.copy(type = "docker.ping_timeout", problemCode = "docker.ping_timeout", targetKind = "dockerOverview")
        show()
        rule.onNodeWithText(text(R.string.alert_docker_api_timeout)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.alert_docker_ping_timeout)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.event_center_resolve)).performScrollTo().assertIsDisplayed().assertIsEnabled()
        assertEquals(0, writes)
    }

    @Test fun dockerNetworkInspectTimeoutIsDistinctFromListTimeout() {
        current = current.copy(type = "docker.network_inspect_timeout", problemCode = "docker.network_inspect_timeout", targetKind = "dockerOverview")
        show()
        rule.onNodeWithText(text(R.string.alert_docker_inventory_timeout)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.alert_docker_network_inspect_timeout)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.event_center_resolve)).performScrollTo().assertIsDisplayed().assertIsEnabled()
        assertEquals(0, writes)
    }

    @Test fun dockerContainerListTimeout() =
        assertTargetedTimeout("docker.container_list_timeout", R.string.alert_docker_container_list_timeout)

    @Test fun dockerImageListTimeout() =
        assertTargetedTimeout("docker.image_list_timeout", R.string.alert_docker_image_list_timeout)

    @Test fun dockerNetworkListTimeout() =
        assertTargetedTimeout("docker.network_list_timeout", R.string.alert_docker_network_list_timeout)

    @Test fun dockerVolumeListTimeout() =
        assertTargetedTimeout("docker.volume_list_timeout", R.string.alert_docker_volume_list_timeout)

    @Test fun dockerContainerInspectionTimeout() =
        assertTargetedTimeout("docker.container_inspect_timeout", R.string.alert_docker_container_inspect_timeout)

    @Test fun dockerContainerStatisticsTimeout() =
        assertTargetedTimeout("docker.container_stats_timeout", R.string.alert_docker_container_stats_timeout)

    @Test fun dockerContainerLogsTimeout() =
        assertTargetedTimeout("docker.container_logs_timeout", R.string.alert_docker_container_logs_timeout)

    @Test fun dockerImageInspectionTimeout() =
        assertTargetedTimeout("docker.image_inspect_timeout", R.string.alert_docker_image_inspect_timeout)

    @Test fun dockerTargetNetworkInspectionTimeout() =
        assertTargetedTimeout("docker.target_network_inspect_timeout", R.string.alert_docker_target_network_inspect_timeout)

    @Test fun dockerVolumeInspectionTimeout() =
        assertTargetedTimeout("docker.volume_inspect_timeout", R.string.alert_docker_volume_inspect_timeout)

    private fun assertTargetedTimeout(type: String, label: Int) {
        current = current.copy(type = type, problemCode = type, targetKind = "dockerOverview")
        show()
        rule.onNodeWithText(text(R.string.alert_docker_inventory_timeout)).assertDoesNotExist()
        rule.onNodeWithText(text(label)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.event_center_resolve)).performScrollTo().assertIsDisplayed().assertIsEnabled()
        assertEquals(0, writes)
    }

    @Test fun dockerInventoryTimeoutIsDistinctFromInfoTimeout() {
        current = current.copy(type = "docker.inventory_timeout", problemCode = "docker.inventory_timeout", targetKind = "dockerOverview")
        show()
        rule.onNodeWithText(text(R.string.alert_docker_api_timeout)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.alert_docker_inventory_timeout)).performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.event_center_resolve)).performScrollTo().assertIsDisplayed().assertIsEnabled()
        assertEquals(0, writes)
    }

    @Test fun restrictedAlertRefreshRemovesOldDetailAndActions() {
        show()
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.operations_acknowledge)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle {
            current = current.copy(targetKind = "none", targetResourceId = null)
            browser.refresh()
        }
        rule.waitUntil(5000) { browser.state.value.selectedId == null && !browser.state.value.loading }
        rule.onNodeWithText(text(R.string.event_center_restricted)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.operations_acknowledge)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.operations_open_target)).assertDoesNotExist()
        assertEquals(0, writes)
    }

    @Test fun alertDraftLimitAndCriticalWarningFollowTheSelectedAction() {
        current = current.copy(severity = "critical")
        show()
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performScrollTo().performClick()
        fun confirm(id: Int) = rule.onNode(hasText(text(id)) and hasClickAction() and hasAnyAncestor(isDialog()))
        val permission = rule.onNodeWithText(text(R.string.event_center_critical_permission))
        val input = rule.onNode(hasSetTextAction() and hasAnyAncestor(isDialog()))
        rule.onNodeWithText(text(R.string.operations_acknowledge)).performScrollTo().performClick()
        permission.assertDoesNotExist()
        confirm(R.string.operations_acknowledge).assertIsEnabled()
        val draft = "x".repeat(513)
        input.performScrollTo().performTextReplacement(draft)
        input.assertTextContains(draft)
        rule.onNodeWithText("513 / 512").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.event_center_note_limit)).assertExists()
        confirm(R.string.operations_acknowledge).assertIsNotEnabled()
        input.performTextReplacement(draft.take(512))
        confirm(R.string.operations_acknowledge).assertIsEnabled()
        rule.onNodeWithText(text(R.string.event_center_note_limit)).assertDoesNotExist()
        confirm(R.string.common_cancel).performClick()
        rule.onNodeWithText(text(R.string.event_center_suppress)).performScrollTo().performClick()
        permission.performScrollTo().assertIsDisplayed()
        confirm(R.string.event_center_suppress).assertIsNotEnabled()
        input.performScrollTo().performTextReplacement("  ")
        confirm(R.string.event_center_suppress).assertIsNotEnabled()
        input.performTextReplacement("maintenance")
        confirm(R.string.event_center_suppress).assertIsEnabled()
        confirm(R.string.common_cancel).performClick()
        rule.runOnIdle { assertEquals(0, writes) }
    }

    private fun acknowledge() {
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        InstrumentationRegistry.getInstrumentation().uiAutomation.waitForIdle(500, 5_000)
    }
    @Test fun pauseWithoutComposeFrameWithdrawsConfirmationAndRejectsOldSubmit() {
        show()
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.operations_acknowledge)).performScrollTo().performClick()
        val submit = rule.onNode(hasText(text(R.string.operations_acknowledge)) and hasClickAction() and hasAnyAncestor(isDialog()))
            .fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.OnClick].action!!
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(androidx.lifecycle.Lifecycle.State.STARTED)
            rule.activityRule.scenario.moveToState(androidx.lifecycle.Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.waitUntil(5_000) { browser.state.value.active && !browser.state.value.loading && !browser.state.value.detailLoading }
        rule.runOnIdle { submit() }
        rule.waitForIdle()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun failedSecondPageRetriesInPlaceWithoutLosingTheFirstPage() {
        paged = true
        show()
        rule.runOnIdle { failPage = true }
        rule.onNodeWithText(text(R.string.event_center_more)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.event_center_more_failed)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).assertExists()
        rule.onNodeWithText("private page detail").assertDoesNotExist()
        rule.onNode(hasText(text(R.string.operations_alerts)) and hasClickAction()).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.event_center_more_failed)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { failPage = false }
        rule.onNodeWithText(text(R.string.common_retry)).performScrollTo().performClick()
        rule.waitUntil(5_000) { browser.state.value.pagesLoaded == 2 }
        rule.onNodeWithText(text(R.string.event_center_more_failed)).assertDoesNotExist()
        rule.runOnIdle { browser.select("review-alert") }
        rule.waitUntil(5000) { browser.state.value.detail != null }
        val all = rule.onAllNodes(hasText(text(R.string.event_center_all)) and hasClickAction())
        all.assertCountEquals(2)
        all[0].performScrollTo().performClick()
        all[1].performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.event_center_paused)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle {
            assertEquals("review-alert", browser.state.value.selectedId)
            assertTrue(browser.state.value.detail is ApiResult.Success)
            assertEquals(listOf(null, "next", "next"), cursors)
            assertEquals(listOf("review-alert", "second"), browser.state.value.alerts.map { it.id })
            assertEquals(0, writes)
        }
        rule.onNodeWithText(text(R.string.common_refresh)).performScrollTo().performClick()
        rule.waitUntil(5_000) { browser.state.value.pagesLoaded == 1 }
        rule.onNodeWithText(text(R.string.event_center_observation)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(listOf(null, "next", "next", null), cursors) }
    }
    @Test fun unexpectedReadsShowSafeFailureAndCanRecoverFromProductionActions() {
        failPage = true; show()
        rule.onNodeWithText(text(R.string.operations_alerts_unavailable)).assertIsDisplayed()
        rule.onNodeWithText("private page detail").assertDoesNotExist()
        acknowledge()
        rule.runOnIdle { failPage = false }
        rule.onNodeWithText(text(R.string.common_refresh)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { failDetail = true }
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performClick()
        rule.onNodeWithText(text(R.string.operations_alerts_unavailable)).assertIsDisplayed()
        acknowledge()
        rule.runOnIdle { failDetail = false }
        // Selecting the original row retries the same detail without a write.
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performScrollTo().performClick()
        rule.onNodeWithText("review-alert").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertFalse(browser.state.value.detailLoading); assertEquals(0, writes) }
    }
    @Test fun failedReconciliationKeepsOriginalTargetAndVisibleRetry() {
        show()
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.operations_acknowledge)).performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.operations_acknowledge)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { browser.state.value.unknown && !browser.state.value.actionBusy }
        rule.onNodeWithText(text(R.string.event_center_unknown)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { failDetail = true }
        rule.onNodeWithText(text(R.string.event_center_reconcile)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.operations_alerts_unavailable)).assertIsDisplayed()
        acknowledge()
        rule.onNodeWithText("review-alert").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.event_center_reconcile)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.event_center_unknown)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.event_center_reconcile)).performScrollTo().assertIsDisplayed()
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        automation.waitForIdle(500, 5_000)
        assertEquals(context.packageName, automation.rootInActiveWindow?.packageName?.toString())
        val bitmap = automation.takeScreenshot()
        try {
            java.io.File(context.getExternalFilesDir(null), "alert-reconcile-failed.png").outputStream().use {
                bitmap.compress(android.graphics.Bitmap.CompressFormat.PNG, 100, it)
            }
        } finally { bitmap.recycle() }
        rule.onNodeWithText(text(R.string.event_center_reconcile)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.operations_alerts_unavailable)).assertIsDisplayed()
        val dismiss = rule.onNodeWithText(text(R.string.common_dismiss)).fetchSemanticsNode()
            .config[androidx.compose.ui.semantics.SemanticsActions.OnClick].action!!
        rule.runOnIdle { dismiss(); browser.reconcile() }
        rule.onNodeWithText(text(R.string.operations_alerts_unavailable)).assertIsDisplayed()
        acknowledge()
        rule.runOnIdle { failDetail = false; current = current.copy(version = current.version + 1, status = "acknowledged") }
        rule.onNodeWithText(text(R.string.event_center_reconcile)).performScrollTo().performClick()
        rule.waitUntil(5_000) { !browser.state.value.detailLoading && !browser.state.value.unknown }
        rule.onNodeWithText("review-alert").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertTrue(browser.state.value.detail is ApiResult.Success); assertEquals(1, writes) }
    }
    @Test fun unexpectedSendShowsUnknownAndReadOnlyReconciliationNeverReplays() {
        show()
        rule.onNodeWithText(text(R.string.alert_deployment_failed)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.operations_acknowledge)).performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.operations_acknowledge)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { browser.state.value.unknown && !browser.state.value.actionBusy }
        rule.onNodeWithText(text(R.string.event_center_unknown)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.operations_acknowledge)).performScrollTo().assertIsNotEnabled()
        rule.runOnIdle { current = current.copy(version = current.version + 1, status = "acknowledged") }
        rule.onNodeWithText(text(R.string.event_center_reconcile)).performScrollTo().performClick()
        rule.waitUntil(5_000) { !browser.state.value.unknown && !browser.state.value.detailLoading }
        rule.runOnIdle { assertEquals(1, writes); assertTrue(browser.state.value.detail is ApiResult.Success) }
        rule.onNodeWithText("private send detail").assertDoesNotExist()
    }
}
