package app.relaxkonos.mobile.ui.manage.docker

import androidx.activity.ComponentActivity
import android.accessibilityservice.AccessibilityService
import android.content.Intent
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import app.relaxkonos.mobile.ui.common.WorkspaceSection
import androidx.compose.ui.test.*
import androidx.compose.ui.semantics.SemanticsActions
import androidx.test.espresso.Espresso
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class DockerResourceCancellationFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: DockerResourceViewModel
    private var cancelRead = false
    private var writes = 0
    private val submittedChanges = mutableListOf<DockerResourceChange>()
    private var successWrite = false
    private var failAfterWrite = false
    private var readFailure: Exception? = null
    private var statusReads = 0
    private val createdVolumes = mutableListOf<DockerVolume>()
    private val receipt = DockerOperation(true, "", listOf("created"), false)
    private val active = mutableStateOf(true)
    private var pendingRead: CompletableDeferred<ApiResult<DockerStatus>>? = null
    private val containerId = "a".repeat(64)
    private val statsReads = java.util.concurrent.atomic.AtomicInteger()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    private class Storage : InstallationRequestStorage {
        private var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }
    private fun show(includeVolume: Boolean = false, resourceKind: DockerResourceKind = DockerResourceKind.Volumes) {
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.DOCKER), true),
                    AuthTokens("test-access", "test-refresh", null, null), workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun dockerStatus(serverUrl: String, accessToken: String): ApiResult<DockerStatus> {
                statusReads++
                readFailure?.let { throw it }
                pendingRead?.let { return it.await() }
                if (cancelRead) throw CancellationException("private cancelled read")
                return ApiResult.Success(DockerStatus(true, "", "28", "linux", "amd64"))
            }
            override suspend fun dockerContainers(serverUrl: String, accessToken: String): ApiResult<List<DockerContainer>> = ApiResult.Success(
                if (resourceKind == DockerResourceKind.Containers) listOf(DockerContainer(containerId, "review-container", "image", "running", "running")) else emptyList())
            override suspend fun dockerContainerDetails(serverUrl: String, accessToken: String, id: String): ApiResult<DockerContainerDetails> =
                ApiResult.Success(DockerContainerDetails(id, "review-container", "image", "", "running", "running", "", "", "",
                    emptyList(), emptyList(), emptyList(), emptyList(), emptyMap()))
            override suspend fun dockerContainerStats(serverUrl: String, accessToken: String, id: String): ApiResult<DockerContainerStats> {
                statsReads.incrementAndGet()
                return ApiResult.Success(DockerContainerStats(id, "0", "0", "0", "0"))
            }
            override suspend fun dockerImages(serverUrl: String, accessToken: String): ApiResult<List<DockerImage>> = ApiResult.Success(emptyList())
            override suspend fun dockerNetworks(serverUrl: String, accessToken: String): ApiResult<List<DockerNetwork>> = ApiResult.Success(emptyList())
            override suspend fun dockerVolumes(serverUrl: String, accessToken: String): ApiResult<List<DockerVolume>> = ApiResult.Success(
                (if (includeVolume) listOf(DockerVolume("review-volume", "local", "/review-volume")) else emptyList()) + createdVolumes)
            override suspend fun dockerVolumeDetails(serverUrl: String, accessToken: String, name: String): ApiResult<DockerVolumeDetails> =
                ApiResult.Success(DockerVolumeDetails(name, "local", "/review-volume", emptyList(), mapOf("review-label" to "private-review-value")))
            override suspend fun dockerContainerReview(serverUrl: String, accessToken: String, change: DockerResourceChange, target: DockerContainerDetails) =
                ApiResult.Success(DockerContainerReview(java.util.UUID.randomUUID().toString(), target.id, target.name, target.state,
                    requireNotNull(change.nativeAction), change.value, change.force, "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
            override suspend fun dockerImageRemovalReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
                ApiResult.Success(DockerImageRemovalReview(java.util.UUID.randomUUID().toString(), requireNotNull(change.target),
                    requireNotNull(change.value), "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
            override suspend fun dockerVolumeReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
                ApiResult.Success(DockerVolumeReview(java.util.UUID.randomUUID().toString(), requireNotNull(change.value ?: change.target),
                    requireNotNull(change.driver), requireNotNull(change.volumeAction), change.labels.toList(), "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
            override suspend fun dockerNetworkCreationReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
                ApiResult.Success(DockerNetworkCreationReview(java.util.UUID.randomUUID().toString(), requireNotNull(change.value),
                    requireNotNull(change.driver), "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
            override suspend fun dockerNetworkReview(serverUrl: String, accessToken: String, target: DockerNetworkDetails) =
                ApiResult.Success(DockerNetworkReview(java.util.UUID.randomUUID().toString(), target.id, target.name,
                    target.driver, target.scope, "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
            override suspend fun dockerChangeReceipt(serverUrl: String, accessToken: String, action: DockerResourceAction, operationId: String) =
                ApiResult.Success(DockerChangeReceipt(operationId, "verified", receipt))
            override suspend fun dockerResourceChange(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerOperation> {
                writes++
                submittedChanges += change
                if (!successWrite) throw CancellationException("private cancelled write")
                if (change.action == DockerResourceAction.CreateVolume) createdVolumes += DockerVolume(requireNotNull(change.value), requireNotNull(change.driver), "/review-created")
                if (failAfterWrite) readFailure = IllegalStateException("private verification failure")
                return ApiResult.Success(receipt)
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://docker-review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        val journal = DockerResourceJournal(Storage())
        val gate = DockerMutationGate(DockerControlJournal(Storage()), journal, DockerComposeJournal(Storage())) { ApiResult.Success(Unit) }
        rule.runOnUiThread {
            model = DockerResourceViewModel(session, DockerResourceRepository(gateway, session, journal, gate), gate)
            store.put("resources", model)
        }
        rule.setContent { MaterialTheme {
            WorkspaceSection(active.value) { DockerResourceContent(model, owner, {}, {}, {}, {}, resourceKind = resourceKind, active = active.value) }
            WorkspaceSection(!active.value) { Text("Other Docker resources") }
        } }
        rule.waitUntil(5_000) { model.state.facts != null && !model.state.busy }
    }
    @After fun cleanup() { rule.runOnUiThread { store.clear() } }
    private fun refresh() = rule.onNodeWithText(text(R.string.common_refresh)).performScrollTo().performClick()
    private fun openVolumeDraft(name: String = "review-data") {
        rule.onNodeWithText(text(R.string.docker_resources_create_volume)).performScrollTo().performClick()
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_resources_name))).performScrollTo().performTextInput(name)
        Espresso.closeSoftKeyboard()
        rule.waitForIdle()
    }
    private fun dialogButton(label: Int) = rule.onNode(hasText(text(label)) and hasClickAction() and hasAnyAncestor(isDialog()))
    private fun clickAction(node: SemanticsNodeInteraction) = requireNotNull(node.fetchSemanticsNode().config[SemanticsActions.OnClick].action)
    @Test fun oldDiscardCancelCannotWithdrawReopenedDecision() {
        show(); openVolumeDraft()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        val oldCancel = clickAction(dialogButton(R.string.common_cancel))
        dialogButton(R.string.common_cancel).performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        rule.runOnIdle { oldCancel() }
        rule.onNode(isDialog()).assertExists()
        dialogButton(R.string.common_cancel).performClick()
        rule.onNodeWithText("review-data").assertExists()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun discardedDraftReviewCannotCreateConfirmationForNewEditor() {
        show(); openVolumeDraft()
        val oldReview = clickAction(rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo())
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        dialogButton(R.string.docker_resources_discard).performClick()
        openVolumeDraft("new-data")
        rule.runOnIdle { oldReview(); assertEquals(0, writes); assertNull(model.confirmation) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("new-data").assertExists()
    }
    @Test fun oldReviewCannotConfirmEditedSnapshot() {
        show(); openVolumeDraft()
        val oldReview = clickAction(rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo())
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_resources_name))).performScrollTo().performTextReplacement("new-data")
        rule.runOnIdle { oldReview(); assertNull(model.confirmation); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        rule.runOnIdle { assertEquals("new-data", model.confirmation?.change?.value) }
    }
    @Test fun oldDiscardCannotClearNewDecisionOrDraft() {
        show(); openVolumeDraft()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        val oldDiscard = clickAction(dialogButton(R.string.docker_resources_discard))
        dialogButton(R.string.common_cancel).performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        rule.runOnIdle { oldDiscard() }
        rule.onNode(isDialog()).assertExists()
        dialogButton(R.string.common_cancel).performClick()
        rule.onNodeWithText("review-data").assertExists()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun discardedFieldCallbackCannotOverwriteNewDraft() {
        show(); openVolumeDraft()
        val oldField = requireNotNull(rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_resources_name)))
            .fetchSemanticsNode().config[SemanticsActions.SetText].action)
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        dialogButton(R.string.docker_resources_discard).performClick()
        openVolumeDraft("new-data")
        rule.runOnIdle { oldField(androidx.compose.ui.text.AnnotatedString("stale-data")) }
        rule.onNodeWithText("new-data").assertExists()
        rule.onNodeWithText("stale-data").assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun resumedEditorRejectsOldCallbacksBeforeRedrawAndPreservesCurrentSubmission() {
        show()
        val oldOpen = clickAction(rule.onNodeWithText(text(R.string.docker_resources_create_volume)).performScrollTo())
        openVolumeDraft()
        val oldField = requireNotNull(rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_resources_name)))
            .fetchSemanticsNode().config[SemanticsActions.SetText].action)
        val oldReview = clickAction(rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo())
        val oldCancel = clickAction(rule.onNodeWithText(text(R.string.common_cancel)))
        val activity = rule.activity
        var checkedResume = false
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                oldField(androidx.compose.ui.text.AnnotatedString("stale-data")); oldReview(); oldCancel(); oldOpen()
                assertNull(model.confirmation); assertEquals(0, writes); checkedResume = true
            }
        }
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread {
                oldField(androidx.compose.ui.text.AnnotatedString("paused-data")); oldReview(); oldCancel(); oldOpen()
                assertNull(model.confirmation); assertEquals(0, writes)
                activity.lifecycle.addObserver(observer)
            }
            rule.mainClock.autoAdvance = true
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally {
            rule.mainClock.autoAdvance = true
            rule.runOnUiThread { activity.lifecycle.removeObserver(observer) }
        }
        rule.runOnIdle { assertTrue(checkedResume); oldReview(); oldCancel(); oldOpen() }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("review-data").assertExists()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.docker_resources_driver) + " · local") and hasAnyAncestor(isDialog())).assertExists()
        rule.onNodeWithText(context.getString(R.string.docker_resources_confirm, text(R.string.workspace_records))).assertExists()
        val submit = clickAction(dialogButton(R.string.docker_resources_create_volume))
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.runOnIdle { assertEquals(listOf("review-data"), submittedChanges.map { it.value }); assertEquals(1, writes) }
    }
    @Test fun oldCloseCannotDismissReopenedVolumeReview() {
        show()
        openVolumeDraft()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        val close = rule.onNode(hasText(text(R.string.common_cancel)) and hasClickAction() and hasAnyAncestor(isDialog()))
        val oldClose = requireNotNull(close.fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        close.performClick()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        val fresh = requireNotNull(model.confirmation)
        rule.runOnIdle { oldClose(); assertSame(fresh, model.confirmation); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertExists()
        val submit = requireNotNull(dialogButton(R.string.docker_resources_create_volume).fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.runOnIdle { assertEquals(1, writes); assertEquals(DockerResourceAction.CreateVolume, model.state.pending.single().action) }
    }
    @Test fun renameReviewShowsBothNamesAndExactIdBeforeSubmitting() {
        show(resourceKind = DockerResourceKind.Containers)
        rule.runOnIdle { model.select(DockerResourceKind.Containers, containerId) }
        rule.waitUntil(5_000) { model.state.target?.container != null && !model.state.busy }
        rule.onNodeWithText(text(R.string.docker_resources_rename)).performScrollTo().performClick()
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_resources_name)))
            .performScrollTo().performTextReplacement("new-container")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        for (value in listOf("review-container", context.getString(R.string.docker_resources_new_name, "new-container"), containerId))
            rule.onNode(hasText(value) and hasAnyAncestor(isDialog())).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes) }
        dialogButton(R.string.docker_resources_rename).performClick()
        rule.waitUntil(5_000) { !model.state.busy && submittedChanges.isNotEmpty() }
        rule.runOnIdle {
            assertEquals(DockerResourceChange(DockerResourceAction.RenameContainer, containerId, "new-container"), submittedChanges.single().copy(review = null))
        }
    }
    @Test fun backgroundStatsTimerStopsWithoutComposeFramesAndResumes() {
        show(resourceKind = DockerResourceKind.Containers)
        rule.runOnIdle { model.select(DockerResourceKind.Containers, containerId) }
        rule.waitUntil(5_000) { model.state.stats != null && !model.state.busy }
        rule.waitForIdle()
        val activity = rule.activity
        val stage = java.util.concurrent.atomic.AtomicReference(Lifecycle.State.RESUMED)
        rule.runOnUiThread { activity.lifecycle.addObserver(LifecycleEventObserver { owner, _ -> stage.set(owner.lifecycle.currentState) }) }
        val resume = Intent(context, activity.javaClass).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_REORDER_TO_FRONT or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        var before = 0
        rule.mainClock.autoAdvance = false
        try {
            assertTrue(InstrumentationRegistry.getInstrumentation().uiAutomation.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME))
            rule.waitUntil(5_000) { stage.get() == Lifecycle.State.CREATED }
            before = statsReads.get()
            android.os.SystemClock.sleep(3_500)
            assertEquals(before, statsReads.get())
        } finally {
            try { context.startActivity(resume) } finally { rule.mainClock.autoAdvance = true }
        }
        rule.waitUntil(8_000) { stage.get() == Lifecycle.State.RESUMED && statsReads.get() > before && !model.state.busy }
        rule.runOnIdle { assertEquals(containerId, model.state.target?.id); assertNull(model.state.problem); assertEquals(0, writes) }
    }
    @Test fun hiddenResourcePageWithdrawsConfirmationAndPreservesVolumeDraft() {
        show()
        openVolumeDraft()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        val old = requireNotNull(model.confirmation)
        rule.runOnIdle { active.value = false }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("Other Docker resources").assertIsDisplayed()
        rule.runOnIdle { assertNull(model.confirmation); model.change(old); assertEquals(0, writes) }
        rule.runOnIdle { active.value = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("review-data").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        rule.runOnIdle { active.value = false }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { active.value = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("review-data").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    private fun pauseAndResume() {
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
    }
    @Test fun pausedResourceConfirmationRequiresNewReviewAndKeepsDraft() {
        show()
        openVolumeDraft()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        val old = requireNotNull(model.confirmation)
        pauseAndResume()
        rule.runOnIdle { assertNull(model.confirmation); model.change(old); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("review-data").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        dialogButton(R.string.docker_resources_create_volume).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.runOnIdle { model.change(old); assertEquals(1, writes) }
    }
    @Test fun hiddenReadFailureDoesNotCoverOtherResourcePageAndStillRequiresRefresh() {
        show()
        val response = CompletableDeferred<ApiResult<DockerStatus>>()
        rule.runOnIdle { pendingRead = response; model.refresh() }
        rule.waitUntil(5_000) { model.state.busy }
        rule.runOnIdle { active.value = false; response.complete(ApiResult.Transport(null)) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.problem != null }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("Other Docker resources").assertIsDisplayed()
        rule.runOnIdle { active.value = true }
        dismissFailure()
        rule.runOnIdle { pendingRead = null }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.docker_resources_create_volume)).performScrollTo().assertIsEnabled()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun hiddenAndPausedResourceDetailsRemaskSensitiveLabels() {
        show(includeVolume = true)
        rule.runOnIdle { model.select(DockerResourceKind.Volumes, "review-volume") }
        rule.waitUntil(5_000) { !model.state.busy && model.state.target != null }
        rule.onNodeWithText(text(R.string.docker_resources_show_sensitive)).performScrollTo().performClick()
        rule.onNodeWithText("review-label=private-review-value").performScrollTo().assertIsDisplayed()
        pauseAndResume()
        rule.onNodeWithText("review-label=private-review-value").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_resources_show_sensitive)).performScrollTo().performClick()
        rule.onNodeWithText("review-label=private-review-value").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { active.value = false }
        rule.onNodeWithText("Other Docker resources").assertIsDisplayed()
        rule.runOnIdle { active.value = true }
        rule.onNodeWithText("review-label=private-review-value").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_resources_show_sensitive)).performScrollTo().performClick()
        rule.onNodeWithText("review-label=private-review-value").performScrollTo().assertIsDisplayed()
        pauseAndResume()
        rule.onNodeWithText("review-label=private-review-value").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_resources_show_sensitive)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    private fun dismissFailure() {
        rule.onNodeWithText(text(R.string.common_dismiss)).assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.docker_control_unverified)).assertIsDisplayed()
        rule.onNode(hasClickAction() and hasText(text(R.string.docker_resources_create_volume))).assertDoesNotExist()
    }
    @Test fun cancelledRefreshRemovesActionsUntilExplicitRecovery() {
        show()
        rule.runOnIdle { cancelRead = true }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts == null }
        dismissFailure()
        rule.runOnIdle { cancelRead = false }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.docker_resources_create_volume)).performScrollTo().assertIsEnabled()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun cancelledCreationKeepsMarkerAndRefreshDoesNotReplay() {
        show()
        openVolumeDraft()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        dialogButton(R.string.docker_resources_create_volume).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isNotEmpty() }
        dismissFailure()
        refresh()
        rule.onNode(hasClickAction() and hasText(text(R.string.docker_resources_discard))).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.docker_resources_create_volume)).performScrollTo().assertIsNotEnabled()
        rule.runOnIdle { assertEquals(1, writes); assertEquals(1, model.state.pending.size) }
    }
    private fun createVolume() {
        rule.onNodeWithText(text(R.string.docker_resources_create_volume)).performScrollTo().performClick()
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_resources_name))).performScrollTo().performTextInput("created-data")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.docker_resources_review)).performScrollTo().performClick()
        dialogButton(R.string.docker_resources_create_volume).performClick()
    }
    @Test fun resourceCreationClosesSubmittedDraftAndUsesOneVerification() {
        show(); successWrite = true
        val before = statusReads
        createVolume()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.onNodeWithText(text(R.string.docker_resources_review)).assertDoesNotExist()
        rule.onNodeWithText("created-data").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(3, statusReads - before); assertEquals(receipt, model.state.result); assertEquals(1, writes); assertTrue(model.state.pending.isEmpty()) }
    }
    @Test fun resourceReceiptSurvivesVerificationFailureAndRefreshCannotReplayCreation() {
        show(); successWrite = true; failAfterWrite = true
        createVolume()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.onNodeWithText(text(R.string.docker_control_refresh_failed)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.docker_resources_review)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.runOnIdle { readFailure = null }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.docker_resources_create_volume)).performScrollTo().assertIsNotEnabled()
        rule.runOnIdle { assertEquals(receipt, model.state.result); assertEquals(1, model.state.pending.size); assertEquals(1, writes) }
    }
    @Test fun repeatedImmediateReadFailureReopensResourceFeedback() {
        show()
        rule.runOnIdle { cancelRead = true; model.refresh() }
        rule.onNode(isDialog()).assertExists()
        val dismiss = rule.onNodeWithText(text(R.string.common_dismiss)).fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.runOnIdle { dismiss(); model.refresh() }
        rule.onNode(isDialog()).assertExists()
        rule.runOnIdle { assertNull(model.state.facts); assertFalse(model.state.busy); assertEquals(0, writes) }
    }

}
