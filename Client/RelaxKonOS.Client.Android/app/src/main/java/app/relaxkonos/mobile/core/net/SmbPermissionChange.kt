package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

sealed interface SmbReviewedChange {
    val target: SmbShare
    fun applicable(): Boolean
}

fun SmbFacts.canEditPermissions(share: SmbShare) = capabilities.supported && status.state.manageable &&
    capabilities.nativeSharesSupported && capabilities.windowsShareSecuritySupported &&
    capabilities.sharePermissionReadSupported && capabilities.sharePermissionChangeSupported &&
    completeShares && shares?.singleOrNull { it.shareRef == share.shareRef } == share &&
    share.providerId == "windows.netshare" && share.canEdit && share.permissionsReadable &&
    share.managed && !share.drifted && share.ownership == "recorded" && !share.guestAllowed &&
    share.permissions.isNotEmpty() && !share.revision.isNullOrBlank()

data class SmbGrantChange(val sid: String, val before: SmbAccess?, val after: SmbAccess?) {
    fun json() = JSONObject().put("sid", sid).put("before", before?.wire ?: JSONObject.NULL)
        .put("after", after?.wire ?: JSONObject.NULL)
}

data class SmbPermissionIntent(val target: SmbShare, val permissionRevision: String, val changes: List<SmbGrantChange>) {
    init {
        SmbRoutes.permissions(target.shareRef)
        val hash = Regex("[0-9a-fA-F]{64}")
        require(permissionRevision.matches(hash) && target.revision?.matches(hash) == true)
        require(changes.size in 1..128 && changes.distinctBy { it.sid }.size == changes.size)
        val grants = target.permissions.associate { it.principal to it.access }.toMutableMap()
        require(grants.size == target.permissions.size)
        changes.forEach {
            require(it.sid.length <= 256 && it.sid.matches(Regex("S-1-(0|[1-9][0-9]*)(-(0|[1-9][0-9]*))+")) &&
                it.sid !in setOf("S-1-5-7", "S-1-5-32-546") && it.before != it.after && grants[it.sid] == it.before)
            if (it.after == null) grants.remove(it.sid) else grants[it.sid] = it.after
        }
        require(grants.size in 1..128)
    }

    fun body() = JsonBody().string("expectedRevision", requireNotNull(target.revision))
        .string("permissionRevision", permissionRevision).raw("changes", JSONArray(changes.map { it.json() }).toString())

    companion object {
        fun from(share: SmbShare, details: SmbPermissionDetails, desired: List<SmbPermission>): SmbPermissionIntent {
            require(details.shareRef == share.shareRef && details.outcome == "complete" &&
                details.shareAcl == SmbAcl("present", false, false) && details.directoryAcl != null)
            val before = share.permissions.associate { it.principal to it.access }
            val after = desired.associate { it.principal.trim() to it.access }
            require(after.size == desired.size)
            val changes = (before.keys + after.keys).sorted().filter { before[it] != after[it] }
                .map { SmbGrantChange(it, before[it], after[it]) }
            return SmbPermissionIntent(share, requireNotNull(details.permissionRevision), changes)
        }
    }
}

data class SmbPermissionReview(val intent: SmbPermissionIntent, val id: String, val expiresAt: Long,
    val blocked: Boolean) : SmbReviewedChange {
    override val target get() = intent.target
    override fun applicable() = !blocked && expiresAt > System.currentTimeMillis()
    fun body(operationId: String) = JsonBody().string("operationId", InstallationRoutes.canonicalId(operationId))
        .string("reviewId", id).objectField("intent", intent.body())

    companion object {
        fun read(payload: String, expected: SmbPermissionIntent): SmbPermissionReview {
            val root = JSONObject(payload)
            val id = root.get("reviewId") as String
            require(id.matches(Regex("sp_[A-Za-z0-9_-]{43}")))
            val echoed = root.getJSONObject("intent")
            require(echoed.length() == 3 && echoed.get("expectedRevision") == expected.target.revision &&
                echoed.get("permissionRevision") == expected.permissionRevision)
            val rows = echoed.getJSONArray("changes")
            require(rows.length() == expected.changes.size)
            expected.changes.forEachIndexed { i, change ->
                val row = rows.getJSONObject(i)
                require(row.length() == 3 && row.get("sid") == change.sid &&
                    row.get("before") == (change.before?.wire ?: JSONObject.NULL) &&
                    row.get("after") == (change.after?.wire ?: JSONObject.NULL))
            }
            val action = root.getJSONObject("apply")
            require(action.get("action") == "apply")
            val blocked = action.get("availability") == "denied"
            require(blocked || action.get("availability") == "requiresConfirmation" && action.get("reasonCode") == "host_elevation")
            return SmbPermissionReview(expected, id, IsoInstant.requireEpochMillis(root.get("expiresAtUtc") as String), blocked)
        }
    }
}
