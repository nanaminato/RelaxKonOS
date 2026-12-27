package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.withLock

data class DockerResourceOutcome(val result: ApiResult<DockerOperation>, val facts: ApiResult<DockerResourceFacts>, val storageFailed: Boolean = false)

class DockerResourceRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val journal: DockerResourceJournal, private val gate: DockerMutationGate) {
    fun pending(owner: SessionState.Active) = journal.pending(owner.also(::verify))
    suspend fun facts(owner: SessionState.Active): ApiResult<DockerResourceFacts> {
        val status = read(owner, gateway::dockerStatus); if (status !is ApiResult.Success) return failure(status)
        if (!status.value.available) return ApiResult.Success(DockerResourceFacts(status.value, null, null, null, null))
        val containers = read(owner, gateway::dockerContainers); if (containers !is ApiResult.Success) return failure(containers)
        val images = read(owner, gateway::dockerImages); if (images !is ApiResult.Success) return failure(images)
        val networks = read(owner, gateway::dockerNetworks); if (networks !is ApiResult.Success) return failure(networks)
        val volumes = read(owner, gateway::dockerVolumes); if (volumes !is ApiResult.Success) return failure(volumes)
        return ApiResult.Success(DockerResourceFacts(status.value, containers.value, images.value, networks.value, volumes.value))
    }
    suspend fun target(owner: SessionState.Active, kind: DockerResourceKind, id: String): ApiResult<DockerResourceTarget> = when (kind) {
        DockerResourceKind.Containers -> read(owner) { url, token -> gateway.dockerContainerDetails(url, token, id) }.map { detail ->
            require(DockerResourceValidation.identity(id, detail.id)); DockerResourceTarget(kind, id, container = detail)
        }
        DockerResourceKind.Networks -> read(owner) { url, token -> gateway.dockerNetworkDetails(url, token, id) }.map { detail ->
            require(DockerResourceValidation.identity(id, detail.id)); DockerResourceTarget(kind, id, network = detail)
        }
        DockerResourceKind.Volumes -> read(owner) { url, token -> gateway.dockerVolumeDetails(url, token, id) }.map { detail ->
            require(id == detail.name); DockerResourceTarget(kind, id, volume = detail)
        }
        DockerResourceKind.Images -> ApiResult.Success(DockerResourceTarget(kind, id.also { verify(owner); DockerResourceRoutes.segment(it) }))
    }
    suspend fun stats(owner: SessionState.Active, id: String): ApiResult<DockerContainerStats> =
        read(owner) { url, token -> gateway.dockerContainerStats(url, token, id) }.map { require(DockerResourceValidation.identity(it.containerId, id) || DockerResourceValidation.identity(id, it.containerId)); it }
    suspend fun logs(owner: SessionState.Active, id: String): ApiResult<DockerLogs> = read(owner) { url, token -> gateway.dockerContainerLogs(url, token, id, 200) }
    suspend fun export(owner: SessionState.Active, id: String): ApiResult<DockerImageArchive> {
        require(owner.privilegedOperations && id.matches(Regex("sha256:[0-9a-f]{64}")))
        return read(owner) { url, token -> gateway.dockerExport(url, token, id) }.map { require(it.imageId == id); it }
    }
    suspend fun review(owner: SessionState.Active, target: DockerResourceTarget?, change: DockerResourceChange): ApiResult<DockerChangeReview> {
        require(owner.privilegedOperations)
        if (change.volumeAction != null) {
            validateVolume(target, change)
            return read(owner) { url, token -> gateway.dockerVolumeReview(url, token, change) }
        }
        if (change.action == DockerResourceAction.CreateContainer) {
            require(target == null && change.target == null && DockerResourceValidation.create(requireNotNull(change.container)))
            return read(owner) { url, token -> gateway.dockerContainerCreationReview(url, token, change) }
        }
        if (change.action == DockerResourceAction.BuildImage) {
            require(target == null && change.target == null)
            return read(owner) { url, token -> gateway.dockerBuildReview(url, token, change) }
        }
        if (change.action == DockerResourceAction.ImportImage) {
            require(target == null && change.target == null)
            return read(owner) { url, token -> gateway.dockerImportReview(url, token, change) }
        }
        if (change.action == DockerResourceAction.PullImage) {
            require(target == null && change.target == null && DockerResourceValidation.image(requireNotNull(change.value)))
            return read(owner) { url, token -> gateway.dockerPullReview(url, token, change) }
        }
        if (change.action == DockerResourceAction.CreateNetwork) {
            require(target == null && change.target == null)
            return read(owner) { url, token -> gateway.dockerNetworkCreationReview(url, token, change) }
        }
        require(target != null && !target.managed && target.id == change.target)
        if (change.action == DockerResourceAction.DeleteImage) {
            require(target.kind == DockerResourceKind.Images && DockerResourceValidation.imageRemoval(change))
            return read(owner) { url, token -> gateway.dockerImageRemovalReview(url, token, change) }
        }
        if (change.action == DockerResourceAction.DeleteNetwork) {
            val network = requireNotNull(target.network)
            require(network.id == target.id && DockerResourceValidation.removable(network))
            return read(owner) { url, token -> gateway.dockerNetworkReview(url, token, network) }
        }
        return read(owner) { url, token -> gateway.dockerContainerReview(url, token, change, requireNotNull(target.container)) }
    }

    suspend fun change(owner: SessionState.Active, expected: DockerResourceFacts, target: DockerResourceTarget?, change: DockerResourceChange): DockerResourceOutcome = gate.mutex.withLock {
        verify(owner)
        require(owner.privilegedOperations)
        val available = gate.check(owner); if (available !is ApiResult.Success) return@withLock DockerResourceOutcome(failure(available), ApiResult.Transport(null))
        validate(expected, target, change)
        val before = approved(owner, expected, target); if (before !is ApiResult.Success) return@withLock DockerResourceOutcome(failure(before), ApiResult.Transport(null))
        var marker: PendingDockerResource? = null
        val result = session.authenticated { url, token ->
            verify(owner)
            val latest = approved(owner, expected, target); if (latest !is ApiResult.Success) return@authenticated failure<DockerOperation>(latest)
            currentCoroutineContext().ensureActive()
            if (marker == null) marker = journal.begin(owner, change)
            gateway.dockerResourceChange(url, token, change)
        }
        verify(owner)
        val current = try { facts(owner) }
        catch (cancelled: CancellationException) {
            currentCoroutineContext().ensureActive()
            verify(owner)
            ApiResult.Transport(null)
        } catch (_: Exception) { verify(owner); ApiResult.Transport(null) }
        val storageFailed = if (result is ApiResult.Success && result.value.success && current is ApiResult.Success && current.value.status.available) {
            try { journal.complete(requireNotNull(marker)); false } catch (_: Exception) { true }
        } else false
        DockerResourceOutcome(result, current, storageFailed)
    }
    suspend fun pendingResolutions(owner: SessionState.Active): ApiResult<List<DockerResolutionTarget>> {
        require(owner.privilegedOperations)
        return read(owner, gateway::dockerPendingResolutions)
    }

    suspend fun reviewResolution(owner: SessionState.Active, target: DockerResolutionTarget): ApiResult<DockerResolutionReview> {
        require(owner.privilegedOperations)
        return read(owner) { url, token -> gateway.dockerResolutionReview(url, token, target) }
            .map { require(it.target == target); it }
    }

    suspend fun acceptResolution(owner: SessionState.Active, review: DockerResolutionReview): ApiResult<DockerResourceFacts> = gate.mutex.withLock {
        verify(owner)
        require(owner.privilegedOperations && review.expiresAt > System.currentTimeMillis() / 1000)
        var sent = false
        val receipt = read(owner) { url, token ->
            // An auth refresh must not resubmit a confirmation from an earlier session.
            if (sent) return@read ApiResult.Problem(409, "docker.control.unverified", null)
            sent = true
            gateway.dockerResolutionApply(url, token, review)
        }
        if (receipt !is ApiResult.Success) return@withLock failure(receipt)
        val value = receipt.value
        if (value.operationId != review.target.operationId || value.phase != "resolved" ||
            value.operation.success || value.operation.problemCode != "docker.current_state_accepted")
            return@withLock ApiResult.Problem(409, "docker.control.unverified", null)
        val current = facts(owner)
        verify(owner)
        if (current is ApiResult.Success && current.value.status.available) {
            journal.pending(owner).singleOrNull { it.markerId == review.target.operationId &&
                DockerResourceRoutes.receipt(it.action, it.markerId) == DockerResourceRoutes.receipt(review.target)
            }?.let(journal::complete)
        }
        current
    }

    suspend fun acceptFacts(owner: SessionState.Active, marker: PendingDockerResource): ApiResult<DockerResourceFacts> = gate.mutex.withLock {
        verify(owner); require(marker in journal.pending(owner))
        val result = read(owner) { url, token -> gateway.dockerChangeReceipt(url, token, marker.action, marker.markerId) }
        when (result) {
            is ApiResult.Success -> if (result.value.operationId != marker.markerId ||
                result.value.phase !in setOf("verified", "refused", "resolved"))
                return@withLock ApiResult.Problem(409, "docker.control.unverified", null)
            // A review can be withdrawn before dispatch. There is no server reservation in that case.
            is ApiResult.Problem -> if (result.status != 404) return@withLock result
            is ApiResult.Transport -> return@withLock result
        }
        facts(owner).also { if (it is ApiResult.Success && it.value.status.available) journal.complete(marker) }
    }
    private suspend fun approved(owner: SessionState.Active, expected: DockerResourceFacts, target: DockerResourceTarget?): ApiResult<Unit> {
        val current = facts(owner); if (current !is ApiResult.Success) return failure(current)
        if (current.value.approvalFacts() != expected.approvalFacts()) return ApiResult.Problem(409, "docker.resources.facts_changed", null)
        if (target != null && target.kind != DockerResourceKind.Images) {
            val detail = this.target(owner, target.kind, target.id); if (detail !is ApiResult.Success) return failure(detail)
            if (detail.value != target) return ApiResult.Problem(409, "docker.resources.facts_changed", null)
        }
        return ApiResult.Success(Unit)
    }
    // CLI relative ages change while a confirmation is open; identity and state still gate writes.
    private fun DockerResourceFacts.approvalFacts() = copy(
        containers = containers?.map { it.copy(status = "") }?.sortedBy { it.id },
        images = images?.map { it.copy(createdSince = "") }?.sortedWith(compareBy({ it.id }, { it.repository }, { it.tag })),
        networks = networks?.sortedBy { it.id },
        volumes = volumes?.sortedBy { it.name },
    )
    private fun validateVolume(target: DockerResourceTarget?, change: DockerResourceChange) {
        require(DockerResourceValidation.volume(change))
        if (change.action == DockerResourceAction.CreateVolume) require(target == null)
        else require(target != null && target.kind == DockerResourceKind.Volumes && !target.managed &&
            target.id == change.target && target.volume != null && target.volume.name == target.id &&
            target.volume.driver == change.driver && target.volume.usedBy.isEmpty())
    }
    private fun validate(facts: DockerResourceFacts, target: DockerResourceTarget?, change: DockerResourceChange) {
        require(facts.status.available && facts.containers != null && facts.images != null && facts.networks != null && facts.volumes != null)
        val action = change.action
        when (action) {
            DockerResourceAction.CreateContainer, DockerResourceAction.PullImage, DockerResourceAction.BuildImage, DockerResourceAction.ImportImage -> {
                val proof = requireNotNull(change.review)
                require(target == null && proof.matches(change) && proof.expiresAt > System.currentTimeMillis() / 1000)
            }
            DockerResourceAction.CreateNetwork -> {
                val review = change.review as? DockerNetworkCreationReview
                require(target == null && review != null && review.matches(change) &&
                    DockerResourceValidation.networkCreation(review.name, review.driver) &&
                    review.expiresAt > System.currentTimeMillis() / 1000 && facts.networks.none { it.name == review.name })
            }
            DockerResourceAction.CreateVolume, DockerResourceAction.DeleteVolume -> {
                validateVolume(target, change)
                val review = change.review as? DockerVolumeReview
                require(review != null && review.matches(change) && review.expiresAt > System.currentTimeMillis() / 1000)
                if (action == DockerResourceAction.CreateVolume) require(facts.volumes.none { it.name == review.name })
                else require(facts.volumes.any { it.name == review.name && it.driver == review.driver })
            }
            else -> {
                require(target != null && target.id == change.target && !target.managed)
                when (action) {
                    DockerResourceAction.DeleteImage -> {
                        val review = change.review as? DockerImageRemovalReview
                        val image = facts.images.singleOrNull { it.id == target.id }
                        require(target.kind == DockerResourceKind.Images && image != null && review != null && review.matches(change) &&
                            review.reference == "${image.repository}:${image.tag}" && review.expiresAt > System.currentTimeMillis() / 1000)
                    }
                    DockerResourceAction.DeleteNetwork -> {
                        val network = requireNotNull(target.network)
                        val review = change.review as? DockerNetworkReview
                        require(target.kind == DockerResourceKind.Networks && target.id == network.id &&
                            DockerResourceValidation.removable(network) && review != null && review.matches(change) &&
                            review.identifies(network) && review.expiresAt > System.currentTimeMillis() / 1000 &&
                            facts.networks.any { it.id == network.id && it.name == network.name &&
                                it.driver == network.driver && it.scope == network.scope })
                    }
                    else -> {
                        require(target.kind == DockerResourceKind.Containers && target.container != null && facts.containers.any { it.id == target.id })
                        val proof = change.review as? DockerContainerReview
                        require(proof != null && proof.matches(change) && proof.id == target.container.id &&
                            DockerResourceValidation.nativeId(proof.id) &&
                            proof.name == target.container.name && proof.state == target.container.state &&
                            proof.expiresAt > System.currentTimeMillis() / 1000)
                        if (action == DockerResourceAction.RenameContainer) require(DockerResourceValidation.name(requireNotNull(change.value)))
                        else if (action == DockerResourceAction.Pause) require(target.container.state == "running")
                        else if (action == DockerResourceAction.Unpause) require(target.container.state == "paused")
                    }
                }
            }
        }
    }
    private suspend fun <T> read(owner: SessionState.Active, request: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        verify(owner); return session.authenticated { url, token -> verify(owner); request(url, token) }.also { verify(owner) }
    }
    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("Docker resource session changed")
        require(ServerCapabilities.DOCKER in owner.capabilities)
    }
    private fun <T, R> ApiResult<T>.map(transform: (T) -> R): ApiResult<R> = when (this) {
        is ApiResult.Success -> runCatching { transform(value) }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Mismatched Docker resource response") })
        else -> failure(this)
    }
    private fun <T> failure(result: ApiResult<*>): ApiResult<T> = when (result) {
        is ApiResult.Problem -> result; is ApiResult.Transport -> result; is ApiResult.Success -> error("Expected failed result")
    }
}
