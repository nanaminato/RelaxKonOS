package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID
import java.util.Locale

/** Current definition and runtime facts. Configuration values depend on the current control grant. */
data class DeploymentApplication(
    val id: String,
    val name: String,
    val sourceKind: String,
    val workloadKind: String,
    val desiredState: String,
    val actualState: String,
    val readinessLevel: String,
    val currentRevisionNumber: Int?,
    val containerName: String?,
    val containerPort: Int,
    val hostPort: Int?,
    val bindAddress: String,
    /** Server-authoritative association with a RelaxKonOS-owned reverse-proxy site. */
    val siteId: String?,
    val domain: String?,
    val driftProblemCode: String?,
    /** The exact product template used to create this instance, if any. */
    val catalogTemplateId: String?,
    val catalogTemplateVersion: String?,
    val healthCheckPath: String?,
    val limits: DeploymentLimits,
    val volumes: List<DeploymentVolume>,
    val configuration: List<DeploymentDefinitionConfig>,
    /** Full server timestamp is the optimistic definition version; never truncate its ticks. */
    val updatedAt: String,
    val currentRevisionId: String?,
    val containerId: String?,
)

data class DeploymentRevision(
    val id: String, val number: Int, val imageReference: String, val isCurrent: Boolean,
    val catalogTemplateId: String?, val catalogTemplateVersion: String?,
)

/** Bounded, server-sanitized workload output. Android never receives an unbounded log stream here. */
data class DeploymentLog(
    val applicationId: String,
    val revisionId: String?,
    val containerId: String?,
    val lines: List<String>,
    val truncated: Boolean,
) {
    fun matches(application: DeploymentApplication, tail: Int): Boolean =
        applicationId == application.id && revisionId == application.currentRevisionId &&
            lines.size <= tail && lines.all { it.length <= 512 } &&
            if (containerId == null) lines.isEmpty() && !truncated
            else revisionId != null && containerId == application.containerId && containerId.matches(Regex("[0-9a-f]{64}"))
}
data class DeploymentOperationDiagnostics(val operationId: String, val lines: List<String>, val truncated: Boolean)

data class DeploymentOperation(
    val operationId: String,
    val applicationId: String,
    val kind: String,
    val state: String,
    val stage: String,
    val progress: Int?,
    val problemCode: String?,
    val recoveryProblemCode: String?,
    val createdAtMillis: Long?,
    val cancellable: Boolean,
)

data class DeploymentSnapshot(
    val application: DeploymentApplication,
    val revisions: List<DeploymentRevision>,
    val operations: List<DeploymentOperation>,
    val activeOperation: DeploymentOperation?,
)

data class DeploymentRuntime(
    val isAvailable: Boolean,
    val problemCode: String,
    val serverVersion: String?,
    val operatingSystem: String?,
    val architecture: String?,
)

/** Server-owned template metadata. Android consumes this rather than copying runtime defaults. */
data class DeploymentTemplate(
    val sourceKind: String,
    val displayName: String,
    val defaultBaseImage: String?,
    val requiresArchive: Boolean,
    val requiresImageReference: Boolean,
    val supportsSelfContained: Boolean,
    val defaultContainerPort: Int,
)

data class DeploymentImageTag(val tag: String, val imageReference: String)
data class DeploymentImageTags(val available: Boolean, val tags: List<DeploymentImageTag>)

/** Product application catalogue, distinct from the AD02 runtime-source templates above. */
data class CatalogTemplate(
    val schemaVersion: String,
    val id: String,
    val version: String,
    val publisher: String,
    val source: String,
    val trusted: Boolean,
    val purpose: String,
    val description: String,
    val supportedPlatforms: List<String>,
    val requiredCapabilities: List<String>,
    val minimumResources: CatalogResources,
    val fields: List<CatalogField>,
    val volumes: List<CatalogVolume>,
    val containerPort: Int,
    val accessPath: String?,
    val maintenanceNotes: String,
    val withdrawn: Boolean,
)

data class CatalogResources(val cpuCores: Double?, val memoryBytes: Long?, val pidsLimit: Int?)

data class CatalogField(
    val id: String,
    val type: String,
    val required: Boolean,
    val defaultValue: String?,
    val options: List<String>,
    val labels: Map<String, String>,
    val help: String?,
) {
    fun label(): String = labels[Locale.getDefault().language] ?: labels["en"] ?: id
}
data class CatalogVolume(val name: String, val containerPath: String)
data class CatalogTopology(
    val templateId: String, val templateVersion: String, val bindAddress: String, val hostPort: Int,
    val webService: String, val healthPath: String, val services: List<CatalogTopologyService>,
) {
    fun matches(template: CatalogTemplate, port: Int): Boolean =
        template.id == templateId && template.version == templateVersion && port == hostPort
}

data class CatalogTopologyService(
    val id: String, val imageReference: String, val containerPort: Int,
    val dependsOn: List<String>, val volumes: List<CatalogVolume>,
)

val CatalogTemplate.requiresTopology: Boolean
    get() = ServerCapabilities.APPLICATION_DEPLOYMENTS_COMPOSE in requiredCapabilities

data class CatalogFieldValue(val id: String, val value: String)

/**
 * All local checks are explanatory only; the server repeats every check before it creates a
 * definition.  Unknown catalogue input fails closed instead of being rendered as a text field.
 */
data class CatalogInstallCompatibility(val blockers: Set<CatalogInstallBlocker>) {
    val canInstall: Boolean get() = blockers.isEmpty()
}

enum class CatalogInstallBlocker {
    UnsupportedSchema,
    UntrustedSource,
    Withdrawn,
    MissingCapability,
    RuntimeUnavailable,
    UnsupportedPlatform,
    InvalidField,
}

fun CatalogTemplate.compatibility(
    capabilities: Set<String>,
    runtime: DeploymentRuntime?,
): CatalogInstallCompatibility {
    val blockers = buildSet {
        if (schemaVersion != "2") add(CatalogInstallBlocker.UnsupportedSchema)
        if (!trusted) add(CatalogInstallBlocker.UntrustedSource)
        if (withdrawn) add(CatalogInstallBlocker.Withdrawn)
        if (!requiredCapabilities.all(capabilities::contains)) add(CatalogInstallBlocker.MissingCapability)
        if (!hasValidFields()) add(CatalogInstallBlocker.InvalidField)
        if (runtime?.isAvailable != true) {
            add(CatalogInstallBlocker.RuntimeUnavailable)
        } else if (!supports(runtime)) {
            add(CatalogInstallBlocker.UnsupportedPlatform)
        }
    }
    return CatalogInstallCompatibility(blockers)
}

private fun CatalogTemplate.hasValidFields(): Boolean =
    fields.map(CatalogField::id).toSet().size == fields.size && fields.all { field ->
        field.id.isNotBlank() && field.type in setOf("text", "number", "enum", "secret") &&
            (field.type != "enum" || field.options.isNotEmpty()) &&
            (field.defaultValue == null || field.type != "secret") &&
            (field.defaultValue == null || field.type != "enum" || field.defaultValue in field.options)
    }

private fun CatalogTemplate.supports(runtime: DeploymentRuntime): Boolean {
    val operatingSystem = runtime.operatingSystem?.trim()?.lowercase() ?: return false
    val architecture = when (runtime.architecture?.trim()?.lowercase()) {
        "amd64", "x86_64", "x64" -> "amd64"
        "arm64", "aarch64" -> "arm64"
        "arm", "armv7l", "armhf", "arm/v7" -> "arm"
        else -> return false
    }
    return "$operatingSystem/$architecture" in supportedPlatforms
}

/** A staged archive reference; its server-side expiry and bytes never become a deployment secret. */
data class DeploymentArchive(val referenceId: String, val fileName: String, val length: Long, val expiresAtMillis: Long?)

/** A constrained configuration entry. A secret value is sent only for deployment creation and never retained in snapshots. */
data class DeploymentConfigEntry(val name: String, val value: String, val isSecret: Boolean)

data class DeploymentVolume(val name: String, val containerPath: String, val readOnly: Boolean)
data class DeploymentLimits(val cpuCores: Double?, val memoryBytes: Long?, val pidsLimit: Int?)

/** The definition fields shared by image and archive deployments. */
data class ImageDeploymentDefinition(
    val name: String,
    val containerPort: Int,
    val hostPort: Int? = null,
    val bindAddress: String = "127.0.0.1",
    val healthCheckPath: String = "/",
    val configuration: List<DeploymentConfigEntry> = emptyList(),
    val workloadKind: String = "web",
    val readinessLevel: String = "http",
    val limits: DeploymentLimits? = null,
    val volumes: List<DeploymentVolume> = emptyList(),
    val siteId: String? = null,
)

/** Archive input and the same application definition fields as the image path. */
data class ArchiveDeploymentDefinition(
    val sourceKind: String,
    val name: String,
    val containerPort: Int,
    val workloadKind: String,
    val readinessLevel: String,
    val healthCheckPath: String?,
    val baseImage: String? = null,
    val runtimeVersion: String? = null,
    val programEntry: String? = null,
    val selfContained: Boolean = false,
    val configuration: List<DeploymentConfigEntry> = emptyList(),
    val hostPort: Int? = null,
    val bindAddress: String = "127.0.0.1",
    val limits: DeploymentLimits? = null,
    val volumes: List<DeploymentVolume> = emptyList(),
    val siteId: String? = null,
    val arguments: List<String> = emptyList(),
)

/** Closed set mirroring the server lifecycle routes; callers cannot submit arbitrary action paths. */
enum class DeploymentLifecycleAction { Start, Stop, Restart }

object ApplicationDeploymentRoutes {
    const val APPLICATIONS = "/api/v1.0/application-deployments/applications"
    const val RUNTIME = "/api/v1.0/docker/status"
    const val TEMPLATES = "/api/v1.0/application-deployments/templates"
    const val IMAGE_TAGS = "/api/v1.0/application-deployments/image-tags"
    const val CATALOG = "/api/v1.0/application-deployments/catalog"
    const val CATALOG_INSTALL = "$CATALOG/install"
    const val UPLOADS = "/api/v1.0/application-deployments/uploads"
    const val FILE_REFERENCES = "/api/v1.0/application-deployments/file-references"
    fun application(id: String): String = "$APPLICATIONS/${UUID.fromString(id)}"
    fun deploy(id: String): String = "${application(id)}/deploy"
    fun catalogRemoval(id: String): String = "${application(id)}/catalog-removal"
    fun catalogUninstall(id: String): String = catalogRemoval(id) + "/uninstall"
    const val REVOKE_CATALOG_UNINSTALL = "/api/v1.0/application-deployments/catalog-removal/uninstall/revoke"
    fun catalogReinstall(id: String): String = "${application(id)}/catalog-reinstall"
    fun catalogUpdate(id: String): String = "${application(id)}/catalog-update"
    fun rollback(id: String): String = "${application(id)}/rollback"
    fun delete(id: String): String = application(id)
    fun lifecycle(id: String, action: DeploymentLifecycleAction): String = "${application(id)}/${action.name.lowercase()}"
    fun logs(id: String, tail: Int): String = "${application(id)}/logs?tail=${tail.coerceIn(1, 1_000)}"
    fun cancelOperation(id: String): String = "/api/v1.0/application-deployments/operations/${UUID.fromString(id)}/cancel"
    fun operationLogs(id: String): String = "/api/v1.0/application-deployments/operations/${UUID.fromString(id)}/logs"
    fun operation(id: String): String = "/api/v1.0/application-deployments/operations/${UUID.fromString(id)}"
}

/** Required fields fail closed; unfamiliar enum strings stay unknown in the presentation layer. */
internal object ApplicationDeploymentWire {
    fun topology(payload: String): CatalogTopology = JSONObject(payload).let { json ->
        val services = json.getJSONArray("services")
        CatalogTopology(json.getString("templateId"), json.getString("templateVersion"), json.getString("bindAddress"),
            json.getInt("hostPort"), json.getString("webService"), json.getString("healthPath"),
            List(services.length()) { index ->
                val service = services.getJSONObject(index)
                val dependencies = service.getJSONArray("dependsOn")
                val volumes = service.getJSONArray("volumes")
                CatalogTopologyService(service.getString("id"), service.getString("imageReference"), service.getInt("containerPort"),
                    List(dependencies.length()) { dependencies.getString(it) },
                    List(volumes.length()) { volumeIndex ->
                        volumes.getJSONObject(volumeIndex).let { CatalogVolume(it.getString("name"), it.getString("containerPath")) }
                    })
            })
    }

    fun applications(payload: String): List<DeploymentApplication> = JSONArray(payload).objects(::application)

    fun snapshot(payload: String): DeploymentSnapshot = JSONObject(payload).let { json ->
        DeploymentSnapshot(
            application(json.getJSONObject("application")),
            json.getJSONArray("revisions").objects {
                DeploymentRevision(it.getString("id"), it.getInt("number"), it.getString("imageReference"), it.getBoolean("isCurrent"),
                    it.nullableText("catalogTemplateId"), it.nullableText("catalogTemplateVersion")).also { revision ->
                    require((revision.catalogTemplateId == null) == (revision.catalogTemplateVersion == null))
                }
            },
            json.getJSONArray("operations").objects(::operation),
            if (json.isNull("activeOperation")) null else operation(json.getJSONObject("activeOperation")),
        )
    }

    fun runtime(payload: String): DeploymentRuntime = JSONObject(payload).let {
        DeploymentRuntime(it.getBoolean("isAvailable"), it.getString("problemCode"),
            it.nullableText("serverVersion"), it.nullableText("operatingSystem"), it.nullableText("architecture"))
    }

    fun templates(payload: String): List<DeploymentTemplate> = JSONArray(payload).objects { json ->
        DeploymentTemplate(
            json.getString("sourceKind"), json.getString("displayName"), json.nullableText("defaultBaseImage"),
            json.getBoolean("requiresArchive"), json.getBoolean("requiresImageReference"),
            json.getBoolean("supportsSelfContained"), json.getInt("defaultContainerPort"),
        )
    }

    fun imageTags(payload: String): DeploymentImageTags = JSONObject(payload).let { json ->
        DeploymentImageTags(json.getBoolean("available"), json.getJSONArray("tags").objects {
            DeploymentImageTag(it.getString("tag"), it.getString("imageReference"))
        })
    }

    fun catalog(payload: String): List<CatalogTemplate> = JSONArray(payload).objects { json ->
        CatalogTemplate(
            json.getString("schemaVersion"), json.getString("id"), json.getString("version"), json.getString("publisher"),
            json.getString("source"), json.getBoolean("trusted"), json.getString("purpose"), json.getString("description"),
            json.getJSONArray("supportedPlatforms").strings(), json.getJSONArray("requiredCapabilities").strings(),
            json.getJSONObject("minimumResources").let { resources -> CatalogResources(
                if (resources.isNull("cpuCores")) null else resources.getDouble("cpuCores"),
                if (resources.isNull("memoryBytes")) null else resources.getLong("memoryBytes"),
                if (resources.isNull("pidsLimit")) null else resources.getInt("pidsLimit"),
            ) },
            json.getJSONArray("fields").objects { field -> CatalogField(field.getString("id"), field.getString("type"), field.getBoolean("required"),
                field.nullableText("defaultValue"), field.getJSONArray("options").strings(), field.getJSONObject("labels").let { labels ->
                    mapOf("en" to labels.getString("en"), "zh" to labels.getString("zh"), "ja" to labels.getString("ja"))
                }, field.nullableText("help")) },
            json.getJSONArray("volumes").objects { volume -> CatalogVolume(volume.getString("name"), volume.getString("containerPath")) },
            json.getInt("containerPort"), json.nullableText("accessPath"), json.getString("maintenanceNotes"), json.getBoolean("withdrawn"),
        )
    }

    fun catalogInstall(payload: String): DeploymentOperation = operation(JSONObject(payload).getJSONObject("operation"))

    fun archive(payload: String): DeploymentArchive = JSONObject(payload).let { json ->
        DeploymentArchive(json.getString("referenceId"), json.getString("fileName"), json.getLong("length"),
            IsoInstant.toEpochMillis(json.getString("expiresAt")))
    }

    fun createdApplication(payload: String): DeploymentApplication = application(JSONObject(payload))

    fun acceptedOperation(payload: String): DeploymentOperation = operation(JSONObject(payload))

    fun logs(payload: String): DeploymentLog = JSONObject(payload).let { json ->
        val application = requireNotNull(json.nullableText("applicationId"))
        val revision = json.nullableText("revisionId")
        val container = json.nullableText("containerId")
        for (id in listOfNotNull(application, revision)) {
            val parsed = UUID.fromString(id)
            require(parsed.toString() == id && parsed != UUID(0, 0))
        }
        val array = json.getJSONArray("lines")
        require(array.length() <= 1000)
        val lines = List(array.length()) { (array.get(it) as String).also { line -> require(line.length <= 512) } }
        val truncated = json.get("truncated") as Boolean
        if (container == null) require(lines.isEmpty() && !truncated)
        else require(revision != null && container.matches(Regex("[0-9a-f]{64}")))
        DeploymentLog(application, revision, container, lines, truncated)
    }

    fun operationDiagnostics(payload: String): DeploymentOperationDiagnostics = JSONObject(payload).let { json ->
        DeploymentOperationDiagnostics(json.getString("operationId"), json.getJSONArray("lines").strings(), json.getBoolean("truncated"))
    }

    private fun application(json: JSONObject) = DeploymentApplication(
        json.getString("id"), json.getString("name"), json.getString("sourceKind"),
        json.getString("workloadKind"), json.getString("desiredState"), json.getString("actualState"),
        json.getString("readinessLevel"), json.nullableInt("currentRevisionNumber"),
        json.nullableText("containerName"), json.getInt("containerPort"), json.nullableInt("hostPort"),
        json.getString("bindAddress"), json.nullableText("siteId"), json.nullableText("domain"), json.nullableText("driftProblemCode"),
        json.nullableText("catalogTemplateId"), json.nullableText("catalogTemplateVersion"),
        json.nullableText("healthCheckPath"), DeploymentDefinitionWire.limits(json.getJSONObject("limits")),
        DeploymentDefinitionWire.volumes(json.getJSONArray("volumes")),
        DeploymentDefinitionWire.configuration(json.getJSONArray("configuration")),
        json.getString("updatedAt").also { IsoInstant.requireEpochMillis(it) },
        json.nullableText("currentRevisionId"), json.nullableText("containerId"),
    ).also { require((it.catalogTemplateId == null) == (it.catalogTemplateVersion == null)) }

    private fun operation(json: JSONObject) = DeploymentOperation(
        json.getString("operationId"), json.getString("applicationId"), json.getString("kind"), json.getString("state"), json.getString("stage"),
        json.nullableInt("progress"), json.nullableText("problemCode"), json.nullableText("recoveryProblemCode"),
        IsoInstant.toEpochMillis(json.getString("createdAt")), json.getBoolean("cancellable"),
    )

    private fun JSONObject.nullableText(key: String): String? {
        require(has(key)) { "Missing $key" }
        return if (isNull(key)) null else (get(key) as? String ?: error("Invalid $key"))
    }
    private fun JSONObject.nullableInt(key: String): Int? {
        require(has(key)) { "Missing $key" }
        return if (isNull(key)) null else getInt(key)
    }
    private fun <T> JSONArray.objects(parse: (JSONObject) -> T): List<T> =
        (0 until length()).map { parse(getJSONObject(it)) }
    private fun JSONArray.strings(): List<String> = (0 until length()).map(::getString)
}
