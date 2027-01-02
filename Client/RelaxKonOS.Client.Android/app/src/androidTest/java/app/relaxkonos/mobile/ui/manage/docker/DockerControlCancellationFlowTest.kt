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
import androidx.compose.runtime.CompositionLocalProvider
import app.relaxkonos.mobile.ui.common.WorkspaceSection
import app.relaxkonos.mobile.ui.common.LocalAppContainer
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
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class DockerControlCancellationFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: DockerControlViewModel
    private lateinit var operationIndex: OperationIndex
    private var cancelRead = false
    private var writes = 0
    private var unknownMirrorWrite = false
    private val mirrorRequests = mutableListOf<DockerMirrorRequest>()
    private var statusReads = 0
    private var failAfterMirrorCreate = false
    private var successfulEngineAction = false
    private var readFailure: Exception? = null
    private var mirrors = emptyList<DockerImageMirror>()
    private val section = mutableStateOf("overview")
    private var pendingRead: CompletableDeferred<ApiResult<DockerStatus>>? = null
    private val operationReads = java.util.concurrent.atomic.AtomicInteger()
    private var terminalOperation = false
    private var failFactsAfterInstallation = false
    private val operation = InstallationOperation("11111111-1111-1111-1111-111111111111", InstallationService.Docker,
        InstallationKind.Install, InstallationState.Running, InstallationStage.Installing, null, null, 1, 1, null, true)
    private val tasks = mutableMapOf(operation.operationId to operation)
    private val cancellations = mutableListOf<String>()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    private class Storage : InstallationRequestStorage {
        private var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }
    private val facts = DockerControlFacts(DockerStatus(true, "", "28", "linux", "amd64"), emptyList())
    private fun show(includeMirrors: Boolean = false, includeRecords: Boolean = false, unknownInstallation: Boolean = false,
        unknownKind: InstallationKind = InstallationKind.Install) {
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.DOCKER), true),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun dockerStatus(serverUrl: String, accessToken: String): ApiResult<DockerStatus> {
                statusReads++
                readFailure?.let { throw it }
                pendingRead?.let { return it.await() }
                if (cancelRead) throw CancellationException("private cancelled read")
                return ApiResult.Success(facts.status)
            }
            override suspend fun activeInstallation(serverUrl: String, accessToken: String, service: InstallationService): ApiResult<InstallationOperation?> = ApiResult.Success(null)
            override suspend fun installation(serverUrl: String, accessToken: String, operationId: String): ApiResult<InstallationOperation> {
                operationReads.incrementAndGet()
                if (failFactsAfterInstallation) readFailure = IllegalStateException("private post-installation failure")
                val task = tasks[operationId] ?: return ApiResult.Problem(404, "installation.missing", null)
                return ApiResult.Success(if (terminalOperation) task.copy(state = InstallationState.Succeeded, stage = InstallationStage.Completed, completedAtMillis = 2) else task)
            }
            override suspend fun cancelInstallation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<InstallationOperation> {
                cancellations += operationId
                return ApiResult.Success(requireNotNull(tasks[operationId]).copy(state = InstallationState.Cancelled, stage = InstallationStage.Cancelled, completedAtMillis = 2))
            }
            override suspend fun dockerMirrors(serverUrl: String, accessToken: String): ApiResult<List<DockerImageMirror>> = ApiResult.Success(mirrors)
            override suspend fun dockerCreateMirror(serverUrl: String, accessToken: String, request: DockerMirrorRequest): ApiResult<DockerImageMirror> {
                writes++
                mirrorRequests += request
                if (unknownMirrorWrite) return ApiResult.Transport(null)
                val created = DockerImageMirror("33333333-3333-3333-3333-333333333333", request.name, request.endpoint, false)
                mirrors = listOf(created)
                if (failAfterMirrorCreate) readFailure = IllegalStateException("private verification failure")
                return ApiResult.Success(created)
            }
            override suspend fun dockerEngineReview(serverUrl: String, accessToken: String, action: DockerEngineAction) =
                ApiResult.Success(DockerEngineReview(java.util.UUID.randomUUID().toString(), action, "A".repeat(64),
                    System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
            override suspend fun dockerEngineReceipt(serverUrl: String, accessToken: String, operationId: String) =
                ApiResult.Problem(404, "not_found", null)
            override suspend fun dockerEngineApply(serverUrl: String, accessToken: String, review: DockerEngineReview): ApiResult<DockerChangeReceipt> {
                writes++
                if (successfulEngineAction) return ApiResult.Success(DockerChangeReceipt(review.operationId, "verified", DockerOperation(true, "", emptyList(), false)))
                throw CancellationException("private cancelled write")
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://docker-control-review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        val elevation = ElevationRepository(gateway, session, app.container.vault, UsageMemoryStore(InMemoryUsageMemoryStorage()))
        val controlJournal = DockerControlJournal(Storage())
        val resourceJournal = DockerResourceJournal(Storage())
        val gate = DockerMutationGate(controlJournal, resourceJournal, DockerComposeJournal(Storage())) { ApiResult.Success(Unit) }
        val index = OperationIndex(object : OperationIndexStorage {
            private var bytes: ByteArray? = null
            override fun read() = bytes
            override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
        })
        operationIndex = index
        val installationJournal = InstallationRequestJournal(Storage())
        if (unknownInstallation) {
            val pending = installationJournal.begin(owner, InstallationService.Docker, unknownKind, "review-installation")
            installationJournal.update(pending.copy(attempted = true))
        }
        rule.runOnUiThread {
            model = DockerControlViewModel(session, DockerControlRepository(gateway, session, controlJournal, gate),
                DockerResourceRepository(gateway, session, resourceJournal, gate),
                InstallationRepository(gateway, session, elevation, index, installationJournal), index, gate, ElevationAnswerProvider.Declines)
            store.put("firewall", model)
        }
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides app.container) { MaterialTheme {
            WorkspaceSection(section.value == "overview") { DockerControlContent(model, owner, {}, active = section.value == "overview") }
            if (includeMirrors) WorkspaceSection(section.value == "mirrors") { DockerControlContent(model, owner, {}, mirrorsOnly = true, active = section.value == "mirrors") }
            if (includeRecords) WorkspaceSection(section.value == "records") { DockerControlContent(model, owner, {}, recordsOnly = true, active = section.value == "records") }
            WorkspaceSection(section.value == "other") { Text("Other Docker resources") }
        } } }
        rule.waitUntil(5_000) { model.state.facts != null && !model.state.busy }
    }
    @After fun cleanup() { rule.runOnUiThread { store.clear() } }
    private fun refresh() = rule.onNodeWithText(text(R.string.common_refresh)).performScrollTo().performClick()
    private fun restoreInstallation(id: String, identified: Boolean) {
        val form = requireNotNull(model.requestRecovery(requireNotNull(model.state.owner)))
        model.changeRecoveryId(form, id)
        if (identified) model.identifyRecovery(form, form.draft, true)
        model.submitRecovery(form, form.draft)
    }
    private fun openMirrorDraft(name: String = "Review mirror", endpoint: String = "mirror.review.invalid") {
        rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo().performClick()
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_name))).performScrollTo().performTextInput(name)
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_endpoint))).performScrollTo().performTextInput(endpoint)
        Espresso.closeSoftKeyboard()
    }
    private fun dialogButton(label: Int) = rule.onNode(hasText(text(label)) and hasClickAction() and hasAnyAncestor(isDialog()))
    private fun clickAction(node: SemanticsNodeInteraction) = requireNotNull(node.fetchSemanticsNode().config[SemanticsActions.OnClick].action)
    private fun openRecovery(id: String = operation.operationId) {
        rule.onNodeWithText(text(R.string.installation_recover)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.installation_operation_id)).performTextReplacement(id)
        Espresso.closeSoftKeyboard()
    }
    @Test fun unsupportedRecoveryActionCannotRevealHiddenReceiptAndCurrentInstallStillRecovers() {
        show(includeRecords = true)
        val repair = operation.copy(operationId = "22222222-2222-2222-2222-222222222222", kind = InstallationKind.Repair)
        rule.runOnIdle {
            section.value = "records"; tasks[repair.operationId] = repair
            val owner = requireNotNull(model.state.owner)
            operationIndex.record(owner, OperationDomain.Installation, InstallationService.Docker.name, repair.operationId)
            operationIndex.hide(owner, operationIndex.forOwner(owner).single())
        }
        openRecovery(repair.operationId); dialogButton(R.string.common_refresh).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.problem != null }
        rule.runOnIdle {
            assertTrue(operationIndex.forOwner(requireNotNull(model.state.owner)).isEmpty())
            assertFalse(model.state.installationVerified); assertNull(model.state.installation); assertEquals(0, writes)
        }
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        openRecovery(operation.operationId); dialogButton(R.string.common_refresh).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        rule.runOnIdle {
            assertEquals(listOf(operation.operationId), operationIndex.forOwner(requireNotNull(model.state.owner)).map { it.operationId })
            assertEquals(0, writes); assertTrue(cancellations.isEmpty())
        }
    }
    @Test fun unsupportedOriginalActionRemainsPendingWithoutQueryOrIndexRegistration() {
        show(includeRecords = true, unknownInstallation = true, unknownKind = InstallationKind.Repair)
        rule.runOnIdle { section.value = "records"; tasks[operation.operationId] = operation.copy(kind = InstallationKind.Repair) }
        openRecovery(); rule.onNode(isToggleable() and hasAnyAncestor(isDialog())).performClick()
        dialogButton(R.string.common_refresh).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.problem != null }
        rule.runOnIdle {
            assertEquals(0, operationReads.get()); assertTrue(model.state.pendingInstallation)
            assertTrue(operationIndex.forOwner(requireNotNull(model.state.owner)).isEmpty()); assertEquals(0, writes)
        }
    }
    @Test fun oldRecoveryCloseCannotDismissReopenedForm() {
        show(includeRecords = true); rule.runOnIdle { section.value = "records" }; openRecovery()
        val oldClose = clickAction(dialogButton(R.string.common_cancel))
        dialogButton(R.string.common_cancel).performClick()
        openRecovery()
        rule.runOnIdle { oldClose() }
        rule.onNode(isDialog()).assertExists()
        rule.runOnIdle { assertEquals(0, operationReads.get()); assertEquals(0, writes) }
    }
    @Test fun oldRecoverySubmitCannotReadEditedId() {
        show(includeRecords = true); rule.runOnIdle { section.value = "records" }; openRecovery()
        val oldSubmit = clickAction(dialogButton(R.string.common_refresh))
        val next = operation.copy(operationId = "22222222-2222-2222-2222-222222222222")
        rule.runOnIdle { tasks[next.operationId] = next }
        rule.onNodeWithText(text(R.string.installation_operation_id)).performTextReplacement(next.operationId)
        rule.runOnIdle { oldSubmit(); assertEquals(0, operationReads.get()); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertExists()
        dialogButton(R.string.common_refresh).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.operationId == next.operationId }
    }
    @Test fun oldRecoverySubmitCannotReadReopenedForm() {
        show(includeRecords = true); rule.runOnIdle { section.value = "records" }; openRecovery()
        val oldSubmit = clickAction(dialogButton(R.string.common_refresh))
        dialogButton(R.string.common_cancel).performClick()
        openRecovery()
        rule.runOnIdle { oldSubmit(); assertEquals(0, operationReads.get()); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertExists()
    }
    @Test fun recoveryIdentificationIsRevokedWhenIdChanges() {
        show(includeRecords = true, unknownInstallation = true); rule.runOnIdle { section.value = "records" }; openRecovery()
        rule.onNode(isToggleable() and hasAnyAncestor(isDialog())).performClick().assertIsOn()
        rule.onNodeWithText(text(R.string.installation_operation_id)).performTextReplacement("22222222-2222-2222-2222-222222222222")
        rule.onNode(isToggleable() and hasAnyAncestor(isDialog())).assertIsOff()
        dialogButton(R.string.common_refresh).assertIsNotEnabled()
        rule.runOnIdle { assertEquals(0, operationReads.get()); assertTrue(model.state.pendingInstallation) }
    }
    @Test fun oldRecoveryCheckboxCannotIdentifyChangedIdAndCurrentSubmitReadsOnce() {
        show(includeRecords = true, unknownInstallation = true); rule.runOnIdle { section.value = "records" }; openRecovery()
        val checkbox = rule.onNode(isToggleable() and hasAnyAncestor(isDialog()))
        val oldCheck = clickAction(checkbox)
        checkbox.performClick().assertIsOn()
        val next = operation.copy(operationId = "22222222-2222-2222-2222-222222222222")
        rule.runOnIdle { tasks[next.operationId] = next }
        rule.onNodeWithText(text(R.string.installation_operation_id)).performTextReplacement(next.operationId)
        rule.runOnIdle { oldCheck(); assertFalse(requireNotNull(model.recoveryForm).draft.identified); assertEquals(0, operationReads.get()) }
        rule.onNode(isToggleable() and hasAnyAncestor(isDialog())).assertIsOff().performClick()
        val submit = clickAction(dialogButton(R.string.common_refresh))
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && !model.state.pendingInstallation && model.state.installation?.operationId == next.operationId }
        rule.runOnIdle { assertEquals(1, operationReads.get()); assertEquals(0, writes); assertTrue(cancellations.isEmpty()) }
    }
    @Test fun recoveryFormPausesObservationAndCloseResumesOriginalTask() {
        show(includeRecords = true)
        rule.runOnIdle { section.value = "records"; restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        openRecovery()
        val before = operationReads.get()
        android.os.SystemClock.sleep(1_800)
        rule.runOnIdle { assertEquals(before, operationReads.get()) }
        dialogButton(R.string.common_cancel).performClick()
        rule.waitUntil(5_000) { operationReads.get() > before && !model.state.busy }
        rule.runOnIdle { assertEquals(operation.operationId, model.state.installation?.operationId); assertEquals(0, writes) }
    }
    @Test fun pausedRecoveryCallbacksCannotAffectFreshFormBeforeOrAfterRedraw() {
        show(includeRecords = true); rule.runOnIdle { section.value = "records" }
        val oldOpen = clickAction(rule.onNodeWithText(text(R.string.installation_recover)).performScrollTo())
        openRecovery()
        val oldSubmit = clickAction(dialogButton(R.string.common_refresh))
        val oldClose = clickAction(dialogButton(R.string.common_cancel))
        val oldField = requireNotNull(rule.onNodeWithText(text(R.string.installation_operation_id)).fetchSemanticsNode().config[SemanticsActions.SetText].action)
        var checkedResume = false
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                oldSubmit(); oldClose(); oldOpen(); assertNull(model.recoveryForm); assertEquals(0, operationReads.get()); checkedResume = true
            }
        }
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { oldSubmit(); oldClose(); oldOpen(); assertNull(model.recoveryForm); rule.activity.lifecycle.addObserver(observer) }
            rule.mainClock.autoAdvance = true
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally {
            rule.mainClock.autoAdvance = true
            rule.runOnUiThread { rule.activity.lifecycle.removeObserver(observer) }
        }
        rule.runOnIdle { assertTrue(checkedResume); assertEquals(0, operationReads.get()) }
        val next = operation.copy(operationId = "22222222-2222-2222-2222-222222222222")
        rule.runOnIdle { tasks[next.operationId] = next }
        openRecovery(next.operationId)
        val fresh = requireNotNull(model.recoveryForm)
        rule.runOnIdle {
            oldSubmit(); oldClose(); oldField(androidx.compose.ui.text.AnnotatedString(operation.operationId))
            assertSame(fresh, model.recoveryForm); assertEquals(next.operationId, fresh.draft.id); assertEquals(0, operationReads.get())
        }
        val submit = clickAction(dialogButton(R.string.common_refresh))
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.operationId == next.operationId }
        rule.runOnIdle { assertEquals(1, operationReads.get()); assertEquals(0, writes) }
    }
    @Test fun selectedMirrorReviewDistinguishesEndpointsAndKeepsEditsOnCancel() {
        val id = "33333333-3333-3333-3333-333333333333"
        mirrors = listOf(DockerImageMirror(id, "Current mirror", "old.review.invalid", true))
        show(includeMirrors = true)
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNodeWithText(text(R.string.docker_control_edit_mirror)).performScrollTo().performClick()
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_endpoint)))
            .performScrollTo().performTextReplacement("new.review.invalid")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.common_save)).performScrollTo().performClick()
        for (value in listOf(text(R.string.docker_control_before), "old.review.invalid",
                text(R.string.docker_control_after), "new.review.invalid", text(R.string.docker_control_mirror_warning))) {
            rule.onNode(hasText(value) and hasAnyAncestor(isDialog())).performScrollTo().assertIsDisplayed()
        }
        dialogButton(R.string.common_save).assertIsEnabled()
        rule.runOnIdle {
            val change = requireNotNull(model.confirmation).change
            assertEquals(id, change.target)
            assertEquals("new.review.invalid", change.mirror?.endpoint)
        }
        dialogButton(R.string.common_cancel).performClick()
        rule.onNode(hasSetTextAction() and hasText("new.review.invalid")).assertExists()
        rule.runOnIdle { assertNull(model.confirmation); assertEquals(0, writes) }
    }
    @Test fun oldMirrorDiscardCancelCannotWithdrawReopenedDecision() {
        show(includeMirrors = true); rule.runOnIdle { section.value = "mirrors" }; openMirrorDraft()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        val oldCancel = clickAction(dialogButton(R.string.editor_continue_editing))
        dialogButton(R.string.editor_continue_editing).performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        rule.runOnIdle { oldCancel() }
        rule.onNode(isDialog()).assertExists()
        dialogButton(R.string.editor_continue_editing).performClick()
        rule.onNodeWithText("Review mirror").assertExists()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun oldMirrorDiscardCannotConsumeReopenedDecision() {
        show(includeMirrors = true); rule.runOnIdle { section.value = "mirrors" }; openMirrorDraft()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        val oldDiscard = clickAction(dialogButton(R.string.editor_discard_changes))
        dialogButton(R.string.editor_continue_editing).performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        rule.runOnIdle { oldDiscard() }
        rule.onNode(isDialog()).assertExists()
        dialogButton(R.string.editor_continue_editing).performClick()
        rule.onNodeWithText("Review mirror").assertExists()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun discardedMirrorSaveCannotCreateConfirmationForNewDraft() {
        show(includeMirrors = true); rule.runOnIdle { section.value = "mirrors" }; openMirrorDraft()
        val oldSave = clickAction(rule.onNodeWithText(text(R.string.common_save)).performScrollTo())
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        dialogButton(R.string.editor_discard_changes).performClick()
        openMirrorDraft("New mirror", "new.review.invalid")
        rule.runOnIdle { oldSave(); assertNull(model.confirmation); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("New mirror").assertExists()
    }
    @Test fun oldMirrorSaveCannotConfirmEditedEndpoint() {
        show(includeMirrors = true); rule.runOnIdle { section.value = "mirrors" }; openMirrorDraft()
        val oldSave = clickAction(rule.onNodeWithText(text(R.string.common_save)).performScrollTo())
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_endpoint))).performScrollTo().performTextReplacement("new.review.invalid")
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { oldSave(); assertNull(model.confirmation); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_save)).performScrollTo().performClick()
        rule.runOnIdle { assertEquals("new.review.invalid", model.confirmation?.change?.mirror?.endpoint) }
    }
    @Test fun discardedMirrorFieldCannotOverwriteNewDraft() {
        show(includeMirrors = true); rule.runOnIdle { section.value = "mirrors" }; openMirrorDraft()
        val oldField = requireNotNull(rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_name)))
            .fetchSemanticsNode().config[SemanticsActions.SetText].action)
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        dialogButton(R.string.editor_discard_changes).performClick()
        openMirrorDraft("New mirror", "new.review.invalid")
        rule.runOnIdle { oldField(androidx.compose.ui.text.AnnotatedString("Stale mirror")) }
        rule.onNodeWithText("New mirror").assertExists()
        rule.onNodeWithText("Stale mirror").assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun mirrorResumeRejectsOldCallbacksAndCurrentUnknownSaveRetainsDraft() {
        show(includeMirrors = true); rule.runOnIdle { section.value = "mirrors" }
        val oldOpen = clickAction(rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo())
        openMirrorDraft()
        val oldField = requireNotNull(rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_name)))
            .fetchSemanticsNode().config[SemanticsActions.SetText].action)
        val oldSave = clickAction(rule.onNodeWithText(text(R.string.common_save)).performScrollTo())
        val oldCancel = clickAction(rule.onNodeWithText(text(R.string.common_cancel)))
        var checkedResume = false
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                oldField(androidx.compose.ui.text.AnnotatedString("Stale mirror")); oldSave(); oldCancel(); oldOpen()
                assertNull(model.confirmation); assertEquals(0, writes); checkedResume = true
            }
        }
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread {
                oldField(androidx.compose.ui.text.AnnotatedString("Paused mirror")); oldSave(); oldCancel(); oldOpen()
                assertNull(model.confirmation); assertEquals(0, writes)
                rule.activity.lifecycle.addObserver(observer)
            }
            rule.mainClock.autoAdvance = true
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally {
            rule.mainClock.autoAdvance = true
            rule.runOnUiThread { rule.activity.lifecycle.removeObserver(observer) }
        }
        rule.runOnIdle { assertTrue(checkedResume); oldSave(); oldCancel(); oldOpen(); unknownMirrorWrite = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("Review mirror").assertExists()
        rule.onNodeWithText("mirror.review.invalid").assertExists()
        rule.onNodeWithText(text(R.string.common_save)).performScrollTo().performClick()
        val submit = clickAction(dialogButton(R.string.docker_control_add_mirror))
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText("Review mirror").assertExists()
        rule.onNodeWithText("mirror.review.invalid").assertExists()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.runOnIdle {
            assertEquals(listOf(DockerMirrorRequest("Review mirror", "mirror.review.invalid")), mirrorRequests)
            assertEquals(1, writes)
        }
        refresh()
        rule.onNodeWithText(text(R.string.docker_control_discard_note)).assertIsDisplayed()
        dialogButton(R.string.editor_discard_changes).performClick()
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle { assertEquals(1, writes); assertEquals(1, model.state.pending.size) }
    }
    @Test fun oldCloseCannotDismissReopenedEngineReview() {
        show()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        val close = rule.onNode(hasText(text(R.string.common_cancel)) and hasClickAction() and hasAnyAncestor(isDialog()))
        val oldClose = requireNotNull(close.fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        close.performClick()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        val fresh = requireNotNull(model.confirmation)
        rule.runOnIdle { oldClose(); assertSame(fresh, model.confirmation); assertEquals(0, writes) }
        rule.onNode(isDialog()).assertExists()
        rule.onNodeWithText(text(R.string.docker_control_engine_warning)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.docker_control_start_scope)).assertDoesNotExist()
        val submit = requireNotNull(rule.onNode(hasText(text(R.string.docker_control_engine_restart)) and hasClickAction() and hasAnyAncestor(isDialog()))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.runOnIdle { assertEquals(1, writes); assertTrue(cancellations.isEmpty()) }
    }
    @Test fun oldCloseCannotDismissReopenedInstallationCancellation() {
        show(includeRecords = true)
        rule.runOnIdle { section.value = "records"; restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        rule.onNodeWithText(text(R.string.operations_request_cancel)).performScrollTo().performClick()
        val close = rule.onNode(hasText(text(R.string.common_close)) and hasClickAction() and hasAnyAncestor(isDialog()))
        val oldClose = requireNotNull(close.fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        close.performClick()
        rule.onNodeWithText(text(R.string.operations_request_cancel)).performScrollTo().performClick()
        val fresh = requireNotNull(model.installationCancellation)
        rule.runOnIdle { oldClose(); assertSame(fresh, model.installationCancellation); assertTrue(cancellations.isEmpty()) }
        rule.onNode(isDialog()).assertExists()
        val submit = requireNotNull(rule.onNode(hasText(text(R.string.common_cancel)) and hasClickAction() and hasAnyAncestor(isDialog()))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        rule.runOnIdle { submit(); submit() }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.state == InstallationState.Cancelled }
        rule.runOnIdle { assertEquals(listOf(operation.operationId), cancellations); assertEquals(0, writes) }
    }
    @Test fun recoveryAfterClosingReviewRejectsOldCancelAndTargetsNewTask() {
        show(includeRecords = true)
        val next = operation.copy(operationId = "22222222-2222-2222-2222-222222222222")
        rule.runOnIdle { tasks[next.operationId] = next; section.value = "records"; restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.operationId == operation.operationId }
        rule.onNodeWithText(text(R.string.operations_request_cancel)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        val oldReview = requireNotNull(model.installationCancellation)
        dialogButton(R.string.common_close).performClick()
        rule.runOnIdle { restoreInstallation(next.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.operationId == next.operationId }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { model.cancelInstall(oldReview); assertTrue(cancellations.isEmpty()) }
        rule.onNodeWithText(text(R.string.operations_request_cancel)).performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.state == InstallationState.Cancelled }
        rule.runOnIdle { assertEquals(listOf(next.operationId), cancellations); assertEquals(0, writes) }
    }
    @Test fun hiddenEngineConfirmationIsWithdrawnAndNeedsFreshAction() {
        show()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        val old = requireNotNull(model.confirmation)
        rule.runOnIdle { section.value = "other" }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("Other Docker resources").assertIsDisplayed()
        rule.runOnIdle { assertNull(model.confirmation); model.change(old); assertEquals(0, writes) }
        rule.runOnIdle { section.value = "overview" }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun pausedEngineConfirmationRejectsOldCallbackAndFreshReviewSubmitsOnce() {
        show()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        val old = requireNotNull(model.confirmation)
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { assertNull(model.confirmation); model.change(old); assertEquals(0, writes) }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        dialogButton(R.string.docker_control_engine_restart).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.runOnIdle { model.change(old); assertEquals(1, writes) }
    }
    @Test fun sharedControlFailureHasNoHiddenDialogsAndOnlyOneVisibleFeedback() {
        show(includeMirrors = true)
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo().assertIsEnabled()
        val response = CompletableDeferred<ApiResult<DockerStatus>>()
        rule.runOnIdle { pendingRead = response; model.refresh() }
        rule.waitUntil(5_000) { model.state.busy }
        rule.runOnIdle { section.value = "other"; response.complete(ApiResult.Transport(null)) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.problem != null }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("Other Docker resources").assertIsDisplayed()
        rule.runOnIdle { section.value = "mirrors" }
        rule.onAllNodes(isDialog()).assertCountEquals(1)
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.runOnIdle { assertNull(model.state.facts); pendingRead = null }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo().assertIsEnabled()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    private fun pauseAndResume() {
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
    }
    @Test fun mirrorDraftSurvivesPauseAndHidingButConfirmationsDoNot() {
        show(includeMirrors = true)
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.docker_control_mirror_name)).performScrollTo().performTextInput("review-mirror")
        rule.onNodeWithText(text(R.string.docker_control_mirror_endpoint)).performScrollTo().performTextInput("registry.example.test")
        rule.onNodeWithText(text(R.string.common_save)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        pauseAndResume()
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("review-mirror").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_save)).performScrollTo().performClick()
        rule.runOnIdle { section.value = "other" }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("registry.example.test").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_cancel)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        rule.runOnIdle { section.value = "other" }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText("review-mirror").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun hiddenSharedControlStopsScheduledObservationAndResumesOriginalTask() {
        show(includeMirrors = true)
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo().assertIsEnabled()
        rule.runOnIdle { restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { operationReads.get() >= 1 && !model.state.busy }
        rule.runOnIdle { section.value = "other" }
        rule.onNodeWithText("Other Docker resources").assertIsDisplayed()
        val before = operationReads.get()
        android.os.SystemClock.sleep(2_000)
        assertEquals(before, operationReads.get())
        rule.runOnIdle { terminalOperation = true; section.value = "overview" }
        rule.waitUntil(5_000) { model.state.installation?.state == InstallationState.Succeeded && !model.state.busy }
        rule.runOnIdle { assertEquals(operation.operationId, model.state.installation?.operationId); assertEquals(0, writes) }
    }
    @Test fun backgroundInstallationTimerStopsWithoutComposeFramesAndResumes() {
        show()
        rule.runOnIdle { restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { operationReads.get() >= 1 && !model.state.busy }
        rule.waitForIdle()
        val activity = rule.activity
        val stage = java.util.concurrent.atomic.AtomicReference(Lifecycle.State.RESUMED)
        rule.runOnUiThread { activity.lifecycle.addObserver(LifecycleEventObserver { owner, _ -> stage.set(owner.lifecycle.currentState) }) }
        val resume = Intent(context, activity.javaClass).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_REORDER_TO_FRONT or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        rule.mainClock.autoAdvance = false
        try {
            assertTrue(InstrumentationRegistry.getInstrumentation().uiAutomation.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME))
            rule.waitUntil(5_000) { stage.get() == Lifecycle.State.CREATED }
            val before = operationReads.get()
            android.os.SystemClock.sleep(2_000)
            assertEquals(before, operationReads.get())
            terminalOperation = true
        } finally {
            try { context.startActivity(resume) } finally { rule.mainClock.autoAdvance = true }
        }
        rule.waitUntil(8_000) { stage.get() == Lifecycle.State.RESUMED && model.state.installation?.state == InstallationState.Succeeded && !model.state.busy }
        rule.runOnIdle { assertEquals(operation.operationId, model.state.installation?.operationId); assertEquals(0, writes); assertTrue(cancellations.isEmpty()) }
    }
    private fun dismissFailure() {
        rule.onNodeWithText(text(R.string.common_dismiss)).assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.docker_control_unverified)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).assertDoesNotExist()
    }
    @Test fun cancelledRefreshRemovesOldActionsAndExplicitRefreshRecovers() {
        show()
        rule.runOnIdle { cancelRead = true }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts == null }
        dismissFailure()
        rule.runOnIdle { cancelRead = false }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().assertIsEnabled()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun cancelledChangeRetainsMarkerAndRefreshDoesNotReplayWrite() {
        show()
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        dialogButton(R.string.docker_control_engine_restart).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isNotEmpty() }
        dismissFailure()
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().assertIsNotEnabled()
        rule.runOnIdle { assertEquals(1, writes); assertEquals(1, model.state.pending.size) }
    }
    private fun openInstallationCancellation() {
        rule.onNodeWithText(text(R.string.operations_request_cancel)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
    }
    @Test fun cancellationReviewPausesObservationAndHidingRevokesOldCallback() {
        show(includeRecords = true)
        rule.runOnIdle { section.value = "records"; restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        openInstallationCancellation()
        val old = requireNotNull(model.installationCancellation)
        val before = operationReads.get()
        Thread.sleep(1800)
        rule.runOnIdle { assertEquals(before, operationReads.get()); section.value = "other" }
        rule.onNodeWithText("Other Docker resources").assertIsDisplayed()
        rule.runOnIdle { assertNull(model.installationCancellation); model.cancelInstall(old); assertTrue(cancellations.isEmpty()); section.value = "records" }
        openInstallationCancellation()
        rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.state == InstallationState.Cancelled }
        rule.runOnIdle { assertEquals(listOf(operation.operationId), cancellations); assertEquals(0, writes) }
    }
    @Test fun pauseAndSameTaskRefreshRevokeReviewsAndFreshButtonCancelsOnce() {
        show(includeRecords = true)
        rule.runOnIdle { section.value = "records"; restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installationVerified }
        openInstallationCancellation()
        val paused = requireNotNull(model.installationCancellation)
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { assertNull(model.installationCancellation); model.cancelInstall(paused) }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        openInstallationCancellation()
        val refreshed = requireNotNull(model.installationCancellation)
        rule.runOnIdle { model.pollInstall() }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { model.cancelInstall(refreshed); assertTrue(cancellations.isEmpty()) }
        openInstallationCancellation()
        val fresh = requireNotNull(model.installationCancellation)
        rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation?.state == InstallationState.Cancelled }
        rule.runOnIdle { model.cancelInstall(fresh); assertEquals(listOf(operation.operationId), cancellations); assertEquals(0, writes) }
    }

    private fun createMirror() {
        rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo().performClick()
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_name))).performScrollTo().performTextInput("Review mirror")
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_endpoint))).performScrollTo().performTextInput("mirror.review.invalid")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.common_save)).performScrollTo().performClick()
        dialogButton(R.string.docker_control_add_mirror).performClick()
    }
    @Test fun mirrorCreationClosesSubmittedDraftAndReusesOneVerification() {
        show(includeMirrors = true)
        rule.runOnIdle { section.value = "mirrors" }
        val before = statusReads
        createMirror()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.onNodeWithText(text(R.string.common_save)).assertDoesNotExist()
        rule.onNodeWithText("Review mirror").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(3, statusReads - before); assertEquals(1, writes); assertTrue(model.state.pending.isEmpty()); assertNull(model.state.problem) }
    }
    @Test fun mirrorCreationReceiptSurvivesVerificationFailureAndExplicitAdoptionNeverReplays() {
        show(includeMirrors = true, includeRecords = true)
        rule.runOnIdle { section.value = "mirrors"; failAfterMirrorCreate = true }
        createMirror()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.onNodeWithText(text(R.string.docker_control_refresh_failed)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_save)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.runOnIdle { section.value = "records"; readFailure = null }
        rule.onNodeWithText(text(R.string.docker_control_accept)).performScrollTo().performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isEmpty() }
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNodeWithText("Review mirror").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, writes) }
    }
    @Test fun repeatedImmediateReadFailureReopensDismissedFeedback() {
        show()
        rule.runOnIdle { cancelRead = true; model.refresh() }
        rule.onNode(isDialog()).assertExists()
        val dismiss = rule.onNodeWithText(text(R.string.common_dismiss)).fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.runOnIdle { dismiss(); model.refresh() }
        rule.onNode(isDialog()).assertExists()
        rule.runOnIdle { assertNull(model.state.facts); assertFalse(model.state.busy); assertEquals(0, writes) }
    }

    @Test fun engineSuccessDoesNotCloseUnsubmittedMirrorDraftInHiddenColumn() {
        show(includeMirrors = true)
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNodeWithText(text(R.string.docker_control_add_mirror)).performScrollTo().performClick()
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_name))).performScrollTo().performTextInput("Unsubmitted mirror")
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_endpoint))).performScrollTo().performTextInput("draft.review.invalid")
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { section.value = "overview"; successfulEngineAction = true }
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().performClick()
        dialogButton(R.string.docker_control_engine_restart).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.runOnIdle { section.value = "mirrors" }
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_name))).performScrollTo()
            .assertTextContains("Unsubmitted mirror")
        rule.onNode(hasSetTextAction() and hasText(text(R.string.docker_control_mirror_endpoint))).performScrollTo()
            .assertTextContains("draft.review.invalid")
        rule.runOnIdle { assertEquals(1, writes); assertTrue(mirrors.isEmpty()) }
    }

    @Test fun terminalInstallationRemainsVerifiedWhenEngineFactsFailAndRefreshRecovers() {
        show(includeRecords = true)
        val terminal = operation.copy(state = InstallationState.Succeeded, stage = InstallationStage.Completed,
            completedAtMillis = 2, cancellable = false)
        rule.runOnIdle { tasks[operation.operationId] = terminal; section.value = "records"; failFactsAfterInstallation = true; restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation == terminal }
        rule.onNodeWithText(text(R.string.docker_control_installation_refresh_failed)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText(operation.operationId).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.installation_state_succeeded)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.operations_request_cancel)).assertDoesNotExist()
        rule.runOnIdle { assertTrue(model.state.installationVerified); assertNull(model.state.facts); failFactsAfterInstallation = false; readFailure = null }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.runOnIdle { assertEquals(terminal, model.state.installation); assertTrue(model.state.installationVerified); assertEquals(0, writes); assertTrue(cancellations.isEmpty()); section.value = "overview" }
        rule.onNodeWithText(text(R.string.docker_control_engine_restart)).performScrollTo().assertIsEnabled()
    }
    @Test fun failedInstallationRetainsActualReasonAfterEngineRefresh() {
        show(includeRecords = true)
        val failed = operation.copy(state = InstallationState.Failed, stage = InstallationStage.Failed,
            problemCode = InstallationProblemCodes.FAILED, completedAtMillis = 2, cancellable = false)
        rule.runOnIdle { tasks[operation.operationId] = failed; section.value = "records"; restoreInstallation(operation.operationId, false) }
        rule.waitUntil(5_000) { !model.state.busy && model.state.installation == failed }
        rule.onNode(hasText(text(R.string.installation_problem_failed)) and hasAnyAncestor(isDialog())).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText(text(R.string.installation_state_failed)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.installation_problem_failed)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertEquals(failed.problemCode, model.state.problem); assertTrue(model.state.installationVerified); assertEquals(0, writes) }
    }

}

