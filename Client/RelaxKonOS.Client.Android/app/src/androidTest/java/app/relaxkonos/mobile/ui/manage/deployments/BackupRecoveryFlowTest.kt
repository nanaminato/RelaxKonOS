package app.relaxkonos.mobile.ui.manage.deployments

import app.relaxkonos.mobile.core.net.descriptorFixture
import android.os.SystemClock
import androidx.compose.runtime.mutableStateOf
import app.relaxkonos.mobile.testing.IsolatedDocumentPicker
import androidx.activity.ComponentActivity
import androidx.lifecycle.Lifecycle
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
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

class BackupRecoveryFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private lateinit var editor: BackupRecoveryEditor
    private val applicationId = "review-application"
    private val manifest = BackupManifest("review-backup", "review-operation", applicationId, "completed", "key-reference", emptyList(), null)
    private var reads = 0
    private var reconciliations = 0
    private val sentKeys = mutableListOf<String>()
    private val readKeys = mutableListOf<String>()
    private var onManifests: suspend () -> ApiResult<List<BackupManifest>> = { ApiResult.Success(listOf(manifest)) }
    private var onReconcile: suspend () -> ApiResult<BackupManifest?> = { throw IllegalStateException("private reconcile detail") }
    private var onCreate: suspend () -> ApiResult<BackupManifest> = { ApiResult.Transport(null) }
    private var preflights = 0
    private var deletes = 0
    private var lookupCount = 0
    private var grants = 0
    private val revocations = java.util.concurrent.atomic.AtomicInteger()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private fun action(id: Int) = rule.onNode(hasClickAction() and hasText(text(id)))
    private fun setupRepository(wrap: (RelaxKonGateway) -> RelaxKonGateway = { it }): Pair<AuthSession, BackupRecoveryRepository> {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val base = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.BACKUP_RECOVERY, ServerCapabilities.APPLICATION_DEPLOYMENTS), privilegedOperations = true),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111", controller = true))
            override suspend fun reviewBackupUninstall(serverUrl: String, accessToken: String, application: String, id: String) =
                ApiResult.Success(BackupRemovalReview("uplan-" + (if (id == manifest.backupId) "7" else "8").repeat(32), id, application,
                    "2026-12-01T00:00:00Z", 128, java.time.Instant.now().plusSeconds(115).toString(), "private-review"))
            override suspend fun authorizeBackupUninstall(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupUninstallGrant> {
                grants++
                return ApiResult.Success(BackupUninstallGrant(review.planId, review.backupId, "code-not-for-accessibility-" + review.backupId, review.expiresAt))
            }
            override suspend fun revokeBackupUninstall(serverUrl: String, accessToken: String, authorizationId: String): ApiResult<Unit> {
                assertTrue(authorizationId.startsWith("code-not-for-accessibility-"))
                revocations.incrementAndGet()
                return ApiResult.Success(Unit)
            }
            override suspend fun reviewBackupRemoval(serverUrl: String, accessToken: String, application: String, id: String) =
                ApiResult.Success(BackupRemovalReview("uplan-" + "1".repeat(32), id, application,
                    "2026-12-01T00:00:00Z", 128, "2026-12-01T00:02:00Z", "private-proof"))
            override suspend fun applyBackupRemoval(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupRemovalReceipt> {
                deletes++
                return ApiResult.Transport(null)
            }
            override suspend fun backupRemovalReceipt(serverUrl: String, accessToken: String, application: String, id: String, planId: String): ApiResult<BackupRemovalReceipt> {
                lookupCount++
                return ApiResult.Success(BackupRemovalReceipt(planId, id, application, lookupCount == 1))
            }
            override suspend fun backupManifests(serverUrl: String, accessToken: String, applicationId: String): ApiResult<List<BackupManifest>> {
                assertEquals(this@BackupRecoveryFlowTest.applicationId, applicationId); reads++; return onManifests()
            }
            override suspend fun definitionBackupRequest(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest?> {
                readKeys.add(idempotencyKey); reconciliations++; return onReconcile()
            }
            override suspend fun createDefinitionBackup(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest> {
                sentKeys.add(idempotencyKey); return onCreate()
            }
            override suspend fun backupPreflight(serverUrl: String, accessToken: String, backupId: String): ApiResult<BackupPreflight> {
                preflights++; return ApiResult.Success(BackupPreflight(backupId, applicationId, "review-restored", true, false, listOf("review blocker")))
            }
        }
        val gateway = wrap(base)
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://backup-review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        val journal = BackupRecoveryRequestJournal(object : BackupRecoveryRequestStorage {
            var bytes: ByteArray? = null
            override fun read() = bytes
            override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
        })
        journal.begin(owner, applicationId)
        val repository = BackupRecoveryRepository(gateway, session, OperationIndex(object : OperationIndexStorage {
            override fun read(): ByteArray? = null
            override fun write(bytes: ByteArray) = Unit
        }), journal)
        return session to repository
    }
    private fun show() {
        val (session, repository) = setupRepository()
        val owner = session.state.value as SessionState.Active
        rule.runOnUiThread { editor = BackupRecoveryEditor(session, repository, owner, applicationId, scope) }
        rule.setContent { MaterialTheme { Column(Modifier.verticalScroll(rememberScrollState())) { BackupRecoveryContent(editor) } } }
        rule.waitUntil(5_000) { !editor.state.loading && reads == 1 }
    }
    @After fun cleanup() { rule.runOnUiThread { scope.cancel() } }

    @Test fun isolatedDocumentPickerValidatesRegistrationBeforeDescriptorRestore() {
        val picker = IsolatedDocumentPicker()
        val app = DeploymentApplication("11111111-2222-3333-4444-555555555555", "review", "image", "web",
            "running", "running", "http", 2, null, 80, null, "127.0.0.1", null, null, null, null, null,
            "/", DeploymentLimits(null, null, null), emptyList(), emptyList(), "2026-10-01T00:00:00Z",
        currentRevisionId = null, containerId = null)
        val bundle = "12345678-1234-1234-1234-123456789abc"
        val bytes = descriptorFixture(app.id, bundle).toByteArray()
        val restored = mutableListOf<DeploymentDescriptor>()
        val registered = mutableStateOf(listOf(app))
        var refreshes = 0
        val (session, repository) = setupRepository { base ->
            object : RelaxKonGateway by base {
                override suspend fun exportDeploymentDescriptor(serverUrl: String, accessToken: String, id: String): ApiResult<DeploymentDescriptor> {
                    check(id == app.id)
                    return ApiResult.Success(DeploymentDescriptor.read(bytes))
                }
                override suspend fun restoreDeploymentDescriptor(serverUrl: String, accessToken: String, file: DeploymentDescriptor): ApiResult<DeploymentApplication> {
                    restored.add(file)
                    return ApiResult.Success(app)
                }
            }
        }
        val owner = session.state.value as SessionState.Active
        rule.setContent { MaterialTheme { Column {
            DescriptorTransfer(owner, true, exportId = app.id, repository = repository)
            DescriptorTransfer(owner, true, existing = registered.value, repository = repository, refresh = { refreshes++ })
        } } }
        action(R.string.descriptor_export).performClick()
        picker.save(app.id + ".rkdeploy")
        fun selectFile(message: Int) {
            action(R.string.descriptor_restore).performClick()
            picker.open("rkdeploy")
            val prompt = rule.activity.getString(message, app.id)
            rule.waitUntil(5_000) { rule.onAllNodesWithText(prompt).fetchSemanticsNodes().isNotEmpty() }
            rule.runOnIdle { assertTrue(restored.isEmpty()); assertEquals(0, refreshes) }
        }
        val confirm = rule.onNode(hasClickAction() and hasText(text(R.string.descriptor_restore)) and hasAnyAncestor(isDialog()))
        selectFile(R.string.descriptor_exists)
        confirm.assertIsNotEnabled()
        action(R.string.common_cancel).performClick()
        rule.runOnIdle { registered.value = emptyList() }
        selectFile(R.string.descriptor_confirm)
        confirm.assertIsEnabled().performClick()
        rule.waitUntil(5_000) { refreshes == 1 }
        rule.runOnIdle {
            assertArrayEquals(bytes, restored.single().bytes())
            assertEquals(app.id, restored.single().applicationId)
            assertEquals(bundle.replace("-", ""), restored.single().key)
        }
    }

    @Test fun uninstallNeedsSeparateConfirmationAndDoesNotExposeTheCodeInSemantics() {
        onManifests = { ApiResult.Success(listOf(manifest.copy(state = "verified"))) }
        onReconcile = { ApiResult.Success(manifest.copy(state = "verified")) }
        show()
        action(R.string.backup_uninstall).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.state.uninstallReview != null }
        rule.onNodeWithText(manifest.backupId, substring = true).assertIsDisplayed()
        action(R.string.common_cancel).performClick()
        rule.runOnIdle { assertEquals(0, grants) }
        action(R.string.backup_uninstall).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.state.uninstallReview != null }
        action(R.string.backup_uninstall_issue).performClick()
        rule.waitUntil(5_000) { editor.state.grants.size == 1 }
        action(R.string.backup_uninstall_show).assertIsDisplayed().performClick()
        action(R.string.backup_uninstall_hide).assertIsDisplayed()
        rule.onNodeWithText("code-not-for-accessibility", substring = true).assertDoesNotExist()
        action(R.string.common_close).performClick()
        rule.waitUntil(5_000) { editor.state.handoff == BackupHandoffResult.Revoked }
        rule.runOnIdle {
            assertEquals(1, grants)
            assertEquals(1, revocations.get())
            assertEquals(0, deletes)
            assertTrue(editor.state.grants.isEmpty())
        }
    }

    @Test fun uninstallBatchFollowsSelectionOrderAndRevokesBothOnPause() {
        val first = manifest.copy(state = "verified")
        val second = first.copy(backupId = "other-backup")
        onManifests = { ApiResult.Success(listOf(first, second)) }
        onReconcile = { ApiResult.Success(null) }
        show()
        action(R.string.backup_uninstall).performScrollTo().performClick()
        action(R.string.backup_uninstall_review).assertIsNotEnabled()
        for (id in listOf(second.backupId, first.backupId))
            rule.onNode(hasText(id) and isToggleable()).assertIsOff().performScrollTo().performClick()
        action(R.string.backup_uninstall_review).performClick()
        rule.waitUntil(5_000) { editor.state.uninstallReview?.backupId == second.backupId }
        action(R.string.backup_uninstall_next).performClick()
        rule.runOnIdle {
            assertEquals(0, grants)
            assertEquals(first.backupId, editor.state.uninstallReview?.backupId)
        }
        action(R.string.backup_uninstall_issue).performClick()
        rule.waitUntil(5_000) { editor.state.grants.size == 2 }
        action(R.string.backup_uninstall_show).performScrollTo().performClick()
        rule.onNodeWithText("code-not-for-accessibility", substring = true).assertDoesNotExist()
        rule.runOnIdle { assertEquals(listOf(second.backupId, first.backupId), editor.state.grants.map { it.backupId }) }
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.waitUntil(5_000) { editor.state.handoff == BackupHandoffResult.Revoked }
        rule.runOnIdle {
            assertEquals(2, revocations.get())
            assertEquals(0, deletes)
            assertTrue(editor.state.grants.isEmpty())
        }
    }

    @Test fun confirmSingleBackupAndCheckReceiptAfterDisconnect() {
        onManifests = { ApiResult.Success(listOf(manifest.copy(state = "verified"))) }
        onReconcile = { ApiResult.Success(manifest.copy(state = "verified")) }
        show()
        action(R.string.backup_remove).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.state.review != null }
        rule.onNodeWithText(manifest.backupId, substring = true).assertIsDisplayed()
        rule.onNodeWithText("private-proof", substring = true).assertDoesNotExist()
        action(R.string.common_cancel).performClick()
        rule.runOnIdle { assertEquals(0, deletes) }
        action(R.string.backup_remove).performScrollTo().performClick()
        rule.waitUntil(5_000) { editor.state.review != null }
        action(R.string.common_delete).performClick()
        rule.waitUntil(5_000) { !editor.state.removing && editor.state.lookup != null }
        rule.onNodeWithText(text(R.string.backup_remove_pending)).performScrollTo().assertIsDisplayed()
        action(R.string.backup_remove_check).performScrollTo().performClick()
        rule.waitUntil(5_000) { !editor.state.removing && editor.state.lookup == null }
        rule.onNodeWithText(text(R.string.backup_removed)).performScrollTo().assertIsDisplayed()
        action(R.string.backup_remove).assertDoesNotExist()
        rule.runOnIdle { assertEquals(1, deletes); assertEquals(2, lookupCount) }
    }

    @Test fun reconciliationFailureRetainsListAndPendingKeyAndBusyRefreshBlocksWrites() {
        show()
        rule.onNodeWithText(text(R.string.backup_recovery_reconcile_failed)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.backup_recovery_unavailable)).assertDoesNotExist()
        action(R.string.backup_recovery_preflight).performScrollTo().assertIsEnabled()
        action(R.string.backup_recovery_retry_create).performScrollTo().assertIsEnabled()
        val receipt = CompletableDeferred<ApiResult<BackupManifest?>>()
        rule.runOnIdle { onReconcile = { receipt.await() } }
        action(R.string.common_refresh).performScrollTo().performClick()
        rule.waitUntil(5_000) { reconciliations == 2 }
        action(R.string.common_refresh).assertIsNotEnabled()
        action(R.string.backup_recovery_retry_create).performScrollTo().assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.backup_recovery_request_unknown)).performScrollTo().assertIsDisplayed()
        receipt.complete(ApiResult.Success(manifest))
        rule.waitUntil(5_000) { !editor.state.loading }
        rule.onNodeWithText(text(R.string.backup_recovery_reconcile_failed)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.backup_recovery_request_unknown)).assertDoesNotExist()
        action(R.string.backup_recovery_create).performScrollTo().assertIsEnabled()
        rule.runOnIdle { assertTrue(sentKeys.isEmpty()); assertEquals(1, readKeys.distinct().size); assertEquals(listOf(manifest), (editor.state.manifests as ApiResult.Success).value) }
    }

    @Test fun repeatedUnknownRetryShowsEachFailureAndReusesExactPendingKey() {
        show()
        repeat(2) { attempt ->
            action(R.string.backup_recovery_retry_create).performScrollTo().performClick()
            rule.waitUntil(5_000) { !editor.state.creating && sentKeys.size == attempt + 1 }
            rule.waitUntil(5_000) { rule.onAllNodes(hasClickAction() and hasText(text(R.string.common_dismiss))).fetchSemanticsNodes().size == 1 }
            rule.onNodeWithText(text(R.string.backup_recovery_create_failed)).assertIsDisplayed()
            action(R.string.common_dismiss).performClick(); rule.waitForIdle(); SystemClock.sleep(500)
        }
        rule.runOnIdle { assertTrue(editor.state.pendingRequest); assertEquals(readKeys.single(), sentKeys[0]); assertEquals(sentKeys[0], sentKeys[1]); assertEquals(1, reads) }
    }
    @Test fun successfulRetryClearsOldReconciliationWarning() {
        show()
        rule.runOnIdle { onCreate = { ApiResult.Success(manifest) } }
        action(R.string.backup_recovery_retry_create).performScrollTo().performClick()
        rule.waitUntil(5_000) { !editor.state.creating && editor.state.creation is ApiResult.Success }
        rule.onNodeWithText(text(R.string.backup_recovery_created)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.backup_recovery_reconcile_failed)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.backup_recovery_request_unknown)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(1, sentKeys.size); assertEquals(readKeys.single(), sentKeys.single()) }
    }
    @Test fun repeatedBlockedPreflightShowsEachResultWithoutCreatingBackup() {
        show()
        repeat(2) { attempt ->
            action(R.string.backup_recovery_preflight).performScrollTo().performClick()
            rule.waitUntil(5_000) { preflights == attempt + 1 && editor.state.preflight != null }
            rule.waitUntil(5_000) { rule.onAllNodes(hasClickAction() and hasText(text(R.string.common_dismiss))).fetchSemanticsNodes().size == 1 }
            rule.onNodeWithText(text(R.string.backup_recovery_blocked) + "\nreview blocker").assertIsDisplayed()
            action(R.string.common_dismiss).performClick(); rule.waitForIdle(); SystemClock.sleep(500)
        }
        rule.runOnIdle { assertTrue(sentKeys.isEmpty()); assertTrue(editor.state.pendingRequest) }
    }
}
