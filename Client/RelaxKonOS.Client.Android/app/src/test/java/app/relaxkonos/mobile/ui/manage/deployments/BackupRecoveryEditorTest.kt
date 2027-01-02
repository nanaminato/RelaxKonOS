package app.relaxkonos.mobile.ui.manage.deployments

import app.relaxkonos.mobile.core.net.descriptorFixture
import app.relaxkonos.mobile.*
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.*
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class BackupRecoveryEditorTest {
    private val authentication = FakeGateway()
    private val session = AuthSession(authentication)
    private val applicationId = "review-application"
    private val manifest = BackupManifest("review-backup", "review-operation", applicationId, "completed", "key-reference", emptyList(), null)
    private var onManifests: suspend () -> ApiResult<List<BackupManifest>> = { ApiResult.Success(listOf(manifest)) }
    private var onReconcile: suspend () -> ApiResult<BackupManifest?> = { ApiResult.Success(null) }
    private var reads = 0
    private var reconciliations = 0
    private var sends = 0
    private var preflightResponse: ApiResult<BackupPreflight> = ApiResult.Transport(null)
    private var manifestResponse: ApiResult<BackupManifest> = ApiResult.Transport(null)
    private var onCreate: suspend () -> ApiResult<BackupManifest> = { ApiResult.Transport(null) }
    private val uninstall = reviewedForUninstall()
    private fun reviewedForUninstall() = BackupRemovalReview("uplan-" + "2".repeat(32), manifest.backupId, applicationId,
        "2026-01-01T00:00:00Z", 90, java.time.Instant.now().plusSeconds(115).toString(), "uninstall-proof")
    private val grant = BackupUninstallGrant(uninstall.planId, manifest.backupId, "private-code", uninstall.expiresAt)
    private val other = uninstall.copy(planId = "uplan-" + "3".repeat(32), backupId = "another")
    private val otherGrant = BackupUninstallGrant(other.planId, other.backupId, "private-second", other.expiresAt)
    private val revoked = mutableListOf<String>()
    private var issues = 0
    private var revocations = 0
    private var authorize: suspend () -> ApiResult<BackupUninstallGrant> = { ApiResult.Success(grant) }
    private var revoke: () -> ApiResult<Unit> = { ApiResult.Success(Unit) }
    private var deletes = 0
    private var lookups = 0
    private val reviewed = BackupRemovalReview("uplan-" + "1".repeat(32), manifest.backupId, applicationId,
        "2026-01-01T00:00:00Z", 90, "2026-01-01T00:02:00Z", "private-proof")
    private val gateway = object : RelaxKonGateway by authentication {
        override suspend fun reviewBackupUninstall(serverUrl: String, accessToken: String, application: String, id: String) =
            ApiResult.Success(if (id == other.backupId) other else uninstall)
        override suspend fun authorizeBackupUninstall(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupUninstallGrant> {
            issues++
            if (review === other) return ApiResult.Success(otherGrant)
            assertSame(uninstall, review)
            return authorize()
        }
        override suspend fun revokeBackupUninstall(serverUrl: String, accessToken: String, authorizationId: String): ApiResult<Unit> {
            assertTrue(authorizationId in listOf(grant.authorizationId, otherGrant.authorizationId))
            revoked.add(authorizationId)
            revocations++
            return revoke()
        }
        override suspend fun reviewBackupRemoval(serverUrl: String, accessToken: String, application: String, id: String) =
            ApiResult.Success(reviewed)
        override suspend fun applyBackupRemoval(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupRemovalReceipt> {
            deletes++
            return ApiResult.Transport(null)
        }
        override suspend fun backupRemovalReceipt(serverUrl: String, accessToken: String, application: String, id: String, planId: String): ApiResult<BackupRemovalReceipt> {
            lookups++
            return ApiResult.Success(BackupRemovalReceipt(planId, id, application, lookups == 1))
        }
        override suspend fun backupManifests(serverUrl: String, accessToken: String, applicationId: String): ApiResult<List<BackupManifest>> {
            reads++; return onManifests()
        }
        override suspend fun definitionBackupRequest(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest?> {
            reconciliations++; return onReconcile()
        }
        override suspend fun createDefinitionBackup(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest> {
            sends++; return onCreate()
        }
        override suspend fun backupPreflight(serverUrl: String, accessToken: String, backupId: String): ApiResult<BackupPreflight> = preflightResponse
        override suspend fun backupManifest(serverUrl: String, accessToken: String, backupId: String) = manifestResponse
    }
    private val journal = BackupRecoveryRequestJournal(object : BackupRecoveryRequestStorage {
        var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    })
    private val repository = BackupRecoveryRepository(gateway, session, OperationIndex(object : OperationIndexStorage {
        override fun read(): ByteArray? = null
        override fun write(bytes: ByteArray) = Unit
    }), journal)
    private suspend fun TestScope.reviewForUninstall(): BackupRecoveryEditor {
        authentication.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let {
            it.copy(controller = true, server = it.server.copy(privilegedOperations = true,
                capabilities = setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS, ServerCapabilities.BACKUP_RECOVERY)))
        }) }
        session.login(ServerConnectionIdentityRules.direct("https://backup-review.invalid"), "review", "test".toCharArray()) {}
        val editor = BackupRecoveryEditor(session, repository, session.state.value as SessionState.Active, applicationId,
            this, StandardTestDispatcher(testScheduler))
        onManifests = { ApiResult.Success(listOf(manifest.copy(state = "verified"))) }
        editor.load()
        runCurrent()
        editor.reviewUninstall(listOf(manifest.backupId))
        runCurrent()
        assertSame(uninstall, editor.state.uninstallReview)
        return editor
    }

    @Test fun mismatchedResponsesDoNotCompleteRequestsOrReportReadiness() = runTest {
        val editor = reviewForUninstall()
        editor.dismissUninstall()
        val owner = session.state.value as SessionState.Active
        val foreign = manifest.copy(applicationId = "foreign")
        val ready = BackupPreflight(manifest.backupId, applicationId, null, true, true, emptyList())
        for (wrong in listOf(ready.copy(backupId = "foreign"), ready.copy(sourceApplicationId = "foreign"))) {
            preflightResponse = ApiResult.Success(wrong)
            editor.select(manifest.backupId)
            runCurrent()
            assertTrue(editor.state.preflight is ApiResult.Transport)
        }
        preflightResponse = ApiResult.Success(ready)
        editor.select(manifest.backupId)
        runCurrent()
        assertEquals(ApiResult.Success(ready), editor.state.preflight)
        manifestResponse = ApiResult.Success(manifest.copy(backupId = "foreign"))
        assertTrue(repository.manifest(owner, manifest.backupId) is ApiResult.Transport)
        for (wrong in listOf(foreign.copy(backupId = "x", operationId = "y"), manifest.copy(operationId = "other"), manifest.copy(backupId = "other"))) {
            onManifests = { ApiResult.Success(listOf(manifest, wrong)) }
            assertTrue(repository.manifests(owner, applicationId) is ApiResult.Transport)
        }
        onCreate = { ApiResult.Success(foreign) }
        assertTrue(repository.createDefinitionBackup(owner, applicationId) is ApiResult.Transport)
        val pending = journal.pending(owner, applicationId)!!
        onReconcile = { ApiResult.Success(foreign) }
        assertTrue(repository.reconcileDefinitionBackup(owner, applicationId) is ApiResult.Transport)
        assertEquals(pending.idempotencyKey, journal.pending(owner, applicationId)?.idempotencyKey)
        onReconcile = { ApiResult.Success(manifest) }
        assertEquals(ApiResult.Success(manifest), repository.reconcileDefinitionBackup(owner, applicationId))
        assertFalse(repository.hasPendingDefinitionBackup(owner, applicationId))
        editor.close()
    }

    private suspend fun TestScope.batchEditor(): BackupRecoveryEditor {
        val editor = reviewForUninstall()
        editor.dismissUninstall()
        val first = manifest.copy(state = "verified")
        onManifests = { ApiResult.Success(listOf(first, first.copy(backupId = other.backupId, operationId = "second-operation"))) }
        editor.load()
        runCurrent()
        return editor
    }

    @Test fun batchRequiresEveryConfirmationBeforeIssuingAndRevokesIndependently() = runTest {
        val editor = batchEditor()
        try {
            val selected = listOf(other.backupId, uninstall.backupId)
            editor.reviewUninstall(listOf(other.backupId, other.backupId))
            runCurrent()
            assertNull(editor.state.uninstallReview)
            editor.reviewUninstall(selected)
            runCurrent()
            editor.confirmUninstall(other)
            assertSame(uninstall, editor.state.uninstallReview)
            editor.dismissUninstall()
            editor.confirmUninstall(uninstall)
            runCurrent()
            assertEquals(0, issues)
            editor.reviewUninstall(selected)
            runCurrent()
            editor.confirmUninstall(other)
            editor.confirmUninstall(uninstall)
            runCurrent()
            assertEquals(listOf(otherGrant, grant), editor.state.grants)
            assertFalse(editor.state.toString().contains("private-second"))
            revoke = { if (revocations == 1) ApiResult.Transport(null) else ApiResult.Success(Unit) }
            editor.dismissUninstall()
            assertTrue(editor.state.grants.isEmpty())
            advanceUntilIdle()
            assertEquals(listOf(otherGrant.authorizationId, grant.authorizationId), revoked)
            assertEquals(BackupHandoffResult.Uncertain, editor.state.handoff)
            assertEquals(0, deletes)
        } finally { editor.close() }
    }

    @Test fun lostFinalReplyRevokesKnownGrantWithoutShowingPartialBatch() = runTest {
        val editor = batchEditor()
        try {
            val reply = kotlinx.coroutines.CompletableDeferred<Unit>()
            authorize = { reply.await(); ApiResult.Transport(null) }
            editor.reviewUninstall(listOf(other.backupId, uninstall.backupId))
            runCurrent()
            editor.confirmUninstall(other)
            editor.confirmUninstall(uninstall)
            runCurrent()
            assertTrue(editor.state.grants.isEmpty())
            assertEquals(2, issues)
            reply.complete(Unit)
            advanceUntilIdle()
            assertEquals(listOf(otherGrant.authorizationId), revoked)
            assertEquals(BackupHandoffResult.Uncertain, editor.state.handoff)
            assertTrue(editor.state.grants.isEmpty())
            assertEquals(0, deletes)
        } finally { editor.close() }
    }

    @Test fun handoffCannotApplyOnlineOrAcceptCopiedReviewAndExpires() = runTest {
        val editor = reviewForUninstall()
        try {
            editor.confirmRemoval(uninstall)
            editor.confirmUninstall(uninstall.copy())
            runCurrent()
            assertEquals(0, issues)
            editor.confirmUninstall(uninstall)
            editor.confirmUninstall(uninstall)
            runCurrent()
            assertSame(grant, editor.state.grants.singleOrNull())
            assertFalse(editor.state.toString().contains("private-code"))
            editor.reviewRemoval(manifest.backupId)
            editor.create()
            assertEquals(0, sends)
            assertEquals(0, deletes)
            advanceUntilIdle()
            assertNull(editor.state.grants.singleOrNull())
            assertEquals(1, issues)
            assertEquals(1, revocations)
            assertEquals(BackupHandoffResult.Revoked, editor.state.handoff)
        } finally { editor.close() }
    }

    @Test fun handoffRevokesLateReplyAfterLeavingScreen() = runTest {
        val editor = reviewForUninstall()
        val reply = kotlinx.coroutines.CompletableDeferred<Unit>()
        authorize = { reply.await(); ApiResult.Success(grant) }
        editor.confirmUninstall(uninstall)
        runCurrent()
        assertEquals(1, issues)
        editor.close()
        reply.complete(Unit)
        advanceUntilIdle()
        assertEquals(1, revocations)
        assertNull(editor.state.grants.singleOrNull())
    }

    @Test fun lostAuthorizationOrRevokeResponseDoesNotRetryOrDelete() = runTest {
        val editor = reviewForUninstall()
        try {
            authorize = { ApiResult.Transport(null) }
            editor.confirmUninstall(uninstall)
            advanceUntilIdle()
            assertNull(editor.state.grants.singleOrNull())
            assertEquals(BackupHandoffResult.Uncertain, editor.state.handoff)
            assertEquals(1, issues)
            assertEquals(0, revocations)
            assertEquals(0, deletes)
        } finally { editor.close() }
    }

    @Test fun closeHidesCodeImmediatelyEvenIfRevocationFails() = runTest {
        val editor = reviewForUninstall()
        try {
            revoke = { ApiResult.Problem(404, "", null) }
            editor.confirmUninstall(uninstall)
            runCurrent()
            assertSame(grant, editor.state.grants.singleOrNull())
            editor.dismissUninstall()
            assertNull(editor.state.grants.singleOrNull())
            advanceUntilIdle()
            assertEquals(BackupHandoffResult.Uncertain, editor.state.handoff)
            assertEquals(1, revocations)
        } finally { editor.close() }
    }

    @Test fun controllerChangeRetiresGrantWithoutCallingWithNewCredentials() = runTest {
        val editor = reviewForUninstall()
        try {
            editor.confirmUninstall(uninstall)
            runCurrent()
            assertSame(grant, editor.state.grants.singleOrNull())
            session.login(ServerConnectionIdentityRules.direct("https://other.invalid"), "other", "test".toCharArray()) {}
            runCurrent()
            assertNull(editor.state.grants.singleOrNull())
            assertEquals(0, revocations)
        } finally { editor.close() }
    }

    @Test fun deletionChecksReceiptWithoutRepeatingTheWrite() = runTest {
        authentication.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let {
            it.copy(controller = true, server = it.server.copy(privilegedOperations = true,
                capabilities = setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS, ServerCapabilities.BACKUP_RECOVERY)))
        }) }
        session.login(ServerConnectionIdentityRules.direct("https://backup-review.invalid"), "review", "test".toCharArray()) {}
        val owner = session.state.value as SessionState.Active
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        onManifests = { ApiResult.Success(listOf(manifest.copy(state = "verified"))) }
        editor.load()
        advanceUntilIdle()
        editor.reviewRemoval(manifest.backupId)
        advanceUntilIdle()
        assertSame(reviewed, editor.state.review)
        editor.confirmRemoval(reviewed.copy())
        assertEquals(0, deletes)
        editor.confirmRemoval(reviewed)
        editor.confirmRemoval(reviewed)
        advanceUntilIdle()
        assertEquals(1, deletes)
        assertEquals(1, lookups)
        assertNotNull(editor.state.lookup)
        assertNull(editor.state.review)
        assertTrue((editor.state.manifests as ApiResult.Success).value.isEmpty())
        editor.refreshReceipt()
        advanceUntilIdle()
        assertEquals(1, deletes)
        assertEquals(2, lookups)
        assertNull(editor.state.lookup)
        editor.close()
    }

    @Test fun descriptorAuthorityIsIndependentOfDefinitionBackups() = runTest {
        suspend fun asOwner(manage: Boolean, controller: Boolean = true): SessionState.Active {
            authentication.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let {
                it.copy(controller = controller, server = it.server.copy(capabilities = setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS),
                    privilegedOperations = manage))
            }) }
            session.login(ServerConnectionIdentityRules.direct("https://backup-review.invalid"), "review", "test".toCharArray()) {}
            return session.state.value as SessionState.Active
        }
        val first = asOwner(true)
        assertTrue(repository.canTransfer(first))
        val observer = asOwner(true, controller = false)
        assertFalse(repository.canTransfer(observer))
        val id = java.util.UUID.randomUUID().toString()
        val file = DeploymentDescriptor.read(
            descriptorFixture(id, id).encodeToByteArray()
        )
        assertTrue(runCatching { repository.exportDescriptor(observer, id) }.exceptionOrNull() is IllegalArgumentException)
        assertTrue(runCatching { repository.restoreDescriptor(observer, file) }.exceptionOrNull() is IllegalArgumentException)
        val second = asOwner(false)
        assertFalse(repository.canTransfer(first))
        assertFalse(repository.canTransfer(second))
        assertTrue(runCatching { repository.exportDescriptor(first, applicationId) }.isFailure)
        assertTrue(runCatching { repository.exportDescriptor(second, applicationId) }.isFailure)
    }

    private suspend fun login(): SessionState.Active {
        authentication.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(ServerConnectionIdentityRules.direct("https://backup-review.invalid"), "review", "test".toCharArray()) {}
        return session.state.value as SessionState.Active
    }
    @Test fun `manifest exception cannot erase a persisted unknown request marker`() = runTest {
        val owner = login(); journal.begin(owner, applicationId)
        onManifests = { throw IllegalStateException("private list detail") }
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            editor.load()
            assertTrue(editor.state.pendingRequest)
            advanceUntilIdle()
            assertTrue(editor.state.pendingRequest); assertFalse(editor.state.loading)
            assertEquals(ApiResult.Transport(null), editor.state.manifests); assertEquals(0, sends)
        } finally { editor.close() }
    }
    @Test fun `reconciliation exception cannot discard a successful manifest list`() = runTest {
        val owner = login(); journal.begin(owner, applicationId)
        onReconcile = { throw IllegalStateException("private reconcile detail") }
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            editor.load(); advanceUntilIdle()
            assertEquals(ApiResult.Success(listOf(manifest)), editor.state.manifests)
            assertEquals(ApiResult.Transport(null), editor.state.reconciliation)
            assertTrue(editor.state.pendingRequest); assertFalse(editor.state.loading)
            assertEquals(1, reads); assertEquals(1, reconciliations); assertEquals(0, sends)
        } finally { editor.close() }
    }
    @Test fun `successful reconciliation merges exact facts and clears only the completed request`() = runTest {
        val owner = login(); journal.begin(owner, applicationId)
        val recovered = manifest.copy(backupId = "recovered-backup")
        onReconcile = { ApiResult.Success(recovered) }
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            editor.load(); advanceUntilIdle()
            assertEquals(ApiResult.Success(listOf(recovered, manifest)), editor.state.manifests)
            assertFalse(editor.state.pendingRequest); assertNull(journal.pending(owner, applicationId))
            assertEquals(1, reconciliations); assertEquals(0, sends)
        } finally { editor.close() }
    }
    @Test fun `failed list does not prevent reconciliation or invent a complete inventory`() = runTest {
        val owner = login(); journal.begin(owner, applicationId)
        onManifests = { throw IllegalStateException("private list detail") }
        onReconcile = { ApiResult.Success(manifest) }
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            editor.load(); advanceUntilIdle()
            assertEquals(ApiResult.Transport(null), editor.state.manifests)
            assertEquals(ApiResult.Success(manifest), editor.state.reconciliation)
            assertFalse(editor.state.pendingRequest); assertFalse(editor.state.loading)
            assertEquals(1, reconciliations); assertEquals(0, sends)
        } finally { editor.close() }
    }
    @Test fun `transport reconciliation retains list and pending key without replay`() = runTest {
        val owner = login(); val pending = journal.begin(owner, applicationId)
        onReconcile = { ApiResult.Transport(null) }
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            editor.load(); advanceUntilIdle()
            assertEquals(ApiResult.Success(listOf(manifest)), editor.state.manifests)
            assertEquals(ApiResult.Transport(null), editor.state.reconciliation)
            assertTrue(editor.state.pendingRequest)
            assertEquals(pending, journal.pending(owner, applicationId)); assertEquals(0, sends)
        } finally { editor.close() }
    }
    @Test fun `session change during list read prevents reconciliation and old facts`() = runTest {
        val owner = login(); journal.begin(owner, applicationId)
        onManifests = { session.clearSession(); ApiResult.Success(listOf(manifest)) }
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            editor.load(); advanceUntilIdle()
            assertNull(editor.state.manifests); assertEquals(0, reconciliations); assertEquals(0, sends)
        } finally { editor.close() }
    }
    @Test fun `successful retry clears stale reconciliation failure`() = runTest {
        val owner = login(); journal.begin(owner, applicationId)
        onReconcile = { ApiResult.Transport(null) }
        onCreate = { ApiResult.Success(manifest) }
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            editor.load(); advanceUntilIdle()
            assertEquals(ApiResult.Transport(null), editor.state.reconciliation)
            editor.create(); advanceUntilIdle()
            assertFalse(editor.state.pendingRequest)
            assertNull(editor.state.reconciliation)
            assertEquals(ApiResult.Success(manifest), editor.state.creation)
            assertEquals(1, sends)
        } finally { editor.close() }
    }
    @Test fun `equal creation and preflight failures have distinct feedback events`() = runTest {
        val owner = login(); journal.begin(owner, applicationId)
        val editor = BackupRecoveryEditor(session, repository, owner, applicationId, this, StandardTestDispatcher(testScheduler))
        try {
            repeat(2) { attempt ->
                editor.create()
                assertEquals(attempt + 1L, editor.creationFeedbackVersion)
                editor.create()
                assertEquals(attempt + 1L, editor.creationFeedbackVersion)
                advanceUntilIdle()
                assertEquals(ApiResult.Transport(null), editor.state.creation)
                editor.select(manifest.backupId); advanceUntilIdle()
                assertEquals(attempt + 1L, editor.preflightFeedbackVersion)
                assertEquals(ApiResult.Transport(null), editor.state.preflight)
                assertTrue(editor.state.pendingRequest)
            }
            assertEquals(2, sends)
        } finally { editor.close() }
    }
}
