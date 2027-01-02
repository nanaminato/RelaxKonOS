package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.requestEmptyResponse
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingCall
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingRead

interface RelaxKonTunnelsGateway {
    suspend fun tailscaleStatus(serverUrl: String, accessToken: String): ApiResult<TailscaleStatus>
    suspend fun prepareTailscaleLogin(serverUrl: String, accessToken: String, request: TailscalePlanRequest): ApiResult<TailscalePlan>
    suspend fun executeTailscaleLogin(serverUrl: String, accessToken: String, plan: TailscalePlan): ApiResult<TailscaleLoginOperation>
    suspend fun tailscaleLoginOperation(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleLoginOperation>
    suspend fun tailscaleLoginChallenge(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleLoginChallenge>
    suspend fun tailscaleLoginRecovery(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleRecovery>
    suspend fun closeTailscaleLogin(serverUrl: String, accessToken: String, id: String, reviewId: String): ApiResult<TailscaleLoginOperation>
    suspend fun tailscaleControl(serverUrl: String, accessToken: String): ApiResult<TailscaleControl>
    suspend fun prepareTailscale(serverUrl: String, accessToken: String, request: TailscalePlanRequest): ApiResult<TailscalePlan>
    suspend fun executeTailscale(serverUrl: String, accessToken: String, plan: TailscalePlan): ApiResult<TailscaleOperation>
    suspend fun tailscaleOperation(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleOperation>
    suspend fun tailscaleRecovery(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleRecovery>
    suspend fun closeTailscale(serverUrl: String, accessToken: String, id: String, reviewId: String): ApiResult<TailscaleOperation>

    suspend fun managedFrps(serverUrl: String, accessToken: String): ApiResult<ManagedFrps>
    suspend fun managedFrpsEditing(serverUrl: String, accessToken: String): ApiResult<ManagedFrpsEditing>
    suspend fun saveManagedFrps(serverUrl: String, accessToken: String, request: ManagedFrpsRequest): ApiResult<ManagedFrps>
    suspend fun startManagedFrps(serverUrl: String, accessToken: String): ApiResult<TunnelResult>
    suspend fun stopManagedFrps(serverUrl: String, accessToken: String): ApiResult<TunnelResult>
    suspend fun managedFrpsLogs(serverUrl: String, accessToken: String): ApiResult<List<TunnelLog>>
    suspend fun managedFrpsAudit(serverUrl: String, accessToken: String): ApiResult<List<TunnelAudit>>
    suspend fun tunnelProfile(serverUrl: String, accessToken: String, id: String): ApiResult<TunnelProfile>
    suspend fun tunnelProfiles(serverUrl: String, accessToken: String): ApiResult<List<TunnelProfile>>
    suspend fun tunnelDefinitions(serverUrl: String, accessToken: String): ApiResult<List<TunnelDefinition>>
    suspend fun tunnelRuntime(serverUrl: String, accessToken: String): ApiResult<TunnelRuntime>
    suspend fun tunnelRuntimeDownload(serverUrl: String, accessToken: String, version: String): ApiResult<TunnelRuntimeDownload>
    suspend fun detectTunnelRuntime(serverUrl: String, accessToken: String, path: String): ApiResult<TunnelRuntime>
    suspend fun saveTunnelProfile(serverUrl: String, accessToken: String, id: String?, request: TunnelProfileRequest): ApiResult<TunnelProfile>
    suspend fun setTunnelToken(serverUrl: String, accessToken: String, id: String, secret: String, expectedRevision: Long): ApiResult<Unit>
    suspend fun saveTunnelDefinition(serverUrl: String, accessToken: String, id: String?, request: TunnelDefinitionRequest): ApiResult<TunnelDefinition>
    suspend fun reviewTunnelUninstall(serverUrl: String, accessToken: String, target: TunnelRemovalTarget): ApiResult<TunnelUninstallReview>
    suspend fun authorizeTunnelUninstall(serverUrl: String, accessToken: String, review: TunnelUninstallReview): ApiResult<TunnelUninstallGrant>
    suspend fun revokeTunnelUninstall(serverUrl: String, accessToken: String, grant: TunnelUninstallGrant): ApiResult<Unit>
    suspend fun removeTunnelRecord(serverUrl: String, accessToken: String, target: TunnelRemovalTarget, confirmedDataId: String): ApiResult<Unit>
    suspend fun applyTunnelProfile(serverUrl: String, accessToken: String, id: String): ApiResult<TunnelResult>
    suspend fun stopTunnelProfile(serverUrl: String, accessToken: String, id: String): ApiResult<TunnelResult>
    suspend fun tunnelLogs(serverUrl: String, accessToken: String, id: String): ApiResult<List<TunnelLog>>
}

internal object RelaxKonTunnelsApi : RelaxKonTunnelsGateway {
    override suspend fun tailscaleStatus(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, TailscaleWire.STATUS, TailscaleWire::status)
    override suspend fun prepareTailscaleLogin(serverUrl: String, accessToken: String, request: TailscalePlanRequest) =
        webPublishingCall("POST",serverUrl,TailscaleLoginWire.OPERATIONS,accessToken,request.body(),TailscaleWire::plan)
    override suspend fun executeTailscaleLogin(serverUrl: String, accessToken: String, plan: TailscalePlan) = webPublishingCall("POST",serverUrl,TailscaleLoginWire.route(plan.operationId)+"/execute",accessToken,plan.execution(),TailscaleLoginWire::operation)
    override suspend fun tailscaleLoginOperation(serverUrl: String, accessToken: String, id: String) = webPublishingRead(serverUrl,accessToken,TailscaleLoginWire.route(id),TailscaleLoginWire::operation)
    override suspend fun tailscaleLoginChallenge(serverUrl: String, accessToken: String, id: String) =
        when (val response = execute("GET", serverUrl, TailscaleLoginWire.route(id) + "/challenge", accessToken,
            body = null, sensitive = true)) {
            is ApiResult.Success -> runCatching { TailscaleLoginWire.challenge(response.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Invalid login challenge") })
            is ApiResult.Problem -> response
            is ApiResult.Transport -> response
        }
    override suspend fun tailscaleLoginRecovery(serverUrl: String, accessToken: String, id: String) = webPublishingRead(serverUrl,accessToken,TailscaleLoginWire.route(id)+"/recovery",TailscaleWire::recovery)
    override suspend fun closeTailscaleLogin(serverUrl: String, accessToken: String, id: String, reviewId: String): ApiResult<TailscaleLoginOperation> {
        TailscaleWire.revision(reviewId)
        return webPublishingCall("POST",serverUrl,TailscaleLoginWire.route(id)+"/recovery/close",accessToken,JsonBody().string("operationId",id).string("reviewId",reviewId).raw("confirmed","true"),TailscaleLoginWire::operation)
    }
    override suspend fun tailscaleControl(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, TailscaleWire.ROOT + "/control", TailscaleWire::control)
    override suspend fun prepareTailscale(serverUrl: String, accessToken: String, request: TailscalePlanRequest) = webPublishingCall("POST",serverUrl,TailscaleWire.ROOT + "/operations",accessToken,request.body(),TailscaleWire::plan)
    override suspend fun executeTailscale(serverUrl: String, accessToken: String, plan: TailscalePlan) = webPublishingCall("POST",serverUrl,TailscaleWire.operationRoute(plan.operationId) + "/execute",accessToken,plan.execution(),TailscaleWire::operation)
    override suspend fun tailscaleOperation(serverUrl: String, accessToken: String, id: String) = webPublishingRead(serverUrl,accessToken,TailscaleWire.operationRoute(id),TailscaleWire::operation)
    override suspend fun tailscaleRecovery(serverUrl: String, accessToken: String, id: String) = webPublishingRead(serverUrl,accessToken,TailscaleWire.operationRoute(id) + "/recovery",TailscaleWire::recovery)
    override suspend fun closeTailscale(serverUrl: String, accessToken: String, id: String, reviewId: String): ApiResult<TailscaleOperation> {
        TailscaleWire.revision(reviewId)
        return webPublishingCall("POST",serverUrl,TailscaleWire.operationRoute(id) + "/recovery/close",accessToken,JsonBody().string("operationId",id).string("reviewId",reviewId).raw("confirmed","true"),TailscaleWire::operation)
    }

    override suspend fun managedFrps(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, ManagedFrpsRoutes.ROOT, ManagedFrpsWire::overview)
    override suspend fun managedFrpsEditing(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, ManagedFrpsRoutes.EDITOR, ManagedFrpsWire::editing)
    override suspend fun saveManagedFrps(serverUrl: String, accessToken: String, request: ManagedFrpsRequest) = webPublishingCall("PUT", serverUrl, ManagedFrpsRoutes.ROOT, accessToken, request.body()) { body ->
        ManagedFrpsWire.configuration(body).also { require(it.revision > 0 && it.revision - 1 == request.expectedRevision) }
    }
    override suspend fun startManagedFrps(serverUrl: String, accessToken: String) = webPublishingCall("POST", serverUrl, ManagedFrpsRoutes.START, accessToken, JsonBody(), TunnelWire::result)
    override suspend fun stopManagedFrps(serverUrl: String, accessToken: String) = webPublishingCall("POST", serverUrl, ManagedFrpsRoutes.STOP, accessToken, JsonBody(), TunnelWire::result)
    override suspend fun managedFrpsLogs(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, ManagedFrpsRoutes.LOGS, TunnelWire::logs)
    override suspend fun managedFrpsAudit(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, ManagedFrpsRoutes.AUDIT, ManagedFrpsWire::audit)
    override suspend fun tunnelProfile(serverUrl: String, accessToken: String, id: String) =
        webPublishingRead(serverUrl, accessToken, TunnelRoutes.profile(id)) { body ->
            TunnelWire.profile(body).also { require(it.id == InstallationRoutes.canonicalId(id)) }
        }
    override suspend fun tunnelProfiles(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, TunnelRoutes.PROFILES, TunnelWire::profiles)
    override suspend fun tunnelDefinitions(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, TunnelRoutes.ROOT, TunnelWire::definitions)
    override suspend fun tunnelRuntime(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, TunnelRoutes.RUNTIME, TunnelWire::runtime)
    override suspend fun tunnelRuntimeDownload(serverUrl: String, accessToken: String, version: String) = webPublishingRead(serverUrl, accessToken, TunnelRoutes.download(version), TunnelWire::download)
    override suspend fun detectTunnelRuntime(serverUrl: String, accessToken: String, path: String) = webPublishingCall("POST", serverUrl, TunnelRoutes.DETECT, accessToken, JsonBody().string("executablePath", path), TunnelWire::runtime)
    override suspend fun saveTunnelProfile(serverUrl: String, accessToken: String, id: String?, request: TunnelProfileRequest) = webPublishingCall(if (id == null) "POST" else "PUT", serverUrl, id?.let(TunnelRoutes::profile) ?: TunnelRoutes.PROFILES, accessToken, request.body()) { body ->
        TunnelWire.profile(body).also { verifyTunnelSave(id, it.id, request.expectedRevision, it.revision) }
    }
    override suspend fun setTunnelToken(serverUrl: String, accessToken: String, id: String, secret: String, expectedRevision: Long) = requestEmptyResponse("PUT", serverUrl, accessToken, TunnelRoutes.token(id), JsonBody().string("token", secret).raw("expectedRevision", expectedRevision.toString()))
    override suspend fun saveTunnelDefinition(serverUrl: String, accessToken: String, id: String?, request: TunnelDefinitionRequest) = webPublishingCall(if (id == null) "POST" else "PUT", serverUrl, id?.let(TunnelRoutes::definition) ?: TunnelRoutes.ROOT, accessToken, request.body()) { body ->
        TunnelWire.definition(body).also {
            verifyTunnelSave(id, it.id, request.expectedRevision, it.revision)
            require(it.profileId == InstallationRoutes.canonicalId(request.profileId))
        }
    }

    private fun verifyTunnelSave(target: String?, actual: String, previous: Long?, revision: Long) {
        if (target == null) require(previous == null && revision == 1L)
        else require(actual == InstallationRoutes.canonicalId(target) && revision >= 2 && revision - 1 == previous)
    }
    private suspend fun <T> uninstall(url: String, token: String, path: String, body: JsonBody, status: Int,
        parse: (String) -> T): ApiResult<T> = when (val result = execute("POST", url, path, token, body,
            sensitive = true, expectedStatus = status)) {
        is ApiResult.Success -> runCatching { ApiResult.Success(parse(result.value)) }.getOrElse { ApiResult.Transport(null) }
        else -> ApiResult.Transport(null)
    }

    override suspend fun reviewTunnelUninstall(serverUrl: String, accessToken: String, target: TunnelRemovalTarget) =
        uninstall(serverUrl, accessToken, TunnelRoutes.REVIEW_UNINSTALL,
            JsonBody().string("dataId", target.dataId).string("recordId", target.id).string("profileId", target.profileId)
                .raw("revision", target.revision.toString()), 200) { TunnelWire.uninstallReview(it, target) }

    override suspend fun authorizeTunnelUninstall(serverUrl: String, accessToken: String, review: TunnelUninstallReview) =
        uninstall(serverUrl, accessToken, TunnelRoutes.AUTHORIZE_UNINSTALL, review.body, 200) { TunnelWire.uninstallGrant(it, review) }

    override suspend fun revokeTunnelUninstall(serverUrl: String, accessToken: String, grant: TunnelUninstallGrant) =
        uninstall(serverUrl, accessToken, TunnelRoutes.REVOKE_UNINSTALL,
            JsonBody().string("authorizationId", grant.code), 204) { Unit }

    override suspend fun removeTunnelRecord(serverUrl: String, accessToken: String, target: TunnelRemovalTarget, confirmedDataId: String): ApiResult<Unit> {
        if (confirmedDataId != target.dataId || target.dataId !in setOf(TunnelRoutes.DEFINITION_TARGET, TunnelRoutes.PROFILE_TARGET)) return ApiResult.Problem(409, "tunnel.removal_blocked", null)
        val request = JsonBody().string("dataId", target.dataId).string("recordId", target.id).string("profileId", target.profileId)
            .raw("revision", target.revision.toString())
        val (operation, review) = when (val result = webPublishingCall("POST", serverUrl, TunnelRoutes.REVIEW_REMOVAL,
            accessToken, request) { TunnelWire.removalReview(it, target) }) {
            is ApiResult.Success -> result.value
            is ApiResult.Problem -> return result
            is ApiResult.Transport -> return result
        }
        val body = JsonBody().objectField("review", review).string("confirmedDataId", confirmedDataId)
        val receipt: (String) -> Unit = { TunnelWire.removalReceipt(it, target, operation) }
        val applied = webPublishingCall("POST", serverUrl, TunnelRoutes.APPLY_REMOVAL, accessToken, body, receipt)
        if (applied !is ApiResult.Transport) return applied
        val lookup = webPublishingRead(serverUrl, accessToken, TunnelRoutes.removalReceipt(operation), receipt)
        return if (lookup is ApiResult.Success) lookup else applied
    }
    override suspend fun applyTunnelProfile(serverUrl: String, accessToken: String, id: String) = webPublishingCall("POST", serverUrl, TunnelRoutes.apply(id), accessToken, JsonBody(), TunnelWire::result)
    override suspend fun stopTunnelProfile(serverUrl: String, accessToken: String, id: String) = webPublishingCall("POST", serverUrl, TunnelRoutes.stop(id), accessToken, JsonBody(), TunnelWire::result)
    override suspend fun tunnelLogs(serverUrl: String, accessToken: String, id: String) = webPublishingRead(serverUrl, accessToken, TunnelRoutes.logs(id), TunnelWire::logs)
}
