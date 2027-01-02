package app.relaxkonos.mobile.ui.manage.websites

import app.relaxkonos.mobile.testing.finishReviewHost
import app.relaxkonos.mobile.testing.whileReviewHostStopped
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModelStore
import androidx.test.platform.app.InstrumentationRegistry
import android.graphics.Bitmap
import java.io.File
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.After
import org.junit.Rule
import org.junit.Test

class NginxTaskFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val pollClockTimes = java.util.concurrent.CopyOnWriteArrayList<Long>()
    private val store = ViewModelStore()
    private lateinit var model: NginxViewModel
    private lateinit var owner: SessionState.Active
    private val install = InstallationOperation("44444444-4444-4444-4444-444444444444", InstallationService.Nginx,
        InstallationKind.Install, InstallationState.Running, InstallationStage.Downloading, 20, null, 1, 1, null, true)
    private var current = install
    private var cancellationReply: InstallationOperation? = null
    private val web = WebServerOperation("55555555-5555-5555-5555-555555555555", "review-instance", "start",
        WebServerOperationState.Running, "starting", "", null, 1, null)
    private val sent = mutableListOf<String>()
    @Volatile private var reads = 0
    @Volatile private var operationReads = 0
    @Volatile private var installationReads = 0
    private var failedRead = false
    private fun storage() = object : InstallationRequestStorage {
        var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    @Test fun staleInstanceOffersRefreshWithoutRepeatingTheAction() {
        val state = androidx.compose.runtime.mutableStateOf(NginxState(problemCode = "webserver.runtime_unverified"))
        var reads = 0
        rule.setContent {
            MaterialTheme {
                NginxInstanceRefresh(state.value.problemCode != null, state.value.loading) {
                    reads++
                    state.value = NginxState(loading = true)
                }
            }
        }
        rule.onNodeWithText(text(R.string.nginx_runtime_unverified)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_refresh)).performClick()
        rule.onNodeWithText(text(R.string.nginx_runtime_unverified)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_refresh)).assertIsNotEnabled()
        rule.runOnIdle { assertEquals(1, reads); state.value = NginxState() }
        rule.onNodeWithText(text(R.string.common_refresh)).assertIsEnabled()
    }

    @Test fun instanceActionsCheckStatusAndNameTheTargetBeforeSubmission() {
        val server = WebServer("east", "nginx", "managed", null, true, true, "test",
            "/opt/nginx", "/etc/nginx.conf", 1L, true, true, true, true, false)
        val status = androidx.compose.runtime.mutableStateOf(WebServerStatus("east", "running", ""))
        val submitted = mutableListOf<WebServerAction>()
        rule.setContent { MaterialTheme { NginxInstanceActions(server, status.value, true) { submitted.add(it) } } }
        fun button(id: Int) = rule.onNode(hasText(text(id)) and hasClickAction() and !hasAnyAncestor(isDialog()))
        button(R.string.nginx_start).assertIsNotEnabled()
        button(R.string.nginx_restart).performClick()
        rule.onNodeWithText(text(R.string.nginx_restart_confirm)).assertIsDisplayed()
        rule.onNodeWithText("Nginx · east").assertIsDisplayed()
        rule.onNodeWithText(server.executablePath).assertIsDisplayed()
        rule.onNodeWithText("/etc/nginx.conf").assertIsDisplayed()
        rule.runOnIdle { status.value = WebServerStatus("east", "stopped", "") }
        rule.onNode(isDialog()).assertDoesNotExist()
        button(R.string.nginx_start).assertIsEnabled()
        button(R.string.nginx_stop).assertIsNotEnabled()
        button(R.string.nginx_restart).assertIsNotEnabled()
        rule.runOnIdle { status.value = WebServerStatus("other", "running", "") }
        button(R.string.nginx_reload).assertIsNotEnabled()
        rule.runOnIdle { status.value = WebServerStatus("east", "running", "") }
        button(R.string.nginx_stop).performClick()
        rule.onNodeWithText(text(R.string.nginx_stop_confirm)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertTrue(submitted.isEmpty()) }
        button(R.string.nginx_restart).performClick()
        rule.onNode(hasText(text(R.string.nginx_restart)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle { assertEquals(listOf(WebServerAction.Restart), submitted) }
    }

    @After fun cleanup() = rule.activityRule.scenario.finishReviewHost(store)
    private val latestSite = WebServerSite("portal", "east", "Latest portal",
        listOf(WebServerBinding("example.org", 80)), emptyList(), null, false, null,
        "2026-01-02T00:00:00Z", "/srv/www", false, false, false, null, null)
    private val deleted = java.util.concurrent.CopyOnWriteArrayList<String>()
    private fun start(section: String = "records") {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.WEB_SERVER), true),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun webServerPublications(serverUrl: String, accessToken: String, instanceId: String) =
                ApiResult.Success(NginxPublicationRecords(listOf(latestSite,
                    latestSite.copy(id = "other", bindings = listOf(WebServerBinding("other.example.org", 443)))), "a".repeat(64), null))
            override suspend fun previewPublication(serverUrl: String, accessToken: String, intent: PublicationIntent) =
                ApiResult.Success(PublicationReview(intent, "b".repeat(64), java.time.Instant.now().epochSecond + 300, "11111111-2222-4333-8444-555555555555"))
            override suspend fun commitPublication(serverUrl: String, accessToken: String, review: PublicationReview): ApiResult<WebServerSite?> {
                val site = requireNotNull(review.intent.withdrawn)
                deleted += "${site.serverId}/${site.id}/${site.updatedAt}"
                return ApiResult.Success(null)
            }
            override suspend fun webServers(serverUrl: String, accessToken: String): ApiResult<List<WebServer>> =
                ApiResult.Success(if (section == "sites") listOf(WebServer("east", "nginx", "managed", null, true, true,
                    "test", "/opt/nginx", "/etc/nginx.conf", 1L, true, true, true, true, false)) else emptyList())
            override suspend fun webServerCandidates(serverUrl: String, accessToken: String): ApiResult<List<WebServerCandidate>> = ApiResult.Success(emptyList())
            override suspend fun hostOperatingSystem(serverUrl: String) = ApiResult.Success(HostOperatingSystemKind.Linux)
            override suspend fun activeInstallation(serverUrl: String, accessToken: String, service: InstallationService): ApiResult<InstallationOperation?> = ApiResult.Success(current)
            override suspend fun installation(serverUrl: String, accessToken: String, operationId: String): ApiResult<InstallationOperation> {
                installationReads++
                pollClockTimes += rule.mainClock.currentTime; reads++; return if (failedRead) ApiResult.Transport(null) else ApiResult.Success(current)
            }
            override suspend fun webServerOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<WebServerOperation> {
                operationReads++
                pollClockTimes += rule.mainClock.currentTime; reads++; return ApiResult.Success(web)
            }
            override suspend fun cancelInstallation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<InstallationOperation> {
                sent += operationId
                return cancellationReply?.let { ApiResult.Success(it) } ?: ApiResult.Transport(null)
            }
            override suspend fun cancelWebServerOperation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<WebServerOperation> {
                sent += operationId; return ApiResult.Transport(null)
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://nginx-review.invalid"), "review", "test".toCharArray()) {} }
        owner = session.state.value as SessionState.Active
        val index = OperationIndex(object : OperationIndexStorage {
            var bytes: ByteArray? = null
            override fun read() = bytes
            override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
        })
        val elevation = ElevationRepository(gateway, session, app.container.vault, UsageMemoryStore(InMemoryUsageMemoryStorage()))
        rule.runOnUiThread {
            model = NginxViewModel(session, gateway,
                WebServerRepository(gateway, session, elevation, index, WebServerRequestJournal(storage())),
                WebPublishingRepository(gateway, session, elevation, index),
                WebSiteRepository(gateway, session, elevation, WebSiteMutationJournal(storage())),
                CertificateRepository(gateway, session, index, CertificateRequestJournal(storage()), elevation),
                InstallationRepository(gateway, session, elevation, index, InstallationRequestJournal(storage())),
                index, ElevationAnswerProvider.Declines, UploadDocumentOpener { null })
            store.put("nginx", model)
        }
        rule.setContent { MaterialTheme {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.6f)) {
                Column(Modifier.widthIn(max = 360.dp).fillMaxHeight().statusBarsPadding().verticalScroll(rememberScrollState())) {
                    NginxContent(model, owner, {}, section, {})
                }
            }
        } }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
    }
    private fun requestButton() = rule.onAllNodesWithText(text(R.string.operations_request_cancel)).filter(hasClickAction()).onFirst()
    @Test fun deletingSiteReviewsTargetAndRejectsOldRevision() {
        start("sites")
        rule.runOnIdle { model.select("east") }
        val delete = hasText(text(R.string.common_delete)) and hasClickAction()
        fun open() = rule.onAllNodes(delete and !hasAnyAncestor(isDialog())).onFirst().performScrollTo().performClick()
        open()
        rule.onNodeWithText(text(R.string.websites_site_delete_title)).assertIsDisplayed()
        rule.onNode(hasText("example.org:80") and hasAnyAncestor(isDialog())).assertIsDisplayed()
        rule.onNodeWithText("east · portal").assertIsDisplayed()
        rule.onNode(hasText("other.example.org:443") and hasAnyAncestor(isDialog())).assertDoesNotExist()
        val old = model.state.requestVersion
        rule.runOnIdle { model.inspectSites("east") }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle {
            val publication = PublicationReview(PublicationIntent(latestSite.serverId, "a".repeat(64), null, latestSite),
                "b".repeat(64), java.time.Instant.now().epochSecond + 300, "11111111-2222-4333-8444-555555555555")
            model.deleteSite(latestSite, model.sessionEpoch, old, publication)
            model.deleteSite(latestSite.copy(name = "Changed"), model.sessionEpoch, model.state.requestVersion, publication)
            assertFalse(model.state.busy)
            assertTrue(deleted.isEmpty())
        }
        open()
        rule.onNode(delete and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { !model.state.busy && deleted.isNotEmpty() }
        rule.runOnIdle { assertEquals(listOf("east/portal/${latestSite.updatedAt}"), deleted) }
    }

    private fun SemanticsNodeInteraction.clickSiteDialog(scroll: Boolean = false) {
        rule.waitForIdle()
        androidx.test.espresso.Espresso.onView(androidx.test.espresso.matcher.ViewMatchers.isRoot())
            .inRoot(object : org.hamcrest.TypeSafeMatcher<androidx.test.espresso.Root>() {
                override fun describeTo(description: org.hamcrest.Description) {
                    description.appendText("focused site dialog")
                }
                override fun matchesSafely(root: androidx.test.espresso.Root) =
                    androidx.test.espresso.matcher.RootMatchers.isDialog().matches(root) && root.decorView.hasWindowFocus()
            }).check { _, error -> if (error != null) throw error }
        if (scroll) {
            performScrollTo()
            rule.waitForIdle()
        }
        rule.waitUntil(5_000) { isDisplayed() }
        assertIsEnabled().assertIsDisplayed().performClick()
    }

    @Test fun loadDefinitionOnlyConfirmsBeforeOverwritingEdits() {
        start("sites")
        rule.runOnIdle { model.select("east") }
        val server = WebServer("east", "nginx", "managed", null, true, true, "test",
            "/opt/nginx", "/etc/nginx.conf", 1L, true, true, true, true, false)
        rule.runOnIdle {
            model.editSite(server, latestSite.copy(name = "Old portal", updatedAt = "2026-01-01T00:00:00Z"))
            model.inspectSites(server.id)
        }
        rule.waitUntil(5_000) { !model.state.busy && model.state.sites[server.id] is ApiResult.Success }
        val load = hasText(text(R.string.websites_site_reload)) and hasClickAction()
        rule.onNode(load).clickSiteDialog(scroll = true)
        val latest = WebSiteDraft.from(latestSite)
        val edited = latest.copy(name = "Local edits")
        rule.runOnIdle {
            assertEquals(latest, model.state.siteDraft)
            model.updateSiteDraft(edited)
        }
        rule.onNode(load).clickSiteDialog(scroll = true)
        rule.onNodeWithText(text(R.string.websites_site_reload_confirm)).assertIsDisplayed()
        rule.onNode(hasText(text(R.string.common_cancel)) and hasClickAction()).clickSiteDialog()
        rule.runOnIdle { assertEquals(edited, model.state.siteDraft) }
        rule.onNode(load).clickSiteDialog(scroll = true)
        rule.onNode(load and hasAnyAncestor(hasAnyDescendant(hasText(text(R.string.websites_site_reload_confirm))))).clickSiteDialog()
        rule.runOnIdle { assertEquals(latest, model.state.siteDraft); assertEquals(latest, model.state.initialSiteDraft) }
    }

    @Test fun siteEditorNamesTheTargetAndKeepsDraftUntilDiscard() {
        start("sites")
        rule.runOnIdle { model.select("east") }
        val server = WebServer("east", "nginx", "managed", null, true, true, "test",
            "/opt/nginx", "/etc/nginx.conf", 1L, true, true, true, true, false)
        fun button(id: Int) = rule.onNode(hasText(text(id)) and hasClickAction() and hasAnyAncestor(isDialog()))
        rule.runOnIdle { model.editSite(server) }
        button(R.string.common_close).clickSiteDialog()
        rule.runOnIdle { assertNull(model.state.siteDraft); model.editSite(server) }
        val draft = requireNotNull(model.state.siteDraft).copy(name = "East portal", rootPath = "/srv/www",
            bindings = listOf(SiteBindingDraft("example.org")))
        rule.runOnIdle { model.updateSiteDraft(draft) }
        button(R.string.common_save).clickSiteDialog()
        button(R.string.websites_site_apply).assertIsDisplayed()
        rule.onNode(hasText(draft.name) and !hasSetTextAction()).assertIsDisplayed()
        button(R.string.common_cancel).clickSiteDialog()
        rule.runOnIdle { assertEquals(draft, model.state.siteDraft) }
        button(R.string.common_close).clickSiteDialog()
        val warning = rule.onNodeWithText(text(R.string.websites_site_discard_confirm))
        rule.waitUntil(5_000) { warning.isDisplayed() }
        warning.assertIsDisplayed()
        rule.onNodeWithText(text(R.string.websites_site_discard_pending)).assertDoesNotExist()
        button(R.string.websites_site_discard).clickSiteDialog()
        rule.runOnIdle { assertNull(model.state.siteDraft); assertTrue(sent.isEmpty()) }
    }

    @Test fun operationLookupChecksIdBeforeKeyboardSearch() {
        start()
        rule.onNodeWithText(text(R.string.nginx_recover)).performScrollTo().performClick()
        val field = rule.onNode(hasSetTextAction() and hasAnyAncestor(isDialog()))
        val search = rule.onNode(hasText(text(R.string.common_search)) and hasAnyAncestor(isDialog()))
        field.assertIsFocused().performTextInput("123")
        search.assertIsNotEnabled()
        field.performImeAction()
        rule.onNodeWithText(text(R.string.nginx_operation_id_format)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, operationReads) }
        field.performTextReplacement(" ${web.operationId} ")
        search.assertIsEnabled()
        field.performImeAction()
        rule.waitUntil(5_000) { !model.state.busy && model.state.operationVerified }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(web.operationId, model.state.operation?.operationId)
            assertTrue(operationReads > 0)
            assertTrue(sent.isEmpty())
        }
    }

    @Test fun mismatchedCancelAndPollDoNotReplaceTheReviewedInstallation() {
        start()
        requestButton().performScrollTo().performClick()
        rule.onNodeWithText(install.operationId).assertIsDisplayed()
        rule.runOnIdle { cancellationReply = install.copy(kind = InstallationKind.Repair) }
        rule.onNode(hasText(text(R.string.operations_request_cancel)) and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { sent.size == 1 && !model.state.busy }
        rule.runOnIdle {
            assertEquals(install, model.state.installation)
            assertFalse(model.state.installationVerified)
            assertTrue(model.state.uncertain)
            current = install.copy(service = InstallationService.Frp)
            model.pollInstallation()
        }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle {
            assertEquals(install, model.state.installation)
            assertFalse(model.state.installationVerified)
            current = install
            model.pollInstallation()
        }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        rule.runOnIdle {
            assertEquals(install, model.state.installation)
            assertEquals(listOf(install.operationId), sent)
        }
    }

    @Test fun taskReplacementWithdrawsOldConfirmationAndButtonCancelsOnlyNewTask() {
        start()
        requestButton().performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.common_back)) and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle { assertNull(model.cancellation); assertTrue(sent.isEmpty()) }
        requestButton().performScrollTo().performClick()
        val old = requireNotNull(model.cancellation)
        rule.onNodeWithText(install.operationId).assertIsDisplayed()
        rule.runOnUiThread {
            current = install.copy(operationId = "66666666-6666-6666-6666-666666666666", kind = InstallationKind.Upgrade)
            model.refresh()
        }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        rule.onNodeWithText(text(R.string.operations_cancel_explanation)).assertDoesNotExist()
        rule.runOnIdle { model.cancel(old); assertTrue(sent.isEmpty()) }
        requestButton().performScrollTo().performClick()
        rule.onNodeWithText(current.operationId).assertIsDisplayed()
        val upgrade = InstrumentationRegistry.getInstrumentation().targetContext.getString(
            R.string.installation_action, text(R.string.installation_kind_upgrade))
        rule.onNode(hasText(upgrade) and hasAnyAncestor(isDialog())).assertIsDisplayed()
        rule.waitForIdle()
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        instrumentation.uiAutomation.waitForIdle(500, 5_000)
        val screenshot = instrumentation.uiAutomation.takeScreenshot()
        try {
            File(instrumentation.targetContext.getExternalFilesDir(null), "nginx-cancellation-review.png").outputStream().use {
                screenshot.compress(Bitmap.CompressFormat.PNG, 100, it)
            }
        } finally { screenshot.recycle() }
        rule.onNode(hasText(text(R.string.operations_request_cancel)) and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { !model.state.busy && sent.size == 1 }
        rule.runOnIdle { assertEquals(listOf(current.operationId), sent); assertFalse(model.state.installationVerified) }
    }
    @Test fun confirmationPausesObservationAndBackgroundRevokesBothTaskTypes() {
        start()
        for (webTask in listOf(false, true)) {
            if (webTask) {
                rule.runOnUiThread { model.recover(web.operationId) }
                rule.waitUntil(5_000) { !model.state.busy && model.state.operationVerified }
            }
            rule.runOnUiThread { model.requestCancellation(if (webTask) NginxCancellation.Web(owner, web) else NginxCancellation.Installation(owner, current)) }
            val old = requireNotNull(model.cancellation)
            rule.onNodeWithText(text(if (webTask) R.string.nginx_cancel_web_title else R.string.nginx_cancel_installation_title)).assertIsDisplayed()
            rule.onNode(hasText(text(R.string.operations_request_cancel)) and hasAnyAncestor(isDialog())).assertIsEnabled()
            rule.onNodeWithText(text(R.string.operations_cancel_explanation)).assertIsDisplayed()
            val before = reads
            Thread.sleep(2_000)
            rule.runOnIdle { assertEquals(before, reads); assertSame(old, model.cancellation) }
            rule.mainClock.autoAdvance = false
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { assertNull(model.cancellation); model.cancel(old); assertTrue(sent.isEmpty()) }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            rule.mainClock.autoAdvance = true
            rule.onNodeWithText(text(R.string.operations_cancel_explanation)).assertDoesNotExist()
        }
    }
    @Test fun failedReadRemovesCancelEntryAndExplicitRefreshRecoversOriginalTask() {
        start()
        rule.runOnUiThread { failedRead = true; model.pollInstallation() }
        rule.waitUntil(5_000) { !model.state.busy && !model.state.installationVerified }
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onAllNodesWithText(text(R.string.operations_request_cancel)).assertCountEquals(0)
        rule.runOnUiThread { failedRead = false; model.refresh() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        requestButton().performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(install.operationId, model.state.installation?.operationId); assertTrue(sent.isEmpty()) }
    }
    @Test fun backgroundStopsAutomaticTaskReadsAndForegroundResumes() {
        start()
        val initial = reads
        rule.waitUntil(8_000) { reads > initial && !model.state.busy }
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.waitForIdle()
        rule.waitUntil(5_000) { !model.state.busy }
        val paused = reads
        Thread.sleep(2_000)
        assertEquals(paused, reads)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.waitUntil(8_000) { reads > paused && !model.state.busy }
        rule.runOnIdle { assertTrue(sent.isEmpty()) }
    }
    @Test fun identicalSnapshotsContinuePollingWithoutBusyFrames() {
        start()
        rule.runOnUiThread { model.recover(web.operationId) }; rule.waitUntil(5_000) { !model.state.busy && model.state.operationVerified }
        rule.waitForIdle()
        val initialOperations = operationReads
        val initialInstallations = installationReads
        rule.waitUntil(10_000) { operationReads >= initialOperations + 3 && installationReads >= initialInstallations + 3 }
        rule.runOnIdle { assertTrue(sent.isEmpty()); assertTrue(model.state.installationVerified) }
    }

    @Test fun pausedTaskObservationRestartsWithFullInterval() {
        start()
        rule.runOnUiThread { model.recover(web.operationId) }; rule.waitUntil(5_000) { !model.state.busy && model.state.operationVerified }
        rule.waitForIdle()
        var paused = 0
        var resumedAt = 0L
        rule.mainClock.autoAdvance = false
        try {
            rule.mainClock.advanceTimeBy(1_000)
            rule.activity.whileReviewHostStopped {
                paused = pollClockTimes.size
                rule.mainClock.advanceTimeBy(4_000)
                android.os.SystemClock.sleep(2_000)
                assertEquals(paused, pollClockTimes.size)
                resumedAt = rule.mainClock.currentTime
            }
        } finally { rule.mainClock.autoAdvance = true }
        rule.waitUntil(6_000) { pollClockTimes.size > paused }
        val interval = pollClockTimes[paused] - resumedAt
        assertTrue("New observation must wait a full interval, got $interval", interval >= 1500)
        rule.runOnIdle { assertTrue(sent.isEmpty()); assertTrue(model.state.installationVerified) }
    }

}
