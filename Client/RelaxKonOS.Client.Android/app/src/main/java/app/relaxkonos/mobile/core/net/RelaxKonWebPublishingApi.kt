package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.deploymentMutation
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingCall
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingRead

interface RelaxKonWebPublishingGateway {
    suspend fun publicationReceipt(serverUrl: String, accessToken: String, instance: String, operationId: String): ApiResult<PublicationReceipt>
    suspend fun acknowledgePublication(serverUrl: String, accessToken: String, instance: String, operationId: String, revision: String): ApiResult<PublicationReceipt>
    suspend fun previewPublication(serverUrl: String, accessToken: String, intent: PublicationIntent): ApiResult<PublicationReview>
    suspend fun commitPublication(serverUrl: String, accessToken: String, review: PublicationReview): ApiResult<WebServerSite?>
    suspend fun previewNativeField(serverUrl: String, accessToken: String, intent: NginxFieldIntent): ApiResult<NginxFieldReview>
    suspend fun applyNativeField(serverUrl: String, accessToken: String, review: NginxFieldReview, id: String): ApiResult<NginxFieldReceipt>
    suspend fun nativeFieldReceipt(serverUrl: String, accessToken: String, id: String): ApiResult<NginxFieldReceipt>
    suspend fun nativeNginx(serverUrl: String, accessToken: String): ApiResult<NginxObservation<NginxInstance>>
    suspend fun nativeNginxSites(serverUrl: String, accessToken: String, ref: String): ApiResult<NginxObservation<NginxSite>>
    suspend fun discoverWebServers(serverUrl: String, accessToken: String): ApiResult<List<WebServer>>
    suspend fun webServerCandidates(serverUrl: String, accessToken: String): ApiResult<List<WebServerCandidate>>
    suspend fun webServerInstallCatalog(serverUrl: String, accessToken: String): ApiResult<WebServerInstallCatalog>
    suspend fun webServerInstallDownload(serverUrl: String, accessToken: String, version: String): ApiResult<WebServerInstallDownload>
    suspend fun integrateWebServer(serverUrl: String, accessToken: String, candidateId: String, confirmed: Boolean,
        idempotencyKey: String): ApiResult<WebServerOperation>
    suspend fun webServerLifecycle(serverUrl: String, accessToken: String, instanceId: String, action: WebServerAction,
        idempotencyKey: String): ApiResult<WebServerOperation>
    suspend fun webServerOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<WebServerOperation>
    suspend fun cancelWebServerOperation(serverUrl: String, accessToken: String, operationId: String,
        idempotencyKey: String): ApiResult<WebServerOperation>

    suspend fun webServers(serverUrl: String, accessToken: String): ApiResult<List<WebServer>> = ApiResult.Transport("Web servers are unavailable.")
    suspend fun webServerStatus(serverUrl: String, accessToken: String, instanceId: String): ApiResult<WebServerStatus> = ApiResult.Transport("Web server status is unavailable.")
    /** A server-side syntax check: it does not write, reload, or start the web server. */
    suspend fun webServerConfigTest(serverUrl: String, accessToken: String, instanceId: String): ApiResult<WebServerConfigTest> = ApiResult.Transport("Web server configuration diagnostics are unavailable.")
    suspend fun webServerPublications(serverUrl: String, accessToken: String, instanceId: String): ApiResult<NginxPublicationRecords> = ApiResult.Transport("Web server sites are unavailable.")
    suspend fun certificates(serverUrl: String, accessToken: String): ApiResult<List<ManagedCertificate>> = ApiResult.Transport("Certificates are unavailable.")

    suspend fun certificate(serverUrl: String, accessToken: String, id: String): ApiResult<ManagedCertificate>
    suspend fun kestrelCertificateDeployment(serverUrl: String, accessToken: String, id: String): ApiResult<KestrelCertificateDeployment>
    suspend fun certificatePreflight(serverUrl: String, accessToken: String, domains: List<String>, challenge: CertificateChallenge): ApiResult<CertificatePreflight>
    suspend fun retainedNginx(serverUrl: String, accessToken: String): ApiResult<List<RetainedNginx>>
    suspend fun reviewRetainedNginx(serverUrl: String, accessToken: String, target: RetainedNginx): ApiResult<NginxRetentionReview>
    suspend fun authorizeRetainedNginx(serverUrl: String, accessToken: String, review: NginxRetentionReview): ApiResult<NginxRetentionGrant>
    suspend fun revokeRetainedNginx(serverUrl: String, accessToken: String, grant: NginxRetentionGrant): ApiResult<Unit>
    suspend fun retainedNginxReceipt(serverUrl: String, accessToken: String, plan: String): ApiResult<NginxRemovalReceipt>

    suspend fun reviewCertificateUninstall(serverUrl: String, accessToken: String, certificate: ManagedCertificate): ApiResult<CertificateUninstallReview>
    suspend fun authorizeCertificateUninstall(serverUrl: String, accessToken: String, review: CertificateUninstallReview): ApiResult<CertificateUninstallGrant>
    suspend fun revokeCertificateUninstall(serverUrl: String, accessToken: String, grant: CertificateUninstallGrant): ApiResult<Unit>
    suspend fun certificateMutation(serverUrl: String, accessToken: String, action: CertificateAction, id: String?, body: JsonBody, idempotencyKey: String): ApiResult<CertificateOperation>
    suspend fun certificateRecovery(serverUrl: String, accessToken: String, operationId: String,
        action: CertificateRecoveryRead): ApiResult<CertificateRecoveryEvidence> = ApiResult.Transport(null)
    suspend fun applyCertificateRecovery(serverUrl: String, accessToken: String, operationId: String,
        planToken: String): ApiResult<CertificateRecoveryEvidence> = ApiResult.Transport(null)
    suspend fun certificateOperation(serverUrl: String, accessToken: String, id: String): ApiResult<CertificateOperation>
    suspend fun cancelCertificateOperation(serverUrl: String, accessToken: String, id: String): ApiResult<CertificateOperation>
    suspend fun publishWebsite(serverUrl: String, accessToken: String, request: WebsitePublishRequest, idempotencyKey: String): ApiResult<WebsitePublicationOperation> = ApiResult.Transport("Website publishing is unavailable.")
    suspend fun websitePublicationHistory(serverUrl: String, accessToken: String, applicationId: String): ApiResult<List<WebsitePublicationOperation>> = ApiResult.Transport("Website publishing history is unavailable.")
    suspend fun recoverWebsiteBootstrap(serverUrl: String, accessToken: String, id: String, action: BootstrapRecovery): ApiResult<WebsitePublicationOperation> =
        ApiResult.Transport(null)
    suspend fun compensateWebServer(serverUrl: String, accessToken: String, operation: WebServerOperation): ApiResult<WebServerOperation> =
        ApiResult.Transport(null)
    suspend fun websitePublication(serverUrl: String, accessToken: String, operationId: String): ApiResult<WebsitePublicationOperation> = ApiResult.Transport("Website publishing operation is unavailable.")
}

internal object RelaxKonWebPublishingApi : RelaxKonWebPublishingGateway {
    override suspend fun certificate(serverUrl: String, accessToken: String, id: String): ApiResult<ManagedCertificate> =
        webPublishingCall("GET", serverUrl, CertificateRoutes.certificate(id), accessToken, null, CertificateWire::certificate)
    override suspend fun kestrelCertificateDeployment(serverUrl: String, accessToken: String, id: String): ApiResult<KestrelCertificateDeployment> =
        webPublishingCall("GET", serverUrl, CertificateRoutes.kestrel(id), accessToken, null, CertificateWire::kestrel)
    override suspend fun certificatePreflight(serverUrl: String, accessToken: String, domains: List<String>, challenge: CertificateChallenge): ApiResult<CertificatePreflight> =
        webPublishingCall("POST", serverUrl, CertificateRoutes.PREFLIGHT, accessToken,
            JsonBody().raw("domains", org.json.JSONArray(domains).toString()).string("challengeType", challenge.wire), CertificateWire::preflight)
    private suspend fun <T> uninstall(url: String, token: String, path: String, body: JsonBody?, status: Int,
        parse: (String) -> T): ApiResult<T> = when (val result = execute("POST", url, path, token, body,
            sensitive = true, expectedStatus = status)) {
        is ApiResult.Success -> runCatching { ApiResult.Success(parse(result.value)) }.getOrElse { ApiResult.Transport(null) }
        is ApiResult.Problem -> ApiResult.Problem(result.status, result.code, null)
        else -> ApiResult.Transport(null)
    }

    private suspend fun <T> getRetention(url: String, token: String, path: String, parse: (String) -> T): ApiResult<T> =
        when (val result = execute("GET", url, path, token, null, sensitive = true, expectedStatus = 200)) {
            is ApiResult.Success -> runCatching { ApiResult.Success(parse(result.value)) }.getOrElse { ApiResult.Transport(null) }
            is ApiResult.Problem -> ApiResult.Problem(result.status, result.code, null)
            else -> ApiResult.Transport(null)
        }

    override suspend fun retainedNginx(serverUrl: String, accessToken: String): ApiResult<List<RetainedNginx>> =
        getRetention(serverUrl, accessToken, NginxRetentionWire.root, NginxRetentionWire::inventory)
    override suspend fun reviewRetainedNginx(serverUrl: String, accessToken: String, target: RetainedNginx): ApiResult<NginxRetentionReview> =
        uninstall(serverUrl, accessToken, NginxRetentionWire.targetPath(target) + "/review", null, 200) {
            NginxRetentionWire.review(it, target)
        }
    override suspend fun authorizeRetainedNginx(serverUrl: String, accessToken: String, review: NginxRetentionReview): ApiResult<NginxRetentionGrant> =
        uninstall(serverUrl, accessToken, NginxRetentionWire.targetPath(review.target) + "/authorize", review.request(), 200) {
            NginxRetentionWire.grant(it, review)
        }
    override suspend fun revokeRetainedNginx(serverUrl: String, accessToken: String, grant: NginxRetentionGrant): ApiResult<Unit> =
        uninstall(serverUrl, accessToken, NginxRetentionWire.root + "/uninstall/revoke",
            JsonBody().string("authorizationId", grant.code), 204) { require(it.isEmpty()) }
    override suspend fun retainedNginxReceipt(serverUrl: String, accessToken: String, plan: String): ApiResult<NginxRemovalReceipt> =
        getRetention(serverUrl, accessToken, NginxRetentionWire.receiptPath(plan)) { NginxRetentionWire.receipt(it, plan) }

    override suspend fun reviewCertificateUninstall(serverUrl: String, accessToken: String, certificate: ManagedCertificate) =
        uninstall(serverUrl, accessToken, CertificateRoutes.certificate(certificate.id) + "/uninstall/review", null, 200) {
            CertificateUninstallWire.review(it, certificate)
        }

    override suspend fun authorizeCertificateUninstall(serverUrl: String, accessToken: String, review: CertificateUninstallReview) =
        uninstall(serverUrl, accessToken, CertificateRoutes.certificate(review.certificate.id) + "/uninstall/authorize",
            review.request(), 200) { CertificateUninstallWire.grant(it, review) }

    override suspend fun revokeCertificateUninstall(serverUrl: String, accessToken: String, grant: CertificateUninstallGrant) =
        uninstall(serverUrl, accessToken, CertificateRoutes.ROOT + "/uninstall/revoke",
            JsonBody().string("authorizationId", grant.id), 204) { require(it.isEmpty()) }

    override suspend fun certificateMutation(serverUrl: String, accessToken: String, action: CertificateAction, id: String?, body: JsonBody,
        idempotencyKey: String): ApiResult<CertificateOperation> = deploymentMutation(if (action == CertificateAction.Delete) "DELETE" else "POST",
            serverUrl, CertificateRoutes.mutation(action, id), accessToken, body, idempotencyKey, CertificateWire::operation)
    override suspend fun certificateRecovery(serverUrl: String, accessToken: String, operationId: String,
        action: CertificateRecoveryRead): ApiResult<CertificateRecoveryEvidence> =
        webPublishingRead(serverUrl, accessToken, CertificateRoutes.order(operationId) + action.path) {
            CertificateWire.recovery(it, action.statusField)
        }

    override suspend fun applyCertificateRecovery(serverUrl: String, accessToken: String, operationId: String,
        planToken: String): ApiResult<CertificateRecoveryEvidence> =
        webPublishingCall("POST", serverUrl, CertificateRoutes.order(operationId) + "/certificate/kestrel-recovery",
            accessToken, JsonBody().string("planToken", planToken).bool("confirmed", true), CertificateWire::recoveryResult)

    override suspend fun certificateOperation(serverUrl: String, accessToken: String, id: String): ApiResult<CertificateOperation> =
        webPublishingCall("GET", serverUrl, CertificateRoutes.operation(id), accessToken, null, CertificateWire::operation)
    override suspend fun cancelCertificateOperation(serverUrl: String, accessToken: String, id: String): ApiResult<CertificateOperation> =
        webPublishingCall("POST", serverUrl, CertificateRoutes.cancel(id), accessToken, JsonBody(), CertificateWire::operation)

    override suspend fun previewPublication(serverUrl: String, accessToken: String, intent: PublicationIntent) =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.publications(intent.instance) + "/preview",
            accessToken, intent.body()) { PublicationWire.review(intent, it) }
    override suspend fun commitPublication(serverUrl: String, accessToken: String, review: PublicationReview) =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.publications(review.intent.instance) + "/commit",
            accessToken, review.commit()) { PublicationWire.result(review, it) }
    override suspend fun publicationReceipt(serverUrl: String, accessToken: String, instance: String, operationId: String) =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.publications(instance) + "/operations/" +
            publicationId(operationId)) { PublicationWire.receipt(operationId, it) }
    override suspend fun acknowledgePublication(serverUrl: String, accessToken: String, instance: String, operationId: String, revision: String) =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.publications(instance) + "/operations/" +
            publicationId(operationId) + "/acknowledge", accessToken, JsonBody().bool("confirmed", true)
                .string("expectedRevision", revision)) { PublicationWire.receipt(operationId, it) }
    override suspend fun previewNativeField(serverUrl: String, accessToken: String, intent: NginxFieldIntent) =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.nativeNginxSites(intent.instance) + "/preview",
            accessToken, intent.body()) { NativeNginxWire.review(intent,it) }
    override suspend fun applyNativeField(serverUrl: String, accessToken: String, review: NginxFieldReview, id: String) =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.nativeNginxSites(review.intent.instance), accessToken,
            JsonBody().string("operationId", InstallationRoutes.canonicalId(id)).string("reviewId", review.reviewId)
                .objectField("intent", review.intent.body())) { NativeNginxWire.receipt(id,it) }
    override suspend fun nativeFieldReceipt(serverUrl: String, accessToken: String, id: String) =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.nativeNginx() + "/operations/" +
            InstallationRoutes.canonicalId(id)) { NativeNginxWire.receipt(id,it) }
    override suspend fun nativeNginx(serverUrl: String, accessToken: String) =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.nativeNginx(), NativeNginxWire::instances)
    override suspend fun nativeNginxSites(serverUrl: String, accessToken: String, ref: String) =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.nativeNginxSites(ref), NativeNginxWire::sites)
    override suspend fun discoverWebServers(serverUrl: String, accessToken: String): ApiResult<List<WebServer>> =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.discover(), accessToken, JsonBody(), WebPublishingWire::servers)
    override suspend fun webServerCandidates(serverUrl: String, accessToken: String): ApiResult<List<WebServerCandidate>> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.candidates(), WebPublishingWire::candidates)
    override suspend fun webServerInstallCatalog(serverUrl: String, accessToken: String): ApiResult<WebServerInstallCatalog> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.catalog(), WebPublishingWire::catalog)
    override suspend fun webServerInstallDownload(serverUrl: String, accessToken: String, version: String): ApiResult<WebServerInstallDownload> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.installDownload(version), WebPublishingWire::installDownload)
    override suspend fun integrateWebServer(serverUrl: String, accessToken: String, candidateId: String, confirmed: Boolean,
        idempotencyKey: String): ApiResult<WebServerOperation> = webPublishingMutation(serverUrl, accessToken,
        WebPublishingRoutes.integrate(candidateId), JsonBody().bool("confirmed", confirmed), idempotencyKey, WebPublishingWire::operation)
    override suspend fun webServerLifecycle(serverUrl: String, accessToken: String, instanceId: String, action: WebServerAction,
        idempotencyKey: String): ApiResult<WebServerOperation> = webPublishingMutation(serverUrl, accessToken,
        WebPublishingRoutes.lifecycle(instanceId, action), JsonBody(), idempotencyKey, WebPublishingWire::operation)
    override suspend fun webServerOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<WebServerOperation> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.operation(operationId), WebPublishingWire::operation)
    override suspend fun cancelWebServerOperation(serverUrl: String, accessToken: String, operationId: String,
        idempotencyKey: String): ApiResult<WebServerOperation> = webPublishingMutation(serverUrl, accessToken,
        WebPublishingRoutes.cancel(operationId), JsonBody(), idempotencyKey, WebPublishingWire::operation)

    override suspend fun webServers(serverUrl: String, accessToken: String): ApiResult<List<WebServer>> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.servers(), WebPublishingWire::servers)

    override suspend fun webServerStatus(serverUrl: String, accessToken: String, instanceId: String): ApiResult<WebServerStatus> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.status(instanceId), WebPublishingWire::status)

    override suspend fun webServerConfigTest(serverUrl: String, accessToken: String, instanceId: String): ApiResult<WebServerConfigTest> =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.testConfiguration(instanceId), accessToken, JsonBody(), WebPublishingWire::configTest)

    override suspend fun webServerPublications(serverUrl: String, accessToken: String, instanceId: String): ApiResult<NginxPublicationRecords> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.publications(instanceId)) { PublicationWire.records(instanceId, it) }

    override suspend fun certificates(serverUrl: String, accessToken: String): ApiResult<List<ManagedCertificate>> =
        webPublishingRead(serverUrl, accessToken, CertificateRoutes.ROOT, CertificateWire::list)

    override suspend fun publishWebsite(
        serverUrl: String, accessToken: String, request: WebsitePublishRequest, idempotencyKey: String,
    ): ApiResult<WebsitePublicationOperation> = webPublishingMutation(
        serverUrl, accessToken, WebPublishingRoutes.publish(),
        JsonBody().string("applicationId", request.applicationId).string("webServerId", request.webServerId)
            .string("domain", request.domain.trim()).string("certificateId", request.certificateId)
            .string("contactEmail", request.contactEmail?.trim()?.takeIf(String::isNotEmpty))
            .bool("acceptedTerms", request.acceptedTerms)
            .bool("publicReachabilityConfirmed", request.publicReachabilityConfirmed)
            .bool("confirmed", request.confirmed),
        idempotencyKey, WebPublishingWire::publication,
    )

    override suspend fun websitePublicationHistory(serverUrl: String, accessToken: String, applicationId: String): ApiResult<List<WebsitePublicationOperation>> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.publicationHistory(applicationId), WebPublishingWire::publicationHistory)

    override suspend fun recoverWebsiteBootstrap(serverUrl: String, accessToken: String, id: String, action: BootstrapRecovery): ApiResult<WebsitePublicationOperation> =
        webPublishingCall("POST", serverUrl, WebPublishingRoutes.recoverBootstrap(id, action), accessToken, JsonBody(), WebPublishingWire::publication)

    override suspend fun compensateWebServer(serverUrl: String, accessToken: String, operation: WebServerOperation): ApiResult<WebServerOperation> =
        webPublishingCall("POST", serverUrl, "${WebPublishingRoutes.operation(operation.operationId)}/${requireNotNull(operation.compensationRoute())}",
            accessToken, JsonBody().bool("confirmed", true), WebPublishingWire::operation)

    override suspend fun websitePublication(serverUrl: String, accessToken: String, operationId: String): ApiResult<WebsitePublicationOperation> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.publication(operationId), WebPublishingWire::publication)

    private suspend fun <T> webPublishingMutation(
        serverUrl: String, accessToken: String, route: String, body: JsonBody, idempotencyKey: String, parse: (String) -> T,
    ): ApiResult<T> = when (val result = execute("POST", serverUrl, route, accessToken, body, mapOf("Idempotency-Key" to idempotencyKey))) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed website publication operation.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }
}
