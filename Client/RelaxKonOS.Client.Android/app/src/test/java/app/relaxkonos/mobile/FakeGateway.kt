package app.relaxkonos.mobile

import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DeploymentApplication
import app.relaxkonos.mobile.core.net.DeploymentLog
import app.relaxkonos.mobile.core.net.DeploymentOperation
import app.relaxkonos.mobile.core.net.DeploymentSnapshot
import app.relaxkonos.mobile.core.net.DeploymentRuntime
import app.relaxkonos.mobile.core.net.DeploymentTemplate
import app.relaxkonos.mobile.core.net.AuthTokens
import app.relaxkonos.mobile.core.net.NginxFieldReceipt
import app.relaxkonos.mobile.core.net.NginxFieldReview
import app.relaxkonos.mobile.core.net.NginxFieldIntent
import app.relaxkonos.mobile.core.net.NginxObservation
import app.relaxkonos.mobile.core.net.NginxInstance
import app.relaxkonos.mobile.core.net.NginxSite
import app.relaxkonos.mobile.core.net.DirectoryListing
import app.relaxkonos.mobile.core.net.DownloadSink
import app.relaxkonos.mobile.core.net.ElevationGrant
import app.relaxkonos.mobile.core.net.FileElevationGrant
import app.relaxkonos.mobile.core.net.HostOperatingSystemKind
import app.relaxkonos.mobile.core.net.LoginSession
import app.relaxkonos.mobile.core.net.PerformanceInfo
import app.relaxkonos.mobile.core.net.NetworkAddress
import app.relaxkonos.mobile.core.net.PerformanceSnapshot
import app.relaxkonos.mobile.core.net.ProcessSort
import app.relaxkonos.mobile.core.net.ProcessPage
import app.relaxkonos.mobile.core.net.RelaxKonGateway
import app.relaxkonos.mobile.core.net.RemoteFileProperties
import app.relaxkonos.mobile.core.net.ServerDescriptor
import app.relaxkonos.mobile.core.net.UploadChunkResult
import app.relaxkonos.mobile.core.net.UploadSession
import java.io.InputStream

/**
 * Scriptable [RelaxKonGateway].
 *
 * Each operation has a handler the test sets, plus counters for the calls that matter to the rules under
 * test. A handler that was not set throws, so a test cannot pass because an unexpected call quietly
 * returned a default.
 */
class FakeGateway : RelaxKonGateway {
    var onCatalogReview: suspend (String) -> ApiResult<CatalogRemovalReview> = { error("Unexpected catalog review") }
    var onCatalogRemoval: suspend (CatalogRemovalReview) -> ApiResult<CatalogRemovalReceipt> = { error("Unexpected catalog removal") }
    var onCatalogReceipt: suspend (String, String) -> ApiResult<CatalogRemovalReceipt> = { _, _ -> error("Unexpected catalog receipt") }
    override suspend fun reviewCatalogUninstall(serverUrl: String, accessToken: String, id: String): ApiResult<CatalogRemovalReview> = ApiResult.Transport(null)
    override suspend fun authorizeCatalogUninstall(serverUrl: String, accessToken: String, review: CatalogRemovalReview): ApiResult<CatalogUninstallGrant> = ApiResult.Transport(null)
    override suspend fun revokeCatalogUninstall(serverUrl: String, accessToken: String, authorizationId: String): ApiResult<Unit> = ApiResult.Transport(null)
    override suspend fun retainedVolumes(serverUrl: String, accessToken: String): ApiResult<List<RetainedVolume>> = ApiResult.Transport(null)
    override suspend fun reviewVolume(serverUrl: String, accessToken: String, row: RetainedVolume): ApiResult<VolumeReview> = ApiResult.Transport(null)
    override suspend fun applyVolume(serverUrl: String, accessToken: String, review: VolumeReview): ApiResult<VolumeReceipt> = ApiResult.Transport(null)
    override suspend fun volumeReceipt(serverUrl: String, accessToken: String, review: VolumeReview): ApiResult<VolumeReceipt> = ApiResult.Transport(null)
    override suspend fun reviewCatalogRemoval(serverUrl: String, accessToken: String, id: String) = onCatalogReview(id)
    override suspend fun applyCatalogRemoval(serverUrl: String, accessToken: String, review: CatalogRemovalReview) = onCatalogRemoval(review)
    override suspend fun catalogRemovalReceipt(serverUrl: String, accessToken: String, id: String, planId: String) =
        onCatalogReceipt(id, planId)
    override suspend fun reviewComposeUninstall(serverUrl: String, accessToken: String, name: String): ApiResult<ComposeUninstallReview> = ApiResult.Transport(null)
    override suspend fun authorizeComposeUninstall(serverUrl: String, accessToken: String, review: ComposeUninstallReview): ApiResult<ComposeUninstallGrant> = ApiResult.Transport(null)
    override suspend fun revokeComposeUninstall(serverUrl: String, accessToken: String, grant: ComposeUninstallGrant): ApiResult<Unit> = ApiResult.Transport(null)
    override suspend fun reviewBackupUninstall(serverUrl: String, accessToken: String, application: String, id: String): ApiResult<BackupRemovalReview> =
        error("Unexpected backup uninstall operation")
    override suspend fun authorizeBackupUninstall(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupUninstallGrant> =
        error("Unexpected backup uninstall operation")
    override suspend fun revokeBackupUninstall(serverUrl: String, accessToken: String, authorizationId: String): ApiResult<Unit> =
        error("Unexpected backup uninstall operation")
    override suspend fun reviewBackupRemoval(serverUrl: String, accessToken: String, application: String, id: String): ApiResult<BackupRemovalReview> =
        error("Unexpected backup review")
    override suspend fun applyBackupRemoval(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupRemovalReceipt> =
        error("Unexpected backup removal")
    override suspend fun backupRemovalReceipt(serverUrl: String, accessToken: String, application: String, id: String, planId: String): ApiResult<BackupRemovalReceipt> =
        error("Unexpected backup receipt")
    override suspend fun tailscaleStatus(serverUrl: String, accessToken: String): ApiResult<TailscaleStatus> = error("Unexpected Tailscale status")
    override suspend fun prepareTailscaleLogin(serverUrl: String, accessToken: String, request: TailscalePlanRequest): ApiResult<TailscalePlan> = error("Unexpected Tailscale login prepare")
    override suspend fun executeTailscaleLogin(serverUrl: String, accessToken: String, plan: TailscalePlan): ApiResult<TailscaleLoginOperation> = error("Unexpected Tailscale login execute")
    override suspend fun tailscaleLoginOperation(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleLoginOperation> = error("Unexpected Tailscale login operation")
    override suspend fun tailscaleLoginChallenge(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleLoginChallenge> = error("Unexpected Tailscale login challenge")
    override suspend fun tailscaleLoginRecovery(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleRecovery> = error("Unexpected Tailscale login recovery")
    override suspend fun closeTailscaleLogin(serverUrl: String, accessToken: String, id: String, reviewId: String): ApiResult<TailscaleLoginOperation> = error("Unexpected Tailscale login close")
    override suspend fun tailscaleControl(serverUrl: String, accessToken: String): ApiResult<TailscaleControl> = error("Unexpected Tailscale control")
    override suspend fun prepareTailscale(serverUrl: String, accessToken: String, request: TailscalePlanRequest): ApiResult<TailscalePlan> = error("Unexpected Tailscale prepare")
    override suspend fun executeTailscale(serverUrl: String, accessToken: String, plan: TailscalePlan): ApiResult<TailscaleOperation> = error("Unexpected Tailscale execute")
    override suspend fun tailscaleOperation(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleOperation> = error("Unexpected Tailscale operation")
    override suspend fun tailscaleRecovery(serverUrl: String, accessToken: String, id: String): ApiResult<TailscaleRecovery> = error("Unexpected Tailscale recovery")
    override suspend fun closeTailscale(serverUrl: String, accessToken: String, id: String, reviewId: String): ApiResult<TailscaleOperation> = error("Unexpected Tailscale close")
    var onManagedRuntime: (suspend (String, String, JsonBody?, String?) -> ApiResult<String>)? = null
    override suspend fun managedRuntime(serverUrl: String, accessToken: String, method: String, route: String,
        body: JsonBody?, key: String?): ApiResult<String> = requireHandler(onManagedRuntime, "managedRuntime")(method, route, body, key)

    var onComponentState: (suspend (String) -> ApiResult<ComponentStateView>)? = null
    override suspend fun componentState(serverUrl: String, accessToken: String, componentId: String): ApiResult<ComponentStateView> =
        requireHandler(onComponentState, "componentState")(componentId)

    var onComponentPlan: (suspend (String, ComponentChange, JsonBody) -> ApiResult<ComponentPlanResult>)? = null
    override suspend fun componentPlan(serverUrl: String, accessToken: String, componentId: String,
        change: ComponentChange, body: JsonBody): ApiResult<ComponentPlanResult> =
        requireHandler(onComponentPlan, "componentPlan")(componentId, change, body)

    var onCurrentNginx: (suspend () -> ApiResult<String?>)? = null
    override suspend fun currentNginx(serverUrl: String, accessToken: String): ApiResult<String?> =
        requireHandler(onCurrentNginx, "currentNginx")()

    var onSelectCurrentNginx: (suspend (String) -> ApiResult<String?>)? = null
    override suspend fun selectCurrentNginx(serverUrl: String, accessToken: String, serverId: String): ApiResult<String?> =
        requireHandler(onSelectCurrentNginx, "selectCurrentNginx")(serverId)

    var onWebServers: (suspend () -> ApiResult<List<WebServer>>)? = null
    override suspend fun webServers(serverUrl: String, accessToken: String): ApiResult<List<WebServer>> =
        requireHandler(onWebServers, "webServers")()

    var onHostTime: (suspend () -> ApiResult<HostTimeSettings>)? = null
    var onHostIdentity: (suspend () -> ApiResult<HostIdentitySettings>)? = null
    var onHostEnvironmentTarget: (suspend (HostEnvironmentScope) -> ApiResult<HostSettingsTarget>)? = null
    var onHostEnvironment: (suspend (HostEnvironmentScope) -> ApiResult<HostEnvironmentSettings>)? = null
    var onHostPreview: (suspend (HostSettingKind, String, String, String?, HostEnvironmentScope?, HostEnvironmentMutation?, Boolean) -> ApiResult<HostSettingsPlan>)? = null
    var onHostApply: (suspend (HostSettingKind, String) -> ApiResult<HostSettingsOperation>)? = null
    var onHostOperation: (suspend (String) -> ApiResult<HostSettingsOperation>)? = null
    var onHostRollback: (suspend (String, String) -> ApiResult<HostSettingsOperation>)? = null
    override suspend fun hostTime(serverUrl: String, accessToken: String) = requireHandler(onHostTime, "hostTime")()
    override suspend fun hostIdentity(serverUrl: String, accessToken: String) = requireHandler(onHostIdentity, "hostIdentity")()
    override suspend fun hostEnvironmentTarget(serverUrl: String, accessToken: String, scope: HostEnvironmentScope) = requireHandler(onHostEnvironmentTarget, "hostEnvironmentTarget")(scope)
    override suspend fun hostEnvironment(serverUrl: String, accessToken: String, scope: HostEnvironmentScope) = requireHandler(onHostEnvironment, "hostEnvironment")(scope)
    override suspend fun previewHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind, expectedRevision: String, key: String, value: String?, scope: HostEnvironmentScope?, mutation: HostEnvironmentMutation?, confirmHighImpact: Boolean) = requireHandler(onHostPreview, "hostPreview")(kind, expectedRevision, key, value, scope, mutation, confirmHighImpact)
    override suspend fun applyHostSettings(serverUrl: String, accessToken: String, kind: HostSettingKind, planId: String) = requireHandler(onHostApply, "hostApply")(kind, planId)
    override suspend fun hostSettingsOperation(serverUrl: String, accessToken: String, id: String) = requireHandler(onHostOperation, "hostOperation")(id)
    override suspend fun rollbackHostSettings(serverUrl: String, accessToken: String, id: String, expectedRevision: String) = requireHandler(onHostRollback, "hostRollback")(id, expectedRevision)

    var onGuardianStatus: (suspend () -> ApiResult<GuardianStatus>)? = null
    var onGuardianBackup: (suspend (String) -> ApiResult<ByteArray>)? = null
    var onGuardianRestore: (suspend (ByteArray) -> ApiResult<String>)? = null
    var onGuardianWorkloads: (suspend () -> ApiResult<List<GuardianWorkload>>)? = null
    var onGuardianDefinition: (suspend (String) -> ApiResult<GuardianDefinitionResult>)? = null
    var onGuardianLogs: (suspend (String) -> ApiResult<List<GuardianLog>>)? = null
    var onGuardianSave: (suspend (GuardianDefinition, GuardianApproval?) -> ApiResult<GuardianDefinitionResult>)? = null
    var onGuardianAction: (suspend (String, String) -> ApiResult<GuardianOperation>)? = null
    var onGuardianDelete: (suspend (String) -> ApiResult<GuardianOperation>)? = null
    override suspend fun guardianStatus(serverUrl: String, accessToken: String) = requireHandler(onGuardianStatus, "guardianStatus")()
    override suspend fun guardianBackup(serverUrl: String, accessToken: String, id: String) = requireHandler(onGuardianBackup, "guardianBackup")(id)
    override suspend fun guardianRestore(serverUrl: String, accessToken: String, data: ByteArray) = requireHandler(onGuardianRestore, "guardianRestore")(data)
    override suspend fun guardianWorkloads(serverUrl: String, accessToken: String) = requireHandler(onGuardianWorkloads, "guardianWorkloads")()
    override suspend fun guardianDefinition(serverUrl: String, accessToken: String, id: String) = requireHandler(onGuardianDefinition, "guardianDefinition")(id)
    override suspend fun guardianLogs(serverUrl: String, accessToken: String, id: String) = requireHandler(onGuardianLogs, "guardianLogs")(id)
    override suspend fun guardianSave(serverUrl: String, accessToken: String, definition: GuardianDefinition, approval: GuardianApproval?) = requireHandler(onGuardianSave, "guardianSave")(definition, approval)
    override suspend fun guardianAction(serverUrl: String, accessToken: String, id: String, action: String) = requireHandler(onGuardianAction, "guardianAction")(id, action)
    override suspend fun guardianDelete(serverUrl: String, accessToken: String, id: String) = requireHandler(onGuardianDelete, "guardianDelete")(id)

    var onSmbStatus: (() -> ApiResult<SmbStatus>)? = null
    var onSmbCapabilities: (() -> ApiResult<SmbCapabilities>)? = null
    var onDatabaseInstances: (suspend (DatabaseEngine) -> ApiResult<DatabaseList<DatabaseInstance>>)? = null
    var onTestDatabase: (suspend (DatabaseInstance) -> ApiResult<DatabaseProbe>)? = null
    var onDatabaseObjects: (suspend (DatabaseConnection) -> ApiResult<DatabaseList<DatabaseObject>>)? = null
    override suspend fun databaseInstances(serverUrl: String, accessToken: String, engine: DatabaseEngine) =
        onDatabaseInstances?.invoke(engine) ?: error("Unexpected database inventory")
    override suspend fun testDatabase(serverUrl: String, accessToken: String, instance: DatabaseInstance) =
        onTestDatabase?.invoke(instance) ?: error("Unexpected database test")
    override suspend fun databaseObjects(serverUrl: String, accessToken: String, connection: DatabaseConnection) =
        onDatabaseObjects?.invoke(connection) ?: error("Unexpected database objects")

    var onSmbShares: (() -> ApiResult<SmbShareObservation>)? = null
    var onSmbUsers: (() -> ApiResult<List<SmbUser>>)? = null
    var onSmbConnection: (() -> ApiResult<SmbConnection>)? = null
    var onSmbChange: ((SmbChange, CharArray?) -> ApiResult<SmbReceipt>)? = null
    var onDockerContainerDetails: (String) -> ApiResult<DockerContainerDetails> = { error("Unexpected container details") }
    var onDockerContainerStats: (String) -> ApiResult<DockerContainerStats> = { error("Unexpected stats") }
    var onDockerNetworkDetails: (String) -> ApiResult<DockerNetworkDetails> = { error("Unexpected network details") }
    var onDockerVolumeDetails: (String) -> ApiResult<DockerVolumeDetails> = { error("Unexpected volume details") }
    var onDockerChangeReceipt: (String) -> ApiResult<DockerChangeReceipt> = { error("Unexpected container receipt") }
    var onDockerResourceChange: (DockerResourceChange) -> ApiResult<DockerOperation> = { error("Unexpected resource change") }
    var onDockerContainers: () -> ApiResult<List<DockerContainer>> = { ApiResult.Transport(null) }
    var onDockerImages: () -> ApiResult<List<DockerImage>> = { ApiResult.Transport(null) }
    var onDockerNetworks: () -> ApiResult<List<DockerNetwork>> = { ApiResult.Transport(null) }
    var onDockerVolumes: () -> ApiResult<List<DockerVolume>> = { ApiResult.Transport(null) }
    override suspend fun dockerContainerDetails(serverUrl: String, accessToken: String, id: String) = onDockerContainerDetails(id)
    override suspend fun dockerContainerStats(serverUrl: String, accessToken: String, id: String) = onDockerContainerStats(id)
    override suspend fun dockerNetworkDetails(serverUrl: String, accessToken: String, id: String) = onDockerNetworkDetails(id)
    override suspend fun dockerVolumeDetails(serverUrl: String, accessToken: String, name: String) = onDockerVolumeDetails(name)
    override suspend fun dockerContainerReview(serverUrl: String, accessToken: String, change: DockerResourceChange, target: DockerContainerDetails) =
        ApiResult.Success(DockerContainerReview(java.util.UUID.randomUUID().toString(), target.id, target.name, target.state,
            requireNotNull(change.nativeAction), change.value, change.force, "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    override suspend fun dockerImageRemovalReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        ApiResult.Success(DockerImageRemovalReview(java.util.UUID.randomUUID().toString(), requireNotNull(change.target),
            requireNotNull(change.value), "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    override suspend fun dockerVolumeReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        ApiResult.Success(DockerVolumeReview(java.util.UUID.randomUUID().toString(), requireNotNull(change.value ?: change.target),
            requireNotNull(change.driver), requireNotNull(change.volumeAction), change.labels.toList(), "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    override suspend fun dockerContainerCreationReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        ApiResult.Success(DockerContainerCreationReview(java.util.UUID.randomUUID().toString(), "sha256:" + "a".repeat(64),
            "b".repeat(64), requireNotNull(change.container), "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    var onDockerExport: (String) -> ApiResult<DockerImageArchive> = { error("Unexpected export") }
    override suspend fun dockerExport(serverUrl: String, accessToken: String, id: String) = onDockerExport(id)
    override suspend fun dockerBuildReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        requireNotNull(change.build).let { ApiResult.Success(DockerBuildReview(java.util.UUID.randomUUID().toString(),
            it.digest, it.reference, it.stageBases, it.fileCount, it.runsCommands, "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64))) }
    override suspend fun dockerImportReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        requireNotNull(change.archive).let { ApiResult.Success(DockerImportReview(java.util.UUID.randomUUID().toString(),
            it.imageId, it.digest, it.layerCount, "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64))) }
    override suspend fun dockerPullReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        ApiResult.Success(DockerPullReview(java.util.UUID.randomUUID().toString(), requireNotNull(change.value),
            "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    override suspend fun dockerNetworkCreationReview(serverUrl: String, accessToken: String, change: DockerResourceChange) =
        ApiResult.Success(DockerNetworkCreationReview(java.util.UUID.randomUUID().toString(), requireNotNull(change.value),
            requireNotNull(change.driver), "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    override suspend fun dockerNetworkReview(serverUrl: String, accessToken: String, target: DockerNetworkDetails) =
        ApiResult.Success(DockerNetworkReview(java.util.UUID.randomUUID().toString(), target.id, target.name,
            target.driver, target.scope, "A".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64)))
    var onDockerPending: () -> ApiResult<List<DockerResolutionTarget>> = { error("Unexpected pending lookup") }
    var onDockerReviewResolution: (DockerResolutionTarget) -> ApiResult<DockerResolutionReview> = { error("Unexpected resolution") }
    var onDockerApplyResolution: (DockerResolutionReview) -> ApiResult<DockerChangeReceipt> = { error("Unexpected acceptance") }
    override suspend fun dockerPendingResolutions(serverUrl: String, accessToken: String) = onDockerPending()
    override suspend fun dockerResolutionReview(serverUrl: String, accessToken: String, target: DockerResolutionTarget) = onDockerReviewResolution(target)
    override suspend fun dockerResolutionApply(serverUrl: String, accessToken: String, review: DockerResolutionReview) = onDockerApplyResolution(review)
    override suspend fun dockerChangeReceipt(serverUrl: String, accessToken: String, action: DockerResourceAction, operationId: String) = onDockerChangeReceipt(operationId)
    override suspend fun dockerResourceChange(serverUrl: String, accessToken: String, change: DockerResourceChange) = onDockerResourceChange(change)
    override suspend fun dockerContainers(serverUrl: String, accessToken: String) = onDockerContainers()
    override suspend fun dockerImages(serverUrl: String, accessToken: String) = onDockerImages()
    override suspend fun dockerNetworks(serverUrl: String, accessToken: String) = onDockerNetworks()
    override suspend fun dockerVolumes(serverUrl: String, accessToken: String) = onDockerVolumes()
    var onStackRequest: (String) -> ApiResult<DockerStackOperation> = { error("Unexpected stack request lookup") }
    override suspend fun dockerStackOperationByRequest(serverUrl: String, accessToken: String, requestKey: String) = onStackRequest(requestKey)
    var onDockerStatus: () -> ApiResult<DockerStatus> = { error("Unexpected Docker status read") }
    var onDockerEngineAction: (DockerEngineReview) -> ApiResult<DockerChangeReceipt> = { error("Unexpected engine action") }
    var onDockerEngineReceipt: (String) -> ApiResult<DockerChangeReceipt> = { ApiResult.Success(verifiedEngine(it)) }
    var onDockerEngineReview: suspend (DockerEngineAction) -> ApiResult<DockerEngineReview> = { ApiResult.Success(engineProof(it)) }
    var onDockerMirrors: () -> ApiResult<List<DockerImageMirror>> = { error("Unexpected mirrors read") }
    var onDockerCreateMirror: (DockerMirrorRequest) -> ApiResult<DockerImageMirror> = { error("Unexpected mirror create") }
    var onDockerUpdateMirror: (String, DockerMirrorRequest) -> ApiResult<DockerImageMirror> = { _, _ -> error("Unexpected mirror update") }
    var onDockerDeleteMirror: (String) -> ApiResult<Unit> = { error("Unexpected mirror delete") }
    var onDockerSelectMirror: (String?) -> ApiResult<Unit> = { error("Unexpected mirror select") }
    var onDockerInventory: suspend () -> ApiResult<DockerInventory> = { ApiResult.Transport(null) }
    var onSelectSource: suspend (DockerSourceTarget, DockerSourceSelection) -> ApiResult<DockerSourceTicket> =
        { _, _ -> error("Unexpected Docker source selection") }
    var onSourceReview: suspend (DockerSourceTarget, DockerSourceTicket) -> ApiResult<DockerSourceReport> =
        { _, _ -> error("Unexpected Docker source review") }
    override suspend fun dockerSelectSource(serverUrl: String, accessToken: String, target: DockerSourceTarget,
        selection: DockerSourceSelection) = onSelectSource(target, selection)
    override suspend fun dockerSourceReview(serverUrl: String, accessToken: String, target: DockerSourceTarget,
        ticket: DockerSourceTicket) = onSourceReview(target, ticket)
    override suspend fun dockerInventory(serverUrl: String, accessToken: String) = onDockerInventory()
    override suspend fun dockerStatus(serverUrl: String, accessToken: String) = onDockerStatus()
    override suspend fun dockerEngineReview(serverUrl: String, accessToken: String, action: DockerEngineAction) = onDockerEngineReview(action)
    override suspend fun dockerEngineApply(serverUrl: String, accessToken: String, review: DockerEngineReview) = onDockerEngineAction(review)
    override suspend fun dockerEngineReceipt(serverUrl: String, accessToken: String, operationId: String) = onDockerEngineReceipt(operationId)
    override suspend fun dockerMirrors(serverUrl: String, accessToken: String) = onDockerMirrors()
    override suspend fun dockerCreateMirror(serverUrl: String, accessToken: String, request: DockerMirrorRequest) = onDockerCreateMirror(request)
    override suspend fun dockerUpdateMirror(serverUrl: String, accessToken: String, id: String, request: DockerMirrorRequest) = onDockerUpdateMirror(id, request)
    override suspend fun dockerDeleteMirror(serverUrl: String, accessToken: String, id: String) = onDockerDeleteMirror(id)
    override suspend fun dockerSelectMirror(serverUrl: String, accessToken: String, id: String?) = onDockerSelectMirror(id)
    override suspend fun smbStatus(serverUrl: String, accessToken: String) = onSmbStatus?.invoke() ?: error("Unexpected SMB status")
    override suspend fun smbCapabilities(serverUrl: String, accessToken: String) = onSmbCapabilities?.invoke() ?: error("Unexpected SMB capabilities")
    override suspend fun smbShares(serverUrl: String, accessToken: String) = onSmbShares?.invoke() ?: error("Unexpected SMB shares")
    var onSmbPermissions: (suspend (String) -> ApiResult<SmbPermissionDetails>)? = null
    var onPreviewPatch: ((SmbPatch) -> ApiResult<SmbPatchReview>)? = null
    var onApplyPatch: ((String, SmbPatchReview) -> ApiResult<SmbPatchReceipt>)? = null
    var onPatchOperation: ((String) -> ApiResult<SmbPatchReceipt>)? = null
    var onCreationContext: ((String, String) -> ApiResult<SmbCreationContext>)? = null
    var onPreviewCreation: ((SmbCreationIntent) -> ApiResult<SmbCreationReview>)? = null
    var onApplyCreation: ((String, SmbCreationReview) -> ApiResult<SmbPatchReceipt>)? = null
    override suspend fun smbCreationContext(serverUrl: String, accessToken: String, name: String, path: String): ApiResult<SmbCreationContext> =
        onCreationContext?.invoke(name, path) ?: error("Unexpected creation context")
    override suspend fun smbPreviewCreation(serverUrl: String, accessToken: String, intent: SmbCreationIntent): ApiResult<SmbCreationReview> =
        onPreviewCreation?.invoke(intent) ?: error("Unexpected creation preview")
    override suspend fun smbApplyCreation(serverUrl: String, accessToken: String, operationId: String, review: SmbCreationReview): ApiResult<SmbPatchReceipt> =
        onApplyCreation?.invoke(operationId, review) ?: error("Unexpected creation")
    var onPreviewPermissions: ((SmbPermissionIntent) -> ApiResult<SmbPermissionReview>)? = null
    var onApplyPermissions: ((String, SmbPermissionReview) -> ApiResult<SmbPatchReceipt>)? = null
    override suspend fun smbPreviewPermissions(serverUrl: String, accessToken: String, intent: SmbPermissionIntent): ApiResult<SmbPermissionReview> =
        onPreviewPermissions?.invoke(intent) ?: error("Unexpected permission review")
    override suspend fun smbApplyPermissions(serverUrl: String, accessToken: String, operationId: String, review: SmbPermissionReview): ApiResult<SmbPatchReceipt> =
        onApplyPermissions?.invoke(operationId, review) ?: error("Unexpected permission write")
    override suspend fun smbPreviewPatch(serverUrl: String, accessToken: String, patch: SmbPatch): ApiResult<SmbPatchReview> =
        onPreviewPatch?.invoke(patch) ?: error("Unexpected SMB patch call")
    override suspend fun smbApplyPatch(serverUrl: String, accessToken: String, operationId: String, review: SmbPatchReview): ApiResult<SmbPatchReceipt> =
        onApplyPatch?.invoke(operationId, review) ?: error("Unexpected SMB patch call")
    override suspend fun smbPatchOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<SmbPatchReceipt> =
        onPatchOperation?.invoke(operationId) ?: error("Unexpected SMB patch call")
    override suspend fun smbPermissions(serverUrl: String, accessToken: String, shareRef: String): ApiResult<SmbPermissionDetails> =
        onSmbPermissions?.invoke(shareRef) ?: error("Unexpected SMB permissions")
    override suspend fun smbUsers(serverUrl: String, accessToken: String) = onSmbUsers?.invoke() ?: error("Unexpected SMB users")
    override suspend fun smbConnection(serverUrl: String, accessToken: String) = onSmbConnection?.invoke() ?: error("Unexpected SMB connection")
    override suspend fun smbChange(serverUrl: String, accessToken: String, change: SmbChange, password: CharArray?) = onSmbChange?.invoke(change, password) ?: error("Unexpected SMB change")
    var onAlerts: ((String?, AlertQuery) -> ApiResult<OperationalAlertPage>)? = null
    var onEvents: ((String?, EventQuery) -> ApiResult<OperationalEventPage>)? = null
    var onEventSummary: (() -> ApiResult<EventAlertSummary>)? = null
    var onMutateAlert: ((String, AlertMutation, String?, String?) -> ApiResult<OperationalAlert>)? = null
    override suspend fun alerts(serverUrl: String, accessToken: String, cursor: String?, query: AlertQuery) = onAlerts?.invoke(cursor, query) ?: error("Unexpected alert page")
    override suspend fun operationalEvents(serverUrl: String, accessToken: String, cursor: String?, query: EventQuery) = onEvents?.invoke(cursor, query) ?: error("Unexpected event page")
    override suspend fun eventAlertSummary(serverUrl: String, accessToken: String) = onEventSummary?.invoke() ?: error("Unexpected summary")
    override suspend fun mutateAlert(serverUrl: String, accessToken: String, id: String, action: AlertMutation, reason: String?, expiresAt: String?) = onMutateAlert?.invoke(id, action, reason, expiresAt) ?: error("Unexpected alert mutation")
    var onAlertDetail: ((String) -> ApiResult<OperationalAlertDetail>)? = null
    override suspend fun alertDetail(serverUrl: String, accessToken: String, id: String) = onAlertDetail?.invoke(id) ?: error("Unexpected alert detail")
    var onFirewallPolicy: (() -> ApiResult<FirewallPolicy>)? = null
    var onFirewallRules: (suspend () -> ApiResult<FirewallRules>)? = null
    var onChangeFirewall: ((FirewallChange) -> ApiResult<FirewallResult>)? = null
    override suspend fun firewallPolicy(serverUrl: String, accessToken: String) = onFirewallPolicy?.invoke() ?: error("Unexpected firewall policy")
    override suspend fun firewallRules(serverUrl: String, accessToken: String) = onFirewallRules?.invoke() ?: error("Unexpected firewall rules")
    var firewallBlockers: List<String> = emptyList()
    override suspend fun reviewFirewall(serverUrl: String, accessToken: String, change: FirewallChange, revision: String) =
        ApiResult.Success(FirewallReview(change, revision, "review", java.time.Instant.now().plusSeconds(60), firewallBlockers))
    override suspend fun changeFirewall(serverUrl: String, accessToken: String, review: FirewallReview, id: java.util.UUID) =
        onChangeFirewall?.invoke(review.change) ?: error("Unexpected firewall change")
    var firewallReceiptResult = FirewallResult(true, "")
    override suspend fun firewallReceipt(serverUrl: String, accessToken: String, kind: FirewallChangeKind, id: java.util.UUID) =
        ApiResult.Success(firewallReceiptResult)
    var onProxySettings: suspend () -> ApiResult<ProxySettings> = { error("Unexpected proxy diagnostic call") }
    override suspend fun proxySettings(serverUrl: String, accessToken: String): ApiResult<ProxySettings> = onProxySettings()
    var onProxyRecovery: suspend () -> ApiResult<ProxyRecovery> = { error("Unexpected proxy diagnostic call") }
    override suspend fun proxyRecovery(serverUrl: String, accessToken: String): ApiResult<ProxyRecovery> = onProxyRecovery()
    override suspend fun proxyTun(serverUrl: String, accessToken: String): ApiResult<ProxyRecovery> = error("Unexpected proxy diagnostic call")
    var onProxyTraffic: suspend () -> ApiResult<ProxyTraffic> = { error("Unexpected proxy diagnostic call") }
    override suspend fun proxyTraffic(serverUrl: String, accessToken: String): ApiResult<ProxyTraffic> = onProxyTraffic()
    var onProxyConnections: suspend () -> ApiResult<List<ProxyConnection>> = { error("Unexpected proxy diagnostic call") }
    override suspend fun proxyConnections(serverUrl: String, accessToken: String): ApiResult<List<ProxyConnection>> = onProxyConnections()
    var onProxyLogs: suspend () -> ApiResult<List<ProxyLog>> = { error("Unexpected proxy diagnostic call") }
    override suspend fun proxyLogs(serverUrl: String, accessToken: String): ApiResult<List<ProxyLog>> = onProxyLogs()
    var onRuntimeResources: suspend () -> ApiResult<ManagedRuntimeResources> = { error("Unexpected proxy diagnostic call") }
    override suspend fun runtimeResources(serverUrl: String, accessToken: String): ApiResult<ManagedRuntimeResources> = onRuntimeResources()
    var onSaveProxySettings: suspend (ProxySettings) -> ApiResult<Unit> = { _ -> error("Unexpected proxy diagnostic call") }
    override suspend fun saveProxySettings(serverUrl: String, accessToken: String, settings: ProxySettings): ApiResult<Unit> = onSaveProxySettings(settings)
    override suspend fun closeProxyConnection(serverUrl: String, accessToken: String, id: String): ApiResult<Unit> = error("Unexpected proxy diagnostic call")
    var onProxyOverview: suspend () -> ApiResult<ProxyOverview> = { error("Unexpected proxy call") }
    override suspend fun proxyOverview(serverUrl: String, accessToken: String): ApiResult<ProxyOverview> = onProxyOverview()
    var onProxyProfiles: suspend () -> ApiResult<List<ProxyProfile>> = { error("Unexpected proxy call") }
    override suspend fun proxyProfiles(serverUrl: String, accessToken: String): ApiResult<List<ProxyProfile>> = onProxyProfiles()
    var onProxySubscriptions: suspend () -> ApiResult<List<ProxySubscription>> = { error("Unexpected proxy call") }
    override suspend fun proxySubscriptions(serverUrl: String, accessToken: String): ApiResult<List<ProxySubscription>> = onProxySubscriptions()
    var onProxyGroups: suspend () -> ApiResult<List<ProxyGroup>> = { error("Unexpected proxy call") }
    override suspend fun proxyGroups(serverUrl: String, accessToken: String): ApiResult<List<ProxyGroup>> = onProxyGroups()
    var onProxyControllerConfiguration: suspend () -> ApiResult<ProxyControllerConfiguration> = { error("Unexpected proxy call") }
    override suspend fun proxyControllerConfiguration(serverUrl: String, accessToken: String): ApiResult<ProxyControllerConfiguration> =
        onProxyControllerConfiguration()
    var onProxyDownloadOptions: suspend () -> ApiResult<Boolean> = { error("Unexpected proxy call") }
    override suspend fun proxyDownloadOptions(serverUrl: String, accessToken: String): ApiResult<Boolean> = onProxyDownloadOptions()
    var onProxyOperation: suspend (String) -> ApiResult<ProxyOperation> = { _ -> error("Unexpected proxy call") }
    override suspend fun proxyOperation(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyOperation> = onProxyOperation(id)
    var onProxyQueue: suspend (ProxyAction, String?, String) -> ApiResult<String> = { _, _, _ -> error("Unexpected proxy call") }
    override suspend fun proxyQueue(serverUrl: String, accessToken: String, action: ProxyAction, target: String?, key: String): ApiResult<String> = onProxyQueue(action, target, key)
    override suspend fun saveProxyProfile(serverUrl: String, accessToken: String, id: String?, request: ProxyProfileRequest): ApiResult<ProxyProfile> = error("Unexpected proxy call")
    override suspend fun activateProxyProfile(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyProfile> = error("Unexpected proxy call")
    var onProfileRemovalReview: suspend (String) -> ApiResult<ProfileRemovalReview> = { ApiResult.Transport(null) }
    var onRemoveProfile: suspend (ProfileRemovalReview) -> ApiResult<ProfileRemovalReceipt> = { ApiResult.Transport(null) }
    var onProfileRemovalReceipt: suspend (String) -> ApiResult<ProfileRemovalReceipt> = { ApiResult.Transport(null) }
    var onReviewProxyUninstall: suspend (ProxyUninstallTarget) -> ApiResult<ProxyUninstallReview> = { ApiResult.Transport(null) }
    override suspend fun reviewProxyUninstall(serverUrl: String, accessToken: String, target: ProxyUninstallTarget) = onReviewProxyUninstall(target)
    var onAuthorizeProxyUninstall: suspend (ProxyUninstallReview) -> ApiResult<ProxyUninstallGrant> = { ApiResult.Transport(null) }
    override suspend fun authorizeProxyUninstall(serverUrl: String, accessToken: String, review: ProxyUninstallReview) = onAuthorizeProxyUninstall(review)
    var onRevokeProxyUninstall: suspend (ProxyUninstallGrant) -> ApiResult<Unit> = { ApiResult.Transport(null) }
    override suspend fun revokeProxyUninstall(serverUrl: String, accessToken: String, grant: ProxyUninstallGrant) = onRevokeProxyUninstall(grant)
    override suspend fun reviewProxyProfileRemoval(serverUrl: String, accessToken: String, id: String) = onProfileRemovalReview(id)
    override suspend fun removeProxyProfile(serverUrl: String, accessToken: String, plan: ProfileRemovalReview) = onRemoveProfile(plan)
    override suspend fun proxyProfileRemovalReceipt(serverUrl: String, accessToken: String, planId: String) = onProfileRemovalReceipt(planId)
    override suspend fun applyProxyConfiguration(serverUrl: String, accessToken: String, id: String, yaml: String): ApiResult<Unit> = error("Unexpected proxy call")
    var onImportProxySubscription: suspend (ProxyImportRequest) -> ApiResult<ProxySubscription> = { _ -> error("Unexpected proxy call") }
    var onOrphans: suspend () -> ApiResult<List<SubscriptionTarget>> = { ApiResult.Transport(null) }
    var onRemovalReview: suspend (String) -> ApiResult<SubscriptionRemovalReview> = { ApiResult.Transport(null) }
    var onRemoveSubscription: suspend (SubscriptionRemovalReview) -> ApiResult<SubscriptionRemovalReceipt> = { ApiResult.Transport(null) }
    var onRemovalReceipt: suspend (String) -> ApiResult<SubscriptionRemovalReceipt> = { ApiResult.Transport(null) }
    var onBackupSubscription: suspend (String) -> ApiResult<ByteArray> = { ApiResult.Transport(null) }
    var onRestoreSubscription: suspend (SubscriptionRestore) -> ApiResult<ProxySubscription> = { ApiResult.Transport(null) }
    override suspend fun proxySubscriptionOrphans(serverUrl: String, accessToken: String) = onOrphans()
    override suspend fun reviewProxySubscriptionRemoval(serverUrl: String, accessToken: String, id: String) = onRemovalReview(id)
    override suspend fun removeProxySubscription(serverUrl: String, accessToken: String, plan: SubscriptionRemovalReview) = onRemoveSubscription(plan)
    override suspend fun proxySubscriptionRemovalReceipt(serverUrl: String, accessToken: String, planId: String) = onRemovalReceipt(planId)
    override suspend fun backupProxySubscription(serverUrl: String, accessToken: String, id: String) = onBackupSubscription(id)
    override suspend fun restoreProxySubscription(serverUrl: String, accessToken: String, request: SubscriptionRestore) = onRestoreSubscription(request)
    override suspend fun importProxySubscription(serverUrl: String, accessToken: String, request: ProxyImportRequest): ApiResult<ProxySubscription> = onImportProxySubscription(request)
    override suspend fun selectProxyNode(serverUrl: String, accessToken: String, group: String, proxy: String): ApiResult<Unit> = error("Unexpected proxy call")
    override suspend fun setProxyRouting(serverUrl: String, accessToken: String, mode: ProxyRoutingMode): ApiResult<Unit> = error("Unexpected proxy call")
    var onTestProxyDelay: suspend (String, String, String, Int) -> ApiResult<ProxyDelay> = { _, _, _, _ -> error("Unexpected proxy call") }
    override suspend fun testProxyDelay(serverUrl: String, accessToken: String, group: String, proxy: String, url: String, timeout: Int): ApiResult<ProxyDelay> = onTestProxyDelay(group, proxy, url, timeout)

    var onSquidConfiguration: suspend () -> ApiResult<SquidSnapshot> = { error("Unexpected Squid call") }
    override suspend fun squidListenerPreview(serverUrl: String, accessToken: String, target: SquidListenerTarget, port: Int): ApiResult<SquidListenerReview> = error("Unexpected listener call")
    override suspend fun squidListenerValidate(serverUrl: String, accessToken: String, review: SquidListenerReview): ApiResult<SquidListenerReport> = error("Unexpected listener call")
    override suspend fun squidListenerApply(serverUrl: String, accessToken: String, report: SquidListenerReport): ApiResult<SquidListenerReceipt> = error("Unexpected listener call")
    override suspend fun squidListenerReceipt(serverUrl: String, accessToken: String, id: String): ApiResult<SquidListenerReceipt> = error("Unexpected listener call")
    var onSquidNative: suspend () -> ApiResult<SquidNativeConfiguration> = { ApiResult.Transport(null) }
    override suspend fun squidNativeConfiguration(serverUrl: String, accessToken: String) = onSquidNative()
    override suspend fun squidConfiguration(serverUrl: String, accessToken: String): ApiResult<SquidSnapshot> = onSquidConfiguration()
    var onSquidPreview: suspend (SquidConfiguration) -> ApiResult<SquidPreview> = { _ -> error("Unexpected Squid call") }
    override suspend fun squidPreview(serverUrl: String, accessToken: String, configuration: SquidConfiguration): ApiResult<SquidPreview> = onSquidPreview(configuration)
    var onSquidValidate: suspend (SquidConfiguration) -> ApiResult<SquidValidation> = { _ -> error("Unexpected Squid call") }
    override suspend fun squidValidate(serverUrl: String, accessToken: String, configuration: SquidConfiguration): ApiResult<SquidValidation> = onSquidValidate(configuration)
    override suspend fun squidAccounts(serverUrl: String, accessToken: String): ApiResult<List<SquidAccount>> = ApiResult.Success(emptyList())
    var onSquidQueue: suspend (SquidRequest, String) -> ApiResult<String> = { _, _ -> error("Unexpected Squid call") }
    override suspend fun squidQueue(serverUrl: String, accessToken: String, request: SquidRequest, key: String): ApiResult<String> = onSquidQueue(request, key)

    var onProxyServerSnapshot: suspend () -> ApiResult<ProxyServerSnapshot> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerSnapshot(serverUrl: String, accessToken: String): ApiResult<ProxyServerSnapshot> = onProxyServerSnapshot()
    var onProxyServerReleases: suspend () -> ApiResult<List<ProxyServerRelease>> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerReleases(serverUrl: String, accessToken: String): ApiResult<List<ProxyServerRelease>> = onProxyServerReleases()
    var onProxyServerOperation: suspend (String) -> ApiResult<ProxyOperation> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerOperation(serverUrl: String, accessToken: String, id: String): ApiResult<ProxyOperation> = onProxyServerOperation(id)
    var onProxyServerValidate: suspend () -> ApiResult<ProxyServerValidation> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerValidate(serverUrl: String, accessToken: String): ApiResult<ProxyServerValidation> = onProxyServerValidate()
    var onProxyServerApply: suspend (String) -> ApiResult<String> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerApply(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = onProxyServerApply(idempotencyKey)
    var onProxyServerRollback: suspend (String) -> ApiResult<String> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerRollback(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = onProxyServerRollback(idempotencyKey)
    var onProxyServerRecover: suspend (String) -> ApiResult<String> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerRecover(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = onProxyServerRecover(idempotencyKey)
    var onProxyServerRuntime: suspend (ProxyServerRuntimeAction, String) -> ApiResult<String> = { _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerRuntime(serverUrl: String, accessToken: String, action: ProxyServerRuntimeAction, idempotencyKey: String): ApiResult<String> = onProxyServerRuntime(action, idempotencyKey)
    var onProxyServerInstall: suspend (String) -> ApiResult<String> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerInstall(serverUrl: String, accessToken: String, idempotencyKey: String): ApiResult<String> = onProxyServerInstall(idempotencyKey)
    var onProxyServerUpgrade: suspend (String, String) -> ApiResult<String> = { _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerUpgrade(serverUrl: String, accessToken: String, version: String, idempotencyKey: String): ApiResult<String> = onProxyServerUpgrade(version, idempotencyKey)
    var onProxyServerUninstall: suspend (Boolean, String) -> ApiResult<String> = { _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerUninstall(serverUrl: String, accessToken: String, keepData: Boolean, idempotencyKey: String): ApiResult<String> = onProxyServerUninstall(keepData, idempotencyKey)
    var onProxyServerSaveConfiguration: suspend (SaveProxyServerConfiguration, String) -> ApiResult<String> = { _, _ -> error("Unexpected configuration save") }
    override suspend fun proxyServerSaveConfiguration(serverUrl: String, accessToken: String, request: SaveProxyServerConfiguration, idempotencyKey: String) = onProxyServerSaveConfiguration(request, idempotencyKey)
    var onProxyServerSavePrincipal: suspend (String?, SaveProxyServerPrincipal, String) -> ApiResult<String> = { _, _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerSavePrincipal(serverUrl: String, accessToken: String, id: String?, request: SaveProxyServerPrincipal, idempotencyKey: String): ApiResult<String> = onProxyServerSavePrincipal(id, request, idempotencyKey)
    var onProxyServerDeletePrincipal: suspend (String, DeleteProxyServerRecord, String) -> ApiResult<String> = { _, _, _ -> error("Unexpected Proxy Server call") }
    var onProxyServerDeleteSubscription: suspend (String, DeleteProxyServerRecord, String) -> ApiResult<String> = { _, _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerDeletePrincipal(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> = onProxyServerDeletePrincipal(id, request, idempotencyKey)
    override suspend fun proxyServerDeleteSubscription(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> = onProxyServerDeleteSubscription(id, request, idempotencyKey)
    var onProxyServerSaveCredential: suspend (String?, SaveProxyServerCredential, String) -> ApiResult<String> = { _, _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerSaveCredential(serverUrl: String, accessToken: String, id: String?, request: SaveProxyServerCredential, idempotencyKey: String): ApiResult<String> = onProxyServerSaveCredential(id, request, idempotencyKey)
    var onProxyServerRotateCredential: suspend (String, RotateProxyServerCredential, String) -> ApiResult<String> = { _, _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerRotateCredential(serverUrl: String, accessToken: String, id: String, request: RotateProxyServerCredential, idempotencyKey: String): ApiResult<String> = onProxyServerRotateCredential(id, request, idempotencyKey)
    var onReviewRetirement: suspend (Long) -> ApiResult<InboundRetirementReview> = { error("Unexpected retirement") }
    var onConfirmRetirement: suspend (InboundRetirementReview) -> ApiResult<Unit> = { error("Unexpected confirmation") }
    var onRetirementReceipt: suspend (InboundRetirementReview) -> ApiResult<Unit> = { error("Unexpected receipt") }
    override suspend fun reviewInboundRetirement(serverUrl: String, accessToken: String, revision: Long) = onReviewRetirement(revision)
    override suspend fun confirmInboundRetirement(serverUrl: String, accessToken: String, review: InboundRetirementReview) = onConfirmRetirement(review)
    override suspend fun inboundRetirementReceipt(serverUrl: String, accessToken: String, review: InboundRetirementReview) = onRetirementReceipt(review)
    var onReviewInbound: suspend (InboundRemovalTarget) -> ApiResult<InboundUninstallReview> = { error("Unexpected review") }
    var onAuthorizeInbound: suspend (InboundUninstallReview) -> ApiResult<InboundUninstallGrant> = { error("Unexpected grant") }
    var onRevokeInbound: suspend (InboundUninstallGrant) -> ApiResult<Unit> = { error("Unexpected revocation") }
    override suspend fun reviewInboundUninstall(serverUrl: String, accessToken: String, target: InboundRemovalTarget) = onReviewInbound(target)
    override suspend fun authorizeInboundUninstall(serverUrl: String, accessToken: String, review: InboundUninstallReview) = onAuthorizeInbound(review)
    override suspend fun revokeInboundUninstall(serverUrl: String, accessToken: String, grant: InboundUninstallGrant) = onRevokeInbound(grant)
    var onProxyServerDeleteCredential: suspend (String, DeleteProxyServerRecord, String) -> ApiResult<String> = { _, _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerDeleteCredential(serverUrl: String, accessToken: String, id: String, request: DeleteProxyServerRecord, idempotencyKey: String): ApiResult<String> = onProxyServerDeleteCredential(id, request, idempotencyKey)
    var onProxyServerExportFormats: suspend (String) -> ApiResult<List<ProxyServerExportOption>> = { error("Unexpected Proxy Server call") }
    override suspend fun proxyServerExportFormats(serverUrl: String, accessToken: String, credentialId: String): ApiResult<List<ProxyServerExportOption>> = onProxyServerExportFormats(credentialId)
    var onProxyServerExport: suspend (String, ProxyServerExportRequest) -> ApiResult<ProxyServerExport> = { _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerExport(serverUrl: String, accessToken: String, credentialId: String, request: ProxyServerExportRequest): ApiResult<ProxyServerExport> = onProxyServerExport(credentialId, request)
    var onProxyServerIssueSubscription: suspend (IssueProxyServerSubscription, String) -> ApiResult<ProxyServerSubscriptionIssued> = { _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerIssueSubscription(serverUrl: String, accessToken: String, request: IssueProxyServerSubscription, idempotencyKey: String): ApiResult<ProxyServerSubscriptionIssued> = onProxyServerIssueSubscription(request, idempotencyKey)
    var onProxyServerRevokeSubscription: suspend (String, String) -> ApiResult<String> = { _, _ -> error("Unexpected Proxy Server call") }
    override suspend fun proxyServerRevokeSubscription(serverUrl: String, accessToken: String, id: String, idempotencyKey: String): ApiResult<String> = onProxyServerRevokeSubscription(id, idempotencyKey)
    var onManagedFrps: suspend () -> ApiResult<ManagedFrps> = { error("Unexpected frps read") }
    var onManagedFrpsEditing: suspend () -> ApiResult<ManagedFrpsEditing> = { error("Unexpected frps secret read") }
    var onSaveManagedFrps: suspend (ManagedFrpsRequest) -> ApiResult<ManagedFrps> = { error("Unexpected frps write") }
    var onStartManagedFrps: suspend () -> ApiResult<TunnelResult> = { error("Unexpected frps start") }
    var onStopManagedFrps: suspend () -> ApiResult<TunnelResult> = { error("Unexpected frps stop") }
    var onManagedFrpsLogs: suspend () -> ApiResult<List<TunnelLog>> = { error("Unexpected frps logs") }
    var onManagedFrpsAudit: suspend () -> ApiResult<List<TunnelAudit>> = { error("Unexpected frps audit") }
    override suspend fun managedFrps(serverUrl: String, accessToken: String) = onManagedFrps()
    override suspend fun managedFrpsEditing(serverUrl: String, accessToken: String) = onManagedFrpsEditing()
    override suspend fun saveManagedFrps(serverUrl: String, accessToken: String, request: ManagedFrpsRequest) = onSaveManagedFrps(request)
    override suspend fun startManagedFrps(serverUrl: String, accessToken: String) = onStartManagedFrps()
    override suspend fun stopManagedFrps(serverUrl: String, accessToken: String) = onStopManagedFrps()
    override suspend fun managedFrpsLogs(serverUrl: String, accessToken: String) = onManagedFrpsLogs()
    override suspend fun managedFrpsAudit(serverUrl: String, accessToken: String) = onManagedFrpsAudit()
    var onTunnelProfile: suspend (String) -> ApiResult<TunnelProfile> = { error("Unexpected profile detail") }
    var onTunnelProfiles: suspend () -> ApiResult<List<TunnelProfile>> = { error("Unexpected profiles read") }
    var onTunnelDefinitions: suspend () -> ApiResult<List<TunnelDefinition>> = { error("Unexpected definitions read") }
    var onTunnelRuntime: suspend () -> ApiResult<TunnelRuntime> = { error("Unexpected runtime read") }
    var onTunnelDownload: suspend (String) -> ApiResult<TunnelRuntimeDownload> = { error("Unexpected download read") }
    var onTunnelDetect: suspend (String) -> ApiResult<TunnelRuntime> = { error("Unexpected external detection") }
    var onSaveTunnelProfile: suspend (String?, TunnelProfileRequest) -> ApiResult<TunnelProfile> = { _, _ -> error("Unexpected profile write") }
    var onTunnelToken: suspend (String, String, Long) -> ApiResult<Unit> = { _, _, _ -> error("Unexpected token write") }
    var onSaveTunnelDefinition: suspend (String?, TunnelDefinitionRequest) -> ApiResult<TunnelDefinition> = { _, _ -> error("Unexpected definition write") }
    var onRemoveTunnelRecord: suspend (TunnelRemovalTarget, String) -> ApiResult<Unit> = { _, _ -> error("Unexpected definition delete") }
    var onApplyTunnelProfile: suspend (String) -> ApiResult<TunnelResult> = { error("Unexpected profile apply") }
    var onStopTunnelProfile: suspend (String) -> ApiResult<TunnelResult> = { error("Unexpected profile stop") }
    var onTunnelLogs: suspend (String) -> ApiResult<List<TunnelLog>> = { error("Unexpected logs read") }
    override suspend fun tunnelProfile(serverUrl: String, accessToken: String, id: String) = onTunnelProfile(id)
    override suspend fun tunnelProfiles(serverUrl: String, accessToken: String) = onTunnelProfiles()
    override suspend fun tunnelDefinitions(serverUrl: String, accessToken: String) = onTunnelDefinitions()
    override suspend fun tunnelRuntime(serverUrl: String, accessToken: String) = onTunnelRuntime()
    override suspend fun tunnelRuntimeDownload(serverUrl: String, accessToken: String, version: String) = onTunnelDownload(version)
    override suspend fun detectTunnelRuntime(serverUrl: String, accessToken: String, path: String) = onTunnelDetect(path)
    override suspend fun saveTunnelProfile(serverUrl: String, accessToken: String, id: String?, request: TunnelProfileRequest) = onSaveTunnelProfile(id, request)
    override suspend fun setTunnelToken(serverUrl: String, accessToken: String, id: String, secret: String, expectedRevision: Long) = onTunnelToken(id, secret, expectedRevision)
    override suspend fun saveTunnelDefinition(serverUrl: String, accessToken: String, id: String?, request: TunnelDefinitionRequest) = onSaveTunnelDefinition(id, request)
    override suspend fun reviewTunnelUninstall(serverUrl: String, accessToken: String, target: TunnelRemovalTarget): ApiResult<TunnelUninstallReview> = error("Unexpected tunnel uninstall")
    var onAuthorizeTunnelUninstall: suspend (TunnelUninstallReview) -> ApiResult<TunnelUninstallGrant> = { error("Unexpected tunnel uninstall") }
    override suspend fun authorizeTunnelUninstall(serverUrl: String, accessToken: String, review: TunnelUninstallReview) = onAuthorizeTunnelUninstall(review)
    override suspend fun revokeTunnelUninstall(serverUrl: String, accessToken: String, grant: TunnelUninstallGrant): ApiResult<Unit> = error("Unexpected tunnel uninstall")
    override suspend fun removeTunnelRecord(serverUrl: String, accessToken: String, target: TunnelRemovalTarget, confirmedDataId: String) = onRemoveTunnelRecord(target, confirmedDataId)
    override suspend fun applyTunnelProfile(serverUrl: String, accessToken: String, id: String) = onApplyTunnelProfile(id)
    override suspend fun stopTunnelProfile(serverUrl: String, accessToken: String, id: String) = onStopTunnelProfile(id)
    override suspend fun tunnelLogs(serverUrl: String, accessToken: String, id: String) = onTunnelLogs(id)
    var onKestrelDeployment: suspend (String) -> ApiResult<KestrelCertificateDeployment> = { ApiResult.Transport(null) }
    override suspend fun kestrelCertificateDeployment(serverUrl: String, accessToken: String, id: String) = onKestrelDeployment(id)
    var onCertificates: suspend () -> ApiResult<List<ManagedCertificate>> = { ApiResult.Success(emptyList()) }
    var onCertificate: suspend (String) -> ApiResult<ManagedCertificate> = { ApiResult.Transport(null) }
    var onCertificatePreflight: suspend (List<String>, CertificateChallenge) -> ApiResult<CertificatePreflight> = { _, _ -> ApiResult.Transport(null) }
    var onCertificateMutation: suspend (CertificateAction, String?, JsonBody, String) -> ApiResult<CertificateOperation> = { _, _, _, _ -> ApiResult.Transport(null) }
    var onCertificateOperation: suspend (String) -> ApiResult<CertificateOperation> = { ApiResult.Transport(null) }
    var onCertificateCancel: suspend (String) -> ApiResult<CertificateOperation> = { ApiResult.Transport(null) }
    override suspend fun certificates(serverUrl: String, accessToken: String) = onCertificates()
    override suspend fun certificate(serverUrl: String, accessToken: String, id: String) = onCertificate(id)
    override suspend fun certificatePreflight(serverUrl: String, accessToken: String, domains: List<String>, challenge: CertificateChallenge) = onCertificatePreflight(domains, challenge)
    var onReviewCertificateUninstall: suspend (ManagedCertificate) -> ApiResult<CertificateUninstallReview> = { error("Unexpected certificate uninstall") }
    var onRetainedNginx: suspend () -> ApiResult<List<RetainedNginx>> = { error("Not configured.") }
    override suspend fun retainedNginx(serverUrl: String, accessToken: String): ApiResult<List<RetainedNginx>> =
        onRetainedNginx()
    var onReviewRetainedNginx: suspend (RetainedNginx) -> ApiResult<NginxRetentionReview> = { error("Not configured.") }
    override suspend fun reviewRetainedNginx(serverUrl: String, accessToken: String, target: RetainedNginx): ApiResult<NginxRetentionReview> =
        onReviewRetainedNginx(target)
    var onAuthorizeRetainedNginx: suspend (NginxRetentionReview) -> ApiResult<NginxRetentionGrant> = { error("Not configured.") }
    override suspend fun authorizeRetainedNginx(serverUrl: String, accessToken: String, review: NginxRetentionReview): ApiResult<NginxRetentionGrant> =
        onAuthorizeRetainedNginx(review)
    var onRevokeRetainedNginx: suspend (NginxRetentionGrant) -> ApiResult<Unit> = { error("Not configured.") }
    override suspend fun revokeRetainedNginx(serverUrl: String, accessToken: String, grant: NginxRetentionGrant): ApiResult<Unit> =
        onRevokeRetainedNginx(grant)
    var onRetainedNginxReceipt: suspend (String) -> ApiResult<NginxRemovalReceipt> = { error("Not configured.") }
    override suspend fun retainedNginxReceipt(serverUrl: String, accessToken: String, plan: String): ApiResult<NginxRemovalReceipt> =
        onRetainedNginxReceipt(plan)

    override suspend fun reviewCertificateUninstall(serverUrl: String, accessToken: String, certificate: ManagedCertificate) = onReviewCertificateUninstall(certificate)
    var onAuthorizeCertificateUninstall: suspend (CertificateUninstallReview) -> ApiResult<CertificateUninstallGrant> = { error("Unexpected certificate uninstall") }
    override suspend fun authorizeCertificateUninstall(serverUrl: String, accessToken: String, review: CertificateUninstallReview) = onAuthorizeCertificateUninstall(review)
    var onRevokeCertificateUninstall: suspend (CertificateUninstallGrant) -> ApiResult<Unit> = { error("Unexpected certificate uninstall") }
    override suspend fun revokeCertificateUninstall(serverUrl: String, accessToken: String, grant: CertificateUninstallGrant) = onRevokeCertificateUninstall(grant)
    override suspend fun certificateMutation(serverUrl: String, accessToken: String, action: CertificateAction, id: String?, body: JsonBody, idempotencyKey: String) = onCertificateMutation(action, id, body, idempotencyKey)
    override suspend fun certificateOperation(serverUrl: String, accessToken: String, id: String) = onCertificateOperation(id)
    override suspend fun cancelCertificateOperation(serverUrl: String, accessToken: String, id: String) = onCertificateCancel(id)
    var onWebSites: (suspend (String) -> ApiResult<List<WebServerSite>>)? = null
    override suspend fun webServerPublications(serverUrl: String, accessToken: String, instanceId: String) =
        when (val result = requireNotNull(onWebSites)(instanceId)) {
            is ApiResult.Success -> ApiResult.Success(NginxPublicationRecords(result.value, "a".repeat(64), null))
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    var onSaveWebSite: (suspend (String, WebServerSiteRequest) -> ApiResult<WebServerSite>)? = null
    var onDeleteWebSite: (suspend (String, String, String) -> ApiResult<Unit>)? = null
    var onPublicationReceipt: (String, String) -> ApiResult<PublicationReceipt> = { _, _ -> ApiResult.Problem(404, "missing", null) }
    override suspend fun publicationReceipt(serverUrl: String, accessToken: String, instance: String, operationId: String) = onPublicationReceipt(instance, operationId)
    override suspend fun acknowledgePublication(serverUrl: String, accessToken: String, instance: String, operationId: String, revision: String) = onPublicationReceipt(instance, operationId)
    override suspend fun previewPublication(serverUrl: String, accessToken: String, intent: PublicationIntent) =
        ApiResult.Success(PublicationReview(intent, "b".repeat(64), java.time.Instant.now().epochSecond + 300, "11111111-2222-4333-8444-555555555555"))
    override suspend fun commitPublication(serverUrl: String, accessToken: String, review: PublicationReview): ApiResult<WebServerSite?> {
        val intent = review.intent
        intent.definition?.let { return requireNotNull(onSaveWebSite)(intent.instance, it) }
        val site = requireNotNull(intent.withdrawn)
        return when (val result = requireNotNull(onDeleteWebSite)(intent.instance, site.id, site.updatedAt)) {
            is ApiResult.Success -> ApiResult.Success(null)
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    var onWebDiscover: () -> ApiResult<List<WebServer>> = { ApiResult.Success(emptyList()) }
    var onWebStatus: (String) -> ApiResult<WebServerStatus> = { ApiResult.Transport(null) }
    override suspend fun webServerStatus(serverUrl: String, accessToken: String, instanceId: String) = onWebStatus(instanceId)
    var onWebLifecycle: (String, WebServerAction, String) -> ApiResult<WebServerOperation> = { _, _, _ -> ApiResult.Transport(null) }
    var onWebOperation: (String) -> ApiResult<WebServerOperation> = { ApiResult.Transport(null) }
    override suspend fun previewNativeField(serverUrl: String, accessToken: String, intent: NginxFieldIntent): ApiResult<NginxFieldReview> = ApiResult.Transport(null)
    override suspend fun applyNativeField(serverUrl: String, accessToken: String, review: NginxFieldReview, id: String): ApiResult<NginxFieldReceipt> = ApiResult.Transport(null)
    override suspend fun nativeFieldReceipt(serverUrl: String, accessToken: String, id: String): ApiResult<NginxFieldReceipt> = ApiResult.Transport(null)
    override suspend fun nativeNginx(serverUrl: String, accessToken: String): ApiResult<NginxObservation<NginxInstance>> =
        ApiResult.Transport(null)
    override suspend fun nativeNginxSites(serverUrl: String, accessToken: String, ref: String): ApiResult<NginxObservation<NginxSite>> =
        ApiResult.Transport(null)
    override suspend fun discoverWebServers(serverUrl: String, accessToken: String): ApiResult<List<WebServer>> = onWebDiscover()
    override suspend fun webServerCandidates(serverUrl: String, accessToken: String): ApiResult<List<WebServerCandidate>> = ApiResult.Success(emptyList())
    override suspend fun webServerInstallCatalog(serverUrl: String, accessToken: String): ApiResult<WebServerInstallCatalog> = ApiResult.Success(WebServerInstallCatalog(null, null, emptyList(), ""))
    override suspend fun webServerInstallDownload(serverUrl: String, accessToken: String, version: String): ApiResult<WebServerInstallDownload> = error("Unexpected download call")
    override suspend fun integrateWebServer(serverUrl: String, accessToken: String, candidateId: String, confirmed: Boolean, idempotencyKey: String): ApiResult<WebServerOperation> = ApiResult.Transport(null)
    override suspend fun webServerLifecycle(serverUrl: String, accessToken: String, instanceId: String, action: WebServerAction, idempotencyKey: String): ApiResult<WebServerOperation> = onWebLifecycle(instanceId, action, idempotencyKey)
    override suspend fun webServerOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<WebServerOperation> = onWebOperation(operationId)
    var onWebCancel: (String) -> ApiResult<WebServerOperation> = { ApiResult.Transport(null) }
    override suspend fun cancelWebServerOperation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<WebServerOperation> = onWebCancel(operationId)

    var onOutboundProxyStatus: (suspend () -> ApiResult<OutboundProxyStatus>)? = null
    var onReviewOutboundProxy: suspend (OutboundProxyChange) -> ApiResult<OutboundProxyReview> = { change ->
        ApiResult.Success(OutboundProxyReview(java.util.UUID.randomUUID().toString(), "A".repeat(64), Long.MAX_VALUE, "B".repeat(64), change))
    }
    var onApplyOutboundProxy: (suspend (OutboundProxyReview) -> ApiResult<DockerChangeReceipt>)? = null
    var onProxyReceipt: (suspend (String) -> ApiResult<DockerChangeReceipt>)? = null
    override suspend fun outboundProxyStatus(serverUrl: String, accessToken: String) = requireNotNull(onOutboundProxyStatus)()
    override suspend fun reviewOutboundProxy(serverUrl: String, accessToken: String, change: OutboundProxyChange) =
        onReviewOutboundProxy(change)
    override suspend fun applyOutboundProxy(serverUrl: String, accessToken: String, review: OutboundProxyReview) =
        requireNotNull(onApplyOutboundProxy)(review)
    override suspend fun outboundProxyReceipt(serverUrl: String, accessToken: String, operationId: String) =
        requireNotNull(onProxyReceipt)(operationId)

    var onStartInstallation: (suspend (InstallationKind, InstallationRequest, String) -> ApiResult<InstallationOperation>)? = null
    var onInstallation: (suspend (String) -> ApiResult<InstallationOperation>)? = null
    var onActiveInstallation: (suspend (InstallationService) -> ApiResult<InstallationOperation?>)? = null
    var onCancelInstallation: (suspend (String, String) -> ApiResult<InstallationOperation>)? = null
    var onInstallationFileReference: (suspend (InstallationService, String) -> ApiResult<InstallationFileReference>)? = null
    var onInstallationUpload: (suspend (InstallationService, String, Long?, () -> InputStream) -> ApiResult<InstallationFileReference>)? = null
    override suspend fun startInstallation(serverUrl: String, accessToken: String, kind: InstallationKind,
        request: InstallationRequest, idempotencyKey: String) = requireNotNull(onStartInstallation)(kind, request, idempotencyKey)
    override suspend fun installation(serverUrl: String, accessToken: String, operationId: String) = requireNotNull(onInstallation)(operationId)
    override suspend fun activeInstallation(serverUrl: String, accessToken: String, service: InstallationService) = requireNotNull(onActiveInstallation)(service)
    override suspend fun cancelInstallation(serverUrl: String, accessToken: String, operationId: String,
        idempotencyKey: String) = requireNotNull(onCancelInstallation)(operationId, idempotencyKey)
    override suspend fun installationFileReference(serverUrl: String, accessToken: String, service: InstallationService,
        path: String) = requireNotNull(onInstallationFileReference)(service, path)
    override suspend fun uploadInstallationPackage(serverUrl: String, accessToken: String, service: InstallationService,
        fileName: String, length: Long?, open: () -> InputStream, onProgress: ((Long) -> Unit)?) =
        requireNotNull(onInstallationUpload)(service, fileName, length, open)

    var onDeploymentApplications: (suspend (String, String) -> ApiResult<List<DeploymentApplication>>)? = null
    var onDeploymentSnapshot: (suspend (String, String, String) -> ApiResult<DeploymentSnapshot>)? = null
    var onDeployRevision: suspend (String, DeploymentRevisionSource, String, String) -> ApiResult<DeploymentOperation> = { _, _, _, _ -> ApiResult.Transport(null) }
    override suspend fun deployRevision(serverUrl: String, accessToken: String, applicationId: String, source: DeploymentRevisionSource, expectedUpdatedAt: String, idempotencyKey: String) =
        onDeployRevision(applicationId, source, expectedUpdatedAt, idempotencyKey)
    var onPreviewCatalogUpdate: suspend (String, String) -> ApiResult<CatalogApplicationUpdatePreview> = { _, _ -> ApiResult.Transport(null) }
    override suspend fun previewCatalogUpdate(serverUrl: String, accessToken: String, applicationId: String, templateVersion: String) = onPreviewCatalogUpdate(applicationId, templateVersion)
    var onUpdateCatalog: suspend (CatalogApplicationUpdatePreview, String) -> ApiResult<DeploymentOperation> = { _, _ -> ApiResult.Transport(null) }
    override suspend fun updateCatalogApplication(serverUrl: String, accessToken: String, preview: CatalogApplicationUpdatePreview, idempotencyKey: String) = onUpdateCatalog(preview, idempotencyKey)
    var onUpdateDeploymentDefinition: suspend (String, DeploymentDefinitionUpdate, String) -> ApiResult<DeploymentApplication> = { _, _, _ -> ApiResult.Transport(null) }
    override suspend fun updateDeploymentDefinition(serverUrl: String, accessToken: String, applicationId: String, definition: DeploymentDefinitionUpdate, idempotencyKey: String) =
        onUpdateDeploymentDefinition(applicationId, definition, idempotencyKey)
    var onDeploymentRuntime: (suspend (String, String) -> ApiResult<DeploymentRuntime>)? = null
    var onDeploymentTemplates: (suspend (String, String) -> ApiResult<List<DeploymentTemplate>>)? = null
    var onDeploymentLogs: (suspend (String, String, String, Int) -> ApiResult<DeploymentLog>)? = null
    var onRollbackDeployment: (suspend (String, String, String, String, String) -> ApiResult<DeploymentOperation>)? = null
    var onDeploymentLifecycle: suspend (String, String, String, DeploymentLifecycleAction, String) -> ApiResult<DeploymentOperation> = { _, _, _, _, _ -> ApiResult.Transport(null) }
    var onDeleteDeployment: suspend (String, String, String, String) -> ApiResult<DeploymentOperation> = { _, _, _, _ -> ApiResult.Transport(null) }
    var onCancelDeploymentOperation: suspend (String, String, String, String) -> ApiResult<DeploymentOperation> = { _, _, _, _ -> ApiResult.Transport(null) }
    override suspend fun deploymentLifecycle(serverUrl: String, accessToken: String, applicationId: String, action: DeploymentLifecycleAction, idempotencyKey: String) =
        onDeploymentLifecycle(serverUrl, accessToken, applicationId, action, idempotencyKey)
    override suspend fun deleteDeployment(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String) =
        onDeleteDeployment(serverUrl, accessToken, applicationId, idempotencyKey)
    override suspend fun cancelDeploymentOperation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String) =
        onCancelDeploymentOperation(serverUrl, accessToken, operationId, idempotencyKey)

    override suspend fun exportDeploymentDescriptor(serverUrl: String, accessToken: String, id: String) = ApiResult.Transport(null)
    override suspend fun restoreDeploymentDescriptor(serverUrl: String, accessToken: String, file: DeploymentDescriptor) = ApiResult.Transport(null)
    override suspend fun deploymentApplications(serverUrl: String, accessToken: String) =
        requireNotNull(onDeploymentApplications)(serverUrl, accessToken)
    override suspend fun deploymentSnapshot(serverUrl: String, accessToken: String, applicationId: String) =
        requireNotNull(onDeploymentSnapshot)(serverUrl, accessToken, applicationId)
    override suspend fun deploymentRuntime(serverUrl: String, accessToken: String) =
        requireNotNull(onDeploymentRuntime)(serverUrl, accessToken)
    override suspend fun deploymentTemplates(serverUrl: String, accessToken: String) =
        requireNotNull(onDeploymentTemplates)(serverUrl, accessToken)
    override suspend fun deploymentLogs(serverUrl: String, accessToken: String, applicationId: String, tail: Int) =
        requireNotNull(onDeploymentLogs)(serverUrl, accessToken, applicationId, tail)
    override suspend fun rollbackDeployment(serverUrl: String, accessToken: String, applicationId: String, revisionId: String, idempotencyKey: String) =
        requireNotNull(onRollbackDeployment)(serverUrl, accessToken, applicationId, revisionId, idempotencyKey)

    var onLogin: (suspend (String, String, CharArray) -> ApiResult<LoginSession>)? = null
    var onHostOperatingSystem: (suspend (String) -> ApiResult<HostOperatingSystemKind>)? = null
    var onRefresh: (suspend (String, String) -> ApiResult<AuthTokens>)? = null
    var onLogout: (suspend (String, String, String) -> ApiResult<Unit>)? = null
    var onElevation: (suspend (String, String, String, String, CharArray?, String?) -> ApiResult<ElevationGrant>)? = null
    var onFileElevation: (suspend (String, String, String, String?, CharArray?, List<String>, Boolean, String?) -> ApiResult<FileElevationGrant>)? = null
    var onListDirectory: (suspend (String, String, String) -> ApiResult<DirectoryListing>)? = null
    var onSetFilePermissions: (suspend (String, String, String, Int, Boolean) -> ApiResult<RemoteFileProperties>)? = null
    var onFileProperties: (suspend (String, String, String) -> ApiResult<RemoteFileProperties>)? = null
    var onCreateDirectory: (suspend (String, String, String) -> ApiResult<Unit>)? = null
    var onDelete: (suspend (String, String, String) -> ApiResult<Unit>)? = null
    var onRename: (suspend (String, String, String, String) -> ApiResult<Unit>)? = null
    var onMove: (suspend (String, String, String, String) -> ApiResult<Unit>)? = null
    var onCopy: (suspend (String, String, String, String) -> ApiResult<Unit>)? = null
    var onUpload: (suspend (String, String, String, String, InputStream, Long?, ((Long) -> Unit)?) -> ApiResult<Unit>)? = null
    var onPerformanceInfo: (suspend (String, String) -> ApiResult<PerformanceInfo>)? = null
    var onPerformanceHistory: (suspend (String, String) -> ApiResult<List<PerformanceSnapshot>>)? = null
    var onNetworkAddresses: (suspend (String, String) -> ApiResult<List<NetworkAddress>>)? = null
    var onPerformance: (suspend (String, String) -> ApiResult<PerformanceSnapshot>)? = null
    var onProcesses: (suspend (String, String, Int, Int, String?, ProcessSort, Boolean) -> ApiResult<ProcessPage>)? = null
    var onKill: (suspend (String, String, Int, String) -> ApiResult<ProcessKillResult>)? = null
    var onDownload: (suspend (String, String, String, DownloadSink, ((Long, Long?) -> Unit)?) -> ApiResult<Long>)? = null
    var onThumbnail: (suspend (String, String, String, Int) -> ApiResult<ByteArray>)? = null
    var onCreateUploadSession:
        (suspend (String, String, String, String, Long, Long?, String) -> ApiResult<UploadSession>)? = null
    var onUploadSession: (suspend (String, String, String) -> ApiResult<UploadSession>)? = null
    var onSendUploadChunk:
        (suspend (String, String, String, Long, Long, InputStream, ((Long) -> Unit)?) -> UploadChunkResult)? = null
    var onCommitUpload: (suspend (String, String, String, String?) -> ApiResult<Unit>)? = null
    var onAbortUpload: (suspend (String, String, String) -> ApiResult<Unit>)? = null

    var loginCount = 0
        private set

    var refreshCount = 0
        private set

    var elevationCount = 0
        private set

    var logoutCount = 0
        private set

    val elevationTargets = mutableListOf<String>()
    val elevationAccounts = mutableListOf<String?>()
    val listDirectoryPaths = mutableListOf<String>()
    val killCalls = mutableListOf<Pair<Int, String>>()

    /** Abandoned sessions, so a test can assert that cancel really told the server. */
    val abortedUploadIds = mutableListOf<String>()
    val committedUploadIds = mutableListOf<String>()

    /** Offsets requested through the authoritative read, so a test can count resynchronisations. */
    val uploadSessionReads = mutableListOf<String>()

    override suspend fun login(serverUrl: String, identifier: String, password: CharArray): ApiResult<LoginSession> {
        loginCount++
        return requireHandler(onLogin, "login")(serverUrl, identifier, password)
    }

    /** Addresses asked for their host operating system, so a test can prove who was *not* asked. */
    val hostOperatingSystemLookups = mutableListOf<String>()

    override suspend fun hostOperatingSystem(serverUrl: String): ApiResult<HostOperatingSystemKind> {
        hostOperatingSystemLookups += serverUrl
        return requireHandler(onHostOperatingSystem, "hostOperatingSystem")(serverUrl)
    }

    override suspend fun refresh(serverUrl: String, refreshToken: String): ApiResult<AuthTokens> {
        refreshCount++
        return requireHandler(onRefresh, "refresh")(serverUrl, refreshToken)
    }

    override suspend fun logout(serverUrl: String, accessToken: String, refreshToken: String): ApiResult<Unit> {
        logoutCount++
        return requireHandler(onLogout, "logout")(serverUrl, accessToken, refreshToken)
    }

    override suspend fun requestElevation(
        serverUrl: String,
        accessToken: String,
        capability: String,
        target: String,
        password: CharArray?,
        administratorUsername: String?,
    ): ApiResult<ElevationGrant> {
        elevationCount++
        elevationTargets += target
        elevationAccounts += administratorUsername
        return requireHandler(onElevation, "requestElevation")(serverUrl, accessToken, capability, target, password, administratorUsername)
    }

    override suspend fun requestFileElevation(
        serverUrl: String,
        accessToken: String,
        path: String,
        capability: String?,
        password: CharArray?,
        relatedPaths: List<String>,
        includeDescendants: Boolean,
        administratorUsername: String?,
    ): ApiResult<FileElevationGrant> {
        elevationCount++
        elevationTargets += path
        elevationAccounts += administratorUsername
        return requireHandler(onFileElevation, "requestFileElevation")(
            serverUrl,
            accessToken,
            path,
            capability,
            password,
            relatedPaths,
            includeDescendants,
            administratorUsername,
        )
    }

    override suspend fun listDirectory(serverUrl: String, accessToken: String, path: String): ApiResult<DirectoryListing> {
        listDirectoryPaths += path
        return requireHandler(onListDirectory, "listDirectory")(serverUrl, accessToken, path)
    }

    override suspend fun setFilePermissions(serverUrl: String, accessToken: String, path: String, unixMode: Int, recursive: Boolean): ApiResult<RemoteFileProperties> =
        requireHandler(onSetFilePermissions, "setFilePermissions")(serverUrl, accessToken, path, unixMode, recursive)

    var onTerminalSettings: (suspend (String) -> ApiResult<app.relaxkonos.mobile.core.net.TerminalSettings>)? = null
    var onSaveTerminalSettings: (suspend (String, app.relaxkonos.mobile.core.net.TerminalSettings) -> ApiResult<app.relaxkonos.mobile.core.net.TerminalSettings>)? = null
    override suspend fun terminalSettings(serverUrl: String, accessToken: String, workspaceId: String) = requireNotNull(onTerminalSettings)(workspaceId)
    override suspend fun saveTerminalSettings(serverUrl: String, accessToken: String, workspaceId: String, settings: app.relaxkonos.mobile.core.net.TerminalSettings) = requireNotNull(onSaveTerminalSettings)(workspaceId, settings)

    override suspend fun fileProperties(serverUrl: String, accessToken: String, path: String): ApiResult<RemoteFileProperties> =
        requireHandler(onFileProperties, "fileProperties")(serverUrl, accessToken, path)

    override suspend fun createDirectory(serverUrl: String, accessToken: String, path: String): ApiResult<Unit> =
        requireHandler(onCreateDirectory, "createDirectory")(serverUrl, accessToken, path)

    override suspend fun delete(serverUrl: String, accessToken: String, path: String): ApiResult<Unit> =
        requireHandler(onDelete, "delete")(serverUrl, accessToken, path)

    override suspend fun rename(serverUrl: String, accessToken: String, sourcePath: String, newName: String): ApiResult<Unit> =
        requireHandler(onRename, "rename")(serverUrl, accessToken, sourcePath, newName)

    override suspend fun move(serverUrl: String, accessToken: String, sourcePath: String, destinationPath: String): ApiResult<Unit> =
        requireHandler(onMove, "move")(serverUrl, accessToken, sourcePath, destinationPath)

    override suspend fun copy(serverUrl: String, accessToken: String, sourcePath: String, destinationPath: String): ApiResult<Unit> =
        requireHandler(onCopy, "copy")(serverUrl, accessToken, sourcePath, destinationPath)

    override suspend fun upload(
        serverUrl: String,
        accessToken: String,
        targetDirectoryPath: String,
        fileName: String,
        source: InputStream,
        contentLength: Long?,
        onProgress: ((Long) -> Unit)?,
    ): ApiResult<Unit> = requireHandler(onUpload, "upload")(
        serverUrl,
        accessToken,
        targetDirectoryPath,
        fileName,
        source,
        contentLength,
        onProgress,
    )

    override suspend fun createUploadSession(
        serverUrl: String,
        accessToken: String,
        targetDirectoryPath: String,
        fileName: String,
        length: Long,
        lastModifiedMillis: Long?,
        idempotencyKey: String,
    ): ApiResult<UploadSession> = requireHandler(onCreateUploadSession, "createUploadSession")(
        serverUrl,
        accessToken,
        targetDirectoryPath,
        fileName,
        length,
        lastModifiedMillis,
        idempotencyKey,
    )

    override suspend fun uploadSession(serverUrl: String, accessToken: String, uploadId: String): ApiResult<UploadSession> {
        uploadSessionReads += uploadId
        return requireHandler(onUploadSession, "uploadSession")(serverUrl, accessToken, uploadId)
    }

    override suspend fun sendUploadChunk(
        serverUrl: String,
        accessToken: String,
        uploadId: String,
        offset: Long,
        chunkLength: Long,
        source: InputStream,
        onInFlight: ((Long) -> Unit)?,
    ): UploadChunkResult = requireHandler(onSendUploadChunk, "sendUploadChunk")(
        serverUrl,
        accessToken,
        uploadId,
        offset,
        chunkLength,
        source,
        onInFlight,
    )

    override suspend fun commitUpload(
        serverUrl: String,
        accessToken: String,
        uploadId: String,
        contentHash: String?,
    ): ApiResult<Unit> {
        committedUploadIds += uploadId
        return requireHandler(onCommitUpload, "commitUpload")(serverUrl, accessToken, uploadId, contentHash)
    }

    override suspend fun abortUpload(serverUrl: String, accessToken: String, uploadId: String): ApiResult<Unit> {
        abortedUploadIds += uploadId
        return requireHandler(onAbortUpload, "abortUpload")(serverUrl, accessToken, uploadId)
    }

    override suspend fun performanceInfo(serverUrl: String, accessToken: String): ApiResult<PerformanceInfo> =
        requireHandler(onPerformanceInfo, "performanceInfo")(serverUrl, accessToken)
    override suspend fun performanceHistory(serverUrl: String, accessToken: String): ApiResult<List<PerformanceSnapshot>> =
        requireHandler(onPerformanceHistory, "performanceHistory")(serverUrl, accessToken)
    override suspend fun networkAddresses(serverUrl: String, accessToken: String): ApiResult<List<NetworkAddress>> =
        requireHandler(onNetworkAddresses, "networkAddresses")(serverUrl, accessToken)
    override suspend fun performanceSnapshot(serverUrl: String, accessToken: String): ApiResult<PerformanceSnapshot> =
        requireHandler(onPerformance, "performanceSnapshot")(serverUrl, accessToken)
    override suspend fun queryProcesses(
        serverUrl: String,
        accessToken: String,
        page: Int,
        pageSize: Int,
        filter: String?,
        sort: ProcessSort,
        descending: Boolean,
        elevated: Boolean,
    ): ApiResult<ProcessPage> = requireHandler(onProcesses, "queryProcesses")(serverUrl, accessToken, page, pageSize, filter, sort, descending)

    override suspend fun killProcess(serverUrl: String, accessToken: String, pid: Int, expectedStartTime: String, elevated: Boolean): ApiResult<ProcessKillResult> {
        killCalls += pid to expectedStartTime
        return requireHandler(onKill, "killProcess")(serverUrl, accessToken, pid, expectedStartTime)
    }

    override suspend fun download(
        serverUrl: String,
        accessToken: String,
        path: String,
        sink: DownloadSink,
        onProgress: ((Long, Long?) -> Unit)?,
    ): ApiResult<Long> = requireHandler(onDownload, "download")(serverUrl, accessToken, path, sink, onProgress)

    override suspend fun thumbnail(
        serverUrl: String,
        accessToken: String,
        path: String,
        maxEdge: Int,
    ): ApiResult<ByteArray> = requireHandler(onThumbnail, "thumbnail")(serverUrl, accessToken, path, maxEdge)

    private fun <T> requireHandler(handler: T?, name: String): T =
        handler ?: error("FakeGateway.$name was called but no handler was configured.")
}

/** A successful login result with the given token values. */
fun loginSession(
    accessToken: String = "access-1",
    refreshToken: String = "refresh-1",
    userName: String = "nana",
    workspaceName: String = "studio",
    capabilities: Set<String> = emptySet(),
): LoginSession = LoginSession(
    userName = userName,
    workspaceName = workspaceName,
    server = ServerDescriptor(platform = "linux", capabilities = capabilities),
    tokens = AuthTokens(
        accessToken = accessToken,
        refreshToken = refreshToken,
        accessTokenExpiresAtMillis = null,
        refreshTokenExpiresAtMillis = null,
    ),
 workspaceId = "11111111-1111-1111-1111-111111111111")

fun engineProof(action: DockerEngineAction) = DockerEngineReview(java.util.UUID.randomUUID().toString(), action,
    "a".repeat(64), System.currentTimeMillis() / 1000 + 300, "B".repeat(64))
fun verifiedEngine(id: String) = DockerChangeReceipt(id, "verified", DockerOperation(true, "", emptyList(), false))
