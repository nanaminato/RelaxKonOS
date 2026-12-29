package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.requestEmptyResponse
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingCall
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingRead
import org.json.JSONObject

interface RelaxKonDockerGateway {
    suspend fun dockerContainerDetails(serverUrl: String, accessToken: String, id: String): ApiResult<DockerContainerDetails>
    suspend fun dockerContainerStats(serverUrl: String, accessToken: String, id: String): ApiResult<DockerContainerStats>
    suspend fun dockerNetworkDetails(serverUrl: String, accessToken: String, id: String): ApiResult<DockerNetworkDetails>
    suspend fun dockerContainerReview(serverUrl: String, accessToken: String, change: DockerResourceChange, target: DockerContainerDetails): ApiResult<DockerContainerReview>
    suspend fun dockerImageRemovalReview(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerImageRemovalReview>
    suspend fun dockerVolumeReview(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerVolumeReview>
    suspend fun dockerContainerCreationReview(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerContainerCreationReview>
    suspend fun dockerBuildReview(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerBuildReview>
    suspend fun dockerImportReview(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerImportReview>
    suspend fun dockerExport(serverUrl: String, accessToken: String, id: String): ApiResult<DockerImageArchive>
    suspend fun dockerPullReview(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerPullReview>
    suspend fun dockerNetworkCreationReview(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerNetworkCreationReview>
    suspend fun dockerNetworkReview(serverUrl: String, accessToken: String, target: DockerNetworkDetails): ApiResult<DockerNetworkReview>
    suspend fun dockerPendingResolutions(serverUrl: String, accessToken: String): ApiResult<List<DockerResolutionTarget>>
    suspend fun dockerResolutionReview(serverUrl: String, accessToken: String, target: DockerResolutionTarget): ApiResult<DockerResolutionReview>
    suspend fun dockerResolutionApply(serverUrl: String, accessToken: String, review: DockerResolutionReview): ApiResult<DockerChangeReceipt>
    suspend fun dockerChangeReceipt(serverUrl: String, accessToken: String, action: DockerResourceAction, operationId: String): ApiResult<DockerChangeReceipt>
    suspend fun dockerResourceChange(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerOperation>
    suspend fun dockerEngineReview(serverUrl: String, accessToken: String, action: DockerEngineAction): ApiResult<DockerEngineReview>
    suspend fun dockerEngineApply(serverUrl: String, accessToken: String, review: DockerEngineReview): ApiResult<DockerChangeReceipt>
    suspend fun dockerEngineReceipt(serverUrl: String, accessToken: String, operationId: String): ApiResult<DockerChangeReceipt>
    suspend fun dockerMirrors(serverUrl: String, accessToken: String): ApiResult<List<DockerImageMirror>>
    suspend fun dockerCreateMirror(serverUrl: String, accessToken: String, request: DockerMirrorRequest): ApiResult<DockerImageMirror>
    suspend fun dockerUpdateMirror(serverUrl: String, accessToken: String, id: String, request: DockerMirrorRequest): ApiResult<DockerImageMirror>
    suspend fun dockerDeleteMirror(serverUrl: String, accessToken: String, id: String): ApiResult<Unit>
    suspend fun dockerSelectMirror(serverUrl: String, accessToken: String, id: String?): ApiResult<Unit>
    suspend fun dockerSelectSource(serverUrl: String, accessToken: String, target: DockerSourceTarget,
        selection: DockerSourceSelection): ApiResult<DockerSourceTicket>
    suspend fun dockerSourceReview(serverUrl: String, accessToken: String, target: DockerSourceTarget,
        ticket: DockerSourceTicket): ApiResult<DockerSourceReport>
    suspend fun dockerInventory(serverUrl: String, accessToken: String): ApiResult<DockerInventory>
    suspend fun dockerStatus(serverUrl: String, accessToken: String): ApiResult<DockerStatus> = ApiResult.Transport("Docker is unavailable.")
    suspend fun dockerContainers(serverUrl: String, accessToken: String): ApiResult<List<DockerContainer>> = ApiResult.Transport("Docker is unavailable.")
    suspend fun dockerImages(serverUrl: String, accessToken: String): ApiResult<List<DockerImage>> = ApiResult.Transport("Docker is unavailable.")
    suspend fun dockerNetworks(serverUrl: String, accessToken: String): ApiResult<List<DockerNetwork>> = ApiResult.Transport("Docker is unavailable.")
    suspend fun dockerVolumes(serverUrl: String, accessToken: String): ApiResult<List<DockerVolume>> = ApiResult.Transport("Docker is unavailable.")
    suspend fun dockerVolumeDetails(serverUrl: String, accessToken: String, name: String): ApiResult<DockerVolumeDetails> = ApiResult.Transport("Docker is unavailable.")
    /** Releases a volume's data. The server refuses while a container still references it. */
    suspend fun dockerStacks(serverUrl: String, accessToken: String): ApiResult<List<DockerStack>> = ApiResult.Transport("Docker is unavailable.")
    suspend fun dockerStackServices(serverUrl: String, accessToken: String, name: String): ApiResult<List<DockerStackService>> = ApiResult.Transport("Docker is unavailable.")
    suspend fun dockerContainerLogs(serverUrl: String, accessToken: String, id: String, tail: Int): ApiResult<DockerLogs> = ApiResult.Transport("Docker is unavailable.")
    /** Parses a Compose definition without applying it. Nothing on the host changes. */
    suspend fun dockerStackPreview(serverUrl: String, accessToken: String, name: String, composeYaml: String): ApiResult<DockerStackPreview> = ApiResult.Transport("Docker Compose is unavailable.")
    /** Submits a deployment, or returns the operation already bound to this idempotency key. */
    suspend fun dockerStackDeploy(serverUrl: String, accessToken: String, name: String, composeYaml: String, definitionVersion: String, idempotencyKey: String): ApiResult<DockerStackOperation> = ApiResult.Transport("Docker Compose is unavailable.")
    suspend fun reviewComposeUninstall(serverUrl: String, accessToken: String, name: String): ApiResult<ComposeUninstallReview>
    suspend fun authorizeComposeUninstall(serverUrl: String, accessToken: String, review: ComposeUninstallReview): ApiResult<ComposeUninstallGrant>
    suspend fun revokeComposeUninstall(serverUrl: String, accessToken: String, grant: ComposeUninstallGrant): ApiResult<Unit>
    suspend fun dockerStackActionReview(serverUrl: String, accessToken: String, name: String, action: String): ApiResult<DockerStackActionReview> = ApiResult.Transport("Docker Compose is unavailable.")
    suspend fun dockerStackAction(serverUrl: String, accessToken: String, review: DockerStackActionReview, idempotencyKey: String): ApiResult<DockerStackOperation> = ApiResult.Transport("Docker Compose is unavailable.")
    suspend fun dockerStackOperations(serverUrl: String, accessToken: String, name: String, limit: Int): ApiResult<List<DockerStackOperation>> = ApiResult.Transport("Docker Compose is unavailable.")
    suspend fun dockerStackOperationByRequest(serverUrl: String, accessToken: String, requestKey: String): ApiResult<DockerStackOperation>
    suspend fun dockerStackOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<DockerStackOperation> = ApiResult.Transport("Docker Compose is unavailable.")
    suspend fun dockerStackOperationDiagnostics(serverUrl: String, accessToken: String, operationId: String): ApiResult<DockerStackOperationDiagnostics> = ApiResult.Transport("Docker Compose is unavailable.")
    suspend fun dockerStackOperationCancel(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<DockerStackOperation> = ApiResult.Transport("Docker Compose is unavailable.")
}

internal object RelaxKonDockerApi : RelaxKonDockerGateway {
    override suspend fun dockerContainerDetails(serverUrl: String, accessToken: String, id: String): ApiResult<DockerContainerDetails> =
        webPublishingRead(serverUrl, accessToken, DockerResourceRoutes.resource(DockerResourceKind.Containers, id), DockerResourceWire::container)
    override suspend fun dockerContainerStats(serverUrl: String, accessToken: String, id: String): ApiResult<DockerContainerStats> =
        webPublishingRead(serverUrl, accessToken, DockerResourceRoutes.stats(id), DockerResourceWire::stats)
    override suspend fun dockerNetworkDetails(serverUrl: String, accessToken: String, id: String): ApiResult<DockerNetworkDetails> =
        webPublishingRead(serverUrl, accessToken, DockerResourceRoutes.resource(DockerResourceKind.Networks, id), DockerResourceWire::network)
    override suspend fun dockerContainerReview(serverUrl: String, accessToken: String, change: DockerResourceChange, target: DockerContainerDetails) =
        webPublishingCall("POST", serverUrl, DockerResourceRoutes.REVIEW, accessToken, DockerResourceRoutes.proposal(change, target.name, target.state)) {
            DockerResourceWire.review(it, change, target)
        }
    override suspend fun dockerImageRemovalReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        webPublishingCall("POST", serverUrl, DockerResourceRoutes.IMAGE_REVIEW, accessToken,
            DockerResourceRoutes.imageRemovalProposal(change)) { DockerResourceWire.imageRemovalReview(it, change) }
    override suspend fun dockerVolumeReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        webPublishingCall("POST", serverUrl, DockerResourceRoutes.VOLUME_REVIEW, accessToken,
            DockerResourceRoutes.volumeProposal(change)) { DockerResourceWire.volumeReview(it, change) }
    override suspend fun dockerContainerCreationReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        webPublishingCall("POST", serverUrl, DockerResourceRoutes.CREATE_REVIEW, accessToken,
            requireNotNull(change.container).body()) { DockerResourceWire.containerCreationReview(it, change) }
    override suspend fun dockerExport(serverUrl: String, accessToken: String, id: String) =
        DockerArchiveTransfer.export(serverUrl, accessToken, id)
    override suspend fun dockerBuildReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        DockerArchiveTransfer.upload(serverUrl, accessToken, DockerResourceRoutes.BUILD_REVIEW,
            requireNotNull(change.build).body()) { DockerResourceWire.buildReview(it, change) }
    override suspend fun dockerImportReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        DockerArchiveTransfer.upload(serverUrl, accessToken, DockerResourceRoutes.IMPORT_REVIEW,
            requireNotNull(change.archive).body()) { DockerResourceWire.importReview(it, change) }
    override suspend fun dockerPullReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        webPublishingCall("POST", serverUrl, DockerResourceRoutes.PULL_REVIEW, accessToken,
            JsonBody().string("imageReference", requireNotNull(change.value))) { DockerResourceWire.pullReview(it, change) }
    override suspend fun dockerNetworkCreationReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        webPublishingCall("POST", serverUrl, DockerResourceRoutes.CREATION_REVIEW, accessToken,
            DockerResourceRoutes.creationProposal(change)) { DockerResourceWire.creationReview(it, change) }
    override suspend fun dockerNetworkReview(serverUrl: String, accessToken: String, target: DockerNetworkDetails) =
        webPublishingCall("POST", serverUrl, DockerResourceRoutes.NETWORK_REVIEW, accessToken,
            DockerResourceRoutes.networkProposal(target.id, target.name, target.driver, target.scope)) {
            DockerResourceWire.networkReview(it, target)
        }
    override suspend fun dockerPendingResolutions(serverUrl: String, accessToken: String) =
        webPublishingRead(serverUrl, accessToken, "${DockerResourceRoutes.RESOLUTIONS}/pending", DockerResolutionWire::pending)
    override suspend fun dockerResolutionReview(serverUrl: String, accessToken: String, target: DockerResolutionTarget) =
        webPublishingCall("POST", serverUrl, "${DockerResourceRoutes.RESOLUTIONS}/review", accessToken, target.body()) {
            DockerResolutionWire.review(it, target)
        }
    override suspend fun dockerResolutionApply(serverUrl: String, accessToken: String, review: DockerResolutionReview): ApiResult<DockerChangeReceipt> {
        val decode = { body: String -> DockerResourceWire.receipt(body, review.target.operationId) }
        val result = webPublishingCall("POST", serverUrl, "${DockerResourceRoutes.RESOLUTIONS}/apply", accessToken, review.body(), decode)
        return if (result is ApiResult.Transport || result is ApiResult.Problem && result.status >= 500)
            webPublishingRead(serverUrl, accessToken, DockerResourceRoutes.receipt(review.target), decode)
        else result
    }
    override suspend fun dockerChangeReceipt(serverUrl: String, accessToken: String, action: DockerResourceAction, operationId: String) =
        webPublishingRead(serverUrl, accessToken, DockerResourceRoutes.receipt(action, operationId)) { DockerResourceWire.receipt(it, operationId) }
    override suspend fun dockerResourceChange(serverUrl: String, accessToken: String, change: DockerResourceChange): ApiResult<DockerOperation> {
        val review = requireNotNull(change.review)
        val decode = { body: String -> DockerResourceWire.receipt(body, review.operationId) }
        val path = DockerResourceRoutes.route(change)
        val result = if (change.action == DockerResourceAction.ImportImage || change.action == DockerResourceAction.BuildImage)
            DockerArchiveTransfer.upload(serverUrl, accessToken, path, review.body(change), decode)
        else webPublishingCall("POST", serverUrl, path, accessToken, review.body(change), decode)
        val receipt = if (result is ApiResult.Transport || result is ApiResult.Problem && result.status == 503 ||
            result is ApiResult.Success && result.value.phase in setOf("reconcile", "dispatching"))
            dockerChangeReceipt(serverUrl, accessToken, change.action, review.operationId).let { lookup ->
                // A 401 from the GET must never cause AuthSession to repeat the POST.
                if (lookup is ApiResult.Problem && lookup.isSessionExpired()) ApiResult.Transport(null) else lookup
            } else result
        return when (receipt) {
            is ApiResult.Success -> ApiResult.Success(receipt.value.operation)
            is ApiResult.Problem -> receipt
            is ApiResult.Transport -> receipt
        }
    }
    override suspend fun dockerEngineReview(serverUrl: String, accessToken: String, action: DockerEngineAction) =
        webPublishingCall("POST", serverUrl, DockerControlRoutes.ENGINE + "review", accessToken, action.proposal()) {
            DockerControlWire.engineReview(it, action)
        }
    override suspend fun dockerEngineApply(serverUrl: String, accessToken: String, review: DockerEngineReview) =
        webPublishingCall("POST", serverUrl, DockerControlRoutes.ENGINE + "apply", accessToken, review.commit()) {
            DockerResourceWire.receipt(it, review.operationId)
        }
    override suspend fun dockerEngineReceipt(serverUrl: String, accessToken: String, operationId: String) =
        webPublishingRead(serverUrl, accessToken, DockerControlRoutes.ENGINE + "operations/" + InstallationRoutes.canonicalId(operationId)) {
            DockerResourceWire.receipt(it, operationId)
        }
    override suspend fun dockerMirrors(serverUrl: String, accessToken: String): ApiResult<List<DockerImageMirror>> =
        webPublishingRead(serverUrl, accessToken, DockerControlRoutes.MIRRORS, DockerControlWire::mirrors)
    override suspend fun dockerCreateMirror(serverUrl: String, accessToken: String, request: DockerMirrorRequest): ApiResult<DockerImageMirror> =
        webPublishingCall("POST", serverUrl, DockerControlRoutes.MIRRORS, accessToken, request.body(), DockerControlWire::mirror)
    override suspend fun dockerUpdateMirror(serverUrl: String, accessToken: String, id: String, request: DockerMirrorRequest): ApiResult<DockerImageMirror> =
        webPublishingCall("PUT", serverUrl, DockerControlRoutes.mirror(id), accessToken, request.body(), DockerControlWire::mirror)
    override suspend fun dockerDeleteMirror(serverUrl: String, accessToken: String, id: String): ApiResult<Unit> =
        requestEmptyResponse("DELETE", serverUrl, accessToken, DockerControlRoutes.mirror(id))
    override suspend fun dockerSelectMirror(serverUrl: String, accessToken: String, id: String?): ApiResult<Unit> =
        requestEmptyResponse("PUT", serverUrl, accessToken, DockerControlRoutes.MIRRORS + "/selection", JsonBody().apply {
            if (id == null) raw("mirrorId", "null") else string("mirrorId", InstallationRoutes.canonicalId(id))
        })
    override suspend fun dockerSelectSource(serverUrl: String, accessToken: String, target: DockerSourceTarget,
        selection: DockerSourceSelection) = webPublishingCall("POST", serverUrl, DockerRoutes.SOURCE, accessToken,
        JsonBody().objectField("target", target.body()).objectField("selection", selection.body()), DockerSourceWire::ticket)

    override suspend fun dockerSourceReview(serverUrl: String, accessToken: String, target: DockerSourceTarget,
        ticket: DockerSourceTicket) = webPublishingCall("POST", serverUrl, DockerRoutes.SOURCE_REVIEW, accessToken,
        JsonBody().objectField("target", target.body()).string("sourceRef", ticket.sourceRef)) { DockerSourceWire.report(it, ticket) }

    override suspend fun dockerInventory(serverUrl: String, accessToken: String) =
        dockerRead(serverUrl, accessToken, DockerRoutes.INVENTORY, DockerInventoryWire::parse)

    override suspend fun dockerStatus(serverUrl: String, accessToken: String): ApiResult<DockerStatus> =
        dockerRead(serverUrl, accessToken, DockerRoutes.STATUS, DockerWire::status)

    override suspend fun dockerContainers(serverUrl: String, accessToken: String): ApiResult<List<DockerContainer>> =
        dockerRead(serverUrl, accessToken, DockerRoutes.CONTAINERS, DockerWire::containers)

    override suspend fun dockerImages(serverUrl: String, accessToken: String): ApiResult<List<DockerImage>> =
        dockerRead(serverUrl, accessToken, DockerRoutes.IMAGES, DockerWire::images)

    override suspend fun dockerNetworks(serverUrl: String, accessToken: String): ApiResult<List<DockerNetwork>> =
        dockerRead(serverUrl, accessToken, DockerRoutes.NETWORKS, DockerWire::networks)

    override suspend fun dockerVolumes(serverUrl: String, accessToken: String): ApiResult<List<DockerVolume>> =
        dockerRead(serverUrl, accessToken, DockerRoutes.VOLUMES, DockerWire::volumes)

    override suspend fun dockerVolumeDetails(serverUrl: String, accessToken: String, name: String): ApiResult<DockerVolumeDetails> =
        dockerRead(serverUrl, accessToken, DockerRoutes.volumeDetails(name), DockerWire::volumeDetails)

    override suspend fun dockerStacks(serverUrl: String, accessToken: String): ApiResult<List<DockerStack>> =
        dockerRead(serverUrl, accessToken, DockerRoutes.STACKS, DockerWire::stacks)

    override suspend fun dockerStackServices(serverUrl: String, accessToken: String, name: String): ApiResult<List<DockerStackService>> =
        dockerRead(serverUrl, accessToken, DockerRoutes.stackServices(name), DockerWire::services)

    override suspend fun dockerContainerLogs(serverUrl: String, accessToken: String, id: String, tail: Int): ApiResult<DockerLogs> =
        dockerRead(serverUrl, accessToken, DockerRoutes.containerLogs(id, tail.coerceIn(1, 500)), DockerWire::logs)

    private suspend fun <T> uninstall(url: String, token: String, path: String, body: JsonBody?, status: Int,
        parse: (String) -> T): ApiResult<T> = when (val result = execute("POST", url, path, token, body,
            sensitive = true, expectedStatus = status)) {
        is ApiResult.Success -> runCatching { ApiResult.Success(parse(result.value)) }.getOrElse { ApiResult.Transport(null) }
        else -> ApiResult.Transport(null)
    }

    override suspend fun reviewComposeUninstall(serverUrl: String, accessToken: String, name: String) =
        uninstall(serverUrl, accessToken, ComposeUninstallWire.path(name) + "/review", null, 200) {
            ComposeUninstallWire.review(it, name)
        }

    override suspend fun authorizeComposeUninstall(serverUrl: String, accessToken: String, review: ComposeUninstallReview) =
        uninstall(serverUrl, accessToken, ComposeUninstallWire.path(review.project) + "/authorize", review.request(), 200) {
            ComposeUninstallWire.grant(it, review)
        }

    override suspend fun revokeComposeUninstall(serverUrl: String, accessToken: String, grant: ComposeUninstallGrant) =
        uninstall(serverUrl, accessToken, ComposeUninstallWire.root + "/uninstall/revoke",
            JsonBody().string("authorizationId", grant.id), 204) { require(it.isEmpty()) }

    override suspend fun dockerStackActionReview(serverUrl: String, accessToken: String, name: String, action: String): ApiResult<DockerStackActionReview> =
        dockerStackMutation("POST", serverUrl, DockerRoutes.actionReview(name, action), accessToken, JsonBody(), null) {
            DockerWire.actionReview(it, name, action)
        }

    override suspend fun dockerStackAction(serverUrl: String, accessToken: String, review: DockerStackActionReview, idempotencyKey: String): ApiResult<DockerStackOperation> =
        dockerStackMutation("POST", serverUrl, DockerRoutes.actionApply(review.projectName, review.action), accessToken,
            JsonBody().string("expectedRevision", review.revision).string("reviewId", review.reviewId).bool("confirmed", true),
            idempotencyKey, DockerWire::stackOperation)

    override suspend fun dockerStackPreview(serverUrl: String, accessToken: String, name: String, composeYaml: String): ApiResult<DockerStackPreview> =
        dockerStackMutation("POST", serverUrl, DockerRoutes.DRAFT_REVIEW, accessToken,
            JsonBody().string("name", name.trim()).string("composeYaml", composeYaml), null, DockerWire::preview)

    override suspend fun dockerStackDeploy(serverUrl: String, accessToken: String, name: String, composeYaml: String, definitionVersion: String, idempotencyKey: String): ApiResult<DockerStackOperation> {
        // The definition is a nested object: it is what the server parses and what the version refers to.
        val definition = JSONObject().put("name", name.trim()).put("composeYaml", composeYaml).toString()
        return dockerStackMutation("POST", serverUrl, DockerRoutes.DRAFT_APPLY, accessToken,
            JsonBody().raw("definition", definition).string("definitionVersion", definitionVersion),
            idempotencyKey, DockerWire::stackOperation)
    }

    override suspend fun dockerStackOperations(serverUrl: String, accessToken: String, name: String, limit: Int): ApiResult<List<DockerStackOperation>> =
        dockerRead(serverUrl, accessToken, DockerRoutes.stackOperations(name, limit.coerceIn(1, 100)), DockerWire::stackOperations)

    override suspend fun dockerStackOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<DockerStackOperation> =
        dockerRead(serverUrl, accessToken, DockerRoutes.stackOperation(operationId), DockerWire::stackOperation)

    override suspend fun dockerStackOperationByRequest(serverUrl: String, accessToken: String, requestKey: String): ApiResult<DockerStackOperation> =
        dockerRead(serverUrl, accessToken, DockerRoutes.STACK_OPERATION_BY_REQUEST, DockerWire::stackOperation, mapOf("Idempotency-Key" to requestKey))

    override suspend fun dockerStackOperationDiagnostics(serverUrl: String, accessToken: String, operationId: String): ApiResult<DockerStackOperationDiagnostics> =
        dockerRead(serverUrl, accessToken, DockerRoutes.stackOperationDiagnostics(operationId), DockerWire::diagnostics)

    override suspend fun dockerStackOperationCancel(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<DockerStackOperation> =
        dockerStackMutation("POST", serverUrl, DockerRoutes.stackOperationCancel(operationId), accessToken,
            JsonBody(), idempotencyKey, DockerWire::stackOperation)

    private suspend fun <T> dockerRead(serverUrl: String, accessToken: String, route: String, parse: (String) -> T, headers: Map<String, String> = emptyMap()): ApiResult<T> =
        when (val result = execute("GET", serverUrl, route, accessToken, null, headers)) {
            is ApiResult.Success -> runCatching { parse(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed Docker response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    private suspend fun dockerMutation(method: String, serverUrl: String, route: String, accessToken: String, body: JsonBody): ApiResult<DockerOperation> =
        when (val result = execute(method, serverUrl, route, accessToken, body)) {
            is ApiResult.Success -> runCatching { DockerWire.operation(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed Docker operation response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    /**
     * A stack mutation carries an idempotency key, so a retry after an unanswered request returns the
     * operation that was already created instead of starting a second one. The response is a durable
     * operation rather than a result, and it is `202`, which the transport still reads as success.
     */
    private suspend fun <T> dockerStackMutation(
        method: String, serverUrl: String, route: String, accessToken: String, body: JsonBody,
        idempotencyKey: String?, parse: (String) -> T,
    ): ApiResult<T> {
        val headers = if (idempotencyKey == null) emptyMap() else mapOf("Idempotency-Key" to idempotencyKey)
        return when (val result = execute(method, serverUrl, route, accessToken, body, headers)) {
            is ApiResult.Success -> runCatching { parse(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed Docker stack response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
}
