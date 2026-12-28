package app.relaxkonos.mobile.core.net

import java.net.URLEncoder
import org.json.JSONArray
import org.json.JSONObject

enum class SmbRuntimeState(val wire: String) {
    Unsupported("unsupported"), NotInstalled("notInstalled"), Stopped("stopped"), Running("running"), Failed("failed"), Unavailable("unavailable");
    val manageable get() = this == Stopped || this == Running
}
enum class SmbAccess(val wire: String) { Read("read"), ReadWrite("readWrite") }
data class SmbStatus(val state: SmbRuntimeState, val version: String?, val serviceActive: Boolean, val port445Listening: Boolean, val healthProblemCode: String?)
data class SmbCapabilities(
    val supported: Boolean,
    val installSupported: Boolean,
    val sambaCredentialsSupported: Boolean,
    val windowsShareSecuritySupported: Boolean,
    val nativeSharesSupported: Boolean,
    val shareCreationSupported: Boolean,
    val configurationValidationSupported: Boolean,
    val sharePermissionReadSupported: Boolean,
    val sharePermissionChangeSupported: Boolean,
    val shareRemovalSupported: Boolean,
    val serviceControlSupported: Boolean,
    val problemCode: String?)
data class SmbPermission(val principal: String, val access: SmbAccess)
data class SmbShare(val id: String, val name: String, val path: String, val description: String?, val readOnly: Boolean,
    val enabled: Boolean, val guestAllowed: Boolean, val permissions: List<SmbPermission>, val managed: Boolean, val drifted: Boolean,
    val shareRef: String = "", val revision: String? = null, val ownership: String = "unknown",
    val canEdit: Boolean = false, val removalBlock: SmbRemovalBlock? = null, val permissionsReadable: Boolean = false,
    val diskFlags: SmbDiskFlags? = null, val providerId: String = "", val removalOffered: Boolean = false)
enum class SmbRemovalBlock { Identity, Evidence }
data class SmbDiskFlags(val readOnly: Boolean?, val available: Boolean?, val guestAllowed: Boolean?)
data class SmbShareObservation(val outcome: String, val items: List<SmbShare>, val diskPropertiesCovered: Boolean = false)
data class SmbAcl(val kind: String, val hasDeny: Boolean, val hasInherited: Boolean)
data class SmbUnixDirectory(val mode: Int, val hasAccessAcl: Boolean, val hasDefaultAcl: Boolean)
data class SmbPermissionDetails(val shareRef: String, val outcome: String, val shareAcl: SmbAcl?,
    val directoryAcl: SmbAcl?, val unixDirectory: SmbUnixDirectory?, val configuration: SmbDiskFlags?,
    val permissionRevision: String?)
data class SmbUser(val username: String, val enabled: Boolean, val eligible: Boolean)
data class SmbConnection(val host: String, val port: Int, val windowsUncPrefix: String, val smbUriPrefix: String)
data class SmbReceipt(val operationId: String, val succeeded: Boolean, val problemCode: String?, val configurationOnly: Boolean)
data class SmbFacts(val capabilities: SmbCapabilities, val status: SmbStatus, val shares: List<SmbShare>?, val users: List<SmbUser>?, val connection: SmbConnection,
    val shareOutcome: String? = null, val diskPropertiesCovered: Boolean = false) {
    val completeShares get() = shareOutcome == "complete" && shares != null
    fun canReviewRemoval(share: SmbShare): Boolean =
        capabilities.supported && capabilities.configurationValidationSupported && capabilities.shareRemovalSupported &&
            status.state == SmbRuntimeState.Running && shareOutcome == "partial" && diskPropertiesCovered &&
            share.removalEligible && shares?.singleOrNull { it.removalOffered } == share &&
            shares.all { it.providerId == "samba.disk" && it.patchEligible && it.revision == share.revision &&
                it.diskFlags?.available == true && it.diskFlags.guestAllowed == false && it.diskFlags.readOnly != null }

    fun covers(review: SmbReviewedChange): Boolean {
        if (review !is SmbPatchReview) return completeShares
        if (review.patch.removeDefinition) return review.reload == true && canReviewRemoval(review.target)
        if (review.patch.readOnly != null && (review.patch.description != null || review.reload != true ||
                review.target.diskFlags?.available != true || review.target.diskFlags?.guestAllowed != false)) return false
        return completeShares || (diskPropertiesCovered && shareOutcome == "partial" &&
            review.target.providerId == "samba.disk" && shares?.contains(review.target) == true &&
            (review.patch.readOnly != null || !review.patch.description.isNullOrEmpty()))
    }
    val usersUnavailable get() = capabilities.sambaCredentialsSupported && status.state.manageable && users == null
    // A new list issues fresh scoped references even when the observed facts are unchanged.
    fun sameEvidence(other: SmbFacts) = copy(shares = shares?.map { it.copy(shareRef = "") }) ==
        other.copy(shares = other.shares?.map { it.copy(shareRef = "") })
}
data class SmbShareRequest(val name: String, val path: String, val description: String?, val readOnly: Boolean, val enabled: Boolean,
    val guestAllowed: Boolean, val permissions: List<SmbPermission>)
enum class SmbChangeKind { Start, Stop, Restart, CreateShare, Permissions, EnableUser, DisableUser, Password, PatchShare, PatchOwnedShare, RemoveDefinition;
    val isReviewed get() = this == CreateShare || this == Permissions || this == PatchShare || this == PatchOwnedShare || this == RemoveDefinition
}
data class SmbChange(val kind: SmbChangeKind, val target: String? = null)
object SmbRoutes {
    const val ROOT = "/api/v1.0/file-services/smb"
    fun segment(value: String): String {
        require(value.isNotBlank() && value.length <= 256 && value.none(Char::isISOControl))
        return URLEncoder.encode(value, "UTF-8").replace("+", "%20")
    }
    fun share(id: String) = "$ROOT/shares/${segment(id)}"
    fun permissions(ref: String): String {
        require(ref.matches(Regex("sh_[A-Za-z0-9_-]{118}")))
        return share(ref) + "/permissions"
    }
    fun user(username: String) = "$ROOT/users/${segment(username)}"
    fun route(change: SmbChange) = when (change.kind) {
        SmbChangeKind.Start -> "$ROOT/start"; SmbChangeKind.Stop -> "$ROOT/stop"; SmbChangeKind.Restart -> "$ROOT/restart"
        SmbChangeKind.EnableUser -> user(requireNotNull(change.target)) + "/enable"
        SmbChangeKind.DisableUser -> user(requireNotNull(change.target)) + "/disable"
        SmbChangeKind.Password -> user(requireNotNull(change.target)) + "/password"
        SmbChangeKind.CreateShare, SmbChangeKind.Permissions, SmbChangeKind.PatchShare, SmbChangeKind.PatchOwnedShare, SmbChangeKind.RemoveDefinition -> error("A reviewed patch requires an operation ID")
    }
    fun method(kind: SmbChangeKind) = when (kind) { SmbChangeKind.Password -> "PUT"; else -> "POST" }
}
internal object SmbWire {
    fun status(payload: String): SmbStatus = JSONObject(payload).let {
        require(it.getString("protocol") == "smb")
        SmbStatus(SmbRuntimeState.entries.single { state -> state.wire == it.getString("state") }, nullable(it, "version"),
            it.getBoolean("serviceActive"), it.getBoolean("port445Listening"), nullable(it, "healthProblemCode"))
    }
    fun capabilities(payload: String): SmbCapabilities = JSONObject(payload).let {
        SmbCapabilities(
            supported = it.get("supported") as Boolean,
            installSupported = it.get("installSupported") as Boolean,
            sambaCredentialsSupported = it.get("sambaCredentialsSupported") as Boolean,
            windowsShareSecuritySupported = it.get("windowsShareSecuritySupported") as Boolean,
            nativeSharesSupported = it.get("nativeSharesSupported") as Boolean,
            shareCreationSupported = it.get("shareCreationSupported") as Boolean,
            configurationValidationSupported = it.get("configurationValidationSupported") as Boolean,
            sharePermissionReadSupported = it.get("sharePermissionReadSupported") as Boolean,
            sharePermissionChangeSupported = it.get("sharePermissionChangeSupported") as Boolean,
            shareRemovalSupported = it.get("shareRemovalSupported") as Boolean,
            serviceControlSupported = it.get("serviceControlSupported") as Boolean,
            problemCode = nullable(it, "problemCode"))
    }
    fun permissions(payload: String, expectedRef: String): SmbPermissionDetails {
        val root = JSONObject(payload)
        SmbRoutes.permissions(expectedRef)
        require(root.getString("shareRef") == expectedRef)
        val outcome = observationOutcome(root)
        val revision = nullable(root, "permissionRevision")
        require(revision == null || outcome == "complete" && revision.matches(Regex("[0-9A-F]{64}")))
        val decision = root.getJSONObject("changePermissions")
        require(decision.getString("action") == "permissions.change")
        require(decision.getString("availability") == if (revision == null) "unknown" else "denied")
        require(!nullable(decision, "reasonCode").isNullOrBlank())
        fun field(key: String) = root.get(key).let { if (it === JSONObject.NULL) null else it as JSONObject }
        fun acl(key: String) = field(key)?.let {
            val kind = it.getString("kind")
            require(kind in setOf("absent", "empty", "present"))
            SmbAcl(kind, it.get("hasDeny") as Boolean, it.get("hasInherited") as Boolean)
        }
        val share = acl("shareAcl")
        val directory = acl("directoryAcl")
        val unix = field("unixDirectory")?.let {
            val mode = it.get("mode") as Int
            require(mode in 0..4095)
            SmbUnixDirectory(mode, it.get("hasAccessAcl") as Boolean, it.get("hasDefaultAcl") as Boolean)
        }
        require(directory == null || unix == null)
        require(outcome != "complete" || share != null && (directory != null || unix != null))
        val configuration = field("configuration")?.let {
            fun flag(key: String) = if (it.isNull(key)) null else it.get(key) as Boolean
            SmbDiskFlags(flag("readOnly"), flag("available"), flag("guestAllowed"))
        }
        return SmbPermissionDetails(expectedRef, outcome, share, directory, unix, configuration, revision)
    }

    private fun observationOutcome(root: JSONObject): String {
        val summary = root.getJSONObject("summary")
        val outcome = summary.getString("outcome")
        require(summary.getString("observedAtUtc").isNotBlank())
        val sources = summary.getJSONArray("sources")
        require(sources.length() in 1..64)
        val ids = mutableSetOf<String>()
        var succeeded = false
        var failed = false
        var complete = true
        for (i in 0 until sources.length()) {
            val source = sources.getJSONObject(i)
            val id = source.getString("sourceId")
            require(id.isNotBlank() && ids.add(id))
            val status = source.getString("status")
            require(status in setOf("succeeded", "failed", "unsupported"))
            val issues = source.getJSONArray("issues")
            require(status == "succeeded" || issues.length() > 0)
            for (j in 0 until issues.length()) {
                val issue = issues.getJSONObject(j)
                require(issue.getString("sourceId") == id && issue.getString("code").isNotBlank() && issue.get("retryable") is Boolean)
            }
            succeeded = succeeded || status == "succeeded"
            failed = failed || status == "failed"
            complete = complete && status == "succeeded" && issues.length() == 0
        }
        require(outcome == when { complete -> "complete"; succeeded -> "partial"; failed -> "unavailable"; else -> "unsupported" })
        return outcome
    }

    fun shares(payload: String): SmbShareObservation {
        val root = JSONObject(payload)
        val outcome = observationOutcome(root)
        val complete = outcome == "complete"
        val succeeded = complete || outcome == "partial"
        val rows = root.getJSONArray("items")
        require(rows.length() <= 10000 && (succeeded || rows.length() == 0))
        val items = (0 until rows.length()).map { parseShare(rows.getJSONObject(it), complete) }
        require(items.distinctBy { it.id }.size == items.size && items.distinctBy { it.shareRef }.size == items.size)
        val sources = root.getJSONObject("summary").getJSONArray("sources")
        val source = sources.getJSONObject(0)
        val issues = source.getJSONArray("issues")
        val diskPropertiesCovered = outcome == "partial" && sources.length() == 1 &&
            source.getString("sourceId") == "samba.disk" && source.getString("status") == "succeeded" &&
            issues.length() == 1 && issues.getJSONObject(0).getString("code") == "effective_access_unverified"
        return SmbShareObservation(outcome, items, diskPropertiesCovered)
    }

    private fun parseShare(item: JSONObject, complete: Boolean): SmbShare {
        val resource = item.getJSONObject("resource")
        val ref = resource.getString("resourceKey")
        require(ref.matches(Regex("sh_[A-Za-z0-9_-]{118}")))
        require(resource.getString("providerId").isNotBlank() && resource.getString("origin").isNotBlank())
        val revision = nullable(resource, "revision")
        val ownership = item.getString("ownership")
        require(ownership in setOf("unknown", "noRecord", "recorded", "pending", "dedicatedFile"))
        val readable = item.get("sharePermissionsReadable") as Boolean
        val actions = resource.getJSONArray("actions")
        var removalBlock: SmbRemovalBlock? = null
        var removalOffered = false
        val allowed = mutableMapOf<String, Boolean>()
        for (i in 0 until actions.length()) {
            val action = actions.getJSONObject(i)
            val name = action.getString("action")
            val status = action.getString("availability")
            require(name.isNotBlank() && name !in allowed && status in setOf("allowed", "requiresConfirmation", "denied", "unknown"))
            val reason = nullable(action, "reasonCode")
            require(if (status == "allowed") reason == null else !reason.isNullOrBlank())
            if (name == "remove") removalOffered = status == "requiresConfirmation" && reason == "removal_review_required"
            if (name == "remove") removalBlock = when {
                status == "denied" && reason == "creation_continuity_unverified" -> SmbRemovalBlock.Identity
                status == "unknown" && reason == "evidence_incomplete" -> SmbRemovalBlock.Evidence
                else -> null
            }
            allowed[name] = status == "allowed" || status == "requiresConfirmation"
        }
        val json = resource.getJSONObject("value")
        val known = complete && readable && !revision.isNullOrBlank() && ownership == "recorded" &&
            json.get("managed") == true && json.get("drifted") == false
        val flags = if (json.isNull("diskFlags")) null else json.getJSONObject("diskFlags").let {
            SmbDiskFlags(it.opt("readOnly") as? Boolean, it.opt("available") as? Boolean, it.opt("guestAllowed") as? Boolean)
        }
        val permissions = json.getJSONArray("permissions").also { require(it.length() <= 128) }
        return SmbShare(json.getString("id").also { SmbRoutes.segment(it) }, json.getString("name"), json.getString("path"), nullable(json, "description"),
            json.getBoolean("readOnly"), json.getBoolean("enabled"), json.getBoolean("guestAllowed"), (0 until permissions.length()).map { i ->
                permissions.getJSONObject(i).let { SmbPermission(it.getString("principal"), SmbAccess.entries.single { access -> access.wire == it.getString("access") }) }
            }, json.get("managed") as Boolean, json.get("drifted") as Boolean, ref, revision, ownership,
            known && allowed["edit"] == true, removalBlock, readable, flags, resource.getString("providerId"), removalOffered)
    }
    fun users(payload: String): List<SmbUser> = array(payload) { SmbUser(it.getString("username"), it.getBoolean("enabled"), it.getBoolean("eligible")) }
        .also { require(it.map(SmbUser::username).distinct().size == it.size) }
    fun connection(payload: String): SmbConnection = JSONObject(payload).let {
        SmbConnection(it.getString("host"), it.getInt("port").also { port -> require(port in 1..65535) }, it.getString("windowsUncPrefix"), it.getString("smbUriPrefix"))
    }
    fun receipt(payload: String): SmbReceipt = JSONObject(payload).let {
        SmbReceipt(InstallationRoutes.canonicalId(it.getString("operationId")), it.get("succeeded") as Boolean, nullable(it, "problemCode"),
            it.get("configurationOnly") as Boolean).also { result -> require(!result.configurationOnly || result.succeeded) }
    }
    private fun <T> array(payload: String, parse: (JSONObject) -> T): List<T> = JSONArray(payload).let { array ->
        require(array.length() <= 10_000); (0 until array.length()).map { parse(array.getJSONObject(it)) }
    }
    private fun nullable(json: JSONObject, key: String): String? { require(json.has(key)); return if (json.isNull(key)) null else json.getString(key) }
}
