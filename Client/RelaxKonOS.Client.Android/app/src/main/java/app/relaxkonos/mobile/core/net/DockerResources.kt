package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

data class DockerContainerDetails(val id: String, val name: String, val image: String, val created: String, val state: String,
    val status: String, val command: String, val workingDirectory: String, val restartPolicy: String,
    val ports: List<String>, val mounts: List<String>, val networks: List<String>, val environment: List<String>, val labels: Map<String, String>)
data class DockerContainerStats(val containerId: String, val cpuPercent: String, val memoryUsage: String, val networkIo: String, val blockIo: String)
data class DockerNetworkDetails(val id: String, val name: String, val driver: String, val scope: String, val containers: List<String>, val labels: Map<String, String>)
data class DockerContainerResources(val cpuCores: Double? = null, val memoryBytes: Long? = null, val pidsLimit: Int? = null,
    val logDriver: String? = null, val logOptions: List<String> = emptyList()) {
    fun body() = JsonBody().apply {
        raw("cpuCores", cpuCores?.toString() ?: "null"); raw("memoryBytes", memoryBytes?.toString() ?: "null")
        raw("pidsLimit", pidsLimit?.toString() ?: "null"); raw("logDriver", logDriver?.let { JSONObject.quote(it) } ?: "null")
        raw("logOptions", JSONArray(logOptions).toString())
    }
}
data class DockerContainerCreate(val name: String, val image: String, val arguments: List<String>, val ports: List<String> = emptyList(),
    val environment: List<String> = emptyList(), val mounts: List<String> = emptyList(), val network: String? = null,
    val restartPolicy: String? = null, val labels: List<String> = emptyList(), val resources: DockerContainerResources? = null) {
    override fun toString() = "DockerContainerCreate(redacted)"
    fun body() = JsonBody().string("name", name).string("image", image).apply {
        raw("arguments", JSONArray(arguments).toString()); raw("ports", JSONArray(ports).toString()); raw("environment", JSONArray(environment).toString())
        raw("mounts", JSONArray(mounts).toString()); raw("labels", JSONArray(labels).toString())
        raw("network", network?.let { JSONObject.quote(it) } ?: "null"); raw("restartPolicy", restartPolicy?.let { JSONObject.quote(it) } ?: "null")
        if (resources == null) raw("resources", "null") else objectField("resources", resources.body())
    }
}
enum class DockerResourceKind { Containers, Images, Networks, Volumes }
enum class DockerResourceAction { CreateContainer, RenameContainer, Start, Stop, Restart, Pause, Unpause, DeleteContainer, PullImage, BuildImage, ImportImage, DeleteImage, CreateNetwork, DeleteNetwork, CreateVolume, DeleteVolume }
data class DockerResourceChange(val action: DockerResourceAction, val target: String? = null, val value: String? = null,
    val driver: String? = null, val container: DockerContainerCreate? = null, val labels: List<String> = emptyList(), val force: Boolean = false,
    val review: DockerChangeReview? = null, val archive: DockerImageArchive? = null, val build: DockerBuildContext? = null) {
    init {
        require((action == DockerResourceAction.ImportImage) == (archive != null))
        require((action == DockerResourceAction.BuildImage) == (build != null))
    }
    val volumeAction get() = when (action) {
        DockerResourceAction.CreateVolume -> "create"
        DockerResourceAction.DeleteVolume -> "remove"
        else -> null
    }
    val nativeAction get() = when (action) {
        DockerResourceAction.RenameContainer -> "rename"
        DockerResourceAction.DeleteContainer -> "delete"
        DockerResourceAction.Start, DockerResourceAction.Stop, DockerResourceAction.Restart,
        DockerResourceAction.Pause, DockerResourceAction.Unpause -> action.name.lowercase()
        else -> null
    }
}
data class DockerChangeReceipt(val operationId: String, val phase: String, val operation: DockerOperation)
sealed interface DockerChangeReview {
    val operationId: String
    val revision: String
    val expiresAt: Long
    val reviewId: String
    fun matches(change: DockerResourceChange): Boolean
    fun proposal(change: DockerResourceChange): JsonBody
    fun body(change: DockerResourceChange): JsonBody {
        require(matches(change) && expiresAt > System.currentTimeMillis() / 1000)
        return JsonBody().bool("confirmed", true).objectField("review", JsonBody().string("operationId", operationId)
            .objectField("change", proposal(change))
            .string("revision", revision).raw("expiresAt", expiresAt.toString()).string("reviewId", reviewId))
    }
}
data class DockerContainerReview(override val operationId: String, val id: String, val name: String, val state: String,
    val action: String, val newName: String?, val force: Boolean, override val revision: String,
    override val expiresAt: Long, override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = change.target == id && change.nativeAction == action &&
        change.value == newName && change.force == force
    override fun proposal(change: DockerResourceChange) = DockerResourceRoutes.proposal(change, name, state)
    override fun toString() = "DockerContainerReview($operationId)"
}
data class DockerImageRemovalReview(override val operationId: String, val imageId: String, val reference: String,
    override val revision: String, override val expiresAt: Long, override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = DockerResourceValidation.imageRemoval(change) &&
        imageId == change.target && reference == change.value
    override fun proposal(change: DockerResourceChange) = DockerResourceRoutes.imageRemovalProposal(change)
    override fun toString() = "DockerImageRemovalReview($operationId)"
}
data class DockerVolumeReview(override val operationId: String, val name: String, val driver: String,
    val action: String, val labels: List<String>, override val revision: String, override val expiresAt: Long,
    override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = DockerResourceValidation.volume(change) &&
        name == (change.value ?: change.target) && driver == change.driver && change.volumeAction == action && change.labels == labels
    override fun proposal(change: DockerResourceChange) = DockerResourceRoutes.volumeProposal(change)
    override fun toString() = "DockerVolumeReview($operationId)"
}
class DockerContainerCreationReview(override val operationId: String, val imageId: String, val networkId: String,
    original: DockerContainerCreate, override val revision: String, override val expiresAt: Long,
    override val reviewId: String) : DockerChangeReview {
    private val draft = original.copy(arguments = original.arguments.toList(), ports = original.ports.toList(),
        environment = original.environment.toList(), mounts = original.mounts.toList(), labels = original.labels.toList(),
        resources = original.resources?.let { it.copy(logOptions = it.logOptions.toList()) })
    override fun matches(change: DockerResourceChange) = change.action == DockerResourceAction.CreateContainer &&
        change.container == draft && change.target == null && change.value == null && change.driver == null &&
        !change.force && change.labels.isEmpty() && DockerResourceValidation.create(draft)
    override fun proposal(change: DockerResourceChange) = draft.body()
    override fun toString() = "DockerContainerCreationReview($operationId)"
}
data class DockerPullReview(override val operationId: String, val reference: String, override val revision: String,
    override val expiresAt: Long, override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = change.action == DockerResourceAction.PullImage &&
        change.value == reference && change.target == null && change.container == null && change.driver == null &&
        !change.force && change.labels.isEmpty() && DockerResourceValidation.image(reference)
    override fun proposal(change: DockerResourceChange) = JsonBody().string("imageReference", reference)
    override fun toString() = "DockerPullReview($operationId)"
}
data class DockerNetworkCreationReview(override val operationId: String, val name: String, val driver: String,
    override val revision: String, override val expiresAt: Long, override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = change.action == DockerResourceAction.CreateNetwork &&
        change.target == null && change.value == name && change.driver == driver && !change.force && change.labels.isEmpty()
    override fun proposal(change: DockerResourceChange) = DockerResourceRoutes.creationProposal(change)
    override fun toString() = "DockerNetworkCreationReview($operationId)"
}
data class DockerNetworkReview(override val operationId: String, val id: String, val name: String,
    val driver: String, val scope: String, override val revision: String, override val expiresAt: Long,
    override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = change.action == DockerResourceAction.DeleteNetwork &&
        change.target == id && !change.force && change.value == null && DockerResourceValidation.nativeId(id)
    fun identifies(target: DockerNetworkDetails) = id == target.id && name == target.name &&
        driver == target.driver && scope == target.scope
    override fun proposal(change: DockerResourceChange) = DockerResourceRoutes.networkProposal(id, name, driver, scope)
    override fun toString() = "DockerNetworkReview($operationId)"
}
data class DockerResourceFacts(val status: DockerStatus, val containers: List<DockerContainer>?, val images: List<DockerImage>?,
    val networks: List<DockerNetwork>?, val volumes: List<DockerVolume>?)
data class DockerResourceTarget(val kind: DockerResourceKind, val id: String, val container: DockerContainerDetails? = null,
    val network: DockerNetworkDetails? = null, val volume: DockerVolumeDetails? = null) {
    val labels get() = container?.labels ?: network?.labels ?: volume?.labels.orEmpty()
    val applicationId get() = labels["relaxkonos.application-id"]?.takeIf { labels["relaxkonos.owner"] == "application-deployment" }
    val stack get() = labels["com.docker.compose.project"]?.takeIf(String::isNotBlank)
    val managed get() = labels.keys.any(DockerResourceValidation::ownedLabel)
}
object DockerResourceRoutes {
    private const val ROOT = "/api/v1.0/docker"
    fun segment(value: String): String { require(value.isNotBlank() && value.length <= 256 && value.none(Char::isISOControl)); return java.net.URLEncoder.encode(value, "UTF-8").replace("+", "%20") }
    fun resource(kind: DockerResourceKind, id: String): String {
        require(kind == DockerResourceKind.Containers || kind == DockerResourceKind.Networks)
        require(id.matches(Regex("[0-9a-f]{64}")))
        return "$ROOT/${kind.name.lowercase()}/$id"
    }
    fun stats(id: String) = resource(DockerResourceKind.Containers, id) + "/stats"
    const val CREATE_REVIEW = "$ROOT/container-creations/review"
    const val CREATE_APPLY = "$ROOT/container-creations/apply"
    const val BUILD_REVIEW = "$ROOT/image-builds/review"
    const val BUILD_APPLY = "$ROOT/image-builds/apply"
    const val IMPORT_REVIEW = "$ROOT/image-imports/review"
    const val IMPORT_APPLY = "$ROOT/image-imports/apply"
    const val EXPORT = "$ROOT/image-exports/"
    const val PULL_REVIEW = "$ROOT/image-pulls/review"
    const val PULL_APPLY = "$ROOT/image-pulls/apply"
    const val REVIEW = "$ROOT/container-changes/review"
    const val APPLY = "$ROOT/container-changes/apply"
    const val IMAGE_REVIEW = "$ROOT/image-removals/review"
    const val IMAGE_APPLY = "$ROOT/image-removals/apply"
    const val VOLUME_REVIEW = "$ROOT/volume-changes/review"
    const val VOLUME_APPLY = "$ROOT/volume-changes/apply"
    const val CREATION_REVIEW = "$ROOT/network-creations/review"
    const val CREATION_APPLY = "$ROOT/network-creations/apply"
    const val NETWORK_REVIEW = "$ROOT/network-removals/review"
    const val NETWORK_APPLY = "$ROOT/network-removals/apply"
    const val RESOLUTIONS = "$ROOT/resolutions"
    fun receipt(target: DockerResolutionTarget): String {
        val route = when (target.resource) {
            "container" -> DockerResourceAction.RenameContainer
            "container_creation" -> DockerResourceAction.CreateContainer
            "network" -> DockerResourceAction.DeleteNetwork
            "network_creation" -> DockerResourceAction.CreateNetwork
            "volume" -> DockerResourceAction.CreateVolume
            "image" -> DockerResourceAction.DeleteImage
            "image_build" -> DockerResourceAction.BuildImage
            "image_import" -> DockerResourceAction.ImportImage
            "image_pull" -> DockerResourceAction.PullImage
            else -> error("Unknown resource")
        }
        return receipt(route, target.operationId)
    }
    fun receipt(action: DockerResourceAction, id: String): String {
        val path = when (action) {
            DockerResourceAction.CreateContainer -> "container-creations"
            DockerResourceAction.BuildImage -> "image-builds"
            DockerResourceAction.ImportImage -> "image-imports"
            DockerResourceAction.PullImage -> "image-pulls"
            DockerResourceAction.DeleteImage -> "image-removals"
            DockerResourceAction.CreateVolume, DockerResourceAction.DeleteVolume -> "volume-changes"
            DockerResourceAction.DeleteNetwork -> "network-removals"
            DockerResourceAction.CreateNetwork -> "network-creations"
            else -> "container-changes"
        }
        return "$ROOT/$path/operations/" + InstallationRoutes.canonicalId(id)
    }
    fun imageRemovalProposal(change: DockerResourceChange): JsonBody {
        require(DockerResourceValidation.imageRemoval(change))
        return JsonBody().string("imageId", requireNotNull(change.target)).string("reference", requireNotNull(change.value))
    }
    fun volumeProposal(change: DockerResourceChange): JsonBody {
        require(DockerResourceValidation.volume(change))
        return JsonBody().string("name", requireNotNull(change.value ?: change.target)).string("driver", requireNotNull(change.driver))
            .string("action", requireNotNull(change.volumeAction)).apply {
                if (change.action == DockerResourceAction.CreateVolume) raw("labels", JSONArray(change.labels).toString())
            }
    }
    fun creationProposal(change: DockerResourceChange): JsonBody {
        require(change.action == DockerResourceAction.CreateNetwork && change.target == null && change.labels.isEmpty())
        val name = requireNotNull(change.value)
        val driver = requireNotNull(change.driver)
        require(DockerResourceValidation.networkCreation(name, driver))
        return JsonBody().string("name", name).string("driver", driver)
    }
    fun networkProposal(id: String, name: String, driver: String, scope: String): JsonBody {
        require(DockerResourceValidation.nativeId(id) && scope == "local")
        return JsonBody().string("networkId", id).string("name", name).string("driver", driver).string("scope", scope)
    }
    fun proposal(change: DockerResourceChange, name: String, state: String): JsonBody {
        val id = requireNotNull(change.target)
        require(id.matches(Regex("[0-9a-f]{64}")))
        return JsonBody().string("containerId", id).string("name", name).string("state", state)
            .string("action", requireNotNull(change.nativeAction)).bool("force", change.force)
            .raw("newName", change.value?.let(JSONObject::quote) ?: "null")
    }
    fun route(change: DockerResourceChange): String = when (change.action) {
        DockerResourceAction.CreateContainer -> CREATE_APPLY
        DockerResourceAction.RenameContainer, DockerResourceAction.Start, DockerResourceAction.Stop, DockerResourceAction.Restart,
        DockerResourceAction.Pause, DockerResourceAction.Unpause, DockerResourceAction.DeleteContainer -> APPLY
        DockerResourceAction.BuildImage -> BUILD_APPLY
        DockerResourceAction.ImportImage -> IMPORT_APPLY
        DockerResourceAction.PullImage -> PULL_APPLY
        DockerResourceAction.DeleteImage -> IMAGE_APPLY
        DockerResourceAction.CreateNetwork -> CREATION_APPLY
        DockerResourceAction.DeleteNetwork -> NETWORK_APPLY.also {
            require(DockerResourceValidation.nativeId(requireNotNull(change.target)))
        }
        DockerResourceAction.CreateVolume, DockerResourceAction.DeleteVolume -> VOLUME_APPLY
    }
}
object DockerResourceValidation {
    fun name(value: String) = value.length in 3..128 && !value.startsWith('-') && value.all { it.isLetterOrDigit() && it.code < 128 || it in "_.-" }
    fun image(value: String) = value.length in 1..255 &&
        value.matches(Regex("[a-zA-Z0-9][a-zA-Z0-9/:._-]*(?:@sha256:[a-f0-9]{64})?"))
    fun option(value: String) = value.length in 1..4096 && value.none(Char::isISOControl)
    fun ownedLabel(key: String) = key.startsWith("relaxkonos.", ignoreCase = true) ||
        key.startsWith("com.docker.compose.", ignoreCase = true)
    fun labels(values: List<String>) = values.size <= 32 && values.all {
        it.length in 3..256 && '=' in it && !ownedLabel(it.substringBefore('=')) &&
            it.all { c -> c.isLetterOrDigit() && c.code < 128 || c in "_-.=/: " || c.code in 128..65535 }
    }
    fun create(value: DockerContainerCreate): Boolean {
        val r = value.resources
        return name(value.name) && image(value.image) && value.arguments.size <= 64 && value.arguments.all(::option) &&
            value.ports.size <= 32 && value.ports.all(::option) && value.environment.size <= 64 && value.environment.all {
                option(it) && '=' in it && it.substringBefore('=').matches(Regex("[a-zA-Z_][a-zA-Z0-9_]*"))
            } &&
            value.mounts.size <= 32 && value.mounts.all(::option) && labels(value.labels) &&
            (value.network.isNullOrEmpty() || name(value.network) && value.network != "host") && (value.restartPolicy.isNullOrEmpty() || value.restartPolicy in setOf("no", "always", "unless-stopped", "on-failure")) &&
            (r?.cpuCores == null || r.cpuCores.isFinite() && r.cpuCores >= 0.001 && r.cpuCores <= 1024) &&
            (r?.memoryBytes == null || r.memoryBytes in 6291456L..(1L shl 42)) && (r?.pidsLimit == null || r.pidsLimit in 1..1048576) &&
            (r?.logDriver.isNullOrEmpty() || r?.logDriver in setOf("json-file", "local", "journald", "none")) &&
            (r == null || r.logOptions.size <= 8 && r.logOptions.all { it.length in 3..128 && '=' in it && it.all { c -> c.isLetterOrDigit() && c.code < 128 || c in "_-.=/" } })
    }
    fun imageRemoval(change: DockerResourceChange) = change.action == DockerResourceAction.DeleteImage &&
        change.target?.matches(Regex("sha256:[0-9a-f]{64}")) == true &&
        change.value?.let { ref -> ref.length in 1..512 && ref.none { it.isWhitespace() || it.isISOControl() } } == true &&
        !change.force && change.driver == null && change.container == null && change.labels.isEmpty()
    fun volume(change: DockerResourceChange): Boolean {
        if (change.force || change.container != null) return false
        val driver = change.driver ?: return false
        if (driver.length !in 1..128 || !driver.matches(Regex("[A-Za-z0-9][A-Za-z0-9_.-]*(?::[A-Za-z0-9][A-Za-z0-9_.-]*)?")) ||
            (driver != "local" && driver.substringBefore(':').equals("local", ignoreCase = true))) return false
        val name = change.value ?: change.target ?: return false
        if (!name.matches(Regex("[A-Za-z0-9][A-Za-z0-9_.-]{1,127}"))) return false
        return when (change.action) {
            DockerResourceAction.CreateVolume -> {
                val keys = mutableSetOf("io.relaxkonos.volume-instance")
                change.target == null && labels(change.labels) && change.labels.all {
                    val key = it.substringBefore('=')
                    key.isNotBlank() && key == key.trim() && it.none(Char::isISOControl) && keys.add(key.lowercase())
                }
            }
            DockerResourceAction.DeleteVolume -> change.value == null && change.labels.isEmpty()
            else -> false
        }
    }
    fun networkCreation(value: String, driver: String) = name(value) && value.first().isLetterOrDigit() &&
        value !in setOf("default", "none", "bridge", "host", "ingress", "docker_gwbridge") &&
        driver in setOf("bridge", "ipvlan", "macvlan", "overlay")
    fun removable(target: DockerNetworkDetails) = nativeId(target.id) && target.scope == "local" &&
        target.containers.isEmpty() && target.labels.keys.none(::ownedLabel) &&
        target.name !in setOf("bridge", "host", "none", "docker_gwbridge", "ingress")
    fun nativeId(id: String) = id.length == 64 && id.all { it in "0123456789abcdef" }
    fun identity(expected: String, actual: String) = expected == actual && expected.matches(Regex("[0-9a-f]{64}"))
}
internal object DockerResourceWire {
    fun review(body: String, change: DockerResourceChange, target: DockerContainerDetails): DockerContainerReview {
        val json = JSONObject(body)
        val current = json.getJSONObject("change")
        val review = DockerContainerReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            current.getString("containerId"), current.getString("name"), current.getString("state"),
            current.getString("action"), if (current.isNull("newName")) null else current.getString("newName"),
            current.getBoolean("force"), json.getString("revision"), json.getLong("expiresAt"), json.getString("reviewId"))
        require(review.matches(change) && review.id == target.id && review.name == target.name && review.state == target.state &&
            review.revision.matches(Regex("[A-F0-9]{64}")) && review.reviewId.matches(Regex("[A-F0-9]{64}")) &&
            review.expiresAt > System.currentTimeMillis() / 1000)
        return review
    }
    fun imageRemovalReview(body: String, change: DockerResourceChange): DockerImageRemovalReview {
        val json = JSONObject(body)
        val current = json.getJSONObject("change")
        val review = DockerImageRemovalReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            current.getString("imageId"), current.getString("reference"), json.getString("revision"),
            json.getLong("expiresAt"), json.getString("reviewId"))
        require(review.matches(change) && review.revision.matches(Regex("[A-F0-9]{64}")) &&
            review.reviewId.matches(Regex("[A-F0-9]{64}")) && review.expiresAt > System.currentTimeMillis() / 1000)
        return review
    }
    fun volumeReview(body: String, change: DockerResourceChange): DockerVolumeReview {
        val json = JSONObject(body)
        val current = json.getJSONObject("change")
        val labels = if (current.isNull("labels")) emptyList() else current.getJSONArray("labels").let { array ->
            List(array.length()) { array.get(it) as String }
        }
        val review = DockerVolumeReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            current.getString("name"), current.getString("driver"), current.getString("action"), labels,
            json.getString("revision"), json.getLong("expiresAt"), json.getString("reviewId"))
        require(review.matches(change) && review.revision.matches(Regex("[A-F0-9]{64}")) &&
            review.reviewId.matches(Regex("[A-F0-9]{64}")) && review.expiresAt > System.currentTimeMillis() / 1000)
        return review
    }
    fun containerCreationReview(body: String, change: DockerResourceChange): DockerContainerCreationReview {
        val json = JSONObject(body)
        require(!json.has("change"))
        val review = DockerContainerCreationReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            json.getString("imageId"), json.getString("networkId"), requireNotNull(change.container),
            json.getString("revision"), json.getLong("expiresAt"), json.getString("reviewId"))
        require(review.imageId.matches(Regex("sha256:[0-9a-f]{64}")) && DockerResourceValidation.nativeId(review.networkId))
        requireFresh(review, change)
        return review
    }
    fun buildReview(body: String, change: DockerResourceChange): DockerBuildReview {
        val json = JSONObject(body)
        require(!json.has("change") && !json.has("contentBase64"))
        val stages = json.getJSONArray("stageBases")
        require(stages.length() in 1..32)
        val review = DockerBuildReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            json.getString("contextDigest"), json.getString("reference"), List(stages.length()) { stages.get(it) as String },
            json.get("fileCount") as Int, json.get("runsCommands") as Boolean,
            json.getString("revision"), json.getLong("expiresAt"), json.getString("reviewId"))
        requireFresh(review, change)
        return review
    }
    fun importReview(body: String, change: DockerResourceChange): DockerImportReview {
        val json = JSONObject(body)
        require(!json.has("change") && !json.has("contentBase64"))
        val review = DockerImportReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            json.getString("imageId"), json.getString("archiveDigest"), json.get("layerCount") as Int,
            json.getString("revision"), json.getLong("expiresAt"), json.getString("reviewId"))
        requireFresh(review, change)
        return review
    }
    fun pullReview(body: String, change: DockerResourceChange): DockerPullReview {
        val json = JSONObject(body)
        val review = DockerPullReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            json.getJSONObject("change").getString("imageReference"), json.getString("revision"),
            json.getLong("expiresAt"), json.getString("reviewId"))
        requireFresh(review, change)
        return review
    }
    private fun requireFresh(review: DockerChangeReview, change: DockerResourceChange) {
        require(review.matches(change) && review.revision.matches(Regex("[A-F0-9]{64}")) &&
            review.reviewId.matches(Regex("[A-F0-9]{64}")) && review.expiresAt > System.currentTimeMillis() / 1000)
    }
    fun creationReview(body: String, change: DockerResourceChange): DockerNetworkCreationReview {
        val json = JSONObject(body)
        val current = json.getJSONObject("change")
        val review = DockerNetworkCreationReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            current.getString("name"), current.getString("driver"), json.getString("revision"),
            json.getLong("expiresAt"), json.getString("reviewId"))
        require(review.matches(change) && review.revision.matches(Regex("[A-F0-9]{64}")) &&
            review.reviewId.matches(Regex("[A-F0-9]{64}")) && review.expiresAt > System.currentTimeMillis() / 1000)
        return review
    }
    fun networkReview(body: String, target: DockerNetworkDetails): DockerNetworkReview {
        val json = JSONObject(body)
        val current = json.getJSONObject("change")
        val review = DockerNetworkReview(InstallationRoutes.canonicalId(json.getString("operationId")),
            current.getString("networkId"), current.getString("name"), current.getString("driver"), current.getString("scope"),
            json.getString("revision"), json.getLong("expiresAt"), json.getString("reviewId"))
        require(DockerResourceValidation.removable(target) && review.identifies(target) &&
            review.revision.matches(Regex("[A-F0-9]{64}")) && review.reviewId.matches(Regex("[A-F0-9]{64}")) &&
            review.expiresAt > System.currentTimeMillis() / 1000)
        return review
    }
    fun receipt(body: String, operationId: String): DockerChangeReceipt {
        val json = JSONObject(body)
        val phase = json.getString("phase")
        require(json.getString("operationId") == operationId && phase in setOf("verified", "refused", "dispatching", "reconcile", "resolved") &&
            (phase == "resolved") == (json.getString("problemCode") == "docker.current_state_accepted") &&
            json.getBoolean("success") == (phase == "verified"))
        return DockerChangeReceipt(operationId, phase,
            DockerOperation(phase == "verified", json.getString("problemCode"), emptyList(), false))
    }
    fun container(body: String) = JSONObject(body).let { j -> DockerContainerDetails(j.getString("id"), j.getString("name"), j.getString("image"), j.getString("created"),
        j.getString("state"), j.getString("status"), j.getString("command"), j.getString("workingDirectory"), j.getString("restartPolicy"),
        strings(j, "ports"), strings(j, "mounts"), strings(j, "networks"), strings(j, "environment"), labels(j)) }
    fun network(body: String) = JSONObject(body).let { DockerNetworkDetails(it.getString("id"), it.getString("name"), it.getString("driver"), it.getString("scope"), strings(it, "containers"), labels(it)) }
    fun stats(body: String) = JSONObject(body).let { DockerContainerStats(it.getString("containerId"), it.getString("cpuPercent"), it.getString("memoryUsage"), it.getString("networkIo"), it.getString("blockIo")) }
    fun volume(body: String) = JSONObject(body).let { DockerVolumeDetails(it.getString("name"), it.getString("driver"), it.getString("mountpoint"), strings(it, "usedBy"), labels(it)) }
    private fun strings(j: JSONObject, key: String): List<String> = j.getJSONArray(key).let { a -> require(a.length() <= 10000); List(a.length()) { a.getString(it) } }
    private fun labels(j: JSONObject): Map<String, String> = j.getJSONObject("labels").let { json ->
        require(json.length() <= 10000); json.keys().asSequence().associateWith { json.getString(it) }
    }
}
