package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.*
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DockerComposeRecoveryTest {
    private class Storage : InstallationRequestStorage {
        var bytes: ByteArray? = null
        var failWrite = false
        override fun read() = bytes
        override fun write(bytes: ByteArray) { if (failWrite) error("storage failure"); this.bytes = bytes }
    }
    private val storage = Storage()
    private val base = FakeGateway()
    private var writes = 0
    private val queries = mutableListOf<String>()
    private var response: ApiResult<DockerStackOperation> = ApiResult.Transport(null)
    private var cancelled = false
    private var deploymentResponse: ApiResult<DockerStackOperation> = ApiResult.Transport(null)
    private val gateway = object : RelaxKonGateway by base {
        override suspend fun dockerStackDeploy(serverUrl: String, accessToken: String, name: String, composeYaml: String, definitionVersion: String, idempotencyKey: String): ApiResult<DockerStackOperation> {
            writes++
            assertEquals(idempotencyKey, journal.pending(owner).single().requestKey)
            assertFalse(storage.bytes!!.decodeToString().contains("private yaml"))
            if (cancelled) throw CancellationException("response lost")
            return deploymentResponse
        }
        override suspend fun dockerStackOperationByRequest(serverUrl: String, accessToken: String, requestKey: String): ApiResult<DockerStackOperation> {
            queries += requestKey; return response
        }
        override suspend fun dockerStackOperation(serverUrl: String, accessToken: String, operationId: String) = response
        override suspend fun dockerStackOperationCancel(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String) = response
        override suspend fun dockerStackOperations(serverUrl: String, accessToken: String, name: String, limit: Int) =
            ApiResult.Success(listOf((response as ApiResult.Success).value))
    }
    private val session = AuthSession(gateway)
    private val journal = DockerComposeJournal(storage)
    private val index = OperationIndex(object : OperationIndexStorage {
        var data: ByteArray? = null
        override fun read() = data
        override fun write(bytes: ByteArray) { data = bytes }
    })
    private lateinit var owner: SessionState.Active
    private fun repository(journal: DockerComposeJournal = this.journal) = DockerRepository(gateway, session, index, testDockerGate(compose = journal))
    private suspend fun login(controller: Boolean = false) {
        base.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let { it.copy(controller = controller, server = it.server.copy(capabilities = setOf(ServerCapabilities.DOCKER), privilegedOperations = true)) }) }
        session.login(ServerConnectionIdentityRules.direct("https://compose-review.invalid"), "review", "test".toCharArray()) {}
        owner = session.state.value as SessionState.Active
    }
    @Test fun reviewRequiresControllerAndDiscardsTicketsAndReportsAfterRelogin() = runTest {
        val target = DockerSourceTarget("A".repeat(64), "B".repeat(64))
        val selection = DockerSourceSelection("/tmp/project", listOf("compose.yaml"), emptyList(), emptyList())
        val ticket = DockerSourceTicket("fixture", "C".repeat(64), System.currentTimeMillis() / 1000 + 30)
        val repo = repository()
        login(controller = false)
        assertFalse(repo.reviewSource(owner, target, selection) is ApiResult.Success)
        login(controller = true)
        var reviews = 0
        base.onSelectSource = { _, _ -> login(controller = true); ApiResult.Success(ticket) }
        base.onSourceReview = { _, _ -> reviews++; ApiResult.Transport(null) }
        suspend fun expectInvalidated() {
            val prior = owner
            try {
                repo.reviewSource(prior, target, selection)
                fail("A replacement login must invalidate an in-flight review")
            } catch (_: CancellationException) { assertNotSame(prior, owner) }
        }
        expectInvalidated()
        assertEquals(0, reviews)
        base.onSelectSource = { _, _ -> ApiResult.Success(ticket) }
        base.onSourceReview = { _, _ ->
            reviews++
            login(controller = true)
            ApiResult.Success(DockerSourceReport(emptyList(), listOf("blocked"), null))
        }
        expectInvalidated()
        assertEquals(1, reviews)
        assertEquals(0, writes)
        assertNull(storage.bytes)
    }

    @Test fun discardRequiresZeroImpactAndItsOwnPersistentRequest() = runTest {
        login()
        val record = journal.begin(owner, "review", "discard")
        assertEquals(record, DockerComposeJournal(storage).pending(owner).single())
        assertEquals(DockerStackOperationKind.DISCARD, DockerStackOperationKind.fromWire(record.action))
        assertEquals("/api/v1.0/docker/compose/projects/review/discard/review", DockerRoutes.actionReview("review", record.action))
        assertThrows(IllegalArgumentException::class.java) {
            DockerStackActionReview("review", "discard", "A".repeat(64), "1234567890." + "B".repeat(64), 1, 0, 0)
        }
    }

    private val operation = DockerStackOperation("11111111-1111-1111-1111-111111111111", "review", DockerStackOperationKind.DEPLOY,
        DockerStackOperationState.SUCCEEDED, "completed", null, null, "2026-10-14T00:00:00Z", false, emptyList())
    @Test fun `response loss persists original identity and blocks a new submission`() = runTest {
        login(); val repo = repository()
        repo.deployStack(owner, "review", "private yaml", "version")
        val record = journal.pending(owner).single()
        assertEquals(record, DockerComposeJournal(storage).pending(owner).single())
        assertTrue(repo.deployStack(owner, "review", "private yaml", "version") is ApiResult.Problem)
        assertEquals(1, writes)
    }
    @Test fun `cancelled submission preserves pending identity`() = runTest {
        login(); cancelled = true
        try { repository().deployStack(owner, "review", "private yaml", "version"); fail() } catch (_: CancellationException) {}
        assertEquals(1, writes); assertEquals(1, journal.pending(owner).size)
    }
    @Test fun `not found and transport never clear uncertainty or replay a write`() = runTest {
        login(); val repo = repository(); repo.deployStack(owner, "review", "private yaml", "version")
        val record = journal.pending(owner).single()
        response = ApiResult.Problem(404, "", null); repo.recoverRequest(owner, record)
        response = ApiResult.Transport(null); repo.recoverRequest(owner, record)
        assertEquals(listOf(record.requestKey, record.requestKey), queries)
        assertEquals(listOf(record), journal.pending(owner)); assertEquals(1, writes)
    }
    @Test fun `positive exact lookup after reopening records operation before clearing pending`() = runTest {
        login(); repository().deployStack(owner, "review", "private yaml", "version")
        val reopened = DockerComposeJournal(storage); val record = reopened.pending(owner).single()
        response = ApiResult.Success(operation)
        assertTrue(repository(reopened).recoverRequest(owner, record) is ApiResult.Success)
        assertTrue(reopened.pending(owner).isEmpty()); assertEquals(operation.operationId, index.forOwner(owner).single().operationId)
        assertEquals(listOf(record.requestKey), queries); assertEquals(1, writes)
    }
    @Test fun `mismatched lookup cannot erase pending or index another project`() = runTest {
        login(); val repo = repository(); repo.deployStack(owner, "review", "private yaml", "version")
        response = ApiResult.Success(operation.copy(projectName = "different"))
        try { repo.recoverRequest(owner, journal.pending(owner).single()); fail() } catch (_: IllegalArgumentException) {}
        assertEquals(1, journal.pending(owner).size); assertTrue(index.forOwner(owner).isEmpty())
    }
    @Test fun `journal write failure prevents any remote submission`() = runTest {
        login(); storage.failWrite = true
        try { repository().deployStack(owner, "review", "private yaml", "version"); fail() } catch (_: IllegalStateException) {}
        assertEquals(0, writes)
    }
    @Test fun `wrong operation or project cannot enter index through query or cancellation`() = runTest {
        login(); val repo = repository()
        for (wrong in listOf(operation.copy(operationId = "22222222-2222-2222-2222-222222222222"), operation.copy(projectName = "different"))) {
            response = ApiResult.Success(wrong)
            assertTrue(repo.stackOperation(owner, "review", operation.operationId) is ApiResult.Transport)
            assertTrue(repo.cancelStackOperation(owner, "review", operation.operationId) is ApiResult.Transport)
            assertTrue(index.forOwner(owner).isEmpty())
        }
        response = ApiResult.Success(operation)
        assertTrue(repo.stackOperation(owner, "review", operation.operationId) is ApiResult.Success)
        assertEquals(operation.operationId, index.forOwner(owner).single().operationId)
    }
    @Test fun `foreign project history is rejected without indexing`() = runTest {
        login(); response = ApiResult.Success(operation.copy(projectName = "different"))
        assertTrue(repository().stackOperations(owner, "review") is ApiResult.Transport)
        assertTrue(index.forOwner(owner).isEmpty())
    }
    @Test fun `mismatched submission receipt preserves uncertainty without indexing`() = runTest {
        login()
        deploymentResponse = ApiResult.Success(operation.copy(kind = DockerStackOperationKind.STOP))
        val repo = repository()
        assertTrue(repo.deployStack(owner, "review", "private yaml", "version") is ApiResult.Transport)
        assertEquals(1, journal.pending(owner).size)
        assertTrue(index.forOwner(owner).isEmpty())
        assertTrue(repo.deployStack(owner, "review", "private yaml", "version") is ApiResult.Problem)
        assertEquals(1, writes)
    }
}
