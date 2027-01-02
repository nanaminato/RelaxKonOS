package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

class ProxyRepository(private val gateway: RelaxKonGateway, private val session: AuthSession,
    private val index: OperationIndex, private val journal: ProxyRequestJournal) {
    private val mutations = Mutex()
    suspend fun runtime(owner: SessionState.Active, method: String, route: String, body: JsonBody? = null, key: String? = null) =
        read(owner) { u, t -> gateway.managedRuntime(u, t, method, route, body, key) }

    fun pending(owner: SessionState.Active) = journal.pending(owner.also(::verify))
    suspend fun overview(owner: SessionState.Active) = read(owner, gateway::proxyOverview)
    suspend fun profiles(owner: SessionState.Active) = read(owner, gateway::proxyProfiles)
    suspend fun subscriptions(owner: SessionState.Active) = read(owner, gateway::proxySubscriptions)
    suspend fun groups(owner: SessionState.Active) = read(owner, gateway::proxyGroups)
    suspend fun controllerConfiguration(owner: SessionState.Active) = read(owner, gateway::proxyControllerConfiguration)
    suspend fun downloadOptions(owner: SessionState.Active) = read(owner, gateway::proxyDownloadOptions)
    suspend fun settings(owner: SessionState.Active) = read(owner, gateway::proxySettings)
    suspend fun recovery(owner: SessionState.Active) = read(owner, gateway::proxyRecovery)
    suspend fun traffic(owner: SessionState.Active) = read(owner, gateway::proxyTraffic)
    suspend fun connections(owner: SessionState.Active) = read(owner, gateway::proxyConnections)
    suspend fun logs(owner: SessionState.Active) = read(owner, gateway::proxyLogs)
    suspend fun resources(owner: SessionState.Active) = read(owner, gateway::runtimeResources)
    suspend fun saveSettings(owner: SessionState.Active, settings: ProxySettings) = mutate(owner, ProxyWrite.Settings, null) { u, t -> gateway.saveProxySettings(u, t, settings) }
    suspend fun closeConnection(owner: SessionState.Active, id: String) = mutate(owner, ProxyWrite.Connection, null) { u, t -> gateway.closeProxyConnection(u, t, id) }
    suspend fun operation(owner: SessionState.Active, id: String): ApiResult<ProxyOperation> {
        val canonical = InstallationRoutes.canonicalId(id)
        return read(owner) { u, t -> gateway.proxyOperation(u, t, canonical) }.let { result ->
            if (result is ApiResult.Success) {
                if (result.value.operationId != canonical) return@let ApiResult.Transport(null)
                index.record(owner, OperationDomain.Proxy, result.value.kind, canonical)
            }; result
        }
    }
    suspend fun queue(owner: SessionState.Active, action: ProxyAction, target: String? = null) = mutations.withLock {
        manage(owner); val pending = journal.begin(owner, action, target?.let(InstallationRoutes::canonicalId)); submit(owner, pending)
    }
    suspend fun resume(owner: SessionState.Active, pending: PendingProxyRequest) = mutations.withLock {
        manage(owner); require(pending in journal.pending(owner) && pending.action != null)
        // Read current host state before explicit replay with the original key.
        if (pending.action != ProxyAction.EmergencyDisableTun) {
            val facts = overview(owner)
            if (facts !is ApiResult.Success) return@withLock when (facts) { is ApiResult.Problem -> facts; is ApiResult.Transport -> facts; else -> error("Unreachable") }
        }
        submit(owner, pending)
    }
    private suspend fun submit(owner: SessionState.Active, pending: PendingProxyRequest): ApiResult<ProxyOperation> {
        val action = requireNotNull(pending.action)
        val accepted = read(owner) { u, t -> gateway.proxyQueue(u, t, action, pending.target, pending.key) }
        return when (accepted) {
            is ApiResult.Success -> {
                // Save ID before dropping the request key; querying failure never loses the accepted task.
                index.record(owner, OperationDomain.Proxy, action.kind, accepted.value); journal.complete(pending)
                operation(owner, accepted.value).let { result ->
                    if (result is ApiResult.Success && result.value.kind != action.kind) ApiResult.Transport(null) else result
                }
            }
            is ApiResult.Problem -> accepted.also { if (it.status in setOf(400, 401, 403)) journal.complete(pending) }
            is ApiResult.Transport -> accepted
        }
    }
    suspend fun saveProfile(owner: SessionState.Active, id: String?, request: ProxyProfileRequest) = mutate(owner, ProxyWrite.Profile, id) { u, t -> gateway.saveProxyProfile(u, t, id, request) }
    suspend fun activateProfile(owner: SessionState.Active, id: String) = mutate(owner, ProxyWrite.Activate, id) { u, t -> gateway.activateProxyProfile(u, t, id) }
    suspend fun apply(owner: SessionState.Active, id: String, yaml: String) = mutate(owner, ProxyWrite.Configuration, id) { u, t -> gateway.applyProxyConfiguration(u, t, id, yaml) }
    fun canTransfer(owner: SessionState.Active) = session.state.value === owner && owner.controller &&
        owner.privilegedOperations && ServerCapabilities.PROXY in owner.capabilities

    suspend fun backup(owner: SessionState.Active, id: String): ApiResult<ByteArray> {
        verify(owner)
        require(canTransfer(owner))
        val key = InstallationRoutes.canonicalId(id)
        return read(owner) { u, t -> gateway.backupProxySubscription(u, t, key) }.let { result ->
            if (result is ApiResult.Success && result.value.size !in 1..SubscriptionBackupLimit) ApiResult.Transport(null) else result
        }
    }
    // A session refresh must never replay an issue or revoke request.
    private suspend fun <T> uninstall(owner: SessionState.Active, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        var sent = false
        return read(owner) { url, token ->
            if (sent || !canTransfer(owner)) ApiResult.Transport(null)
            else {
                sent = true
                call(url, token)
            }
        }
    }

    internal suspend fun reviewUninstall(owner: SessionState.Active, target: ProxyUninstallTarget) =
        uninstall(owner) { u, t -> gateway.reviewProxyUninstall(u, t, target) }

    internal suspend fun authorizeUninstall(owner: SessionState.Active, review: ProxyUninstallReview) =
        mutations.withLock {
            uninstall(owner) { u, t ->
                if (review.expires <= System.currentTimeMillis() || pending(owner).isNotEmpty()) ApiResult.Transport(null)
                else gateway.authorizeProxyUninstall(u, t, review)
            }
        }

    internal suspend fun revokeUninstall(owner: SessionState.Active, grant: ProxyUninstallGrant) =
        uninstall(owner) { u, t -> gateway.revokeProxyUninstall(u, t, grant) }

    suspend fun orphans(owner: SessionState.Active): ApiResult<List<SubscriptionTarget>> {
        verify(owner)
        require(canTransfer(owner))
        return read(owner, gateway::proxySubscriptionOrphans)
    }

    suspend fun reviewRemoval(owner: SessionState.Active, target: SubscriptionTarget): ApiResult<SubscriptionRemovalReview> {
        verify(owner)
        require(canTransfer(owner))
        val result = read(owner) { u, t -> gateway.reviewProxySubscriptionRemoval(u, t, target.id) }
        if (result is ApiResult.Success && (result.value.target != target || result.value.expiresMillis <= System.currentTimeMillis()))
            return ApiResult.Transport(null)
        return result
    }

    suspend fun remove(owner: SessionState.Active, plan: SubscriptionRemovalReview): ApiResult<SubscriptionRemovalReceipt> =
        removeOnce(owner, plan.target.id, ProxyWrite.RemoveSubscription, plan.planId, plan.expiresMillis,
            "proxy.subscription_audit_unavailable", "proxy.subscription_removal_audit_incomplete",
            { read(owner) { u, t -> gateway.removeProxySubscription(u, t, plan) } },
            { read(owner) { u, t -> gateway.proxySubscriptionRemovalReceipt(u, t, plan.planId) } },
            { it.matches(plan) })

    suspend fun reviewProfileRemoval(owner: SessionState.Active, profile: ProxyProfile): ApiResult<ProfileRemovalReview> {
        verify(owner)
        require(canTransfer(owner) && !profile.active)
        val result = read(owner) { u, t -> gateway.reviewProxyProfileRemoval(u, t, profile.id) }
        if (result is ApiResult.Success && (!result.value.matches(profile) || result.value.expiresMillis <= System.currentTimeMillis()))
            return ApiResult.Transport(null)
        return result
    }

    suspend fun removeProfile(owner: SessionState.Active, plan: ProfileRemovalReview): ApiResult<ProfileRemovalReceipt> =
        removeOnce(owner, plan.id, ProxyWrite.RemoveProfile, plan.planId, plan.expiresMillis,
            "proxy.profile_audit_unavailable", "proxy.profile_removal_audit_incomplete",
            { read(owner) { u, t -> gateway.removeProxyProfile(u, t, plan) } },
            { read(owner) { u, t -> gateway.proxyProfileRemovalReceipt(u, t, plan.planId) } },
            { it.matches(plan) })

    private suspend fun <T> removeOnce(owner: SessionState.Active, target: String, write: ProxyWrite,
        planId: String, expiresMillis: Long, auditUnavailable: String, auditIncomplete: String,
        apply: suspend () -> ApiResult<T>, lookup: suspend () -> ApiResult<T>, matches: (T) -> Boolean): ApiResult<T> =
        mutations.withLock {
            verify(owner)
            require(canTransfer(owner) && expiresMillis > System.currentTimeMillis())
            val pending = journal.begin(owner, null, target, write, planId)
            val result = apply()
            currentCoroutineContext().ensureActive()
            if (result is ApiResult.Problem && (result.status in setOf(400, 401, 403, 404, 409) ||
                    result.status == 503 && result.code == auditUnavailable)) {
                journal.complete(pending)
                return@withLock result
            }
            // A lost reply must not send the confirmation a second time.
            val receipt = if (result is ApiResult.Success && matches(result.value)) result
                else lookup()
            currentCoroutineContext().ensureActive()
            verify(owner)
            if (receipt is ApiResult.Success && matches(receipt.value)) {
                journal.complete(pending)
                if (result is ApiResult.Problem && result.code == auditIncomplete)
                    return@withLock result
                return@withLock receipt
            }
            ApiResult.Transport(null)
        }

    suspend fun restore(owner: SessionState.Active, request: SubscriptionRestore): ApiResult<ProxySubscription> {
        var sent = false
        return mutate(owner, ProxyWrite.Restore, null) { u, t ->
            // Keep the unresolved journal entry if refresh would replay a confirmed write.
            if (sent) return@mutate ApiResult.Transport(null)
            sent = true
            val result = gateway.restoreProxySubscription(u, t, request)
            if (result is ApiResult.Success && (result.value.active || result.value.lastUpdatedAtMillis != null))
                ApiResult.Transport(null) else result
        }
    }
    suspend fun import(owner: SessionState.Active, request: ProxyImportRequest) = mutate(owner, ProxyWrite.Import, null) { u, t -> gateway.importProxySubscription(u, t, request) }
    suspend fun select(owner: SessionState.Active, group: ProxyGroup, proxy: String): ApiResult<Unit> {
        require(group.selectable && proxy in group.proxies)
        return mutate(owner, ProxyWrite.Selection, null) { u, t -> gateway.selectProxyNode(u, t, group.name, proxy) }
    }
    suspend fun routing(owner: SessionState.Active, mode: ProxyRoutingMode) = mutate(owner, ProxyWrite.Routing, null) { u, t -> gateway.setProxyRouting(u, t, mode) }
    suspend fun delay(owner: SessionState.Active, group: String, proxy: String, url: String, timeout: Int): ApiResult<ProxyDelay> {
        manage(owner); require(timeout in 1..60000)
        return read(owner) { u, t -> gateway.testProxyDelay(u, t, group, proxy, url, timeout) }
    }
    suspend fun acceptFacts(owner: SessionState.Active, pending: PendingProxyRequest): ApiResult<Unit> = mutations.withLock {
        verify(owner); require(pending in journal.pending(owner) && pending.action == null)
        val overview = overview(owner); val profiles = profiles(owner); val subscriptions = subscriptions(owner)
        val extra = when (pending.write) {
            ProxyWrite.RemoveSubscription -> orphans(owner)
            ProxyWrite.Selection -> groups(owner)
            ProxyWrite.Routing -> when (val config = controllerConfiguration(owner)) {
                is ApiResult.Success -> if (config.value.routingProblemCode.isEmpty()) config else ApiResult.Transport(null)
                else -> config
            }
            ProxyWrite.Settings -> settings(owner)
            ProxyWrite.Connection -> connections(owner); else -> ApiResult.Success(Unit)
        }
        currentCoroutineContext().ensureActive()
        verify(owner)
        if (listOf(overview, profiles, subscriptions, extra).all { it is ApiResult.Success }) {
            journal.complete(pending); ApiResult.Success(Unit)
        } else ApiResult.Transport(null)
    }
    private suspend fun <T> mutate(owner: SessionState.Active, write: ProxyWrite, target: String?, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> = mutations.withLock {
        manage(owner)
        if (write == ProxyWrite.Restore) require(canTransfer(owner))
        if (write == ProxyWrite.Import || write == ProxyWrite.Restore) {
            // The import dialog may outlive a working SSH tunnel. Do not leave a
            // write marker when a read already proves the connection unavailable.
            when (val connection = overview(owner)) {
                is ApiResult.Problem -> return@withLock connection
                is ApiResult.Transport -> return@withLock connection
                is ApiResult.Success -> Unit
            }
        }
        val pending = journal.begin(owner, null, target?.let(InstallationRoutes::canonicalId), write)
        read(owner, call).also { result ->
            // Only this explicit pre-commit refusal proves the restore was not applied.
            // A missing final audit entry keeps the marker until the user checks the new subscription.
            val auditRefused = write == ProxyWrite.Restore && result is ApiResult.Problem &&
                result.status == 503 && result.code == "proxy.subscription_audit_unavailable"
            if (auditRefused || result is ApiResult.Success ||
                result is ApiResult.Problem && result.status in setOf(400, 401, 403, 404, 409)) journal.complete(pending)
        }
    }
    private suspend fun <T> read(owner: SessionState.Active, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        verify(owner); require(ServerCapabilities.PROXY in owner.capabilities)
        return session.authenticated { u, t -> verify(owner); call(u, t) }.also { verify(owner) }
    }
    private fun manage(owner: SessionState.Active) { verify(owner); require(owner.privilegedOperations && ServerCapabilities.PROXY in owner.capabilities) }
    private fun verify(owner: SessionState.Active) { if (session.state.value !== owner) throw CancellationException("Proxy session changed") }
}
