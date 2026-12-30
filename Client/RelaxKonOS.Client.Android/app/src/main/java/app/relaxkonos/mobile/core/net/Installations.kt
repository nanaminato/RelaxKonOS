package app.relaxkonos.mobile.core.net

import java.util.UUID
import org.json.JSONObject

/** Current InstallationContracts projection. Route spelling follows InstallationApiRoutes. */
enum class InstallationService(val wire: String, val capability: String, val elevation: String) {
    Smb("smb", ServerCapabilities.FILE_SERVICES, "smbInstall"),
    Nginx("nginx", ServerCapabilities.WEB_SERVER, "nginxInstall"),
    Frp("frp", ServerCapabilities.TUNNELS, "frpInstall"),
    Mihomo("mihomo", ServerCapabilities.PROXY, "mihomoInstall"),
    Docker("docker", ServerCapabilities.DOCKER, "dockerInstall"),
    SingBox("singBox", ServerCapabilities.PROXY_SERVER, "singBoxInstall"),
    Squid("squid", ServerCapabilities.GATEWAY_PROXY, "proxyServiceAction"),
    Tailscale("tailscale", ServerCapabilities.TAILSCALE, "hostNetworkChange");

    val kinds: Set<InstallationKind> get() = when (this) {
        Smb, Docker -> setOf(InstallationKind.Install)
        Nginx, Frp, Tailscale -> setOf(InstallationKind.Install, InstallationKind.Upgrade, InstallationKind.Repair, InstallationKind.Uninstall)
        Squid -> setOf(InstallationKind.Install, InstallationKind.Upgrade, InstallationKind.Uninstall)
        Mihomo, SingBox -> InstallationKind.entries.toSet()
    }
    val elevationTarget: String get() = name.lowercase(java.util.Locale.ROOT)
    val acceptsPackage: Boolean get() = this == Nginx || this == Frp
    val supportsRollback: Boolean get() = this == Frp || this == Mihomo || this == SingBox
}

enum class InstallationKind(val wire: String) {
    Install("install"), Upgrade("upgrade"), Repair("repair"), Uninstall("uninstall"), Rollback("rollback")
}

enum class InstallationState(val wire: String) {
    Queued("queued"), Running("running"), Succeeded("succeeded"), Failed("failed"),
    Cancelled("cancelled"), Interrupted("interrupted");
    val active: Boolean get() = this == Queued || this == Running
}

enum class InstallationStage(val wire: String) {
    Queued("queued"), Preflight("preflight"), Preparing("preparing"), UpdatingPackageLists("updatingPackageLists"),
    Downloading("downloading"), Copying("copying"), Verifying("verifying"), Extracting("extracting"),
    Installing("installing"), Configuring("configuring"), Activating("activating"), HealthChecking("healthChecking"),
    RollingBack("rollingBack"), Completed("completed"), Failed("failed"), Cancelled("cancelled"), Interrupted("interrupted")
}

object InstallationProblemCodes {
    const val STORE_UNAVAILABLE = "installation.store_unavailable"
    const val INVALID_REQUEST = "installation.invalid_request"
    const val CONFIRMATION_REQUIRED = "installation.confirmation_required"
    const val IDEMPOTENCY_REQUIRED = "installation.idempotency_required"
    const val IDEMPOTENCY_CONFLICT = "installation.idempotency_conflict"
    const val RESOURCE_CONFLICT = "installation.resource_conflict"
    const val NOT_CANCELLABLE = "installation.not_cancellable"
    const val INTERRUPTED = "installation.interrupted"
    const val CANCELLED = "installation.cancelled"
    const val HELPER_PROTOCOL = "installation.helper_protocol"
    const val NOT_SUPPORTED = "installation.not_supported"
    const val FAILED = "installation.failed"
    const val RECOVERY_UNKNOWN = "installation.recovery_unknown"
    const val HEALTH_CHECK_FAILED = "installation.health_check_failed"
    const val FILE_REFERENCE_UNAVAILABLE = "installation.file_reference_unavailable"
    const val PERMISSION_DENIED = "installation.permission_denied"
}

data class InstallationOperation(
    val operationId: String,
    val service: InstallationService,
    val kind: InstallationKind,
    val state: InstallationState,
    val stage: InstallationStage,
    /** Verified progress in this stage, never overall progress. */
    val progress: Int?,
    val problemCode: String?,
    val createdAtMillis: Long,
    val startedAtMillis: Long?,
    val completedAtMillis: Long?,
    val cancellable: Boolean,
)

data class InstallationFileReference(val id: String, val fileName: String, val length: Long, val expiresAtMillis: Long) {
    fun expired(nowMillis: Long = System.currentTimeMillis()): Boolean = expiresAtMillis <= nowMillis
}

sealed interface InstallationRequest {
    val confirmed: Boolean
    val service: InstallationService

    /** Kinds this specific request may be submitted with; component-frozen requests add update/uninstall. */
    val allowedKinds: Set<InstallationKind> get() = service.kinds
}
data class SmbInstallationRequest(override val confirmed: Boolean) : InstallationRequest { override val service = InstallationService.Smb }
data class DockerInstallationRequest(override val confirmed: Boolean) : InstallationRequest { override val service = InstallationService.Docker }
data class NginxInstallationRequest(override val confirmed: Boolean, val version: String? = null, val fileReferenceId: String? = null) : InstallationRequest {
    override val service = InstallationService.Nginx
}
data class FrpInstallationRequest(override val confirmed: Boolean, val version: String? = null, val rollback: Boolean = false,
    val fileReferenceId: String? = null) : InstallationRequest { override val service = InstallationService.Frp }

/**
 * A change already frozen by the host component planner. The execution request is submitted through
 * the owning domain's installation ledger, so approval, elevation, idempotency and recovery stay the
 * same as installing from that application; the component center never invents a package or version.
 */
data class ComponentFrozenInstallationRequest(
    override val confirmed: Boolean,
    override val service: InstallationService,
    val componentId: String,
    val planRequestJson: String,
    val expectedTargetJson: String,
    val archive: Boolean,
    override val allowedKinds: Set<InstallationKind>,
) : InstallationRequest

data class ComponentMaintenanceInstallationRequest(
    override val confirmed: Boolean,
    override val service: InstallationService,
    val componentId: String,
    val operationId: String,
    val action: String,
) : InstallationRequest {
    override val allowedKinds: Set<InstallationKind> get() = setOf(InstallationKind.Repair)
}


object InstallationRoutes {
    const val ROOT = "/api/v1.0/installations"
    fun start(service: InstallationService, kind: InstallationKind) = "$ROOT/${service.name}/${kind.name}"
    fun operation(id: String) = "$ROOT/${operationId(id)}"
    fun cancel(id: String) = "${operation(id)}/cancel"
    fun active(service: InstallationService) = "$ROOT/active?service=${service.name}"
    fun fileReference(service: InstallationService) = "$ROOT/${service.name}/file-reference"
    fun packageUpload(service: InstallationService) = "$ROOT/${service.name}/package"
    internal fun canonicalId(id: String): String {
        require(id.matches(Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")))
        return UUID.fromString(id).toString()
    }
    internal fun operationId(id: String) = canonicalId(id).also {
        require(it != "00000000-0000-0000-0000-000000000000")
    }
}

internal object InstallationWire {
    fun request(request: InstallationRequest, kind: InstallationKind): JsonBody {
        require(kind in request.allowedKinds)
        val body = JsonBody().bool("confirmed", request.confirmed)
        when (request) {
            is NginxInstallationRequest -> {
                validateSource(kind, request.fileReferenceId, false)
                body.string("version", request.version).string("fileReferenceId", request.fileReferenceId)
            }
            is FrpInstallationRequest -> {
                validateSource(kind, request.fileReferenceId, request.rollback)
                body.string("version", request.version).bool("rollback", request.rollback).string("fileReferenceId", request.fileReferenceId)
            }
            is ComponentFrozenInstallationRequest -> {
                require(kind in request.allowedKinds)
                val execution = JSONObject()
                    .put("componentId", request.componentId)
                    .put("request", JSONObject(request.planRequestJson))
                    .put("expected", JSONObject(request.expectedTargetJson))
                body.raw(if (request.archive) "frozenArchive" else "frozenPackage", execution.toString())
            }
            is ComponentMaintenanceInstallationRequest -> {
                require(request.componentId == "tailscale" && request.service == InstallationService.Tailscale)
                require(request.action in setOf("ConfigureOfficialSource", "RefreshSources", "Stop", "Close"))
                body.raw("recovery", JSONObject().put("componentId", request.componentId)
                    .put("operationId", request.operationId).put("action", request.action).toString())
            }
            is ManagedRuntimeInstallationRequest -> {
                require(kind == request.kind)
                body.raw("plan", request.plan)
            }
            else -> Unit
        }
        return body
    }

    private fun validateSource(kind: InstallationKind, reference: String?, rollback: Boolean) {
        require(!rollback || kind == InstallationKind.Repair)
        require(reference == null || (reference.isNotBlank() && kind == InstallationKind.Install && !rollback))
    }

    fun operation(payload: String): InstallationOperation = JSONObject(payload).let { json ->
        InstallationOperation(
            InstallationRoutes.operationId(json.getString("operationId")),
            InstallationService.entries.single { it.wire == json.getString("service") },
            InstallationKind.entries.single { it.wire == json.getString("kind") },
            InstallationState.entries.single { it.wire == json.getString("state") },
            InstallationStage.entries.single { it.wire == json.getString("stage") },
            if (json.isNull("progress")) null else json.getInt("progress").also { require(it in 0..100) },
            json.optNullableString("problemCode"), instant(json, "createdAt"),
            optionalInstant(json, "startedAt"), optionalInstant(json, "completedAt"), json.getBoolean("cancellable"),
        )
    }

    fun fileReference(payload: String): InstallationFileReference = JSONObject(payload).let { json ->
        InstallationFileReference(json.getString("id").also { require(it.isNotBlank()) }, json.getString("fileName"),
            json.getLong("length").also { require(it >= 0) }, instant(json, "expiresAt"))
    }
    private fun instant(json: JSONObject, key: String): Long = requireNotNull(IsoInstant.toEpochMillis(json.getString(key)))
    private fun optionalInstant(json: JSONObject, key: String): Long? = if (json.isNull(key)) null else instant(json, key)
}
