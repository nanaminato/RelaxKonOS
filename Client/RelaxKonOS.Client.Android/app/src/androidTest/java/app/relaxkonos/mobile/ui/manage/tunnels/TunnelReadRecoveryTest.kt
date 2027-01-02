package app.relaxkonos.mobile.ui.manage.tunnels

import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import androidx.compose.ui.test.*
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelStore
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class TunnelReadRecoveryTest {
    @get:Rule(order = 0) val diagnostics = app.relaxkonos.mobile.testing.ReviewWaitDiagnostics()
    @get:Rule(order = 1) val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: TunnelsViewModel
    private lateinit var owner: SessionState.Active
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    @Volatile private var frpsReads = 0
    @Volatile private var profileReads = 0
    @Volatile private var installationReads = 0
    private var runningConnection = false
    private var savedDefinition = false
    private var configuredToken = false
    private var tokenReads = 0
    private var runningInstallation = false
    private var completeInstallationAfterReads: Int? = null
    private var activeInstallationEmpty = false
    private var activeInstallationFailure = false
    private var installationStarts = 0
    private val cancelledInstallationIds = mutableListOf<String>()
    private var lifecycleWrites = 0
    private val removals = mutableListOf<String>()
    private val profileWrites = mutableListOf<TunnelProfileRequest>()
    private val definitionWrites = mutableListOf<TunnelDefinitionRequest>()
    private val queriedInstallationIds = mutableListOf<String>()
    private val profileId = "22222222-2222-2222-2222-222222222222"
    private val profile = TunnelProfile(profileId, "review-edge", "frp.example.test", 7000, TunnelAuth.None,
        false, TunnelTls.Default, TunnelRuntimeMode.Managed, null, 1, 1, 1)
    private val definition = TunnelDefinition("33333333-3333-3333-3333-333333333333", profileId, "review-tcp", "review",
        TunnelProtocol.Tcp, "127.0.0.1", 8080, 7001, null, true, false, false, 1, 1, 1, TunnelConnectionState.Connected, "")
    private val operation = InstallationOperation("44444444-4444-4444-4444-444444444444", InstallationService.Frp,
        InstallationKind.Install, InstallationState.Running, InstallationStage.Downloading, 20, null, 1, 1, null, true)
    private var runningFrps = false
    private var savedCredentials = false
    private var editingRevision = 0L
    private var editorBuffer: CharArray? = null
    private var cancelledRead: String? = null
    private var frpsProblem = false
    private val runtime = TunnelRuntime("managed", TunnelRuntimeMode.Managed,
        TunnelRuntimeState.NotInstalled, null, null, "", null, null, false)
    private val frps = ManagedFrps("0.0.0.0", 7000, emptyList(), null, null,
        false, false, false, "127.0.0.1", null, null, false, ManagedFrpsState.NotConfigured,
        0, null, "", null)

    @After fun cleanup() { rule.runOnUiThread { store.clear() } }
    private fun storage() = object : InstallationRequestStorage {
        var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }
    private fun cancelAt(stage: String) {
        if (cancelledRead == stage) throw CancellationException("isolated read cancellation")
    }
    private fun start() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun saveTunnelProfile(serverUrl: String, accessToken: String, id: String?, request: TunnelProfileRequest): ApiResult<TunnelProfile> {
                profileWrites += request; return ApiResult.Transport(null)
            }
            override suspend fun saveTunnelDefinition(serverUrl: String, accessToken: String, id: String?, request: TunnelDefinitionRequest): ApiResult<TunnelDefinition> {
                definitionWrites += request; return ApiResult.Transport(null)
            }
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.TUNNELS), true),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun removeTunnelRecord(serverUrl: String, accessToken: String, target: TunnelRemovalTarget,
                                                    confirmedDataId: String): ApiResult<Unit> {
                removals += confirmedDataId
                return ApiResult.Problem(409, "tunnel.revision_conflict", null)
            }
            override suspend fun tunnelProfile(serverUrl: String, accessToken: String, id: String): ApiResult<TunnelProfile> {
                require(configuredToken && id == profileId)
                tokenReads++
                return ApiResult.Success(profile.copy(auth = TunnelAuth.Token, tokenConfigured = true, token = "current-value"))
            }
            override suspend fun tunnelProfiles(serverUrl: String, accessToken: String): ApiResult<List<TunnelProfile>> {
                profileReads++
                cancelAt("profiles")
                if (configuredToken) return ApiResult.Success(listOf(
                    profile.copy(auth = TunnelAuth.Token, tokenConfigured = true, token = "stale-value")))
                return ApiResult.Success(if (runningConnection || savedDefinition) listOf(profile) else emptyList())
            }
            override suspend fun tunnelDefinitions(serverUrl: String, accessToken: String): ApiResult<List<TunnelDefinition>> {
                cancelAt("definitions")
                return ApiResult.Success(when {
                    runningConnection -> listOf(definition)
                    savedDefinition -> listOf(definition.copy(state = TunnelConnectionState.SavedNotApplied))
                    else -> emptyList()
                })
            }
            override suspend fun tunnelRuntime(serverUrl: String, accessToken: String): ApiResult<TunnelRuntime> {
                cancelAt("runtime"); return ApiResult.Success(runtime)
            }
            override suspend fun managedFrpsEditing(serverUrl: String, accessToken: String): ApiResult<ManagedFrpsEditing> {
                val current = if (savedCredentials) frps.copy(tokenConfigured = true, dashboardPasswordConfigured = true,
                    revision = editingRevision, token = "current", dashboardPassword = "private") else frps
                editorBuffer = current.token?.toCharArray()
                return ApiResult.Success(ManagedFrpsEditing(current, editorBuffer))
            }
            override suspend fun managedFrps(serverUrl: String, accessToken: String): ApiResult<ManagedFrps> {
                frpsReads++
                cancelAt("frps")
                if (savedCredentials) return ApiResult.Success(frps.copy(tokenConfigured = true, dashboardPasswordConfigured = true,
                    token = "stale", dashboardPassword = "stale"))
                return if (frpsProblem) ApiResult.Problem(403, "tunnel.forbidden", null) else ApiResult.Success(
                    if (runningFrps) frps.copy(state = ManagedFrpsState.Running, revision = 1, allowPorts = listOf(TunnelPortRange(7001, 7010))) else frps)
            }
            override suspend fun activeInstallation(serverUrl: String, accessToken: String, service: InstallationService): ApiResult<InstallationOperation?> =
                if (activeInstallationFailure) ApiResult.Transport(null) else ApiResult.Success(if (runningInstallation && !activeInstallationEmpty) operation else null)
            override suspend fun startInstallation(serverUrl: String, accessToken: String, kind: InstallationKind, request: InstallationRequest, idempotencyKey: String): ApiResult<InstallationOperation> {
                installationStarts++; return ApiResult.Problem(400, "installation.invalid_request", null)
            }
            override suspend fun cancelInstallation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<InstallationOperation> {
                cancelledInstallationIds += operationId
                return ApiResult.Problem(403, "installation.forbidden", null)
            }
            override suspend fun installation(serverUrl: String, accessToken: String, operationId: String): ApiResult<InstallationOperation> {
                queriedInstallationIds += operationId
                installationReads++
                cancelAt("installation")
                return ApiResult.Success(if (completeInstallationAfterReads?.let { installationReads >= it } == true)
                    operation.copy(state = InstallationState.Succeeded, stage = InstallationStage.Completed, progress = 100, completedAtMillis = 2, cancellable = false)
                    else operation)
            }
            override suspend fun stopManagedFrps(serverUrl: String, accessToken: String): ApiResult<TunnelResult> {
                lifecycleWrites++; return ApiResult.Problem(403, "tunnel.forbidden", null)
            }
            override suspend fun stopTunnelProfile(serverUrl: String, accessToken: String, id: String): ApiResult<TunnelResult> {
                lifecycleWrites++; return ApiResult.Problem(403, "tunnel.forbidden", null)
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://tunnel-review.invalid"), "review", "test".toCharArray()) {} }
        owner = session.state.value as SessionState.Active
        val index = OperationIndex(object : OperationIndexStorage {
            var bytes: ByteArray? = null
            override fun read() = bytes
            override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
        })
        val elevations = ElevationRepository(gateway, session, app.container.vault, UsageMemoryStore(InMemoryUsageMemoryStorage()))
        val repository = TunnelRepository(gateway, session, elevations, TunnelMutationJournal(storage()))
        val installations = InstallationRepository(gateway, session, elevations, index, InstallationRequestJournal(storage()))
        rule.runOnUiThread {
            model = TunnelsViewModel(session, repository, installations, index, ElevationAnswerProvider.Declines, UploadDocumentOpener { null })
            store.put("tunnels", model)
        }
        refresh()
    }
    private fun refresh() {
        rule.runOnUiThread { model.refresh() }
        rule.waitUntil(5_000) { !model.state.busy }
    }

    private fun click(node: SemanticsNodeInteraction) = requireNotNull(node.fetchSemanticsNode()
        .config[androidx.compose.ui.semantics.SemanticsActions.OnClick].action)
    private fun editorConfirm() = rule.onAllNodesWithText(text(R.string.tunnels_confirm)).filter(hasClickAction()).onLast()

    @Test fun profileSaveUsesCurrentSnapshotAndOldDismissCannotConsumeReopenedReview() {
        start(); showPage()
        rule.runOnIdle { model.editProfile(profile) }
        val oldSave = click(rule.onNodeWithText(text(R.string.common_save)))
        rule.onNodeWithText(text(R.string.tunnels_name)).performTextReplacement("current-profile")
        androidx.test.espresso.Espresso.closeSoftKeyboard()
        rule.runOnIdle { oldSave(); assertTrue(profileWrites.isEmpty()) }
        rule.onNodeWithText(text(R.string.tunnels_profile_save_confirm)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        val oldDismiss = click(rule.onNodeWithText(text(R.string.common_cancel)))
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        rule.runOnIdle { oldDismiss(); assertTrue(profileWrites.isEmpty()) }
        rule.onNodeWithText(text(R.string.tunnels_profile_save_confirm)).assertIsDisplayed()
        val submit = click(editorConfirm())
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isNotEmpty() }
        rule.runOnIdle {
            assertEquals(listOf("current-profile"), profileWrites.map { it.name })
            assertEquals(1L, profileWrites.single().expectedRevision)
            assertEquals("current-profile", model.state.profileDraft?.name)
            assertEquals(1, model.state.pending.size)
        }
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.tunnels_uncertain)).assertExists()
    }

    @Test fun definitionReplacementRevokesReviewAndCurrentSavePreservesPorts() {
        savedDefinition = true
        start(); showPage()
        rule.runOnIdle { model.editDefinition(profileId, definition) }
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        val oldSubmit = click(editorConfirm())
        rule.runOnIdle {
            val old = requireNotNull(model.state.definitionDraft)
            model.updateDefinition(old, old.copy(name = "current-tcp", localPort = "9090"))
        }
        rule.onNodeWithText(text(R.string.tunnels_definition_save_confirm)).assertDoesNotExist()
        rule.runOnIdle { oldSubmit(); assertTrue(definitionWrites.isEmpty()) }
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        val submit = click(editorConfirm())
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isNotEmpty() }
        rule.runOnIdle {
            assertEquals(1, definitionWrites.size)
            val sent = definitionWrites.single()
            assertEquals("current-tcp", sent.name); assertEquals(9090, sent.localPort); assertEquals(7001, sent.remotePort)
            assertEquals(profileId, sent.profileId); assertEquals(1L, sent.expectedRevision)
            assertEquals("9090", model.state.definitionDraft?.localPort)
        }
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
    }

    @Test fun definitionPauseAndResumeRejectOldFieldsSaveCloseAndReload() {
        savedDefinition = true
        start(); showPage()
        rule.runOnIdle { model.editDefinition(profileId, definition) }
        val draft = requireNotNull(model.state.definitionDraft)
        val field = requireNotNull(rule.onNode(hasText(text(R.string.tunnels_name)) and hasSetTextAction())
            .fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.SetText].action)
        val save = click(rule.onNodeWithText(text(R.string.common_save)))
        val close = click(rule.onNodeWithText(text(R.string.common_close)))
        val reload = click(rule.onNodeWithText(text(R.string.tunnels_reload)).performScrollTo())
        val before = profileReads
        fun oldCallbacks() {
            field(androidx.compose.ui.text.AnnotatedString("stale")); save(); close(); reload()
            assertSame(draft, model.state.definitionDraft); assertTrue(definitionWrites.isEmpty()); assertEquals(before, profileReads)
        }
        val resumed = java.util.concurrent.atomic.AtomicBoolean()
        val observer = LifecycleEventObserver { _, event -> if (event == Lifecycle.Event.ON_RESUME) { oldCallbacks(); resumed.set(true) } }
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { oldCallbacks(); rule.activity.lifecycle.addObserver(observer) }
            rule.mainClock.autoAdvance = true
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            rule.waitUntil(5_000) { resumed.get() }
        } finally {
            rule.mainClock.autoAdvance = true
            rule.runOnUiThread { rule.activity.lifecycle.removeObserver(observer) }
        }
        rule.runOnIdle { oldCallbacks() }
        rule.onNodeWithText(text(R.string.tunnels_definition_save_confirm)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.tunnels_discard_confirm)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.tunnels_reload_confirm)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        val current = click(editorConfirm())
        rule.runOnIdle { current(); current() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isNotEmpty() }
        rule.runOnIdle { assertEquals(1, definitionWrites.size); assertSame(draft, model.state.definitionDraft) }
    }

    @Test fun closedProfileAndDefinitionNodesCannotChangeReopenedEditors() {
        start(); showPage()
        rule.runOnIdle { model.editProfile(profile) }
        val profileField = requireNotNull(rule.onNode(hasText(text(R.string.tunnels_name)) and hasSetTextAction())
            .fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.SetText].action)
        val profileSave = click(rule.onNodeWithText(text(R.string.common_save)))
        val profileClose = click(rule.onNodeWithText(text(R.string.common_close)))
        rule.runOnIdle { model.closeProfile(requireNotNull(model.state.profileDraft)); model.editProfile(profile) }
        val freshProfile = requireNotNull(model.state.profileDraft)
        rule.runOnIdle { profileField(androidx.compose.ui.text.AnnotatedString("stale")); profileSave(); profileClose(); assertSame(freshProfile, model.state.profileDraft) }
        rule.onNodeWithText(text(R.string.tunnels_profile_save_confirm)).assertDoesNotExist()
        rule.runOnIdle { model.closeProfile(freshProfile); model.editDefinition(profileId, definition) }
        val field = requireNotNull(rule.onNode(hasText(text(R.string.tunnels_name)) and hasSetTextAction())
            .fetchSemanticsNode().config[androidx.compose.ui.semantics.SemanticsActions.SetText].action)
        val save = click(rule.onNodeWithText(text(R.string.common_save)))
        val close = click(rule.onNodeWithText(text(R.string.common_close)))
        rule.runOnIdle { model.closeDefinition(requireNotNull(model.state.definitionDraft)); model.editDefinition(profileId, definition) }
        val fresh = requireNotNull(model.state.definitionDraft)
        rule.runOnIdle {
            field(androidx.compose.ui.text.AnnotatedString("stale")); save(); close(); profileSave(); profileClose()
            assertSame(fresh, model.state.definitionDraft); assertTrue(profileWrites.isEmpty()); assertTrue(definitionWrites.isEmpty())
        }
        rule.onNodeWithText(text(R.string.tunnels_definition_save_confirm)).assertDoesNotExist()
    }

    @Test fun installationCancellationRejectsDismissedAndReopenedReviewsAndSendsOnce() {
        runningInstallation = true
        start()
        rule.runOnIdle {
            model.requestInstallationCancellation(owner, operation)
            val old = requireNotNull(model.installationCancellation)
            model.dismissInstallationCancellation()
            model.requestInstallationCancellation(owner, operation)
            val current = requireNotNull(model.installationCancellation)
            model.cancelInstall(old)
            assertSame(current, model.installationCancellation)
            assertTrue(cancelledInstallationIds.isEmpty())
            model.cancelInstall(current)
            model.cancelInstall(current)
        }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle { assertEquals(listOf(operation.operationId), cancelledInstallationIds) }
    }

    @Test fun installationConfirmationBlocksConnectionPollingAndIsRevokedOnPause() {
        runningInstallation = true
        runningConnection = true
        start(); showPage()
        rule.runOnIdle {
            model.select(profileId)
            model.requestInstallationCancellation(owner, operation)
        }
        rule.waitForIdle()
        val before = profileReads
        val reads = installationReads
        Thread.sleep(3_800)
        rule.runOnIdle {
            assertEquals(before, profileReads)
            assertEquals(reads, installationReads)
            assertNotNull(model.installationCancellation)
        }
        val review = requireNotNull(model.installationCancellation)
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.runOnIdle {
            assertNull(model.installationCancellation)
            model.cancelInstall(review)
            assertTrue(cancelledInstallationIds.isEmpty())
        }
    }

    @Test fun cancelledAggregateReadNeverRestoresPreviousSuccessfulSnapshots() {
        start()
        for (stage in listOf("profiles", "definitions", "runtime", "frps")) {
            rule.runOnIdle { assertTrue(model.state.frps is ApiResult.Success); cancelledRead = stage }
            refresh()
            rule.runOnIdle {
                assertNull(model.state.facts); assertNull(model.state.runtime)
                assertNull(model.state.frps); assertNull(model.state.frpsAtMillis)
                assertFalse(model.state.busy)
                cancelledRead = null
            }
            refresh()
            rule.runOnIdle { assertTrue(model.state.facts is ApiResult.Success); assertTrue(model.state.frps is ApiResult.Success) }
        }
    }

    @Test fun frpsEditorReloadReviewExpiresOnPauseAndCannotConsumeReplacement() {
        savedCredentials = true
        start()
        showPage()
        rule.runOnIdle { model.editFrps() }
        rule.waitUntil(5_000) { !model.state.busy }
        fun open() {
            rule.onNodeWithText(text(R.string.tunnels_reload)).performScrollTo().performClick()
            rule.onNodeWithText(text(R.string.tunnels_reload_confirm)).assertExists()
        }
        open()
        val stale = click(editorConfirm())
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.onNodeWithText(text(R.string.tunnels_reload_confirm)).assertDoesNotExist()
        open()
        rule.runOnIdle { stale() }
        rule.onNodeWithText(text(R.string.tunnels_reload_confirm)).assertExists()
        rule.runOnIdle { editingRevision++ }
        editorConfirm().performClick()
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle { assertEquals("tunnel.revision_conflict", model.state.problemCode) }
    }

    @Test fun frpsEditorUsesCurrentRevisionWithoutCachingSecretsInOverview() {
        savedCredentials = true
        start()
        rule.runOnIdle {
            val overview = (model.state.frps as ApiResult.Success).value
            assertNull(overview.token)
            assertNull(overview.dashboardPassword)
            model.editFrps()
        }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle {
            assertEquals("current", model.state.frpsDraft?.token)
            assertEquals("private", model.state.frpsDraft?.password)
            assertTrue(requireNotNull(editorBuffer).all { it == '\u0000' })
            editingRevision++
            model.reloadFrpsDraft()
        }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle {
            assertEquals("tunnel.revision_conflict", model.state.problemCode)
            assertTrue(requireNotNull(editorBuffer).all { it == '\u0000' })
            model.closeFrps()
            assertNull(model.state.frpsDraft)
            assertNull(model.state.initialFrps)
        }
    }

    @Test fun cancelledFrpsReadKeepsDraftButRemovesOldServiceSnapshot() {
        start()
        rule.runOnUiThread { model.editFrps() }
        rule.waitUntil(5_000) { !model.state.busy }
        val draft = model.state.frpsDraft!!.copy(bindPort = "7443")
        rule.runOnUiThread { model.updateFrps(draft); cancelledRead = "frps"; model.observeFrps() }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle {
            assertNull(model.state.frps); assertNull(model.state.frpsAtMillis)
            assertEquals(draft, model.state.frpsDraft)
            cancelledRead = null
        }
        rule.runOnUiThread { model.observeFrps() }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle { assertTrue(model.state.frps is ApiResult.Success); assertEquals(draft, model.state.frpsDraft) }
    }

    @Test fun isolatedFrpsRejectionIsReportedAndExplicitRefreshRecovers() {
        start()
        rule.runOnIdle { frpsProblem = true }
        refresh()
        rule.runOnIdle {
            assertTrue(model.state.facts is ApiResult.Success); assertTrue(model.state.runtime is ApiResult.Success)
            assertEquals("tunnel.forbidden", model.state.problemCode); assertTrue(model.state.uncertain)
            frpsProblem = false
        }
        refresh()
        rule.runOnIdle { assertNull(model.state.problemCode); assertFalse(model.state.uncertain) }
    }

    @Test fun frpsPageStopsAutomaticReadsWhilePausedAndResumesInForeground() {
        runningFrps = true
        start()
        showPage()
        rule.waitUntil(5_000) { !model.state.busy }
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.onAllNodesWithText(context.getString(R.string.frps_server_tab)).filter(hasClickAction()).onFirst().performClick()
        val initial = frpsReads
        rule.waitUntil(8_000) { frpsReads > initial && !model.state.busy }
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.runOnUiThread { assertEquals(Lifecycle.State.STARTED, rule.activity.lifecycle.currentState) }
        rule.waitUntil(5_000) { !model.state.busy }
        val paused = frpsReads
        Thread.sleep(3_800)
        assertEquals("Paused page must not poll frps", paused, frpsReads)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.waitUntil(8_000) { frpsReads > paused && !model.state.busy }
    }

    @Test fun tokenEditorReadsCurrentProfileAndDiscardsOnPause() {
        configuredToken = true
        start()
        showPage()
        rule.onAllNodesWithText(text(R.string.workspace_tunnels)).filter(hasClickAction()).onFirst().performClick()
        rule.runOnIdle {
            assertNull((model.state.facts as ApiResult.Success).value.profiles.single().token)
            model.select(profileId)
        }
        rule.onNodeWithText(text(R.string.tunnels_token_set)).performScrollTo().performClick()
        rule.waitUntil(5_000) { tokenReads == 1 && !model.state.busy }
        rule.onNodeWithText("current-value").assertIsDisplayed()
        rule.onNodeWithText("stale-value").assertDoesNotExist()
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.waitForIdle()
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.onNodeWithText("current-value").assertDoesNotExist()
        assertEquals(1, tokenReads)
    }

    private fun showPage() {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        rule.setContent {
            CompositionLocalProvider(LocalAppContainer provides app.container) {
                MaterialTheme { TunnelsContent(model, owner, {}) }
            }
        }
        rule.waitUntil(5_000) { !model.state.busy }
    }
    private fun verifyBackgroundScheduling(reads: () -> Int) {
        val initial = reads()
        rule.waitUntil(8_000) { reads() > initial && !model.state.busy }
        rule.runOnUiThread {
            assertFalse("Observation failed: ${model.state.problemCode}, installationVerified=${model.state.installationVerified}", model.state.uncertain)
        }
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.runOnUiThread { assertEquals(Lifecycle.State.STARTED, rule.activity.lifecycle.currentState) }
        rule.waitUntil(5_000) { !model.state.busy }
        val paused = reads()
        Thread.sleep(3_800)
        assertEquals("Paused page must not schedule reads", paused, reads())
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        try { rule.waitUntil(8_000) { reads() > paused && !model.state.busy } }
        catch (failure: Throwable) {
            throw AssertionError("Resume reads=$paused -> ${reads()}, busy=${model.state.busy}, uncertain=${model.state.uncertain}, problem=${model.state.problemCode}, installationVerified=${model.state.installationVerified}, operation=${model.state.installation}", failure)
        }
    }
    @Test fun connectionObservationStopsWhilePausedAndResumesInForeground() {
        runningConnection = true
        start(); showPage()
        rule.runOnUiThread { model.select(profileId) }
        verifyBackgroundScheduling { profileReads }
    }
    @Test fun installationObservationStopsWhilePausedAndResumesInForeground() {
        runningInstallation = true
        start(); showPage()
        verifyBackgroundScheduling { installationReads }
    }
    @Test fun identicalRunningInstallationSamplesContinueUntilTerminalState() {
        runningInstallation = true
        completeInstallationAfterReads = 4
        start(); showPage()
        rule.waitUntil(12_000) { model.state.installation?.state == InstallationState.Succeeded && !model.state.busy }
        assertEquals(4, installationReads)
        Thread.sleep(2_000)
        assertEquals("Terminal operation must stop polling", 4, installationReads)
    }
    @Test fun cancelledInstallationReadRevokesVerificationAndExplicitPollRecovers() {
        runningInstallation = true
        start()
        rule.runOnUiThread { cancelledRead = "installation"; model.pollInstall() }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle {
            assertEquals(operation.operationId, model.state.installation?.operationId)
            assertFalse(model.state.installationVerified)
            cancelledRead = null
        }
        rule.runOnUiThread { model.pollInstall() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
    }
    @Test fun aggregateFailurePausesConnectionObservationUntilExplicitRecovery() {
        runningConnection = true
        start(); showPage()
        rule.runOnUiThread { model.select(profileId); frpsProblem = true }
        rule.waitUntil(8_000) { model.state.problemCode == "tunnel.forbidden" && !model.state.busy }
        val failed = profileReads
        Thread.sleep(3_800)
        assertEquals("Read rejection must remain until explicit recovery", failed, profileReads)
        rule.runOnUiThread { frpsProblem = false; model.refresh() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.problemCode == null && !model.state.uncertain }
        val recovered = profileReads
        rule.waitUntil(8_000) { profileReads > recovered }
    }
    @Test fun activeInstallationFailureRemainsVisibleWithoutLosingOriginalTask() {
        runningInstallation = true
        start()
        rule.runOnUiThread { activeInstallationFailure = true }
        refresh()
        rule.runOnIdle {
            assertTrue(model.state.uncertain)
            assertFalse(model.state.installationVerified)
            assertEquals(operation.operationId, model.state.installation?.operationId)
            activeInstallationFailure = false
            activeInstallationEmpty = true
            completeInstallationAfterReads = 1
        }
        refresh()
        rule.runOnIdle {
            assertEquals(InstallationState.Succeeded, model.state.installation?.state)
            assertTrue(model.state.installationVerified)
            assertEquals(listOf(operation.operationId), queriedInstallationIds)
            assertEquals(0, installationStarts)
        }
    }
    @Test fun recordsPageRefreshRecoversCancelledOriginalTaskWhenActiveListIsEmpty() {
        runningInstallation = true
        start(); showPage()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.onAllNodesWithText(context.getString(R.string.tunnels_records)).filter(hasClickAction()).onFirst()
            .performScrollTo().performClick().assertIsSelected()
        rule.runOnUiThread { cancelledRead = "installation"; model.pollInstall() }
        rule.waitUntil(8_000) { model.state.uncertain && !model.state.busy && !model.state.installationVerified }
        rule.onNodeWithText(context.getString(R.string.common_dismiss)).performClick()
        rule.onNodeWithText(operation.operationId).assertExists()
        rule.onNodeWithText(context.getString(R.string.tunnels_unknown)).assertExists()
        rule.runOnUiThread {
            cancelledRead = null
            activeInstallationEmpty = true
            completeInstallationAfterReads = installationReads + 1
        }
        rule.onAllNodesWithText(context.getString(R.string.common_refresh)).filter(hasClickAction()).onFirst().performClick()
        rule.waitUntil(5_000) { model.state.installationVerified && !model.state.busy && model.state.installation?.state == InstallationState.Succeeded }
        rule.runOnIdle {
            assertFalse(model.state.uncertain)
            assertTrue(queriedInstallationIds.isNotEmpty())
            assertTrue(queriedInstallationIds.all { it == operation.operationId })
            assertEquals(0, installationStarts)
        }
    }
    @Test fun frpsConfirmationPausesObservationAndIsWithdrawnAfterBackgroundOrRefresh() {
        runningFrps = true
        start(); showPage()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        fun text(id: Int) = context.getString(id)
        rule.onAllNodesWithText(text(R.string.frps_server_tab)).filter(hasClickAction()).onFirst().performClick()
        rule.onNodeWithText(text(R.string.frps_stop)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.frps_stop_confirm)).assertIsDisplayed()
        rule.waitForIdle()
        val before = frpsReads
        Thread.sleep(3_800)
        assertEquals(before, frpsReads)
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.runOnUiThread { assertEquals(Lifecycle.State.STARTED, rule.activity.lifecycle.currentState) }
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.onNodeWithText(text(R.string.frps_stop_confirm)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.frps_stop)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.frps_stop_confirm)).assertIsDisplayed()
        rule.runOnUiThread { model.observeFrps() }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.onNodeWithText(text(R.string.frps_stop_confirm)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, lifecycleWrites) }
    }
    @Test fun dismissedOrReplacedProfileConfirmationCannotDeleteOrCloseTheNextReview() {
        configuredToken = true
        start()
        showPage()
        rule.onAllNodesWithText(text(R.string.workspace_tunnels)).filter(hasClickAction()).onFirst().performClick()
        rule.runOnIdle { model.select(profileId) }
        fun open() {
            rule.onNodeWithText(text(R.string.common_delete)).performScrollTo().performClick()
            rule.onNodeWithText(text(R.string.tunnels_profile_delete_confirm)).assertExists()
        }
        open()
        val oldConfirm = click(editorConfirm())
        val oldDismiss = click(rule.onNodeWithText(text(R.string.common_cancel)))
        rule.runOnIdle { oldDismiss() }
        open()
        rule.runOnIdle { oldConfirm(); oldDismiss() }
        rule.runOnIdle { assertTrue(removals.isEmpty()); assertEquals(profileId, model.state.selectedId) }
        rule.onNodeWithText(text(R.string.tunnels_profile_delete_confirm)).assertExists()
        val stale = click(editorConfirm())
        rule.runOnIdle { model.select(null) }
        rule.onNodeWithText(text(R.string.tunnels_profile_delete_confirm)).assertDoesNotExist()
        rule.runOnIdle { model.select(profileId) }
        open()
        rule.runOnIdle { stale() }
        rule.runOnIdle { assertTrue(removals.isEmpty()) }
        val current = click(editorConfirm())
        rule.runOnIdle { current(); current() }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle {
            assertEquals(listOf(TunnelRoutes.PROFILE_TARGET), removals)
            assertEquals(profileId, model.state.selectedId)
            assertNotNull(model.state.problemCode)
        }
    }

    @Test fun profileConfirmationPausesObservationAndIsWithdrawnAfterBackgroundOrRefresh() {
        runningConnection = true
        start(); showPage()
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        fun text(id: Int) = context.getString(id)
        rule.onAllNodesWithText(text(R.string.workspace_tunnels)).filter(hasClickAction()).onFirst().performClick()
        rule.runOnUiThread { model.select(profileId) }
        rule.onNodeWithText(text(R.string.tunnels_stop)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.tunnels_stop_confirm)).assertIsDisplayed()
        rule.waitForIdle()
        val before = profileReads
        Thread.sleep(3_800)
        assertEquals(before, profileReads)
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.runOnUiThread { assertEquals(Lifecycle.State.STARTED, rule.activity.lifecycle.currentState) }
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.onNodeWithText(text(R.string.tunnels_stop_confirm)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.tunnels_stop)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.tunnels_stop_confirm)).assertIsDisplayed()
        rule.runOnUiThread { model.observe() }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.onNodeWithText(text(R.string.tunnels_stop_confirm)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, lifecycleWrites) }
    }
}
