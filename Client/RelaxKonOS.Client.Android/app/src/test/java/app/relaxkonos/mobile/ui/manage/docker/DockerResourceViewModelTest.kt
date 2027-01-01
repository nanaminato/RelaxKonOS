package app.relaxkonos.mobile.ui.manage.docker

import androidx.lifecycle.ViewModelStore
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import kotlinx.coroutines.test.*
import org.junit.Assert.*
import org.junit.*

@OptIn(ExperimentalCoroutinesApi::class)
class DockerResourceViewModelTest {
    private class Storage : InstallationRequestStorage {
        private var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }
    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)
    private val journal = DockerResourceJournal(Storage())
    private val gate = DockerMutationGate(DockerControlJournal(Storage()), journal, DockerComposeJournal(Storage())) { ApiResult.Success(Unit) }
    private val repository = DockerResourceRepository(gateway, session, journal, gate)
    private val facts = DockerResourceFacts(DockerStatus(true, "", "28", "linux", "amd64"), emptyList(), emptyList(), emptyList(), emptyList())
    private val change = DockerResourceChange(DockerResourceAction.CreateVolume, value = "review-data", driver = "local")
    private val store = ViewModelStore()
    private lateinit var model: DockerResourceViewModel
    @Before fun setup() {
        Dispatchers.setMain(StandardTestDispatcher())
        model = DockerResourceViewModel(session, repository, gate)
        store.put("resources", model)
        gateway.onDockerStatus = { ApiResult.Success(facts.status) }
        gateway.onDockerCatalog = { ApiResult.Success(DockerResourceCatalog(emptyList(), emptyList(), emptyList(), emptyList())) }
    }
    @Test fun oldCatalogCannotOpenReviewAfterIdenticalRefresh() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        val owner = requireNotNull(model.state.owner)
        val old = requireNotNull(model.state.facts)
        model.refresh(); advanceUntilIdle()
        assertEquals(old, model.state.facts)
        model.requestChange(owner, old, null, change); advanceUntilIdle()
        assertNull(model.confirmation)
        model.requestChange(owner, requireNotNull(model.state.facts), null, change); advanceUntilIdle()
        assertNotNull(model.confirmation)
    }

    @Test fun refusedStatsRetireCatalogDetailsAndReview() = runTest {
        login(); runCurrent()
        val id = "a".repeat(64)
        gateway.onDockerContainerDetails = { ApiResult.Success(DockerContainerDetails(id, "review", "image", "", "running", "running", "", "", "",
            emptyList(), emptyList(), emptyList(), emptyList(), emptyMap())) }
        for (status in listOf(401, 403)) {
            gateway.onDockerContainerStats = { ApiResult.Success(DockerContainerStats(id, "0", "0", "0", "0")) }
            model.refresh(); advanceUntilIdle()
            model.select(DockerResourceKind.Containers, id); advanceUntilIdle()
            assertNotNull(model.state.stats)
            val old = model.state
            gateway.onDockerContainerStats = { ApiResult.Problem(status, "docker.denied", null) }
            model.pollStats(); advanceUntilIdle()
            assertNull(model.state.facts); assertNull(model.state.target); assertNull(model.state.stats)
            assertFalse(model.state.busy); assertFalse(model.archiveCurrent(old))
        }
    }

    @Test fun onlyVisibleSessionBoundResolutionCanReleaseMarker() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        val owner = requireNotNull(model.state.owner)
        val proof = (repository.review(owner, null, change) as ApiResult.Success).value
        val marker = journal.begin(owner, change.copy(review = proof))
        val target = DockerResolutionTarget("volume", marker.markerId)
        val review = DockerResolutionReview(target, "create", "review-data", "present", null, null, "unchanged",
            "a".repeat(64), "b".repeat(64), "c".repeat(64), System.currentTimeMillis() / 1000 + 300, "d".repeat(64))
        var calls = 0
        gateway.onDockerPending = { ApiResult.Success(listOf(target)) }
        gateway.onDockerReviewResolution = { ApiResult.Success(review.copy()) }
        gateway.onDockerApplyResolution = {
            calls++
            ApiResult.Success(DockerChangeReceipt(marker.markerId, "resolved",
                DockerOperation(false, "docker.current_state_accepted", emptyList(), false)))
        }
        model.findResolutions(); advanceUntilIdle()
        assertEquals(listOf(target), model.state.unresolved)
        model.reviewResolution(target); model.withdrawReview(owner); advanceUntilIdle()
        assertNull(model.state.resolution)
        model.reviewResolution(target); advanceUntilIdle()
        val stale = requireNotNull(model.state.resolution)
        model.withdrawReview(owner)
        model.acceptResolution(stale); advanceUntilIdle()
        assertEquals(0, calls)
        assertEquals(listOf(marker), model.state.pending)
        model.reviewResolution(target); advanceUntilIdle()
        model.acceptResolution(requireNotNull(model.state.resolution)); advanceUntilIdle()
        assertEquals(1, calls)
        assertTrue(model.state.pending.isEmpty())
        assertEquals(marker.markerId, model.state.accepted)
        model.findResolutions(); advanceUntilIdle()
        model.reviewResolution(target); advanceUntilIdle()
        val old = requireNotNull(model.state.resolution)
        session.clearSession()
        model.acceptResolution(old); advanceUntilIdle()
        assertNull(model.state.unresolved)
        assertEquals(1, calls)
    }

    @Test fun archivePickerCannotFollowRefreshReselectionOrLogout() = runTest {
        val file = DockerImageArchive.read(exportedImageFixture().inputStream())
        val image = DockerImage(file.imageId, "demo", "test", "1MB", "today")
        val other = image.copy(id = file.digest)
        gateway.onDockerCatalog = { ApiResult.Success(DockerResourceCatalog(emptyList(), listOf(image, other), emptyList(), emptyList())) }
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        model.select(DockerResourceKind.Images, file.imageId); advanceUntilIdle()
        val original = model.state
        var calls = 0
        gateway.onDockerExport = { calls++; ApiResult.Success(file) }
        assertSame(file, model.exportSelected(original))
        model.select(DockerResourceKind.Images, other.id); advanceUntilIdle()
        model.select(DockerResourceKind.Images, file.imageId); advanceUntilIdle()
        assertNull(model.exportSelected(original))
        assertEquals(1, calls)
        model.reviewArchive(original, file); advanceUntilIdle()
        assertNull(model.confirmation)
        gateway.onDockerExport = { model.refresh(); ApiResult.Success(file) }
        assertNull(model.exportSelected(model.state))
        advanceUntilIdle()
        val current = model.state
        model.reviewArchive(current, file); advanceUntilIdle()
        val review = requireNotNull(model.confirmation)
        assertSame(file, review.change.archive)
        assertTrue(review.change.review is DockerImportReview)
        model.withdrawReview(current.owner)
        model.change(review); advanceUntilIdle()
        assertTrue(model.state.pending.isEmpty())
        val signedIn = model.state
        session.clearSession()
        assertFalse(model.archiveCurrent(signedIn))
        model.reviewArchive(signedIn, file); advanceUntilIdle()
        assertNull(model.confirmation)
    }
    @After fun cleanup() { store.clear(); Dispatchers.resetMain() }
    private suspend fun login() {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let {
            it.copy(server = it.server.copy(capabilities = setOf(ServerCapabilities.DOCKER), privilegedOperations = true))
        }) }
        session.login(ServerConnectionIdentityRules.direct("https://docker-review.invalid"), "review", "test".toCharArray()) {}
    }
    @Test fun `cancelled refresh removes facts until explicit recovery`() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        assertEquals(facts, model.state.facts)
        gateway.onDockerStatus = { throw CancellationException("private read") }
        model.refresh(); advanceUntilIdle()
        assertNull(model.state.facts); assertFalse(model.state.busy)
        assertEquals("docker.control.unverified", model.state.problem)
        gateway.onDockerStatus = { ApiResult.Success(facts.status) }
        model.refresh(); advanceUntilIdle()
        assertEquals(facts, model.state.facts); assertNull(model.state.problem)
    }
    @Test fun `cancelled creation keeps pending marker without replay`() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        var sends = 0
        gateway.onDockerResourceChange = { sends++; throw CancellationException("private write") }
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), null, change)
        runCurrent()
        model.change(requireNotNull(model.confirmation)); advanceUntilIdle()
        assertNull(model.state.facts); assertEquals(1, model.state.pending.size)
        model.refresh(); advanceUntilIdle()
        assertEquals(facts, model.state.facts); assertEquals(1, model.state.pending.size)
        assertEquals(1, sends); assertNotNull(model.state.blocked)
    }
    @Test fun `adoption failure does not reread facts`() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        val owner = requireNotNull(model.state.owner)
        val proof = (repository.review(owner, null, change) as ApiResult.Success).value
        val marker = journal.begin(owner, change.copy(review = proof))
        gateway.onDockerChangeReceipt = { ApiResult.Success(DockerChangeReceipt(it, "verified", successfulReceipt)) }
        var reads = 0
        gateway.onDockerStatus = { reads++; if (reads == 1) ApiResult.Transport(null) else ApiResult.Success(facts.status) }
        model.accept(marker); advanceUntilIdle()
        assertNull(model.state.facts); assertEquals(listOf(marker), model.state.pending)
        assertEquals(1, reads); assertEquals("docker.control.unverified", model.state.problem)
    }
    private suspend fun TestScope.review(): ResourceConfirmation {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), null, change)
        runCurrent()
        return requireNotNull(model.confirmation)
    }
    @Test fun `same facts after relogin cannot reuse old resource confirmation`() = runTest {
        val old = review(); var sends = 0
        gateway.onDockerResourceChange = { sends++; ApiResult.Transport(null) }
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        model.change(old); advanceUntilIdle(); assertEquals(0, sends); assertTrue(model.state.pending.isEmpty())
    }
    @Test fun `old close cannot dismiss reopened resource review`() = runTest {
        val old = review()
        val close = { model.dismissConfirmation(old) }
        close()
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), null, change)
        runCurrent()
        val fresh = requireNotNull(model.confirmation)
        close(); assertSame(fresh, model.confirmation)
        var sends = 0
        gateway.onDockerResourceChange = { sends++; ApiResult.Transport(null) }
        model.change(fresh); model.change(fresh); advanceUntilIdle(); assertEquals(1, sends)
    }
    @Test fun `old login withdrawal leaves current resource confirmation intact`() = runTest {
        val old = review()
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        val owner = requireNotNull(model.state.owner)
        model.requestChange(owner, requireNotNull(model.state.facts), null, change)
        runCurrent()
        val fresh = requireNotNull(model.confirmation)
        model.withdrawReview(old.owner); assertSame(fresh, model.confirmation)
        model.withdrawReview(owner); assertNull(model.confirmation)
    }
    @Test fun `refresh and dismissal reject old callback even when identical review reopens`() = runTest {
        val old = review(); var sends = 0
        gateway.onDockerResourceChange = { sends++; ApiResult.Transport(null) }
        model.refresh(); advanceUntilIdle(); assertNull(model.confirmation)
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), null, change)
        runCurrent()
        val fresh = requireNotNull(model.confirmation)
        model.change(old); advanceUntilIdle(); assertEquals(0, sends)
        model.dismissConfirmation(fresh); model.change(fresh); advanceUntilIdle(); assertEquals(0, sends)
    }
    @Test fun `stopped review cannot execute and fresh confirmation is consumed once`() = runTest {
        val old = review(); model.stop(); model.change(old); advanceUntilIdle()
        model.refresh(); advanceUntilIdle()
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), null, change)
        runCurrent()
        val fresh = requireNotNull(model.confirmation); var sends = 0
        gateway.onDockerResourceChange = { sends++; ApiResult.Transport(null) }
        model.change(fresh); model.change(fresh); advanceUntilIdle()
        assertEquals(1, sends); assertEquals(1, model.state.pending.size)
    }
    @Test fun `old stats timer cannot query a newly selected container`() = runTest {
        login(); runCurrent()
        val first = "a".repeat(64); val second = "b".repeat(64)
        val reads = mutableListOf<String>()
        gateway.onDockerContainerDetails = { id -> ApiResult.Success(DockerContainerDetails(id, "review", "image", "", "running", "running", "", "", "",
            emptyList(), emptyList(), emptyList(), emptyList(), emptyMap())) }
        gateway.onDockerContainerStats = { id -> reads += id; ApiResult.Success(DockerContainerStats(id, "0", "0", "0", "0")) }
        model.select(DockerResourceKind.Containers, first); runCurrent()
        val timer = launch { model.observeStats { true } }
        runCurrent()
        model.select(DockerResourceKind.Containers, second); runCurrent()
        advanceTimeBy(3_000); runCurrent(); timer.join()
        assertEquals(listOf(first, second), reads)
    }
    @Test fun `creation confirmation is bound to the reviewed driver and consumed only once`() = runTest {
        model.dismissConfirmation(review())
        val owner = requireNotNull(model.state.owner)
        val proposal = DockerResourceChange(DockerResourceAction.CreateNetwork, value = "demo", driver = "bridge")
        model.requestChange(owner, requireNotNull(model.state.facts), null, proposal)
        advanceUntilIdle()
        val old = requireNotNull(model.confirmation)
        val proof = old.change.review as DockerNetworkCreationReview
        assertFalse(proof.matches(proposal.copy(driver = "overlay")))
        model.dismissConfirmation(old)
        model.requestChange(owner, requireNotNull(model.state.facts), null, proposal)
        advanceUntilIdle()
        val current = requireNotNull(model.confirmation)
        assertNotEquals(proof.operationId, current.change.review?.operationId)
        var sends = 0
        gateway.onDockerResourceChange = { sends++; ApiResult.Transport(null) }
        model.change(old); model.change(current); model.change(current)
        advanceUntilIdle()
        assertEquals(1, sends)
        assertEquals(current.change.review?.operationId, model.state.pending.single().markerId)
    }
    @Test fun `force edits replace approval and switching target revokes it`() = runTest {
        model.dismissConfirmation(review())
        val id = "a".repeat(64)
        gateway.onDockerContainerDetails = { target -> ApiResult.Success(DockerContainerDetails(target, "review", "image", "", "running", "running", "", "", "",
            emptyList(), emptyList(), emptyList(), emptyList(), emptyMap())) }
        gateway.onDockerContainerStats = { target -> ApiResult.Success(DockerContainerStats(target, "0", "0", "0", "0")) }
        model.select(DockerResourceKind.Containers, id); advanceUntilIdle()
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), model.state.target,
            DockerResourceChange(DockerResourceAction.Stop, target = id))
        advanceUntilIdle()
        val old = requireNotNull(model.confirmation)
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), model.state.target,
            DockerResourceChange(DockerResourceAction.DeleteContainer, target = id))
        val unapproved = requireNotNull(model.confirmation)
        assertNull(unapproved.change.review)
        model.change(unapproved)
        assertSame(unapproved, model.confirmation)
        model.updateForce(unapproved, true)
        advanceUntilIdle()
        val deleteReview = requireNotNull(model.confirmation)
        assertTrue((deleteReview.change.review as DockerContainerReview).force)
        model.updateForce(deleteReview, false)
        assertNull(requireNotNull(model.confirmation).change.review)
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), model.state.target, old.change.copy(review = null))
        advanceUntilIdle()
        model.updateForce(requireNotNull(model.confirmation), true)
        advanceUntilIdle()
        val forced = requireNotNull(model.confirmation)
        assertNotEquals(old.change.review?.operationId, forced.change.review?.operationId)
        assertNotSame(old, forced); assertTrue(forced.change.force)
        model.updateForce(old, false); assertSame(forced, model.confirmation)
        model.select(DockerResourceKind.Containers, "b".repeat(64)); advanceUntilIdle()
        assertNull(model.confirmation)
        model.updateForce(forced, false); assertNull(model.confirmation)
        model.change(forced); advanceUntilIdle(); assertTrue(model.state.pending.isEmpty())
    }
    @Test fun `stats timer rechecks foreground after delay`() = runTest {
        login(); runCurrent()
        val id = "a".repeat(64)
        var foreground = true; var reads = 0
        gateway.onDockerContainerDetails = { ApiResult.Success(DockerContainerDetails(id, "review", "image", "", "running", "running", "", "", "",
            emptyList(), emptyList(), emptyList(), emptyList(), emptyMap())) }
        gateway.onDockerContainerStats = { reads++; ApiResult.Success(DockerContainerStats(id, "0", "0", "0", "0")) }
        model.select(DockerResourceKind.Containers, id); runCurrent()
        val timer = launch { model.observeStats { foreground } }; runCurrent()
        foreground = false
        advanceTimeBy(3_000); runCurrent(); timer.join()
        assertEquals(1, reads); assertFalse(model.state.busy)
    }
    @Test fun `identical stats replies continue until foreground is withdrawn`() = runTest {
        login(); runCurrent()
        val id = "a".repeat(64)
        var foreground = true; var reads = 0
        gateway.onDockerContainerDetails = { ApiResult.Success(DockerContainerDetails(id, "review", "image", "", "running", "running", "", "", "",
            emptyList(), emptyList(), emptyList(), emptyList(), emptyMap())) }
        gateway.onDockerContainerStats = { reads++; ApiResult.Success(DockerContainerStats(id, "0", "0", "0", "0")) }
        model.select(DockerResourceKind.Containers, id); runCurrent()
        val timer = launch { model.observeStats { foreground } }; runCurrent()
        advanceTimeBy(6_000); runCurrent()
        assertEquals(3, reads)
        foreground = false
        advanceTimeBy(3_000); runCurrent(); timer.join()
        assertEquals(3, reads)
    }
    @Test fun `reselecting same container invalidates old stats deadline`() = runTest {
        login(); runCurrent()
        val id = "a".repeat(64)
        var reads = 0
        gateway.onDockerContainerDetails = { ApiResult.Success(DockerContainerDetails(id, "review", "image", "", "running", "running", "", "", "",
            emptyList(), emptyList(), emptyList(), emptyList(), emptyMap())) }
        gateway.onDockerContainerStats = { reads++; ApiResult.Success(DockerContainerStats(id, "0", "0", "0", "0")) }
        model.select(DockerResourceKind.Containers, id); runCurrent()
        val timer = launch { model.observeStats { true } }; runCurrent()
        advanceTimeBy(2_000)
        model.select(DockerResourceKind.Containers, id); runCurrent()
        advanceTimeBy(1_000); runCurrent()
        assertEquals(2, reads)
        timer.cancelAndJoin()
    }
    private val successfulReceipt = DockerOperation(true, "", listOf("created"), false)
    private fun TestScope.submitVolume() {
        model.requestChange(requireNotNull(model.state.owner), requireNotNull(model.state.facts), null, change)
        runCurrent()
        model.change(requireNotNull(model.confirmation))
    }
    @Test fun `resource success uses one verification and keeps receipt`() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        var reads = 0
        gateway.onDockerStatus = { reads++; check(reads <= 3) { "redundant read" }; ApiResult.Success(facts.status) }
        gateway.onDockerResourceChange = { ApiResult.Success(successfulReceipt) }
        submitVolume(); advanceUntilIdle()
        assertEquals(3, reads); assertEquals(successfulReceipt, model.state.result)
        assertEquals(1, model.state.saved); assertEquals(facts, model.state.facts); assertNull(model.state.problem)
    }
    @Test fun `failed resource verification retains successful receipt and closes submitted editor`() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        gateway.onDockerResourceChange = { gateway.onDockerStatus = { error("private verification error") }; ApiResult.Success(successfulReceipt) }
        submitVolume(); advanceUntilIdle()
        assertEquals(successfulReceipt, model.state.result); assertEquals(1, model.state.saved)
        assertNull(model.state.facts); assertEquals(1, model.state.pending.size)
        assertEquals("docker.control.refresh_failed", model.state.problem)
    }

    @Test fun `read refresh and explicit adoption keep known receipt without replaying write`() = runTest {
        login(); runCurrent(); model.refresh(); advanceUntilIdle()
        var sends = 0
        gateway.onDockerResourceChange = { sends++; gateway.onDockerStatus = { ApiResult.Transport(null) }; ApiResult.Success(successfulReceipt) }
        submitVolume(); advanceUntilIdle()
        assertEquals(successfulReceipt, model.state.result)
        gateway.onDockerStatus = { ApiResult.Success(facts.status) }
        model.refresh(); advanceUntilIdle()
        assertEquals(successfulReceipt, model.state.result); assertEquals(1, model.state.pending.size)
        val marker = model.state.pending.single()
        val queries = mutableListOf<String>()
        gateway.onDockerChangeReceipt = {
            queries += it
            ApiResult.Success(DockerChangeReceipt(it, "reconcile", DockerOperation(false, "docker.control.unverified", emptyList(), false)))
        }
        model.accept(marker); advanceUntilIdle()
        assertEquals(listOf(marker), model.state.pending)
        gateway.onDockerChangeReceipt = {
            queries += it
            ApiResult.Success(DockerChangeReceipt(it, "verified", successfulReceipt))
        }
        model.accept(marker); advanceUntilIdle()
        assertEquals(listOf(marker.markerId, marker.markerId), queries)
        assertEquals(successfulReceipt, model.state.result); assertTrue(model.state.pending.isEmpty()); assertEquals(1, sends)
    }

}
