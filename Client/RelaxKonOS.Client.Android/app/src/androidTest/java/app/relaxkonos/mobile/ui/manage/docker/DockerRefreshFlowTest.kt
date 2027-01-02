package app.relaxkonos.mobile.ui.manage.docker

import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.Lifecycle
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicBoolean
import androidx.test.espresso.Espresso
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import kotlinx.coroutines.*
import org.junit.*
import org.junit.Assert.*
import java.io.File
import java.util.UUID

class DockerRefreshFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: DockerViewModel
    private var fail = false
    private var cancel = false
    private var reads = 0
    private var detailReads = 0
    private var failHistory = false
    private var failDiagnostics = false
    private var diagnosticOutput = DockerStackOperationDiagnostics(emptyList(), false)
    private var completedHistory = emptyList<DockerStackOperation>()
    private var failServices = false
    private var previewAttempts = 0
    private var cancelPreview = false
    private var failPreview = false
    private var deployments = 0
    private var allowSubmission = false
    private var cancelSubmission = false
    private var lookupFound = false
    private val observeOperation = AtomicBoolean()
    private val operationReads = AtomicInteger()
    private val operationBlocked = AtomicBoolean()
    private var suspendFirstRead = false
    private fun runningOperation() = DockerStackOperation("22222222-2222-2222-2222-222222222222", "review-stack", DockerStackOperationKind.DEPLOY,
        DockerStackOperationState.RUNNING, "running", null, null, "2026-10-15T00:00:00Z", true, emptyList())
    private var submittedKey: String? = null
    private val lookupKeys = mutableListOf<String>()
    private lateinit var journalDirectory: File
    private fun memoryStorage() = object : InstallationRequestStorage {
        private var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes }
    }
    private fun text(id: Int) = rule.activity.getString(id)
    private var issued = 0
    private var revoked = 0
    private fun show(controller: Boolean = false) {
        val app = rule.activity.application as RelaxKonApplication
        journalDirectory = File(app.cacheDir, "compose-recovery-" + UUID.randomUUID())
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun reviewComposeUninstall(serverUrl: String, accessToken: String, name: String) =
                ApiResult.Success(ComposeUninstallReview(name, "fixture-plan-$name", "A".repeat(64),
                    java.time.Instant.now().plusSeconds(240), "proof"))
            override suspend fun authorizeComposeUninstall(serverUrl: String, accessToken: String, review: ComposeUninstallReview): ApiResult<ComposeUninstallGrant> {
                check(review.project in setOf("retired", "second"))
                issued++
                return ApiResult.Success(ComposeUninstallGrant(review, "private-fixture-code-${review.project}", review.expiry))
            }
            override suspend fun revokeComposeUninstall(serverUrl: String, accessToken: String, grant: ComposeUninstallGrant): ApiResult<Unit> {
                check(grant.id == "private-fixture-code-${grant.review.project}")
                revoked++
                return ApiResult.Success(Unit)
            }
            override suspend fun dockerStackDeploy(serverUrl: String, accessToken: String, name: String, composeYaml: String, definitionVersion: String, idempotencyKey: String): ApiResult<DockerStackOperation> {
                deployments++; submittedKey = idempotencyKey
                check(allowSubmission)
                if (cancelSubmission) throw CancellationException("private lost receipt")
                return ApiResult.Transport(null)
            }
            override suspend fun dockerStackOperationByRequest(serverUrl: String, accessToken: String, requestKey: String): ApiResult<DockerStackOperation> {
                lookupKeys += requestKey
                return if (!lookupFound) ApiResult.Problem(404, "", null) else ApiResult.Success(DockerStackOperation(
                    "11111111-1111-1111-1111-111111111111", "unsaved-project", DockerStackOperationKind.DEPLOY,
                    DockerStackOperationState.SUCCEEDED, "completed", null, null, "2026-10-14T00:00:00Z", false, emptyList()))
            }
            override suspend fun dockerStackPreview(serverUrl: String, accessToken: String, name: String, composeYaml: String): ApiResult<DockerStackPreview> {
                previewAttempts++
                if (cancelPreview) throw CancellationException("private preview cancellation")
                if (failPreview) error("private preview diagnostic")
                if (allowSubmission) return ApiResult.Success(DockerStackPreview(name, "version", emptyList(), emptyList(), emptyList()))
                return ApiResult.Problem(400, "docker.stack.invalid_yaml", null)
            }
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.DOCKER), true),
                    AuthTokens("test", "test", null, null), controller = controller, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun dockerStatus(serverUrl: String, accessToken: String): ApiResult<DockerStatus> {
                reads++
                if (cancel) throw CancellationException("private cancelled read")
                if (fail) error("private provider exception")
                return ApiResult.Success(DockerStatus(true, "", "test", "linux", "amd64"))
            }
            override suspend fun dockerInventory(serverUrl: String, accessToken: String) =
                ApiResult.Success(DockerInventory("complete", "complete", emptyMap(), emptyList()))
            override suspend fun dockerStacks(serverUrl: String, accessToken: String) = ApiResult.Success(listOf(DockerStack("review-stack", "running", "", "")))
            override suspend fun dockerStackServices(serverUrl: String, accessToken: String, name: String): ApiResult<List<DockerStackService>> =
                if (failServices) ApiResult.Transport(null) else ApiResult.Success(emptyList())
            override suspend fun dockerStackOperations(serverUrl: String, accessToken: String, name: String, limit: Int): ApiResult<List<DockerStackOperation>> {
                detailReads++
                if (failHistory) return ApiResult.Transport(null)
                return ApiResult.Success(if (observeOperation.get()) listOf(runningOperation()) else completedHistory)
            }
            override suspend fun dockerStackOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<DockerStackOperation> {
                assertEquals(runningOperation().operationId, operationId)
                if (operationReads.incrementAndGet() == 1 && suspendFirstRead) { operationBlocked.set(true); awaitCancellation() }
                observeOperation.set(false)
                return ApiResult.Success(runningOperation().copy(state = DockerStackOperationState.SUCCEEDED))
            }
            override suspend fun dockerStackOperationDiagnostics(serverUrl: String, accessToken: String, operationId: String) =
                if (failDiagnostics) error("private log") else ApiResult.Success(diagnosticOutput)
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://docker-review.invalid"), "review", "test".toCharArray()) {} }
        val repository = DockerRepository(gateway, session, OperationIndex(object : OperationIndexStorage {
            override fun read(): ByteArray? = null
            override fun write(bytes: ByteArray) {}
        }), DockerMutationGate(DockerControlJournal(memoryStorage()), DockerResourceJournal(memoryStorage()),
            DockerComposeJournal(FileDockerComposeStorage(journalDirectory))) { ApiResult.Success(Unit) })
        rule.runOnUiThread { model = DockerViewModel(session, repository); store.put("docker", model) }
        rule.setContent { CompositionLocalProvider(LocalAppContainer provides app.container) { MaterialTheme {
            DockerContent(model, null, true, section = "compose")
        } } }
        rule.waitUntil(5_000) { !model.state.loading && model.state.stacks != null }
        rule.onNodeWithText("review-stack").assertExists()
    }
    @After fun cleanup() {
        rule.runOnUiThread { store.clear() }
        if (::journalDirectory.isInitialized) {
            File(journalDirectory, "docker-compose-requests.bin").delete()
            File(journalDirectory, "docker-compose-requests.bin.tmp").delete()
            journalDirectory.delete()
        }
    }
    private fun refresh() = rule.onNodeWithText(text(R.string.common_refresh)).performClick()
    private fun dismissFailure() {
        rule.onNodeWithText(text(R.string.error_connectivity)).assertIsDisplayed()
        rule.onNodeWithText("private", substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
    }
    private fun verifyPreviewRecovery(cancelled: Boolean, deploying: Boolean = false) {
        show()
        rule.onNodeWithText(text(R.string.docker_new_stack)).performClick()
        rule.onNode(hasText(text(R.string.docker_stack_name)) and hasAnyAncestor(isDialog())).performTextInput("unsaved-project")
        Espresso.closeSoftKeyboard()
        rule.runOnIdle { cancelPreview = cancelled; failPreview = !cancelled }
        if (deploying) rule.onNodeWithText(text(R.string.docker_deploy)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.docker_preview)).performClick()
        rule.waitUntil(5_000) { previewAttempts == 1 && !model.state.busy }
        rule.onNodeWithText(text(if (cancelled) R.string.error_connectivity else R.string.error_generic)).assertIsDisplayed()
        rule.onNodeWithText("private", substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText("unsaved-project").assertExists().assertIsEnabled()
        rule.onNodeWithText(text(R.string.docker_preview)).assertIsEnabled()
        rule.runOnIdle { cancelPreview = false; failPreview = false }
        rule.onNodeWithText(text(R.string.docker_preview)).performClick()
        rule.waitUntil(5_000) { previewAttempts == 2 && !model.state.busy }
        rule.runOnIdle { assertNull(model.state.preview); assertNotNull(model.state.message); assertEquals(0, deployments) }
    }
    @Test fun uninstallConfirmsTypedSourceHidesCodeAndRevokesOnPause() {
        show(controller = true)
        val button = rule.onNodeWithText(text(R.string.docker_uninstall_source))
        button.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.docker_uninstall_name)).performScrollTo().performTextInput("retired")
        Espresso.closeSoftKeyboard()
        fun request() {
            button.performScrollTo().assertIsEnabled().performClick()
            rule.onNodeWithText("fixture-plan", substring = true).assertExists()
        }
        request()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertEquals(0, issued) }
        repeat(2) { round ->
            request()
            rule.onNodeWithText(text(R.string.docker_uninstall_issue)).performClick()
            rule.onNodeWithText("--compose-authorizations", substring = true).assertExists()
            rule.onNodeWithText("-ComposeAuthorizations", substring = true).assertExists()
            rule.onNodeWithText(text(R.string.docker_uninstall_hide)).assertDoesNotExist()
            rule.onNodeWithText(text(R.string.docker_uninstall_reveal)).performScrollTo().performClick()
            rule.onNodeWithText(text(R.string.docker_uninstall_hide)).assertExists()
            rule.onNodeWithText("private-fixture-code", substring = true, useUnmergedTree = true).assertDoesNotExist()
            if (round == 0) rule.onNodeWithText(text(R.string.docker_uninstall_revoke)).performClick()
            else {
                rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
                rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            }
            rule.waitUntil(5000) { revoked == round + 1 }
            rule.onNodeWithText(text(R.string.docker_uninstall_closed)).assertIsDisplayed()
            rule.onNodeWithText("--compose-authorizations", substring = true).assertDoesNotExist()
            rule.onNodeWithText("-ComposeAuthorizations", substring = true).assertDoesNotExist()
            rule.onNode(isDialog()).assertDoesNotExist()
            rule.runOnIdle { assertEquals(round + 1, issued); assertNull(model.uninstallGrants) }
        }
    }

    @Test fun uninstallBatchConfirmsInOrderAndRevokesBothOnPause() {
        show(controller = true)
        rule.onNodeWithText(text(R.string.docker_uninstall_name)).performScrollTo().performTextInput("retired,second")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.docker_discard_source)).assertIsNotEnabled()
        fun first() {
            rule.onNodeWithText(text(R.string.docker_uninstall_source)).performScrollTo().assertIsEnabled().performClick()
            rule.onNodeWithText("fixture-plan-retired", substring = true).assertExists()
            rule.onNodeWithText(text(R.string.docker_uninstall_issue)).performClick()
            rule.onNodeWithText("fixture-plan-second", substring = true).assertExists()
            rule.runOnIdle { assertEquals(0, issued) }
        }
        first()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        first()
        rule.onNodeWithText(text(R.string.docker_uninstall_issue)).performClick()
        rule.onNodeWithText(text(R.string.docker_uninstall_reveal)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.docker_uninstall_hide)).assertExists()
        rule.onNodeWithText("private-fixture-code", substring = true, useUnmergedTree = true).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(listOf("retired", "second"), model.uninstallGrants!!.map { it.review.project })
            assertEquals(2, issued)
        }
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.waitUntil(5000) { revoked == 2 }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { assertNull(model.uninstallGrants) }
    }

    @Test fun cancelledPreviewKeepsDraftAndRestoresEditorActions() = verifyPreviewRecovery(true)
    @Test fun retryProjectHistoryPreservesSuccessfulServicesAndDoesNotDeploy() {
        failHistory = true
        show()
        rule.onNodeWithText("review-stack").performClick()
        rule.waitUntil(5_000) { model.state.operations is ApiResult.Transport }
        rule.onNodeWithText(text(R.string.docker_stack_no_services)).assertExists()
        rule.onNodeWithText(text(R.string.docker_stack_operations_failed)).assertExists()
        rule.onNodeWithText(text(R.string.docker_stack_no_operations)).assertDoesNotExist()
        rule.runOnIdle { failHistory = false }
        rule.onNodeWithText(text(R.string.common_retry)).performScrollTo().performClick()
        rule.waitUntil(5_000) { model.state.operations is ApiResult.Success }
        rule.onNodeWithText(text(R.string.docker_stack_no_operations)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.docker_stack_operations_failed)).assertDoesNotExist()
        rule.runOnIdle { check(detailReads == 2 && deployments == 0 && reads == 1) }
    }
    @Test fun oneRetryRestoresHistoryEvenWhenServicesRemainUnavailable() {
        failHistory = true
        failServices = true
        show()
        rule.onNodeWithText("review-stack").performClick()
        rule.waitUntil(5_000) { model.state.operations is ApiResult.Transport }
        rule.onNodeWithText(text(R.string.docker_stack_details_failed)).assertExists()
        rule.onNodeWithText(text(R.string.docker_stack_no_services)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_stack_no_operations)).assertDoesNotExist()
        rule.runOnIdle { failHistory = false }
        rule.onNodeWithText(text(R.string.common_retry)).performScrollTo().performClick()
        rule.waitUntil(5_000) { model.state.operations is ApiResult.Success }
        rule.onNodeWithText(text(R.string.docker_stack_details_failed)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.docker_stack_services_failed)).assertExists()
        rule.onNodeWithText(text(R.string.docker_stack_no_operations)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { check(detailReads == 2 && deployments == 0 && reads == 1) }
    }
    @Test fun identicalDeploymentsRevealOnlyTheChosenReceipt() {
        val first = runningOperation().copy(state = DockerStackOperationState.SUCCEEDED, cancellable = false)
        val second = first.copy(operationId = "33333333-3333-3333-3333-333333333333")
        completedHistory = listOf(first, second)
        show()
        rule.onNodeWithText("review-stack").performClick()
        rule.waitUntil(5_000) { model.state.operations is ApiResult.Success }
        fun toggle(record: DockerStackOperation) {
            rule.onNode(hasText(record.operationId.take(8), substring = true) and hasClickAction())
                .performScrollTo().performClick()
        }
        toggle(first)
        rule.onNodeWithText(first.operationId).performScrollTo().assertIsDisplayed()
        toggle(second)
        rule.onNodeWithText(first.operationId).assertDoesNotExist()
        rule.onNodeWithText(second.operationId).performScrollTo().assertIsDisplayed()
        toggle(second)
        rule.onNodeWithText(second.operationId).assertDoesNotExist()
        rule.runOnIdle { check(detailReads == 1 && deployments == 0 && operationReads.get() == 0) }
    }
    @Test fun failedDiagnosticsKeepConfirmedSuccessAndUpdatedHistory() {
        val tracked = runningOperation().copy(state = DockerStackOperationState.SUCCEEDED, cancellable = false)
        completedHistory = listOf(tracked)
        failDiagnostics = true
        observeOperation.set(true)
        show()
        rule.onNodeWithText("review-stack").performClick()
        rule.waitUntil(6_000) { detailReads == 2 && !model.state.loading }
        rule.onNodeWithText(rule.activity.getString(R.string.docker_stack_operation_succeeded, "review-stack")).assertExists()
        rule.onNode(hasText(tracked.operationId.take(8), substring = true) and hasClickAction()).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.docker_stack_diagnostics_unavailable)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("private log", substring = true).assertDoesNotExist()
        rule.runOnIdle { check(deployments == 0 && operationReads.get() == 1) }
    }
    @Test fun onlyTrackedReceiptShowsItsTruncatedDiagnostics() {
        val tracked = runningOperation().copy(state = DockerStackOperationState.SUCCEEDED, cancellable = false)
        val other = tracked.copy(operationId = "44444444-4444-4444-4444-444444444444")
        completedHistory = listOf(tracked, other)
        diagnosticOutput = DockerStackOperationDiagnostics(listOf("tracked output"), true)
        observeOperation.set(true)
        show()
        rule.onNodeWithText("review-stack").performClick()
        rule.waitUntil(6_000) { model.state.diagnostics != null && detailReads == 2 && !model.state.loading }
        fun toggle(record: DockerStackOperation) {
            rule.onNode(hasText(record.operationId.take(8), substring = true) and hasClickAction())
                .performScrollTo().performClick()
        }
        val output = rule.onNodeWithText("tracked output")
        val truncated = rule.onNodeWithText(text(R.string.docker_logs_truncated))
        output.assertDoesNotExist()
        toggle(tracked)
        output.performScrollTo().assertIsDisplayed()
        truncated.performScrollTo().assertIsDisplayed()
        toggle(other)
        rule.onNodeWithText(other.operationId).performScrollTo().assertIsDisplayed()
        output.assertDoesNotExist()
        truncated.assertDoesNotExist()
        rule.runOnIdle { check(deployments == 0 && operationReads.get() == 1) }
    }
    @Test fun backgroundStopsPollingAndResumeReadsOriginalOperation() {
        suspendFirstRead = true
        observeOperation.set(true); show()
        rule.onNodeWithText("review-stack").performClick()
        rule.waitUntil(6_000) { operationBlocked.get() }
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            val before = operationReads.get()
            android.os.SystemClock.sleep(2_300)
            assertEquals(before, operationReads.get())
            assertNull(model.state.message)
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
        rule.waitUntil(6_000) { operationReads.get() == 2 && model.state.diagnostics != null }
        rule.waitUntil(5_000) { !model.state.loading }
        rule.onNodeWithText(rule.activity.getString(R.string.docker_stack_operation_succeeded, "review-stack")).assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, deployments) }
    }
    @Test fun exceptionInPreviewKeepsDraftAndRestoresEditorActions() = verifyPreviewRecovery(false)
    @Test fun cancelledDeploymentPreflightKeepsDraftWithoutSubmission() = verifyPreviewRecovery(true, true)
    private fun verifyReceiptRecovery(cancelled: Boolean) {
        show()
        rule.runOnIdle { allowSubmission = true; cancelSubmission = cancelled }
        rule.onNodeWithText(text(R.string.docker_new_stack)).performClick()
        rule.onNode(hasText(text(R.string.docker_stack_name)) and hasAnyAncestor(isDialog())).performTextInput("unsaved-project")
        Espresso.closeSoftKeyboard()
        rule.onNodeWithText(text(R.string.docker_preview)).performClick()
        rule.waitUntil(5_000) { model.state.preview != null && !model.state.busy }
        rule.onNodeWithText(text(R.string.docker_deploy)).performClick()
        rule.waitUntil(5_000) { deployments == 1 && !model.state.busy }
        rule.onNode(hasText(text(R.string.docker_stack_result_unknown)) and
            hasAnyAncestor(isDialog() and hasAnyDescendant(hasText(text(R.string.common_dismiss))))).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText("unsaved-project").assertExists()
        rule.onNodeWithText(text(R.string.docker_deploy)).assertDoesNotExist()
        rule.onAllNodes(hasSetTextAction() and hasAnyAncestor(isDialog()))[1].performScrollTo()
        rule.onNodeWithText(text(R.string.docker_stack_show_pending)).performClick()
        rule.runOnIdle { assertTrue(lookupKeys.isEmpty()); assertEquals(1, deployments) }
        rule.onNodeWithText(text(R.string.docker_stack_verify_request)).assertIsDisplayed().performClick()
        rule.waitUntil(5_000) { lookupKeys.size == 1 && !model.state.busy }
        rule.onNodeWithText(text(R.string.docker_stack_lookup_unresolved)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText(text(R.string.docker_deploy)).assertDoesNotExist()
        rule.runOnIdle { lookupFound = true }
        rule.onNodeWithText(text(R.string.docker_stack_verify_request)).performScrollTo().performClick()
        rule.waitUntil(5_000) { lookupKeys.size == 2 && !model.state.busy }
        rule.runOnIdle {
            assertTrue(model.state.pendingRequests.isEmpty())
            assertEquals(listOf(submittedKey, submittedKey), lookupKeys)
            assertEquals(1, deployments)
            assertEquals(DockerStackOperationState.SUCCEEDED, (model.state.operations as ApiResult.Success).value.single().state)
        }
    }
    @Test fun transportReceiptLossAllowsOnlyExactReadbackAndPreservesDraft() = verifyReceiptRecovery(false)
    @Test fun cancelledSubmissionAllowsOnlyExactReadbackAndPreservesDraft() = verifyReceiptRecovery(true)
    @Test fun cancelledRefreshShowsFailureInsteadOfPermanentLoadingAndCanRecover() {
        show(); rule.runOnIdle { cancel = true }; refresh()
        rule.waitUntil(5_000) { reads == 2 && !model.state.loading }
        dismissFailure()
        rule.onNodeWithText(text(R.string.docker_list_failed)).assertIsDisplayed()
        rule.onNodeWithText("review-stack").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_refresh)).assertIsEnabled()
        rule.runOnIdle { cancel = false }; refresh()
        rule.waitUntil(5_000) { reads == 3 && !model.state.loading }
        rule.onNodeWithText("review-stack").assertIsDisplayed()
    }
    @Test fun failedRuntimeReadKeepsSuccessfulStackListAndExplicitRetryRestoresStatus() {
        show(); rule.runOnIdle { fail = true }; refresh()
        rule.waitUntil(5_000) { reads == 2 && !model.state.loading }
        dismissFailure()
        rule.onNodeWithText("review-stack").assertIsDisplayed()
        rule.runOnIdle { fail = false }; refresh()
        rule.waitUntil(5_000) { reads == 3 && !model.state.loading }
        rule.onNodeWithText("review-stack").assertIsDisplayed()
        rule.runOnIdle { assertTrue(model.state.status is ApiResult.Success) }
    }
}
