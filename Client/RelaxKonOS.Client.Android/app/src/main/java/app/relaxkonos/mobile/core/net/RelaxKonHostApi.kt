package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.encodeUrlValue
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingCall
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingRead
import org.json.JSONArray
import org.json.JSONObject

interface RelaxKonHostGateway {
    suspend fun databaseInstances(serverUrl: String, accessToken: String, engine: DatabaseEngine): ApiResult<DatabaseList<DatabaseInstance>>
    suspend fun testDatabase(serverUrl: String, accessToken: String, instance: DatabaseInstance): ApiResult<DatabaseProbe>
    suspend fun databaseObjects(serverUrl: String, accessToken: String, connection: DatabaseConnection): ApiResult<DatabaseList<DatabaseObject>>

    suspend fun hostTime(serverUrl: String, accessToken: String): ApiResult<HostTimeSettings>
    suspend fun hostIdentity(serverUrl: String, accessToken: String): ApiResult<HostIdentitySettings>
    suspend fun hostEnvironmentTarget(serverUrl: String, accessToken: String, scope: HostEnvironmentScope): ApiResult<HostSettingsTarget>
    suspend fun hostEnvironment(serverUrl: String, accessToken: String, scope: HostEnvironmentScope): ApiResult<HostEnvironmentSettings>
    suspend fun previewHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind, expectedRevision: String, key: String,
        value: String?, scope: HostEnvironmentScope?, mutation: HostEnvironmentMutation?, confirmHighImpact: Boolean): ApiResult<HostSettingsPlan>
    suspend fun applyHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind, planId: String): ApiResult<HostSettingsOperation>
    suspend fun hostSettingsOperation(serverUrl: String, accessToken: String, id: String): ApiResult<HostSettingsOperation>
    suspend fun rollbackHostSettings(serverUrl: String, accessToken: String, id: String, expectedRevision: String): ApiResult<HostSettingsOperation>

    suspend fun smbStatus(serverUrl: String, accessToken: String): ApiResult<SmbStatus>
    suspend fun smbCapabilities(serverUrl: String, accessToken: String): ApiResult<SmbCapabilities>
    suspend fun smbShares(serverUrl: String, accessToken: String): ApiResult<SmbShareObservation>
    suspend fun smbCreationContext(serverUrl: String, accessToken: String, name: String, path: String): ApiResult<SmbCreationContext>
    suspend fun smbPreviewCreation(serverUrl: String, accessToken: String, intent: SmbCreationIntent): ApiResult<SmbCreationReview>
    suspend fun smbApplyCreation(serverUrl: String, accessToken: String, operationId: String, review: SmbCreationReview): ApiResult<SmbPatchReceipt>
    suspend fun smbPreviewPermissions(serverUrl: String, accessToken: String, intent: SmbPermissionIntent): ApiResult<SmbPermissionReview>
    suspend fun smbApplyPermissions(serverUrl: String, accessToken: String, operationId: String, review: SmbPermissionReview): ApiResult<SmbPatchReceipt>
    suspend fun smbPreviewPatch(serverUrl: String, accessToken: String, patch: SmbPatch): ApiResult<SmbPatchReview>
    suspend fun smbApplyPatch(serverUrl: String, accessToken: String, operationId: String, review: SmbPatchReview): ApiResult<SmbPatchReceipt>
    suspend fun smbPatchOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<SmbPatchReceipt>
    suspend fun smbPermissions(serverUrl: String, accessToken: String, shareRef: String): ApiResult<SmbPermissionDetails>
    suspend fun smbUsers(serverUrl: String, accessToken: String): ApiResult<List<SmbUser>>
    suspend fun smbConnection(serverUrl: String, accessToken: String): ApiResult<SmbConnection>
    suspend fun smbChange(serverUrl: String, accessToken: String, change: SmbChange, password: CharArray?): ApiResult<SmbReceipt>

    suspend fun firewallPolicy(serverUrl: String, accessToken: String): ApiResult<FirewallPolicy>
    suspend fun firewallRules(serverUrl: String, accessToken: String): ApiResult<FirewallRules>
    suspend fun reviewFirewall(serverUrl: String, accessToken: String, change: FirewallChange, revision: String): ApiResult<FirewallReview>
    suspend fun changeFirewall(serverUrl: String, accessToken: String, review: FirewallReview, id: java.util.UUID): ApiResult<FirewallResult>
    suspend fun firewallReceipt(serverUrl: String, accessToken: String, kind: FirewallChangeKind, id: java.util.UUID): ApiResult<FirewallResult>

    suspend fun terminalSettings(serverUrl: String, accessToken: String, workspaceId: String): ApiResult<TerminalSettings>
    suspend fun saveTerminalSettings(serverUrl: String, accessToken: String, workspaceId: String, settings: TerminalSettings): ApiResult<TerminalSettings>

    suspend fun performanceSnapshot(serverUrl: String, accessToken: String): ApiResult<PerformanceSnapshot>
    suspend fun performanceInfo(serverUrl: String, accessToken: String): ApiResult<PerformanceInfo>
    suspend fun performanceHistory(serverUrl: String, accessToken: String): ApiResult<List<PerformanceSnapshot>>
    suspend fun networkAddresses(serverUrl: String, accessToken: String): ApiResult<List<NetworkAddress>>

    suspend fun queryProcesses(
        serverUrl: String,
        accessToken: String,
        page: Int,
        pageSize: Int,
        filter: String?,
        sort: ProcessSort,
        descending: Boolean,
        elevated: Boolean = false,
    ): ApiResult<ProcessPage>

    suspend fun killProcess(serverUrl: String, accessToken: String, pid: Int, expectedStartTime: String, elevated: Boolean = false): ApiResult<ProcessKillResult>
}

internal object RelaxKonHostApi : RelaxKonHostGateway {
    override suspend fun databaseInstances(serverUrl: String, accessToken: String, engine: DatabaseEngine) =
        webPublishingRead(serverUrl, accessToken, engine.root + "/instances") { DatabaseWire.instances(engine, it) }

    override suspend fun testDatabase(serverUrl: String, accessToken: String, instance: DatabaseInstance) =
        webPublishingCall("POST", serverUrl, instance.engine.root + "/connections/test", accessToken,
            DatabaseWire.request(instance)) { DatabaseWire.probe(instance, it) }

    override suspend fun databaseObjects(serverUrl: String, accessToken: String, connection: DatabaseConnection): ApiResult<DatabaseList<DatabaseObject>> {
        require(connection.instance.canObserve)
        return webPublishingCall("POST", serverUrl, connection.instance.engine.root + "/objects", accessToken,
            DatabaseWire.request(connection.instance).string("connectionRef", connection.reference)) {
            DatabaseWire.objects(connection, it)
        }
    }

    override suspend fun hostTime(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, HostSettingsRoutes.ROOT + "/time", HostSettingsWire::time)
    override suspend fun hostIdentity(serverUrl: String, accessToken: String) = webPublishingRead(serverUrl, accessToken, HostSettingsRoutes.ROOT + "/identity", HostSettingsWire::identity)
    override suspend fun hostEnvironmentTarget(serverUrl: String, accessToken: String, scope: HostEnvironmentScope) = webPublishingRead(serverUrl, accessToken, HostSettingsRoutes.target(scope), HostSettingsWire::target)
    override suspend fun hostEnvironment(serverUrl: String, accessToken: String, scope: HostEnvironmentScope) = webPublishingRead(serverUrl, accessToken, HostSettingsRoutes.environment(scope), HostSettingsWire::environment)
    override suspend fun previewHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind, expectedRevision: String, key: String,
        value: String?, scope: HostEnvironmentScope?, mutation: HostEnvironmentMutation?, confirmHighImpact: Boolean): ApiResult<HostSettingsPlan> {
        require(HostSettingsRules.revision(expectedRevision) && key.length in 1..128 && key.none { it.isISOControl() })
        val body = JsonBody().string("expectedRevision", expectedRevision).string("idempotencyKey", key)
        when (kind) {
            HostSettingKind.Time -> body.raw("change", JSONObject().put("timeZoneId", requireNotNull(value)).toString())
            HostSettingKind.Identity -> body.raw("change", JSONObject().put("hostName", requireNotNull(value)).toString())
            HostSettingKind.Environment -> {
                val m = requireNotNull(mutation)
                body.string("scope", requireNotNull(scope).query).raw("change", JSONObject().put("confirmHighImpact", confirmHighImpact)
                    .put("changes", JSONArray().put(JSONObject().put("name", m.name).put("operation", if (m.delete) "delete" else "set")
                        .put("value", m.value ?: JSONObject.NULL).put("valueKind", if (m.expand) "expandString" else "string"))).toString())
            }
        }
        return webPublishingCall("POST", serverUrl, HostSettingsRoutes.ROOT + "/${kind.path}/preview", accessToken, body, HostSettingsWire::plan)
    }
    override suspend fun applyHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind, planId: String) =
        webPublishingCall("POST", serverUrl, HostSettingsRoutes.ROOT + "/${kind.path}/apply", accessToken,
            JsonBody().string("planId", HostSettingsRules.id(planId)), HostSettingsWire::operation)
    override suspend fun hostSettingsOperation(serverUrl: String, accessToken: String, id: String) =
        webPublishingRead(serverUrl, accessToken, HostSettingsRoutes.operation(id), HostSettingsWire::operation)
    override suspend fun rollbackHostSettings(serverUrl: String, accessToken: String, id: String, expectedRevision: String): ApiResult<HostSettingsOperation> {
        require(HostSettingsRules.revision(expectedRevision))
        return webPublishingCall("POST", serverUrl, HostSettingsRoutes.operation(id) + "/rollback", accessToken,
            JsonBody().string("expectedRevision", expectedRevision), HostSettingsWire::operation)
    }

    override suspend fun smbStatus(serverUrl: String, accessToken: String): ApiResult<SmbStatus> = webPublishingRead(serverUrl, accessToken, SmbRoutes.ROOT + "/status", SmbWire::status)
    override suspend fun smbCapabilities(serverUrl: String, accessToken: String): ApiResult<SmbCapabilities> = webPublishingRead(serverUrl, accessToken, SmbRoutes.ROOT + "/capabilities", SmbWire::capabilities)
    override suspend fun smbShares(serverUrl: String, accessToken: String): ApiResult<SmbShareObservation> = webPublishingRead(serverUrl, accessToken, SmbRoutes.ROOT + "/shares", SmbWire::shares)
    override suspend fun smbCreationContext(serverUrl: String, accessToken: String, name: String, path: String): ApiResult<SmbCreationContext> =
        webPublishingCall("POST", serverUrl, SmbRoutes.ROOT + "/shares/creation-context", accessToken,
            JsonBody().string("name", name).string("path", path)) { SmbCreationContext.read(it) }
    override suspend fun smbPreviewCreation(serverUrl: String, accessToken: String, intent: SmbCreationIntent): ApiResult<SmbCreationReview> =
        webPublishingCall("POST", serverUrl, SmbRoutes.ROOT + "/shares/preview", accessToken, intent.body()) {
            SmbCreationReview.read(it, intent)
        }
    override suspend fun smbApplyCreation(serverUrl: String, accessToken: String, operationId: String, review: SmbCreationReview): ApiResult<SmbPatchReceipt> =
        webPublishingCall("POST", serverUrl, SmbRoutes.ROOT + "/shares/apply", accessToken, review.body(operationId)) {
            SmbPatchWire.receipt(it, operationId)
        }
    override suspend fun smbPreviewPermissions(serverUrl: String, accessToken: String, intent: SmbPermissionIntent): ApiResult<SmbPermissionReview> =
        webPublishingCall("POST", serverUrl, SmbRoutes.permissions(intent.target.shareRef) + "/preview", accessToken, intent.body()) {
            SmbPermissionReview.read(it, intent)
        }
    override suspend fun smbApplyPermissions(serverUrl: String, accessToken: String, operationId: String, review: SmbPermissionReview): ApiResult<SmbPatchReceipt> =
        webPublishingCall("POST", serverUrl, SmbRoutes.permissions(review.target.shareRef) + "/apply", accessToken, review.body(operationId)) {
            SmbPatchWire.receipt(it, operationId)
        }
    override suspend fun smbPreviewPatch(serverUrl: String, accessToken: String, patch: SmbPatch): ApiResult<SmbPatchReview> =
        webPublishingCall("POST", serverUrl, SmbRoutes.ROOT + "/shares/preview", accessToken, patch.body()) { SmbPatchWire.review(it, patch) }
    override suspend fun smbApplyPatch(serverUrl: String, accessToken: String, operationId: String, review: SmbPatchReview): ApiResult<SmbPatchReceipt> =
        webPublishingCall("POST", serverUrl, SmbRoutes.ROOT + "/shares/apply", accessToken, review.body(operationId)) { SmbPatchWire.receipt(it, operationId) }
    override suspend fun smbPatchOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<SmbPatchReceipt> =
        webPublishingRead(serverUrl, accessToken, SmbRoutes.ROOT + "/operations/" + InstallationRoutes.canonicalId(operationId)) { SmbPatchWire.receipt(it, operationId) }
    override suspend fun smbPermissions(serverUrl: String, accessToken: String, shareRef: String): ApiResult<SmbPermissionDetails> =
        webPublishingRead(serverUrl, accessToken, SmbRoutes.permissions(shareRef)) { SmbWire.permissions(it, shareRef) }
    override suspend fun smbUsers(serverUrl: String, accessToken: String): ApiResult<List<SmbUser>> = webPublishingRead(serverUrl, accessToken, SmbRoutes.ROOT + "/users", SmbWire::users)
    override suspend fun smbConnection(serverUrl: String, accessToken: String): ApiResult<SmbConnection> = webPublishingRead(serverUrl, accessToken, SmbRoutes.ROOT + "/connection", SmbWire::connection)
    override suspend fun smbChange(serverUrl: String, accessToken: String, change: SmbChange, password: CharArray?): ApiResult<SmbReceipt> =
        webPublishingCall(SmbRoutes.method(change.kind), serverUrl, SmbRoutes.route(change), accessToken,
            if (change.kind == SmbChangeKind.Password) JsonBody().secret("password", requireNotNull(password)) else null, SmbWire::receipt)

    override suspend fun firewallPolicy(serverUrl: String, accessToken: String): ApiResult<FirewallPolicy> =
        webPublishingRead(serverUrl, accessToken, FirewallRoutes.ROOT + "/policy", FirewallWire::policy)
    override suspend fun firewallRules(serverUrl: String, accessToken: String): ApiResult<FirewallRules> =
        webPublishingRead(serverUrl, accessToken, FirewallRoutes.ROOT + "/rules", FirewallWire::rules)
    override suspend fun reviewFirewall(serverUrl: String, accessToken: String, change: FirewallChange, revision: String) =
        webPublishingCall("POST", serverUrl, "${FirewallRoutes.ROOT}/${change.route}/preview", accessToken,
            FirewallWire.body(change.intent(revision))) { FirewallWire.preview(it, change, revision) }
    override suspend fun changeFirewall(serverUrl: String, accessToken: String, review: FirewallReview, id: java.util.UUID): ApiResult<FirewallResult> {
        require(review.blockers.isEmpty() && review.expiresAt?.isAfter(java.time.Instant.now()) == true)
        val body = JsonBody().string("operationId", id.toString()).string("reviewId", requireNotNull(review.reviewId))
            .raw("change", review.change.intent(review.revision).toString())
        // The server can spend two minutes verifying or compensating a dispatched
        // change. A lost reply still goes through the pending receipt, never a retry.
        val result = execute("POST", serverUrl, "${FirewallRoutes.ROOT}/${review.change.route}/apply",
            accessToken, body, readTimeoutMillis = 150_000)
        return when (result) {
            is ApiResult.Success -> runCatching { FirewallWire.result(result.value, id) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed firewall response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    override suspend fun firewallReceipt(serverUrl: String, accessToken: String, kind: FirewallChangeKind, id: java.util.UUID): ApiResult<FirewallResult> {
        val prefix = if (kind.isRule) "" else "/policy"
        return webPublishingRead(serverUrl, accessToken, "${FirewallRoutes.ROOT}$prefix/operations/$id") { FirewallWire.result(it, id) }
    }

    override suspend fun terminalSettings(serverUrl: String, accessToken: String, workspaceId: String): ApiResult<TerminalSettings> =
        webPublishingRead(serverUrl, accessToken, TerminalSettingsWire.route(workspaceId), TerminalSettingsWire::parse)

    override suspend fun saveTerminalSettings(serverUrl: String, accessToken: String, workspaceId: String, settings: TerminalSettings): ApiResult<TerminalSettings> =
        when (val result = execute("PUT", serverUrl, TerminalSettingsWire.route(workspaceId), accessToken, TerminalSettingsWire.body(settings))) {
            is ApiResult.Success -> runCatching { TerminalSettingsWire.parse(result.value) }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed terminal settings.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    override suspend fun performanceSnapshot(serverUrl: String, accessToken: String): ApiResult<PerformanceSnapshot> =
        readPerformance(serverUrl, accessToken, SystemRoutes.PERFORMANCE_SNAPSHOT, PerformanceWire::snapshot)

    override suspend fun performanceInfo(serverUrl: String, accessToken: String): ApiResult<PerformanceInfo> =
        readPerformance(serverUrl, accessToken, SystemRoutes.PERFORMANCE_INFO, PerformanceWire::info)

    override suspend fun performanceHistory(serverUrl: String, accessToken: String): ApiResult<List<PerformanceSnapshot>> =
        readPerformance(serverUrl, accessToken, SystemRoutes.PERFORMANCE_HISTORY + "?seconds=60", PerformanceWire::history)

    override suspend fun networkAddresses(serverUrl: String, accessToken: String): ApiResult<List<NetworkAddress>> =
        readPerformance(serverUrl, accessToken, SystemRoutes.NETWORK_ADDRESSES, PerformanceWire::addresses)

    private suspend fun <T> readPerformance(url: String, token: String, route: String, parse: (String) -> T): ApiResult<T> =
        when (val result = execute("GET", url, route, token, null)) {
            is ApiResult.Success -> runCatching { parse(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed performance response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    override suspend fun queryProcesses(
        serverUrl: String,
        accessToken: String,
        page: Int,
        pageSize: Int,
        filter: String?,
        sort: ProcessSort,
        descending: Boolean,
        elevated: Boolean,
    ): ApiResult<ProcessPage> {
        require(page > 0 && pageSize in 1..500 && (filter?.length ?: 0) <= 512)
        val query = buildString {
            append("?page=").append(page)
            append("&pageSize=").append(pageSize)
            append("&sort=").append(sort.wireName).append("&direction=").append(if (descending) "desc" else "asc")
            append("&elevated=").append(elevated)
            if (!filter.isNullOrBlank()) {
                append("&filter=").append(encodeUrlValue(filter))
            }
        }
        return when (val parsed = execute("GET", serverUrl, SystemRoutes.PROCESS_QUERY + query, accessToken, null)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> runCatching { SystemProcessWire.page(parsed.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed process page.") })
        }
    }

    override suspend fun killProcess(serverUrl: String, accessToken: String, pid: Int, expectedStartTime: String, elevated: Boolean): ApiResult<ProcessKillResult> {
        require(pid > 0); SystemProcessWire.startTime(expectedStartTime)
        return when (val result = execute("DELETE", serverUrl, SystemRoutes.processKill(pid), accessToken,
            JsonBody().string("expectedStartTime", expectedStartTime).bool("elevated", elevated))) {
            is ApiResult.Success -> runCatching { SystemProcessWire.kill(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed process termination receipt.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
}
