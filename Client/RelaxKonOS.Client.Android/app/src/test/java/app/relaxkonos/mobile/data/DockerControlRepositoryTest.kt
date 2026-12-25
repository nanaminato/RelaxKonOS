package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.engineProof
import app.relaxkonos.mobile.verifiedEngine
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DockerControlRepositoryTest {
    private class Storage : InstallationRequestStorage {
        var bytes: ByteArray? = null
        var failWrites = false
        override fun read() = bytes
        override fun write(bytes: ByteArray) { check(!failWrites); this.bytes = bytes.copyOf() }
    }
    private val gateway = FakeGateway(); private val session = AuthSession(gateway); private val storage = Storage()
    private val journal = DockerControlJournal(storage); private val repository = DockerControlRepository(gateway, session, journal, testDockerGate(journal))
    private val id = "11111111-1111-1111-1111-111111111111"
    private val status = DockerStatus(true, "", "28", "linux", "amd64")
    private val mirror = DockerImageMirror(id, "Mirror", "mirror.example", false)
    private val facts = DockerControlFacts(status, listOf(DockerImageMirror(DockerImageMirror.DEFAULT_ID, "Default", "", true), mirror))
    @Test fun engineReceiptRequiresOriginalOperationBeforeAdoption() = runTest {
        val owner = signIn()
        val review = engineProof(DockerEngineAction.Restart)
        val change = DockerControlChange(DockerControlKind.EngineRestart, review = review)
        var sends = 0
        gateway.onDockerEngineAction = { proof ->
            sends++
            assertEquals(review, proof)
            ApiResult.Transport(null)
        }
        val stale = change.copy(review = review.copy(expiresAt = 0))
        assertTrue(repository.change(owner, facts, stale).result is ApiResult.Problem)
        assertNull(storage.bytes)
        assertTrue(repository.change(owner, facts, change).result is ApiResult.Transport)
        val marker = DockerControlJournal(storage).pending(owner).single()
        assertEquals(review.operationId, marker.markerId)
        assertFalse(storage.bytes!!.decodeToString().contains(review.reviewId))
        for (receipt in listOf(verifiedEngine(id), verifiedEngine(review.operationId).copy(phase = "reconcile"))) {
            gateway.onDockerEngineReceipt = { ApiResult.Success(receipt) }
            assertTrue(repository.acceptFacts(owner, marker) is ApiResult.Problem)
            assertEquals(marker, repository.pending(owner).single())
        }
        gateway.onDockerEngineReceipt = { ApiResult.Success(verifiedEngine(it)) }
        assertTrue(repository.acceptFacts(owner, marker) is ApiResult.Success)
        assertTrue(repository.pending(owner).isEmpty())
        assertEquals(1, sends)
    }

    private suspend fun signIn(manage: Boolean = true, account: String = "alice"): SessionState.Active {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let { it.copy(userName = account,
            server = it.server.copy(capabilities = setOf(ServerCapabilities.DOCKER), privilegedOperations = manage)) }) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), account, "pw".toCharArray()) {}
        gateway.onDockerStatus = { ApiResult.Success(status) }; gateway.onDockerMirrors = { ApiResult.Success(facts.mirrors) }
        return session.state.value as SessionState.Active
    }
    @Test fun `lost mirror creation persists no endpoint body and is never replayed`() = runTest {
        val owner = signIn(); var calls = 0
        val change = DockerControlChange(DockerControlKind.MirrorCreate, mirror = DockerMirrorRequest("PrivateName", "private.example"))
        gateway.onDockerCreateMirror = { calls++; ApiResult.Transport(null) }
        assertTrue(repository.change(owner, facts, change).result is ApiResult.Transport)
        assertFalse(storage.bytes!!.decodeToString().contains("private.example")); assertFalse(storage.bytes!!.decodeToString().contains("PrivateName"))
        repository.facts(owner); val pending = DockerControlJournal(storage).pending(owner).single()
        assertTrue(repository.change(owner, facts, change).result is ApiResult.Problem); assertEquals(1, calls)
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `engine stop succeeds with unavailable post action status after explicit confirmation`() = runTest {
        val owner = signIn()
        gateway.onDockerEngineAction = { proof ->
            assertEquals(DockerEngineAction.Stop, proof.action); assertTrue(proof.current())
            val stopped = status.copy(available = false, problemCode = "docker.unavailable")
            gateway.onDockerStatus = { ApiResult.Success(stopped) }; ApiResult.Success(verifiedEngine(proof.operationId))
        }
        assertTrue(repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineStop, review = engineProof(DockerEngineAction.Stop))).result is ApiResult.Success)
        assertTrue(repository.pending(owner).isEmpty()); assertFalse((repository.facts(owner) as ApiResult.Success).value.status.available)
    }
    @Test fun `state or mirror change refuses write before starting local marker`() = runTest {
        val owner = signIn(); gateway.onDockerMirrors = { ApiResult.Success(facts.mirrors.map { it.copy(selected = !it.selected) }) }
        val result = repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineRestart, review = engineProof(DockerEngineAction.Restart))).result
        assertEquals("docker.control.facts_changed", (result as ApiResult.Problem).code); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `failed or unverified post action retains marker and failed reads cannot adopt`() = runTest {
        val owner = signIn(); gateway.onDockerEngineAction = { proof -> ApiResult.Success(DockerChangeReceipt(proof.operationId, "refused", DockerOperation(false, "docker.engine.problem.action_failed", emptyList(), false))) }
        assertTrue(repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineRestart, review = engineProof(DockerEngineAction.Restart))).result is ApiResult.Problem)
        val pending = repository.pending(owner).single(); gateway.onDockerMirrors = { ApiResult.Transport(null) }
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Transport); assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `selected default becomes null and protected default cannot be edited or deleted`() = runTest {
        val owner = signIn(); gateway.onDockerSelectMirror = { assertNull(it); ApiResult.Success(Unit) }
        assertTrue(repository.change(owner, facts, DockerControlChange(DockerControlKind.MirrorSelect, DockerImageMirror.DEFAULT_ID)).result is ApiResult.Success)
        listOf(DockerControlKind.MirrorDelete, DockerControlKind.MirrorUpdate).forEach {
            assertTrue(runCatching { repository.change(owner, facts, DockerControlChange(it, DockerImageMirror.DEFAULT_ID, DockerMirrorRequest("Default", "host"))).result }.isFailure)
        }
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `observer switched identity and damaged journal cannot submit or erase pending changes`() = runTest {
        val observer = signIn(false)
        assertTrue(runCatching { repository.change(observer, facts, DockerControlChange(DockerControlKind.EngineStart, review = engineProof(DockerEngineAction.Start))).result }.isFailure)
        val owner = signIn(); storage.bytes = byteArrayOf(1, 2)
        assertTrue(runCatching { repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineStart, review = engineProof(DockerEngineAction.Start))).result }.isFailure)
        storage.bytes = null; signIn(account = "bob")
        assertTrue(runCatching { repository.facts(owner) }.exceptionOrNull() is CancellationException)
    }
    @Test fun `wrong update response cannot verify another mirror write`() = runTest {
        val owner = signIn(); gateway.onDockerUpdateMirror = { _, _ -> ApiResult.Success(mirror.copy(id = "22222222-2222-2222-2222-222222222222")) }
        assertTrue(repository.change(owner, facts, DockerControlChange(DockerControlKind.MirrorUpdate, id, DockerMirrorRequest("Changed", "host"))).result is ApiResult.Transport)
        assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `authentication retry rereads facts and refuses changed host before repeating rejected write`() = runTest {
        val owner = signIn(); var calls = 0
        gateway.onDockerEngineAction = { proof -> calls++; ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null) }
        gateway.onRefresh = { _, _ ->
            gateway.onDockerStatus = { ApiResult.Success(status.copy(available = false, problemCode = "docker.unavailable")) }
            ApiResult.Success(AuthTokens("fresh", "refresh-2", null, null))
        }
        assertEquals("docker.control.facts_changed", (repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineRestart, review = engineProof(DockerEngineAction.Restart))).result as ApiResult.Problem).code)
        assertEquals(1, calls); assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `authentication retry uses same approved change and only resumes rejected request`() = runTest {
        val owner = signIn(); var calls = 0
        gateway.onDockerEngineAction = { proof ->
            assertEquals(DockerEngineAction.Restart, proof.action); assertTrue(proof.current()); calls++
            if (calls == 1) ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null) else ApiResult.Success(verifiedEngine(proof.operationId))
        }
        gateway.onRefresh = { _, _ -> ApiResult.Success(AuthTokens("fresh", "refresh-2", null, null)) }
        assertTrue(repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineRestart, review = engineProof(DockerEngineAction.Restart))).result is ApiResult.Success)
        assertEquals(2, calls); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `success followed by lost read remains uncertain`() = runTest {
        val owner = signIn(); gateway.onDockerDeleteMirror = { gateway.onDockerStatus = { ApiResult.Transport(null) }; ApiResult.Success(Unit) }
        assertTrue(repository.change(owner, facts, DockerControlChange(DockerControlKind.MirrorDelete, id)).result is ApiResult.Success)
        assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `write receipt survives follow-up exception and marker remains without replay`() = runTest {
        val owner = signIn(); var sends = 0
        gateway.onDockerDeleteMirror = { sends++; gateway.onDockerStatus = { error("private verification failure") }; ApiResult.Success(Unit) }
        val outcome = repository.change(owner, facts, DockerControlChange(DockerControlKind.MirrorDelete, id))
        assertEquals(ApiResult.Success(Unit), outcome.result); assertEquals(ApiResult.Transport(null), outcome.facts)
        assertEquals(1, repository.pending(owner).size); assertEquals(1, sends)
    }
    @Test fun `cancelled verification in active coroutine preserves known receipt`() = runTest {
        val owner = signIn()
        gateway.onDockerDeleteMirror = { gateway.onDockerStatus = { throw CancellationException("verification cancelled") }; ApiResult.Success(Unit) }
        val outcome = repository.change(owner, facts, DockerControlChange(DockerControlKind.MirrorDelete, id))
        assertEquals(ApiResult.Success(Unit), outcome.result); assertEquals(ApiResult.Transport(null), outcome.facts)
        assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `final preflight drift or transport failure never reserves an unsent write`() = runTest {
        val owner = signIn()
        for (drift in listOf(false, true)) {
            var reads = 0
            gateway.onDockerStatus = {
                when {
                    ++reads != 2 -> ApiResult.Success(status)
                    drift -> ApiResult.Success(status.copy(available = false))
                    else -> ApiResult.Transport(null)
                }
            }
            gateway.onDockerEngineAction = { proof -> fail("unexpected dispatch"); error("unreachable") }
            val outcome = repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineRestart, review = engineProof(DockerEngineAction.Restart)))
            assertFalse(outcome.result is ApiResult.Success)
            assertNull(storage.bytes)
        }
    }
    @Test fun `command success cannot clear a contradictory or missing engine observation`() = runTest {
        val owner = signIn()
        for (reported in listOf(null, status, status.copy(available = false, problemCode = "docker.permission_denied"))) {
            gateway.onDockerStatus = { ApiResult.Success(status) }
            gateway.onDockerEngineAction = { proof ->
                gateway.onDockerStatus = { ApiResult.Success(reported ?: status) }
                ApiResult.Success(verifiedEngine(proof.operationId))
            }
            val outcome = repository.change(owner, facts, DockerControlChange(DockerControlKind.EngineStop, review = engineProof(DockerEngineAction.Stop)))
            assertEquals(ApiResult.Success(Unit), outcome.result)
            repository.acceptFacts(owner, repository.pending(owner).single())
        }
    }
    @Test fun `a mirror receipt must match the approved request and new observation`() = runTest {
        val owner = signIn()
        val request = DockerMirrorRequest(" Updated ", "https://MIRROR.example:443/")
        val change = DockerControlChange(DockerControlKind.MirrorUpdate, id, request)
        val saved = mirror.copy(name = "Updated")
        gateway.onDockerUpdateMirror = { _, _ -> ApiResult.Success(mirror) }
        assertTrue(repository.change(owner, facts, change).result is ApiResult.Transport)
        repository.acceptFacts(owner, repository.pending(owner).single())
        gateway.onDockerUpdateMirror = { _, _ -> ApiResult.Success(saved) }
        assertEquals(ApiResult.Success(Unit), repository.change(owner, facts, change).result)
        repository.acceptFacts(owner, repository.pending(owner).single())
        gateway.onDockerUpdateMirror = { _, _ ->
            gateway.onDockerMirrors = { ApiResult.Success(listOf(facts.mirrors.first(), saved)) }
            ApiResult.Success(saved)
        }
        assertEquals(ApiResult.Success(Unit), repository.change(owner, facts, change).result)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `delete selection and creation require the intended mirror identity`() = runTest {
        val owner = signIn()
        gateway.onDockerDeleteMirror = { ApiResult.Success(Unit) }
        gateway.onDockerSelectMirror = { ApiResult.Success(Unit) }
        gateway.onDockerCreateMirror = { ApiResult.Success(mirror) }
        for (change in listOf(DockerControlChange(DockerControlKind.MirrorDelete, id),
            DockerControlChange(DockerControlKind.MirrorSelect, id),
            DockerControlChange(DockerControlKind.MirrorCreate, mirror = DockerMirrorRequest(mirror.name, mirror.endpoint)))) {
            val outcome = repository.change(owner, facts, change)
            if (change.kind == DockerControlKind.MirrorCreate) assertTrue(outcome.result is ApiResult.Transport)
            else assertEquals(ApiResult.Success(Unit), outcome.result)
            repository.acceptFacts(owner, repository.pending(owner).single())
        }
    }
    @Test fun `cleanup failure does not erase known write and verified facts`() = runTest {
        val owner = signIn()
        val updated = facts.copy(mirrors = facts.mirrors.filterNot { it.id == id })
        gateway.onDockerDeleteMirror = {
            storage.failWrites = true
            gateway.onDockerMirrors = { ApiResult.Success(updated.mirrors) }
            ApiResult.Success(Unit)
        }
        val outcome = repository.change(owner, facts, DockerControlChange(DockerControlKind.MirrorDelete, id))
        assertEquals(ApiResult.Success(Unit), outcome.result); assertEquals(ApiResult.Success(updated), outcome.facts)
        assertTrue(outcome.storageFailed); assertEquals(1, repository.pending(owner).size)
    }

}
