package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.deploymentMutation
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.requestEmptyResponse
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingCall
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingRead

/**
 * Answer of a gateway that does not carry the Proxy Server surface. A transport failure, not a problem
 * code: nothing on the server rejected the request, so no credential or state decision may follow from it.
 */
private val ProxyServerUnavailable: ApiResult<Nothing> = ApiResult.Transport("Proxy Server is unavailable.")

interface RelaxKonProxyGateway {
    suspend fun squidListenerPreview(serverUrl: String, accessToken: String, target: SquidListenerTarget, port: Int): ApiResult<SquidListenerReview>
    suspend fun squidListenerValidate(serverUrl: String, accessToken: String, review: SquidListenerReview): ApiResult<SquidListenerReport>
    suspend fun squidListenerApply(serverUrl: String, accessToken: String, report: SquidListenerReport): ApiResult<SquidListenerReceipt>
    suspend fun squidListenerReceipt(serverUrl: String, accessToken: String, id: String): ApiResult<SquidListenerReceipt>
    suspend fun squidAccounts(serverUrl: String, accessToken: String): ApiResult<List<SquidAccount>>
    suspend fun squidConfiguration(serverUrl: String, accessToken: String): ApiResult<SquidSnapshot>
    suspend fun squidNativeConfiguration(serverUrl: String, accessToken: String): ApiResult<SquidNativeConfiguration>
    suspend fun squidPreview(serverUrl: String, accessToken: String, configuration: SquidConfiguration): ApiResult<SquidPreview>
    suspend fun squidValidate(serverUrl: String, accessToken: String, configuration: SquidConfiguration): ApiResult<SquidValidation>
    suspend fun squidQueue(serverUrl: String, accessToken: String, request: SquidRequest, key: String): ApiResult<String>

    suspend fun proxySettings(serverUrl: String, accessToken: String): ApiResult<ProxySettings>
    suspend fun proxyRecovery(serverUrl: String, accessToken: String): ApiResult<ProxyRecovery>
    suspend fun proxyTun(serverUrl: String, accessToken: String): ApiResult<ProxyRecovery>
    suspend fun proxyTraffic(serverUrl: String, accessToken: String): ApiResult<ProxyTraffic>
    suspend fun proxyConnections(serverUrl: String, accessToken: String): ApiResult<List<ProxyConnection>>
    suspend fun proxyLogs(serverUrl: String, accessToken: String): ApiResult<List<ProxyLog>>
    suspend fun saveProxySettings(serverUrl: String, accessToken: String, settings: ProxySettings): ApiResult<Unit>
    suspend fun closeProxyConnection(serverUrl: String, accessToken: String, id: String): ApiResult<Unit>
    suspend fun proxyOverview(serverUrl: String, accessToken: String): ApiResult<ProxyOverview>
    suspend fun proxyProfiles(serverUrl: String, accessToken: String): ApiResult<List<ProxyProfile>>
    suspend fun proxySubscriptions(serverUrl: String, accessToken: String): ApiResult<List<ProxySubscription>>
    suspend fun proxyGroups(serverUrl: String, accessToken: String): ApiResult<List<ProxyGroup>>
    suspend fun proxyControllerConfiguration(serverUrl: String, accessToken: String): ApiResult<ProxyControllerConfiguration>
    suspend fun proxyDownloadOptions(serverUrl: String, accessToken: String): ApiResult<Boolean>
    suspend fun proxyOperation(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyOperation>
    suspend fun proxyQueue(serverUrl: String, accessToken: String, action: ProxyAction, target: String?, key: String): ApiResult<String>
    suspend fun saveProxyProfile(serverUrl: String, accessToken: String, id: String?, request: ProxyProfileRequest): ApiResult<ProxyProfile>
    suspend fun activateProxyProfile(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyProfile>
    suspend fun reviewProxyUninstall(serverUrl: String, accessToken: String, target: ProxyUninstallTarget): ApiResult<ProxyUninstallReview>
    suspend fun authorizeProxyUninstall(serverUrl: String, accessToken: String, review: ProxyUninstallReview): ApiResult<ProxyUninstallGrant>
    suspend fun revokeProxyUninstall(serverUrl: String, accessToken: String, grant: ProxyUninstallGrant): ApiResult<Unit>
    suspend fun reviewProxyProfileRemoval(serverUrl: String, accessToken: String, id: String): ApiResult<ProfileRemovalReview>
    suspend fun removeProxyProfile(serverUrl: String, accessToken: String, plan: ProfileRemovalReview): ApiResult<ProfileRemovalReceipt>
    suspend fun proxyProfileRemovalReceipt(serverUrl: String, accessToken: String, planId: String): ApiResult<ProfileRemovalReceipt>
    suspend fun applyProxyConfiguration(serverUrl: String, accessToken: String, id: String, yaml: String): ApiResult<Unit>
    suspend fun proxySubscriptionOrphans(serverUrl: String, accessToken: String): ApiResult<List<SubscriptionTarget>>
    suspend fun reviewProxySubscriptionRemoval(serverUrl: String, accessToken: String, id: String): ApiResult<SubscriptionRemovalReview>
    suspend fun removeProxySubscription(serverUrl: String, accessToken: String, plan: SubscriptionRemovalReview): ApiResult<SubscriptionRemovalReceipt>
    suspend fun proxySubscriptionRemovalReceipt(serverUrl: String, accessToken: String, planId: String): ApiResult<SubscriptionRemovalReceipt>
    suspend fun backupProxySubscription(serverUrl: String, accessToken: String, id: String): ApiResult<ByteArray>
    suspend fun restoreProxySubscription(serverUrl: String, accessToken: String, request: SubscriptionRestore): ApiResult<ProxySubscription>
    suspend fun importProxySubscription(serverUrl: String, accessToken: String, request: ProxyImportRequest): ApiResult<ProxySubscription>
    suspend fun selectProxyNode(serverUrl: String, accessToken: String, group: String, proxy: String): ApiResult<Unit>
    suspend fun setProxyRouting(serverUrl: String, accessToken: String, mode: ProxyRoutingMode): ApiResult<Unit>
    suspend fun testProxyDelay(serverUrl: String, accessToken: String, group: String, proxy: String, url: String, timeout: Int): ApiResult<ProxyDelay>

    /**
     * Proxy Server (`relaxkonos.proxy-server`): the host-global sing-box inbound surface.
     *
     * Unlike the client-side proxy above, every mutation here is a queued host operation identified by
     * an idempotency key, and only the applied revision may be exported. The block carries default
     * answers so a gateway that does not implement the application (a test double, a preview) reports
     * the surface as unavailable instead of failing to compile for a capability it does not have.
     */
    suspend fun proxyServerSnapshot(serverUrl: String, accessToken: String): ApiResult<ProxyServerSnapshot> = ProxyServerUnavailable
    suspend fun proxyServerReleases(serverUrl: String, accessToken: String): ApiResult<List<ProxyServerRelease>> = ProxyServerUnavailable
    suspend fun proxyServerOperation(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyOperation> = ProxyServerUnavailable
    suspend fun proxyServerValidate(serverUrl: String, accessToken: String): ApiResult<ProxyServerValidation> = ProxyServerUnavailable
    suspend fun proxyServerApply(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerRollback(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerRecover(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerRuntime(serverUrl: String, accessToken: String, action: ProxyServerRuntimeAction, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerInstall(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerUpgrade(serverUrl: String, accessToken: String, version: String, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerUninstall(serverUrl: String, accessToken: String, keepData: Boolean, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerSaveConfiguration(serverUrl: String, accessToken: String, request: SaveProxyServerConfiguration, idempotencyKey: String): ApiResult<String>
    suspend fun proxyServerSavePrincipal(serverUrl: String, accessToken: String, id: String?, request: SaveProxyServerPrincipal, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerDeletePrincipal(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerDeleteSubscription(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerSaveCredential(serverUrl: String, accessToken: String, id: String?, request: SaveProxyServerCredential, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerRotateCredential(serverUrl: String, accessToken: String, id: String, request: RotateProxyServerCredential, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun reviewInboundRetirement(serverUrl: String, accessToken: String, revision: Long): ApiResult<InboundRetirementReview>
    suspend fun confirmInboundRetirement(serverUrl: String, accessToken: String, review: InboundRetirementReview): ApiResult<Unit>
    suspend fun inboundRetirementReceipt(serverUrl: String, accessToken: String, review: InboundRetirementReview): ApiResult<Unit>
    suspend fun reviewInboundUninstall(serverUrl: String, accessToken: String, target: InboundRemovalTarget): ApiResult<InboundUninstallReview> = ProxyServerUnavailable
    suspend fun authorizeInboundUninstall(serverUrl: String, accessToken: String, review: InboundUninstallReview): ApiResult<InboundUninstallGrant> = ProxyServerUnavailable
    suspend fun revokeInboundUninstall(serverUrl: String, accessToken: String, grant: InboundUninstallGrant): ApiResult<Unit> = ProxyServerUnavailable
    suspend fun proxyServerDeleteCredential(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable
    suspend fun proxyServerExportFormats(serverUrl: String, accessToken: String, credentialId: String): ApiResult<List<ProxyServerExportOption>> = ProxyServerUnavailable
    suspend fun proxyServerExport(serverUrl: String, accessToken: String, credentialId: String, request: ProxyServerExportRequest): ApiResult<ProxyServerExport> = ProxyServerUnavailable
    suspend fun proxyServerIssueSubscription(serverUrl: String, accessToken: String, request: IssueProxyServerSubscription, idempotencyKey: String): ApiResult<ProxyServerSubscriptionIssued> = ProxyServerUnavailable
    suspend fun proxyServerRevokeSubscription(serverUrl: String, accessToken: String, id: String, idempotencyKey: String): ApiResult<String> = ProxyServerUnavailable

    suspend fun outboundProxyStatus(serverUrl: String, accessToken: String): ApiResult<OutboundProxyStatus>
    suspend fun reviewOutboundProxy(serverUrl: String, accessToken: String, change: OutboundProxyChange): ApiResult<OutboundProxyReview>
    suspend fun applyOutboundProxy(serverUrl: String, accessToken: String, review: OutboundProxyReview): ApiResult<DockerChangeReceipt>
    suspend fun outboundProxyReceipt(serverUrl: String, accessToken: String, operationId: String): ApiResult<DockerChangeReceipt>
}

internal object RelaxKonProxyApi : RelaxKonProxyGateway {
    override suspend fun squidListenerPreview(serverUrl: String, accessToken: String, target: SquidListenerTarget, port: Int) =
        webPublishingCall("POST",serverUrl,SquidListenerWire.root + "preview",accessToken,
            SquidWire.body(SquidListenerWire.intent(target,port))) { SquidListenerWire.review(org.json.JSONObject(it),target,port) }
    override suspend fun squidListenerValidate(serverUrl: String, accessToken: String, review: SquidListenerReview) =
        webPublishingCall("POST",serverUrl,SquidListenerWire.root + "validate",accessToken,
            SquidWire.body(SquidListenerWire.body(review))) { SquidListenerWire.report(it,review) }
    override suspend fun squidListenerApply(serverUrl: String, accessToken: String, report: SquidListenerReport) =
        webPublishingCall("POST",serverUrl,SquidListenerWire.root + "apply",accessToken,
            SquidListenerWire.submit(report)) { SquidListenerWire.receipt(it,report.operationId) }
    override suspend fun squidListenerReceipt(serverUrl: String, accessToken: String, id: String) =
        webPublishingCall("POST",serverUrl,SquidListenerWire.root + "receipt",accessToken,
            JsonBody().string("operationId",InstallationRoutes.canonicalId(id))) { SquidListenerWire.receipt(it,id) }
    override suspend fun squidAccounts(serverUrl: String, accessToken: String): ApiResult<List<SquidAccount>> = webPublishingRead(serverUrl, accessToken, SquidWire.ROOT + "/accounts", SquidWire::accounts)
    override suspend fun squidConfiguration(serverUrl: String, accessToken: String): ApiResult<SquidSnapshot> = webPublishingRead(serverUrl, accessToken, SquidWire.ROOT + "/configuration", SquidWire::snapshot)
    override suspend fun squidNativeConfiguration(serverUrl: String, accessToken: String): ApiResult<SquidNativeConfiguration> =
        webPublishingRead(serverUrl, accessToken, SquidWire.ROOT + "/native/configuration", SquidWire::nativeConfiguration)
    override suspend fun squidPreview(serverUrl: String, accessToken: String, configuration: SquidConfiguration): ApiResult<SquidPreview> = webPublishingCall("POST", serverUrl, SquidWire.ROOT + "/configuration/preview", accessToken, configuration.body(), SquidWire::preview)
    override suspend fun squidValidate(serverUrl: String, accessToken: String, configuration: SquidConfiguration): ApiResult<SquidValidation> = webPublishingCall("POST", serverUrl, SquidWire.ROOT + "/configuration/validate", accessToken, configuration.body(), SquidWire::validation)
    override suspend fun squidQueue(serverUrl: String, accessToken: String, request: SquidRequest, key: String): ApiResult<String> = deploymentMutation("POST", serverUrl, request.route, accessToken, request.body(), key, ProxyWire::accepted)

    override suspend fun proxySettings(serverUrl: String, accessToken: String): ApiResult<ProxySettings> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.ROOT + "/settings", ProxyDiagnosticsWire::settings)
    override suspend fun proxyRecovery(serverUrl: String, accessToken: String): ApiResult<ProxyRecovery> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.ROOT + "/recovery", ProxyDiagnosticsWire::recovery)
    override suspend fun proxyTun(serverUrl: String, accessToken: String): ApiResult<ProxyRecovery> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.ROOT + "/tun", ProxyDiagnosticsWire::recovery)
    override suspend fun proxyTraffic(serverUrl: String, accessToken: String): ApiResult<ProxyTraffic> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.ROOT + "/traffic", ProxyDiagnosticsWire::traffic)
    override suspend fun proxyConnections(serverUrl: String, accessToken: String): ApiResult<List<ProxyConnection>> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.ROOT + "/connections", ProxyDiagnosticsWire::connections)
    override suspend fun proxyLogs(serverUrl: String, accessToken: String): ApiResult<List<ProxyLog>> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.ROOT + "/logs?limit=100", ProxyDiagnosticsWire::logs)
    override suspend fun saveProxySettings(serverUrl: String, accessToken: String, settings: ProxySettings): ApiResult<Unit> = requestEmptyResponse("PUT", serverUrl, accessToken, ProxyRoutes.ROOT + "/settings", settings.body())
    override suspend fun closeProxyConnection(serverUrl: String, accessToken: String, id: String): ApiResult<Unit> = requestEmptyResponse("DELETE", serverUrl, accessToken, ProxyRoutes.ROOT + "/connections/" + ProxyRoutes.segment(id))
    override suspend fun proxyOverview(serverUrl: String, accessToken: String): ApiResult<ProxyOverview> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.ROOT, ProxyWire::overview)
    override suspend fun proxyProfiles(serverUrl: String, accessToken: String): ApiResult<List<ProxyProfile>> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.PROFILES, ProxyWire::profiles)
    override suspend fun proxySubscriptions(serverUrl: String, accessToken: String): ApiResult<List<ProxySubscription>> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.SUBSCRIPTIONS, ProxyWire::subscriptions)
    override suspend fun proxyGroups(serverUrl: String, accessToken: String): ApiResult<List<ProxyGroup>> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.GROUPS, ProxyWire::groups)
    override suspend fun proxyControllerConfiguration(serverUrl: String, accessToken: String): ApiResult<ProxyControllerConfiguration> =
        webPublishingRead(serverUrl, accessToken, ProxyRoutes.CONTROLLER_CONFIGURATION, ProxyWire::controllerConfiguration)
    override suspend fun proxyDownloadOptions(serverUrl: String, accessToken: String): ApiResult<Boolean> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.SUBSCRIPTIONS + "/download-options", ProxyWire::downloadOptions)
    override suspend fun proxyOperation(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyOperation> = webPublishingRead(serverUrl, accessToken, ProxyRoutes.operation(id), ProxyWire::operation)
    override suspend fun proxyQueue(serverUrl: String, accessToken: String, action: ProxyAction, target: String?, key: String): ApiResult<String> = deploymentMutation("POST", serverUrl, ProxyRoutes.action(action, target), accessToken, if (action == ProxyAction.EnableTun) JsonBody().string("profileId", InstallationRoutes.canonicalId(requireNotNull(target))) else JsonBody(), key, ProxyWire::accepted)
    override suspend fun saveProxyProfile(serverUrl: String, accessToken: String, id: String?, request: ProxyProfileRequest): ApiResult<ProxyProfile> = webPublishingCall(if (id == null) "POST" else "PUT", serverUrl, id?.let(ProxyRoutes::profile) ?: ProxyRoutes.PROFILES, accessToken, request.body(), ProxyWire::profile)
    override suspend fun activateProxyProfile(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyProfile> = webPublishingCall("POST", serverUrl, ProxyRoutes.profile(id) + "/activate", accessToken, JsonBody(), ProxyWire::profile)
    private suspend fun <T> uninstall(url: String, token: String, path: String, body: JsonBody?, status: Int,
        parse: (String) -> T): ApiResult<T> = when (val result = execute("POST", url, path, token, body,
            sensitive = true, expectedStatus = status)) {
        is ApiResult.Success -> runCatching { ApiResult.Success(parse(result.value)) }.getOrElse { ApiResult.Transport(null) }
        else -> ApiResult.Transport(null)
    }

    override suspend fun reviewProxyUninstall(serverUrl: String, accessToken: String, target: ProxyUninstallTarget) =
        uninstall(serverUrl, accessToken, target.path + "/uninstall/review", null, 200) { ProxyUninstallWire.review(target, it) }
    override suspend fun authorizeProxyUninstall(serverUrl: String, accessToken: String, review: ProxyUninstallReview) =
        uninstall(serverUrl, accessToken, review.target.path + "/uninstall/authorize", review.body, 200) { ProxyUninstallWire.grant(review, it) }
    override suspend fun revokeProxyUninstall(serverUrl: String, accessToken: String, grant: ProxyUninstallGrant) =
        uninstall(serverUrl, accessToken, ProxyRoutes.ROOT + "/uninstall/revoke",
            JsonBody().string("authorizationId", grant.code), 204) { Unit }

    override suspend fun reviewProxyProfileRemoval(serverUrl: String, accessToken: String, id: String) =
        webPublishingCall("POST", serverUrl, ProxyRoutes.profile(id) + "/removal/review", accessToken, null, ProfileRemovalWire::review)
    override suspend fun removeProxyProfile(serverUrl: String, accessToken: String, plan: ProfileRemovalReview) =
        webPublishingCall("POST", serverUrl, ProxyRoutes.profile(plan.id) + "/removal/apply", accessToken, plan.confirmation(), ProfileRemovalWire::receipt)
    override suspend fun proxyProfileRemovalReceipt(serverUrl: String, accessToken: String, planId: String) =
        webPublishingRead(serverUrl, accessToken, ProxyRoutes.PROFILES + "/removal/receipts/" + checkedRemovalPlan(planId), ProfileRemovalWire::receipt)
    override suspend fun applyProxyConfiguration(serverUrl: String, accessToken: String, id: String, yaml: String): ApiResult<Unit> = requestEmptyResponse("POST", serverUrl, accessToken, ProxyRoutes.profile(id) + "/configuration/apply", JsonBody().string("yaml", yaml))
    override suspend fun proxySubscriptionOrphans(serverUrl: String, accessToken: String) =
        webPublishingRead(serverUrl, accessToken, ProxyRoutes.SUBSCRIPTIONS + "/removal/orphans", SubscriptionRemovalWire::orphans)
    override suspend fun reviewProxySubscriptionRemoval(serverUrl: String, accessToken: String, id: String) =
        webPublishingCall("POST", serverUrl, ProxyRoutes.subscription(id) + "/removal/review", accessToken, null, SubscriptionRemovalWire::review)
    override suspend fun removeProxySubscription(serverUrl: String, accessToken: String, plan: SubscriptionRemovalReview) =
        webPublishingCall("POST", serverUrl, ProxyRoutes.subscription(plan.target.id) + "/removal/apply", accessToken, plan.confirmation(), SubscriptionRemovalWire::receipt)
    override suspend fun proxySubscriptionRemovalReceipt(serverUrl: String, accessToken: String, planId: String) =
        webPublishingRead(serverUrl, accessToken, ProxyRoutes.SUBSCRIPTIONS + "/removal/receipts/" + checkedRemovalPlan(planId), SubscriptionRemovalWire::receipt)
    override suspend fun backupProxySubscription(serverUrl: String, accessToken: String, id: String) =
        webPublishingCall("POST", serverUrl, ProxyRoutes.subscription(id) + "/backup", accessToken, null, ProxyWire::backup)
    override suspend fun restoreProxySubscription(serverUrl: String, accessToken: String, request: SubscriptionRestore) =
        webPublishingCall("POST", serverUrl, ProxyRoutes.SUBSCRIPTIONS + "/restore", accessToken, request.body(), ProxyWire::restored)
    override suspend fun importProxySubscription(serverUrl: String, accessToken: String, request: ProxyImportRequest): ApiResult<ProxySubscription> = webPublishingCall("POST", serverUrl, ProxyRoutes.SUBSCRIPTIONS, accessToken, request.body(), ProxyWire::subscription)
    override suspend fun selectProxyNode(serverUrl: String, accessToken: String, group: String, proxy: String): ApiResult<Unit> = requestEmptyResponse("PUT", serverUrl, accessToken, ProxyRoutes.selection(group), JsonBody().string("proxy", proxy))
    override suspend fun setProxyRouting(serverUrl: String, accessToken: String, mode: ProxyRoutingMode): ApiResult<Unit> = requestEmptyResponse("PUT", serverUrl, accessToken, ProxyRoutes.ROUTING, JsonBody().string("mode", mode.wire))
    override suspend fun testProxyDelay(serverUrl: String, accessToken: String, group: String, proxy: String, url: String, timeout: Int): ApiResult<ProxyDelay> = webPublishingCall("POST", serverUrl, ProxyRoutes.delay(group, proxy), accessToken, JsonBody().string("url", url).raw("timeoutMilliseconds", timeout.toString()), ProxyWire::delay)

    override suspend fun proxyServerSnapshot(serverUrl: String, accessToken: String): ApiResult<ProxyServerSnapshot> =
        proxyServerRead(serverUrl, accessToken, ProxyServerRoutes.CONFIGURATION, ProxyServerWire::snapshot)
    override suspend fun proxyServerReleases(serverUrl: String, accessToken: String): ApiResult<List<ProxyServerRelease>> =
        proxyServerRead(serverUrl, accessToken, ProxyServerRoutes.RUNTIME_RELEASES, ProxyServerWire::releases)
    override suspend fun proxyServerOperation(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyOperation> =
        proxyServerRead(serverUrl, accessToken, ProxyServerRoutes.operation(id), ProxyWire::operation)
    override suspend fun proxyServerValidate(serverUrl: String, accessToken: String): ApiResult<ProxyServerValidation> =
        proxyServerRead(serverUrl, accessToken, ProxyServerRoutes.VALIDATE, ProxyServerWire::validation, method = "POST")
    override suspend fun proxyServerApply(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.APPLY, accessToken, JsonBody(), idempotencyKey)
    override suspend fun proxyServerRollback(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.ROLLBACK, accessToken, JsonBody(), idempotencyKey)
    override suspend fun proxyServerRecover(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.RECOVERY, accessToken, JsonBody(), idempotencyKey)
    override suspend fun proxyServerRuntime(serverUrl: String, accessToken: String, action: ProxyServerRuntimeAction, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.runtimeAction(action), accessToken, JsonBody(), idempotencyKey)
    override suspend fun proxyServerInstall(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.RUNTIME_INSTALL, accessToken, JsonBody(), idempotencyKey)
    override suspend fun proxyServerUpgrade(serverUrl: String, accessToken: String, version: String, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.RUNTIME_UPGRADE, accessToken, JsonBody().string("version", version.trim()), idempotencyKey)
    override suspend fun proxyServerUninstall(serverUrl: String, accessToken: String, keepData: Boolean, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.RUNTIME_UNINSTALL, accessToken, JsonBody().bool("keepData", keepData), idempotencyKey)
    override suspend fun proxyServerSaveConfiguration(serverUrl: String, accessToken: String, request: SaveProxyServerConfiguration, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("PUT", serverUrl, ProxyServerRoutes.CONFIGURATION, accessToken, request.body(), idempotencyKey)
    override suspend fun proxyServerSavePrincipal(serverUrl: String, accessToken: String, id: String?, request: SaveProxyServerPrincipal, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation(if (id == null) "POST" else "PUT", serverUrl,
            id?.let(ProxyServerRoutes::principal) ?: ProxyServerRoutes.PRINCIPALS, accessToken, request.body(), idempotencyKey)
    override suspend fun proxyServerDeletePrincipal(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("DELETE", serverUrl, ProxyServerRoutes.principal(id), accessToken, request.body(), idempotencyKey)
    override suspend fun proxyServerDeleteSubscription(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.subscription(id) + "/removal/apply", accessToken, request.body(), idempotencyKey)
    override suspend fun proxyServerSaveCredential(serverUrl: String, accessToken: String, id: String?, request: SaveProxyServerCredential, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation(if (id == null) "POST" else "PUT", serverUrl,
            id?.let(ProxyServerRoutes::credential) ?: ProxyServerRoutes.CREDENTIALS, accessToken, request.body(), idempotencyKey)
    override suspend fun proxyServerRotateCredential(serverUrl: String, accessToken: String, id: String, request: RotateProxyServerCredential, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("POST", serverUrl, ProxyServerRoutes.rotate(id), accessToken, request.body(), idempotencyKey)
    override suspend fun reviewInboundRetirement(serverUrl: String, accessToken: String, revision: Long) =
        uninstall(serverUrl, accessToken, ProxyServerRoutes.RETIREMENT + "/review", null, 200) {
            InboundRetirementWire.review(it, revision)
        }

    override suspend fun confirmInboundRetirement(serverUrl: String, accessToken: String, review: InboundRetirementReview) =
        uninstall(serverUrl, accessToken, ProxyServerRoutes.RETIREMENT + "/confirm", review.request(), 200) {
            InboundRetirementWire.receipt(it, review)
        }

    override suspend fun inboundRetirementReceipt(serverUrl: String, accessToken: String, review: InboundRetirementReview): ApiResult<Unit> {
        require(review.plan.matches(Regex("uplan-[a-f0-9]{32}")))
        return when (val result = execute("GET", serverUrl, ProxyServerRoutes.RETIREMENT + "/receipts/" + review.plan,
            accessToken, null, sensitive = true, expectedStatus = 200)) {
            is ApiResult.Success -> runCatching { InboundRetirementWire.receipt(result.value, review); ApiResult.Success(Unit) }
                .getOrElse { ApiResult.Transport(null) }
            else -> ApiResult.Transport(null)
        }
    }

    override suspend fun reviewInboundUninstall(serverUrl: String, accessToken: String, target: InboundRemovalTarget) =
        uninstall(serverUrl, accessToken, target.itemRoute + "/uninstall/review", null, 200) {
            InboundUninstallWire.review(it, target)
        }

    override suspend fun authorizeInboundUninstall(serverUrl: String, accessToken: String, review: InboundUninstallReview) =
        uninstall(serverUrl, accessToken, review.target.itemRoute + "/uninstall/authorize",
            review.request(), 200) { InboundUninstallWire.grant(it, review) }

    override suspend fun revokeInboundUninstall(serverUrl: String, accessToken: String, grant: InboundUninstallGrant) =
        uninstall(serverUrl, accessToken, grant.review.target.collection + "/uninstall/revoke",
            JsonBody().string("authorizationId", grant.id), 204) { require(it.isEmpty()) }

    override suspend fun proxyServerDeleteCredential(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("DELETE", serverUrl, ProxyServerRoutes.credential(id), accessToken, request.body(), idempotencyKey)
    override suspend fun proxyServerExportFormats(serverUrl: String, accessToken: String, credentialId: String): ApiResult<List<ProxyServerExportOption>> =
        proxyServerRead(serverUrl, accessToken, ProxyServerRoutes.exportFormats(credentialId), ProxyServerWire::exportFormats)
    override suspend fun proxyServerExport(serverUrl: String, accessToken: String, credentialId: String, request: ProxyServerExportRequest): ApiResult<ProxyServerExport> =
        proxyServerRead(serverUrl, accessToken, ProxyServerRoutes.export(credentialId), ProxyServerWire::export, "POST", request.body())
    override suspend fun proxyServerIssueSubscription(serverUrl: String, accessToken: String, request: IssueProxyServerSubscription, idempotencyKey: String): ApiResult<ProxyServerSubscriptionIssued> =
        proxyServerQueued("POST", serverUrl, ProxyServerRoutes.SUBSCRIPTIONS, accessToken, request.body(), idempotencyKey, ProxyServerWire::issued)
    override suspend fun proxyServerRevokeSubscription(serverUrl: String, accessToken: String, id: String, idempotencyKey: String): ApiResult<String> =
        proxyServerMutation("DELETE", serverUrl, ProxyServerRoutes.subscription(id), accessToken, JsonBody(), idempotencyKey)

    private suspend fun <T> proxyServerRead(serverUrl: String, accessToken: String, route: String, parse: (String) -> T,
        method: String = "GET", body: JsonBody? = null): ApiResult<T> = when (val result = execute(method, serverUrl, route, accessToken, body)) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed Proxy Server response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    private suspend fun proxyServerMutation(method: String, serverUrl: String, route: String, accessToken: String,
        body: JsonBody, idempotencyKey: String): ApiResult<String> =
        proxyServerQueued(method, serverUrl, route, accessToken, body, idempotencyKey, ProxyWire::accepted)

    private suspend fun <T> proxyServerQueued(method: String, serverUrl: String, route: String, accessToken: String,
        body: JsonBody, idempotencyKey: String, parse: (String) -> T): ApiResult<T> =
        when (val result = execute(method, serverUrl, route, accessToken, body, mapOf("Idempotency-Key" to idempotencyKey))) {
            is ApiResult.Success -> runCatching { parse(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed Proxy Server response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    override suspend fun outboundProxyStatus(serverUrl: String, accessToken: String): ApiResult<OutboundProxyStatus> =
        outboundProxyCall(serverUrl, accessToken, "", null, OutboundProxyWire::status)

    override suspend fun reviewOutboundProxy(serverUrl: String, accessToken: String, change: OutboundProxyChange) =
        outboundProxyCall(serverUrl, accessToken, "/review", OutboundProxyWire.request(change)) { OutboundProxyWire.review(it, change) }

    override suspend fun applyOutboundProxy(serverUrl: String, accessToken: String, review: OutboundProxyReview) =
        outboundProxyCall(serverUrl, accessToken, "/apply", OutboundProxyWire.commit(review)) {
            DockerResourceWire.receipt(it, review.operationId)
        }

    override suspend fun outboundProxyReceipt(serverUrl: String, accessToken: String, operationId: String) =
        outboundProxyCall(serverUrl, accessToken, "/operations/" + InstallationRoutes.canonicalId(operationId), null) {
            DockerResourceWire.receipt(it, operationId)
        }

    private suspend fun <T> outboundProxyCall(serverUrl: String, accessToken: String, suffix: String, body: JsonBody?,
        decode: (String) -> T): ApiResult<T> =
        when (val result = execute(if (body == null) "GET" else "POST", serverUrl, OutboundProxyWire.ROUTE + suffix, accessToken, body)) {
            is ApiResult.Success -> runCatching { decode(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport(null) })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
}
