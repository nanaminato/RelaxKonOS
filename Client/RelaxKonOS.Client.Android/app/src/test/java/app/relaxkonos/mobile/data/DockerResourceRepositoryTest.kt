package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.engineProof
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test
class DockerResourceRepositoryTest {
    private class Storage : InstallationRequestStorage {
        var bytes: ByteArray? = null
        var failWrites = false
        override fun read() = bytes
        override fun write(bytes: ByteArray) { check(!failWrites); this.bytes = bytes.copyOf() }
    }
    private val gateway = FakeGateway(); private val session = AuthSession(gateway); private val storage = Storage()
    private val journal = DockerResourceJournal(storage); private val control = DockerControlJournal(Storage())
    private var installation: ApiResult<Unit> = ApiResult.Success(Unit)
    private val gate = DockerMutationGate(control, journal, DockerComposeJournal(Storage())) { installation }
    private val repository = DockerResourceRepository(gateway, session, journal, gate)
    private val status = DockerStatus(true, "", "28", "linux", "amd64")
    private val detail = DockerContainerDetails("a".repeat(64), "web", "nginx", "now", "running", "Up", "serve", "", "no", emptyList(), emptyList(), listOf("bridge"), emptyList(), emptyMap())
    private val network = DockerNetworkDetails("e".repeat(64), "custom", "bridge", "local", emptyList(), emptyMap())
    private val volume = DockerVolumeDetails("data", "local", "/data", emptyList(), emptyMap())
    private val facts = DockerResourceFacts(status, listOf(DockerContainer(detail.id, "web", "nginx", "running", "Up")),
        listOf(DockerImage("sha256:" + "a".repeat(64), "nginx", "alpine", "10MB", "now")), listOf(DockerNetwork(network.id, "custom", "bridge", "local")), listOf(DockerVolume("data", "local", "/data")))
    private val target = DockerResourceTarget(DockerResourceKind.Containers, detail.id, container = detail)
    private fun reviewedAction(action: DockerResourceAction, value: String? = null): DockerResourceChange {
        val draft = DockerResourceChange(action, target.id, value, force = action == DockerResourceAction.DeleteContainer)
        return draft.copy(review = DockerContainerReview(java.util.UUID.randomUUID().toString(), detail.id, detail.name,
            detail.state, requireNotNull(draft.nativeAction), value, draft.force, "A".repeat(64),
            System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    }
    @Test fun noLocalOperationNumberForMissingOrChangedReview() = runTest {
        val owner = signIn()
        val valid = reviewedAction(DockerResourceAction.Stop)
        val proof = valid.review as DockerContainerReview
        for (bad in listOf(valid.copy(review = null), valid.copy(force = true),
            valid.copy(review = proof.copy(expiresAt = 1)))) {
            assertTrue(runCatching { journal.begin(owner, bad) }.isFailure)
            assertTrue(runCatching { repository.change(owner, facts, target, bad) }.isFailure)
            assertTrue(journal.pending(owner).isEmpty())
        }
    }
    @Test fun archiveRecoveryPersistsOnlyTheOriginalOperation() = runTest {
        val archive = DockerImageArchive.read(exportedImageFixture().inputStream())
        val change = DockerResourceChange(DockerResourceAction.ImportImage, archive = archive)
        val viewer = signIn(manage = false)
        assertTrue(runCatching { repository.export(viewer, archive.imageId) }.isFailure)
        assertTrue(runCatching { repository.review(viewer, null, change) }.isFailure)
        val owner = signIn()
        gateway.onDockerExport = { ApiResult.Success(archive) }
        assertTrue(repository.export(owner, archive.digest) is ApiResult.Transport)
        val review = (repository.review(owner, null, change) as ApiResult.Success).value
        var calls = 0
        gateway.onDockerResourceChange = { calls++; ApiResult.Transport(null) }
        repository.change(owner, facts, null, change.copy(review = review))
        val marker = DockerResourceJournal(storage).pending(owner).single()
        assertEquals(review.operationId, marker.markerId)
        assertEquals(DockerResourceAction.ImportImage, marker.action)
        assertNull(marker.target)
        assertTrue(storage.bytes!!.size < 512)
        assertFalse(storage.bytes!!.decodeToString().contains("sha256:"))
        gateway.onDockerChangeReceipt = {
            ApiResult.Success(DockerChangeReceipt(it, "verified", DockerOperation(true, "", emptyList(), false)))
        }
        assertTrue(repository.acceptFacts(owner, marker) is ApiResult.Success)
        assertEquals(1, calls)
        assertTrue(repository.pending(owner).isEmpty())
    }
    private suspend fun signIn(manage: Boolean = true, account: String = "alice"): SessionState.Active {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let { it.copy(userName = account,
            server = it.server.copy(capabilities = setOf(ServerCapabilities.DOCKER), privilegedOperations = manage)) }) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), account, "pw".toCharArray()) {}
        gateway.onDockerStatus = { ApiResult.Success(status) }; gateway.onDockerContainers = { ApiResult.Success(facts.containers!!) }
        gateway.onDockerImages = { ApiResult.Success(facts.images!!) }; gateway.onDockerNetworks = { ApiResult.Success(facts.networks!!) }; gateway.onDockerVolumes = { ApiResult.Success(facts.volumes!!) }
        gateway.onDockerContainerDetails = { ApiResult.Success(detail) }; gateway.onDockerNetworkDetails = { ApiResult.Success(network) }; gateway.onDockerVolumeDetails = { ApiResult.Success(volume) }
        return session.state.value as SessionState.Active
    }
    @Test fun `network removal retains its scoped operation until verification`() = runTest {
        val owner = signIn()
        val selected = DockerResourceTarget(DockerResourceKind.Networks, network.id, network = network)
        val change = DockerResourceChange(DockerResourceAction.DeleteNetwork, network.id)
        val review = (repository.review(owner, selected, change) as ApiResult.Success).value as DockerNetworkReview
        assertTrue(runCatching { repository.change(owner, facts, selected, change) }.isFailure)
        assertTrue(runCatching { repository.change(owner, facts, selected,
            change.copy(review = review.copy(driver = "other"))) }.isFailure)
        var writes = 0
        gateway.onDockerResourceChange = { writes++; ApiResult.Transport(null) }
        repository.change(owner, facts, selected, change.copy(review = review))
        val marker = DockerResourceJournal(storage).pending(owner).single()
        assertEquals(review.operationId, marker.markerId)
        gateway.onDockerChangeReceipt = {
            ApiResult.Success(DockerChangeReceipt(it, "reconcile", DockerOperation(false, "", emptyList(), false)))
        }
        assertTrue(repository.acceptFacts(owner, marker) is ApiResult.Problem)
        assertEquals(marker, repository.pending(owner).single())
        gateway.onDockerChangeReceipt = {
            ApiResult.Success(DockerChangeReceipt(it, "verified", DockerOperation(true, "", emptyList(), false)))
        }
        assertTrue(repository.acceptFacts(owner, marker) is ApiResult.Success)
        assertTrue(repository.pending(owner).isEmpty())
        assertEquals(1, writes)
    }
    @Test fun `container recovery uses the persisted operation and never adopts an unresolved receipt`() = runTest {
        val owner = signIn()
        val id = java.util.UUID.randomUUID().toString()
        val review = DockerContainerReview(id, detail.id, detail.name, detail.state, "stop", null, false,
            "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64))
        journal.begin(owner, DockerResourceChange(DockerResourceAction.Stop, detail.id, review = review))
        val marker = DockerResourceJournal(storage).pending(owner).single()
        assertEquals(id, marker.markerId)
        assertFalse(storage.bytes!!.decodeToString().contains(review.reviewId))
        val success = DockerOperation(true, "", emptyList(), false)
        for (result in listOf(ApiResult.Transport(null), ApiResult.Problem(403, "denied", null),
            ApiResult.Success(DockerChangeReceipt("other", "verified", success)),
            ApiResult.Success(DockerChangeReceipt(id, "dispatching", success.copy(success = false))),
            ApiResult.Success(DockerChangeReceipt(id, "reconcile", success.copy(success = false))))) {
            gateway.onDockerChangeReceipt = { assertEquals(id, it); result }
            assertFalse(repository.acceptFacts(owner, marker) is ApiResult.Success)
            assertEquals(marker, journal.pending(owner).single())
        }
        gateway.onDockerChangeReceipt = { ApiResult.Success(DockerChangeReceipt(it, "verified", success)) }
        assertTrue(repository.acceptFacts(owner, marker) is ApiResult.Success)
        assertTrue(journal.pending(owner).isEmpty())
        val withdrawn = journal.begin(owner, DockerResourceChange(DockerResourceAction.Stop, detail.id,
            review = review.copy(operationId = java.util.UUID.randomUUID().toString())))
        gateway.onDockerChangeReceipt = { ApiResult.Problem(404, "not_found", null) }
        gateway.onDockerStatus = { ApiResult.Transport(null) }
        assertFalse(repository.acceptFacts(owner, withdrawn) is ApiResult.Success)
        assertEquals(withdrawn, journal.pending(owner).single())
        gateway.onDockerStatus = { ApiResult.Success(status) }
        assertTrue(repository.acceptFacts(owner, withdrawn) is ApiResult.Success)
        assertTrue(journal.pending(owner).isEmpty())
    }
    @Test fun `unknown creation stores no body or secret and requires explicit adoption without replay`() = runTest {
        val owner = signIn(); var calls = 0
        val draft = DockerResourceChange(DockerResourceAction.CreateContainer, container = DockerContainerCreate("PrivateName", "nginx", listOf("PrivateCommand"), environment = listOf("TOKEN=PrivateSecret")))
        val proof = (repository.review(owner, null, draft) as ApiResult.Success).value
        val change = draft.copy(review = proof)
        assertFalse(change.toString().contains("PrivateSecret"))
        gateway.onDockerChangeReceipt = {
            assertEquals(proof.operationId, it)
            ApiResult.Success(DockerChangeReceipt(it, "verified", DockerOperation(true, "", emptyList(), false)))
        }
        gateway.onDockerResourceChange = { calls++; ApiResult.Transport(null) }
        assertTrue(repository.change(owner, facts, null, change).result is ApiResult.Transport)
        listOf("PrivateName", "PrivateCommand", "PrivateSecret").forEach { assertFalse(storage.bytes!!.decodeToString().contains(it)) }
        val marker = DockerResourceJournal(storage).pending(owner).single(); repository.facts(owner)
        assertTrue(repository.change(owner, facts, null, change).result is ApiResult.Problem); assertEquals(1, calls)
        assertTrue(repository.acceptFacts(owner, marker) is ApiResult.Success); assertTrue(repository.pending(owner).isEmpty()); assertEquals(1, calls)
    }
    @Test fun `all collection failures stay unknown and unavailable engine cannot adopt resource result`() = runTest {
        val owner = signIn()
        val draft = DockerResourceChange(DockerResourceAction.PullImage, value = "nginx")
        val proof = (repository.review(owner, null, draft) as ApiResult.Success).value
        val marker = journal.begin(owner, draft.copy(review = proof))
        gateway.onDockerChangeReceipt = {
            assertEquals(proof.operationId, it)
            ApiResult.Success(DockerChangeReceipt(it, "verified", DockerOperation(true, "", emptyList(), false)))
        }
        gateway.onDockerVolumes = { ApiResult.Transport(null) }; assertTrue(repository.facts(owner) is ApiResult.Transport)
        gateway.onDockerStatus = { ApiResult.Success(status.copy(available = false)) }
        val unavailable = (repository.facts(owner) as ApiResult.Success).value
        assertNull(unavailable.volumes); assertNull(unavailable.containers)
        repository.acceptFacts(owner, marker); assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `changed details refuse before writing even when summary lists are unchanged`() = runTest {
        val owner = signIn(); gateway.onDockerContainerDetails = { ApiResult.Success(detail.copy(labels = mapOf("com.docker.compose.project" to "stack"))) }
        val result = repository.change(owner, facts, target, reviewedAction(DockerResourceAction.DeleteContainer)).result
        assertEquals("docker.resources.facts_changed", (result as ApiResult.Problem).code); assertTrue(repository.pending(owner).isEmpty())
    }
    private suspend fun reviewedVolume(owner: SessionState.Active, name: String): DockerResourceChange {
        val change = DockerResourceChange(DockerResourceAction.CreateVolume, value = name, driver = "local")
        return change.copy(review = (repository.review(owner, null, change) as ApiResult.Success).value)
    }
    @Test fun imageReviewRequiresOneExactTagAndFullId() = runTest {
        val owner = signIn()
        val image = facts.images!!.single()
        val selection = DockerResourceTarget(DockerResourceKind.Images, image.id)
        val change = DockerResourceChange(DockerResourceAction.DeleteImage, image.id, value = "nginx:alpine")
        assertFalse(DockerResourceValidation.imageRemoval(change.copy(target = image.id.take(12))))
        val proof = (repository.review(owner, selection, change) as ApiResult.Success).value
        val approved = change.copy(review = proof)
        var sends = 0
        gateway.onDockerResourceChange = { sends++; ApiResult.Success(DockerOperation(true, "", emptyList(), false)) }
        assertTrue(runCatching { repository.change(owner, facts, selection, change) }.isFailure)
        val aliases = facts.copy(images = listOf(image, image.copy(tag = "other")))
        assertTrue(runCatching { repository.change(owner, aliases, selection, approved) }.isFailure)
        assertEquals(0, sends)
        assertTrue(repository.change(owner, facts, selection, approved).result is ApiResult.Success)
        assertEquals(1, sends)
    }
    @Test fun volumeReviewBindsActionNameLabelsAndExpiry() = runTest {
        val owner = signIn()
        val change = reviewedVolume(owner, "empty")
        val proof = change.review as DockerVolumeReview
        var sends = 0
        gateway.onDockerResourceChange = { sends++; ApiResult.Success(DockerOperation(true, "", emptyList(), false)) }
        for (bad in listOf(change.copy(review = null), change.copy(value = "other"), change.copy(driver = "nfs"),
            change.copy(labels = listOf("env=prod")), change.copy(review = proof.copy(expiresAt = 1)))) {
            assertTrue(runCatching { repository.change(owner, facts, null, bad) }.isFailure)
        }
        for (labels in listOf(listOf("io.RelaxKonOS.volume-instance=forged"), listOf("env=a", "ENV=b"))) {
            assertFalse(DockerResourceValidation.volume(change.copy(labels = labels)))
        }
        val selection = DockerResourceTarget(DockerResourceKind.Volumes, volume.name, volume = volume)
        val removal = DockerResourceChange(DockerResourceAction.DeleteVolume, volume.name, driver = volume.driver)
        assertTrue(runCatching { repository.change(owner, facts, selection, removal.copy(review = proof)) }.isFailure)
        assertEquals(0, sends)
        val approved = (repository.review(owner, selection, removal) as ApiResult.Success).value
        assertTrue(repository.change(owner, facts, selection, removal.copy(review = approved)).result is ApiResult.Success)
        assertEquals(1, sends)
    }
    @Test fun `relative container and image ages do not block an unchanged creation`() = runTest {
        val owner = signIn(); var calls = 0
        gateway.onDockerContainers = { ApiResult.Success(facts.containers!!.map { it.copy(status = "Up 3 minutes") }) }
        gateway.onDockerImages = { ApiResult.Success(facts.images!!.map { it.copy(createdSince = "2 hours ago") }) }
        gateway.onDockerResourceChange = { calls++; ApiResult.Success(DockerOperation(true, "", emptyList(), false)) }
        val change = reviewedVolume(owner, "test-data")
        assertTrue(repository.change(owner, facts, null, change).result is ApiResult.Success)
        assertEquals(1, calls); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `real container state changes still block creation before writing`() = runTest {
        val owner = signIn(); var calls = 0
        gateway.onDockerContainers = { ApiResult.Success(facts.containers!!.map { it.copy(state = "exited", status = "Exited (0) 1 minute ago") }) }
        gateway.onDockerResourceChange = { calls++; ApiResult.Success(DockerOperation(true, "", emptyList(), false)) }
        val result = repository.change(owner, facts, null, reviewedVolume(owner, "test-data")).result
        assertEquals("docker.resources.facts_changed", (result as ApiResult.Problem).code)
        assertEquals(0, calls); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `managed resource and occupied or builtin network and stopped volume references refuse mutations`() = runTest {
        val owner = signIn()
        val managed = target.copy(container = detail.copy(labels = mapOf("relaxkonos.owner" to "application-deployment")))
        assertTrue(runCatching { repository.change(owner, facts, managed, DockerResourceChange(DockerResourceAction.Stop, target.id)).result }.isFailure)
        assertFalse(DockerResourceValidation.labels(listOf("Com.Docker.Compose.project=external")))
        assertFalse(DockerResourceValidation.labels(listOf("RELAXKONOS.owner=external")))
        assertTrue(runCatching { DockerResourceRoutes.route(
            DockerResourceChange(DockerResourceAction.DeleteNetwork, network.id.take(12))) }.isFailure)
        for (n in listOf(network.copy(containers = listOf("stopped")), network.copy(name = "bridge"),
            network.copy(labels = mapOf("Com.Docker.Compose.project" to "external")))) {
            assertTrue(runCatching { repository.change(owner, facts, DockerResourceTarget(DockerResourceKind.Networks, n.id, network = n), DockerResourceChange(DockerResourceAction.DeleteNetwork, n.id)).result }.isFailure)
        }
        assertTrue(runCatching { repository.change(owner, facts, DockerResourceTarget(DockerResourceKind.Volumes, "data", volume = volume.copy(usedBy = listOf("stopped"))), DockerResourceChange(DockerResourceAction.DeleteVolume, "data", driver = volume.driver)).result }.isFailure)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `control unknown and active or unverified installation block standalone and Compose writes`() = runTest {
        val owner = signIn(); val marker = control.begin(owner, DockerControlChange(DockerControlKind.EngineRestart, review = engineProof(DockerEngineAction.Restart)))
        val change = reviewedAction(DockerResourceAction.Start)
        assertTrue(repository.change(owner, facts, target, change).result is ApiResult.Problem)
        val index = OperationIndex(object : OperationIndexStorage { override fun read(): ByteArray? = null; override fun write(bytes: ByteArray) = Unit })
        assertTrue(DockerRepository(gateway, session, index, gate).stackAction(owner,
            app.relaxkonos.mobile.core.net.DockerStackActionReview("stack", "start", "A".repeat(64), "1234567890." + "B".repeat(64), 1, 0, 0)) is ApiResult.Problem)
        control.complete(marker); installation = ApiResult.Transport(null)
        assertTrue(repository.change(owner, facts, target, change).result is ApiResult.Transport); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `resource unknown blocks engine writes through same gate`() = runTest {
        val owner = signIn(); journal.begin(owner, reviewedAction(DockerResourceAction.DeleteContainer))
        assertTrue(DockerControlRepository(gateway, session, control, gate).change(owner, DockerControlFacts(status, emptyList()), DockerControlChange(DockerControlKind.EngineStop, review = engineProof(DockerEngineAction.Stop))).result is ApiResult.Problem)
    }
    @Test fun `successful mutation rereads actual facts before clearing original marker`() = runTest {
        val owner = signIn(); gateway.onDockerResourceChange = { change ->
            assertEquals(DockerResourceAction.RenameContainer, change.action); assertEquals("new-name", change.value)
            gateway.onDockerContainers = { ApiResult.Success(facts.containers!!.map { it.copy(names = "new-name") }) }
            ApiResult.Success(DockerOperation(true, "", listOf("done"), false))
        }
        assertTrue(repository.change(owner, facts, target, reviewedAction(DockerResourceAction.RenameContainer, "new-name")).result is ApiResult.Success)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `success with lost postread or explicit failed operation remains uncertain`() = runTest {
        val owner = signIn(); gateway.onDockerResourceChange = { gateway.onDockerVolumes = { ApiResult.Transport(null) }; ApiResult.Success(DockerOperation(true, "", emptyList(), false)) }
        repository.change(owner, facts, target, reviewedAction(DockerResourceAction.Start)).result; assertEquals(1, repository.pending(owner).size)
        gateway.onDockerVolumes = { ApiResult.Success(facts.volumes!!) }
        gateway.onDockerChangeReceipt = { ApiResult.Success(DockerChangeReceipt(it, "verified",
            DockerOperation(true, "", emptyList(), false))) }
        assertTrue(repository.acceptFacts(owner, repository.pending(owner).single()) is ApiResult.Success)
        assertTrue(repository.pending(owner).isEmpty())
        gateway.onDockerResourceChange = { ApiResult.Success(DockerOperation(false, "docker.operation_failed", emptyList(), false)) }
        repository.change(owner, facts, target, reviewedAction(DockerResourceAction.Start)).result; assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `drift on last check before dispatch leaves no unknown operation`() = runTest {
        val owner = signIn()
        var reads = 0
        gateway.onDockerContainerDetails = {
            ApiResult.Success(if (++reads == 1) detail else detail.copy(state = "exited"))
        }
        val outcome = repository.change(owner, facts, target, reviewedAction(DockerResourceAction.Start))
        assertEquals("docker.resources.facts_changed", (outcome.result as ApiResult.Problem).code)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `401 retry rereads detail ownership before resending rejected write`() = runTest {
        val owner = signIn(); var calls = 0
        gateway.onDockerResourceChange = { calls++; ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null) }
        gateway.onRefresh = { _, _ -> gateway.onDockerContainerDetails = { ApiResult.Success(detail.copy(state = "exited")) }; ApiResult.Success(AuthTokens("fresh", "refresh-2", null, null)) }
        assertEquals("docker.resources.facts_changed", (repository.change(owner, facts, target, reviewedAction(DockerResourceAction.Start)).result as ApiResult.Problem).code)
        assertEquals(1, calls); assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `read identities must match selected resource including full container id prefix`() = runTest {
        val owner = signIn(); assertTrue(repository.target(owner, DockerResourceKind.Containers, target.id) is ApiResult.Success)
        gateway.onDockerContainerDetails = { ApiResult.Success(detail.copy(id = "fffffff")) }; assertTrue(repository.target(owner, DockerResourceKind.Containers, target.id) is ApiResult.Transport)
        gateway.onDockerContainerStats = { ApiResult.Success(DockerContainerStats("fffffff", "0", "0", "0", "0")) }; assertTrue(repository.stats(owner, target.id) is ApiResult.Transport)
        gateway.onDockerVolumeDetails = { ApiResult.Success(volume.copy(name = "other")) }; assertTrue(repository.target(owner, DockerResourceKind.Volumes, "data") is ApiResult.Transport)
    }
    @Test fun `observer switched session and corrupt journal cannot write or erase another owner marker`() = runTest {
        val observer = signIn(false); assertTrue(runCatching { repository.change(observer, facts, target, reviewedAction(DockerResourceAction.Start)).result }.isFailure)
        val owner = signIn(); val marker = journal.begin(owner, reviewedAction(DockerResourceAction.Start)); val bob = signIn(account = "bob")
        assertTrue(repository.pending(bob).isEmpty()); assertTrue(runCatching { repository.acceptFacts(bob, marker) }.isFailure)
        assertTrue(runCatching { repository.facts(owner) }.exceptionOrNull() is CancellationException)
        storage.bytes = byteArrayOf(1, 2); assertTrue(runCatching { repository.change(bob, facts, target, reviewedAction(DockerResourceAction.Start)).result }.isFailure)
    }
    @Test fun `cancelled write waiting for shared gate starts no local marker or host request`() = runTest {
        val owner = signIn(); gate.mutex.lock()
        val job = launch(start = CoroutineStart.UNDISPATCHED) { repository.change(owner, facts, target, reviewedAction(DockerResourceAction.Start)).result }
        job.cancelAndJoin(); gate.mutex.unlock(); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `known resource receipt and logs survive verification exception`() = runTest {
        val owner = signIn(); val receipt = DockerOperation(true, "", listOf("received"), false)
        gateway.onDockerResourceChange = { gateway.onDockerStatus = { error("private verification error") }; ApiResult.Success(receipt) }
        val outcome = repository.change(owner, facts, null, reviewedVolume(owner, "new-data"))
        assertEquals(ApiResult.Success(receipt), outcome.result); assertEquals(ApiResult.Transport(null), outcome.facts)
        assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `local resource marker cleanup cannot erase known successful receipt`() = runTest {
        val owner = signIn(); val receipt = DockerOperation(true, "", emptyList(), false)
        gateway.onDockerResourceChange = { storage.failWrites = true; ApiResult.Success(receipt) }
        val outcome = repository.change(owner, facts, null, reviewedVolume(owner, "new-data"))
        assertEquals(ApiResult.Success(receipt), outcome.result); assertEquals(ApiResult.Success(facts), outcome.facts)
        assertTrue(outcome.storageFailed); assertEquals(1, repository.pending(owner).size)
    }

}
