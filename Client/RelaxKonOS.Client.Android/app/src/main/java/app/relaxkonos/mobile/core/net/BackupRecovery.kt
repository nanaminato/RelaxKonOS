package app.relaxkonos.mobile.core.net

import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import org.json.JSONArray
import org.json.JSONObject

data class BackupManifest(val backupId: String, val operationId: String, val applicationId: String, val state: String,
    val keyId: String, val objects: List<BackupObject>, val problemCode: String?)
data class BackupObject(val kind: String, val reference: String, val consistencyMethod: String, val length: Long, val sha256: String)
data class BackupPreflight(val backupId: String, val sourceApplicationId: String, val suggestedApplicationName: String?,
    val createsNewInstance: Boolean, val canRestore: Boolean, val blockers: List<String>)

data class BackupRemovalReview(val planId: String, val backupId: String, val applicationId: String,
    val verifiedAt: String, val length: Long, val expiresAt: String, val proof: String) {
    override fun toString() = "BackupRemovalReview($planId)"
    fun request(): JsonBody {
        val review = JSONObject().put("planId", planId).put("backupId", backupId).put("applicationId", applicationId)
            .put("verifiedAt", verifiedAt).put("length", length).put("expiresAt", expiresAt).put("proof", proof)
        return JsonBody().raw("review", review.toString()).string("confirmedBackupId", backupId)
    }
}

/** Never put an approval in saved state, logs, or the operation index. */
class BackupUninstallGrant(val planId: String, val backupId: String, val authorizationId: String, val expiresAt: String) {
    override fun toString() = "BackupUninstallGrant($planId)"
}

data class BackupRemovalReceipt(val planId: String, val backupId: String, val applicationId: String, val cleanupPending: Boolean)

const val DescriptorLimit = 2 * 1024 * 1024

// The manifest is an untrusted routing hint. Only the server authenticates the envelope.
class DeploymentDescriptor private constructor(val applicationId: String, val key: String, private val data: ByteArray) {
    fun bytes() = data.copyOf()
    fun body() = JsonBody().string("data", java.util.Base64.getEncoder().encodeToString(data)).bool("confirmed", true)
    override fun toString() = "DeploymentDescriptor"
    companion object {
        private const val Prefix = "application-deployments.descriptor."
        fun read(bytes: ByteArray): DeploymentDescriptor {
            require(bytes.size in 1..DescriptorLimit)
            val snapshot = bytes.copyOf()
            val (domain, bundle) = DefinitionEnvelope.inspect(snapshot)
            val id = InstallationRoutes.operationId(domain.removePrefix(Prefix))
            require(domain == Prefix + id)
            return DeploymentDescriptor(id, bundle.replace("-", ""), snapshot)
        }
        fun response(body: String, requested: String): DeploymentDescriptor =
            read(DefinitionEnvelope.response(body, DescriptorLimit)).also { require(it.applicationId == requested) }
    }
}

object BackupRecoveryRoutes {
    private const val ROOT = "/api/v1.0/backup-recovery"
    fun exportDescriptor(id: String) = "$ROOT/applications/${InstallationRoutes.canonicalId(id)}/export-descriptor"
    fun restoreDescriptor(id: String) = "$ROOT/applications/${InstallationRoutes.canonicalId(id)}/restore-descriptor"
    fun definitionBackup(applicationId: String) = "$ROOT/applications/${URLEncoder.encode(applicationId, StandardCharsets.UTF_8.name())}/definition-backups"
    fun definitionBackupRequest(applicationId: String) = "$ROOT/applications/${URLEncoder.encode(applicationId, StandardCharsets.UTF_8.name())}/definition-backup-request"
    fun backups(applicationId: String) = "$ROOT/applications/${URLEncoder.encode(applicationId, StandardCharsets.UTF_8.name())}/backups"
    fun backup(id: String) = "$ROOT/backups/${URLEncoder.encode(id, StandardCharsets.UTF_8.name())}"
    fun uninstall(id: String) = "${backup(InstallationRoutes.canonicalId(id))}/uninstall"
    const val REVOKE = "$ROOT/uninstall/revoke"
    fun checkAuthorizationId(id: String) {
        require(Regex("bdf-[0-9a-f]{32}-[0-9a-f]{64}").matches(id))
    }
    fun revokeBody(id: String): JsonBody {
        checkAuthorizationId(id)
        return JsonBody().string("authorizationId", id)
    }
    fun removal(id: String) = "${backup(id)}/removal"
    fun preflight(id: String) = "${backup(id)}/restore-preflight"
}

internal object BackupRecoveryWire {
    private val plan = Regex("uplan-[a-f0-9]{32}")
    fun removalReview(payload: String, id: String, application: String): BackupRemovalReview {
        val json = JSONObject(payload)
        val review = BackupRemovalReview(json.getString("planId"), json.getString("backupId"), json.getString("applicationId"),
            json.getString("verifiedAt"), json.getLong("length"), json.getString("expiresAt"), json.getString("proof"))
        require(review.planId.matches(plan) && review.backupId == id && review.applicationId == application &&
            review.length >= 0 && review.proof.length in 1..4096)
        require(java.time.Instant.parse(review.verifiedAt) < java.time.Instant.parse(review.expiresAt))
        return review
    }
    fun uninstallGrant(payload: String, review: BackupRemovalReview): BackupUninstallGrant {
        val json = JSONObject(payload)
        val id = json.getString("authorizationId")
        BackupRecoveryRoutes.checkAuthorizationId(id)
        require(id.startsWith("bdf-" + InstallationRoutes.canonicalId(review.backupId).replace("-", "") + "-"))
        require(json.getString("backupId") == review.backupId && json.getString("planId") == review.planId)
        val expiry = json.getString("expiresAt")
        require(java.time.Instant.parse(expiry) <= java.time.Instant.parse(review.expiresAt))
        return BackupUninstallGrant(review.planId, review.backupId, id, expiry)
    }

    fun removalReceipt(payload: String, planId: String, id: String, application: String): BackupRemovalReceipt {
        val json = JSONObject(payload)
        require(planId.matches(plan) && json.getString("planId") == planId && json.getString("backupId") == id &&
            json.getString("applicationId") == application && json.get("cleanupPending") is Boolean)
        return BackupRemovalReceipt(planId, id, application, json.getBoolean("cleanupPending"))
    }

    fun manifests(payload: String): List<BackupManifest> = JSONArray(payload).let { array -> (0 until array.length()).map { manifest(array.getJSONObject(it)) } }
    fun manifest(payload: String): BackupManifest = manifest(JSONObject(payload))
    fun preflight(payload: String): BackupPreflight {
        val json = JSONObject(payload)
        val ready = json.get("canRestore") as Boolean
        val blockers = json.getJSONArray("blockers").let { items -> (0 until items.length()).map(items::getString) }
        require(json.get("createsNewInstance") == true && ready == blockers.isEmpty())
        // This client only displays preflight. Never retain the confirmation proof in UI state.
        if (ready) {
            val proof = json.opt("restoreProof") as? String
            require(!proof.isNullOrBlank() && proof.length <= 4096)
        } else require(json.isNull("restoreProof"))
        return BackupPreflight(json.getString("backupId"), json.getString("sourceApplicationId"),
            if (json.isNull("suggestedApplicationName")) null else json.getString("suggestedApplicationName"),
            true, ready, blockers)
    }
    private fun manifest(json: JSONObject): BackupManifest {
        val objects = json.getJSONArray("objects").let { items ->
            (0 until items.length()).map { index ->
                items.getJSONObject(index).let { item ->
                    BackupObject(item.getString("kind"), item.getString("reference"), item.getString("consistencyMethod"),
                        item.getLong("length"), item.getString("sha256"))
                }
            }
        }
        return BackupManifest(json.getString("backupId"), json.getString("operationId"), json.getString("applicationId"),
            json.getString("state"), json.getString("keyId"), objects,
            if (json.isNull("problemCode")) null else json.getString("problemCode"))
    }
}
