package app.relaxkonos.mobile.core.net

import org.json.JSONObject

val SmbShare.patchEligible get() = !drifted && !revision.isNullOrBlank() &&
    (ownership == "noRecord" && !managed && providerId in setOf("windows.netshare", "samba.disk") ||
        ownership == "recorded" && managed && providerId == "windows.netshare")

val SmbShare.removalEligible get() = patchEligible && providerId == "samba.disk" && removalOffered &&
    diskFlags?.available == true && diskFlags.guestAllowed == false && diskFlags.readOnly != null

data class SmbPatch(val target: SmbShare, val description: String?, val readOnly: Boolean?,
    val removeDefinition: Boolean = false) {
    init {
        SmbRoutes.permissions(target.shareRef)
        require(target.patchEligible)
        require(!target.revision.isNullOrBlank() && target.revision.length <= 128)
        if (removeDefinition) require(target.removalEligible && description == null && readOnly == null)
        else require((description != null) != (readOnly != null))
        require(description == null || description != target.description.orEmpty() && description.length <= 255 &&
            description.trim() == description && description.none(Char::isISOControl))
        require(readOnly == null || target.providerId == "samba.disk" && target.diskFlags?.readOnly == !readOnly)
    }
    fun body() = if (removeDefinition) JsonBody().string("kind", "removeDefinition")
        .string("shareRef", target.shareRef).string("expectedRevision", target.revision)
    else JsonBody().string("kind", "patch").string("shareRef", target.shareRef)
        .string("expectedRevision", target.revision).objectField("patch", JsonBody().string("description", description)
            .apply { readOnly?.let { bool("readOnly", it) } })
}

data class SmbPatchReview(val patch: SmbPatch, val id: String, val expiresAt: Long, val reload: Boolean?,
    val blockers: List<String>) : SmbReviewedChange {
    val target get() = patch.target
    override fun applicable() = blockers.isEmpty() && reload != null && (!patch.removeDefinition || reload) && expiresAt > System.currentTimeMillis()
    fun body(operationId: String) = JsonBody().string("operationId", InstallationRoutes.canonicalId(operationId))
        .string("reviewId", id).objectField("intent", patch.body())
}

data class SmbPatchReceipt(val id: String, val stage: String, val committed: Boolean?, val ledger: String,
    val audit: String, val verification: String, val recovery: String) {
    val resolved get() = ledger in setOf("notRequired", "recorded") && audit == "recorded" && when (stage) {
        "verified", "compensated" -> committed == true && verification == "verified"
        "configurationOnly" -> committed == true && verification == "configurationOnly"
        "conflict", "rejected" -> committed == false
        else -> false
    }
}

internal object SmbPatchWire {
    private fun JSONObject.optionalString(key: String) = if (get(key) === JSONObject.NULL) null else get(key) as String
    private fun JSONObject.optionalFlag(key: String) = if (get(key) === JSONObject.NULL) null else get(key) as Boolean
    fun review(payload: String, patch: SmbPatch): SmbPatchReview {
        val obj = JSONObject(payload)
        val id = obj.getString("reviewId")
        require(id.matches(Regex("sr_[A-Za-z0-9_-]{43}")))
        val expires = IsoInstant.requireEpochMillis(obj.getString("expiresAtUtc"))
        require(obj.get("directoryPreserved") == true && obj.get("accessMayChange") == (patch.removeDefinition || patch.readOnly != null))
        val changes = obj.getJSONArray("differences")
        var index = 0
        fun checkField(field: String, before: String?, after: String?) {
            val row = changes.getJSONObject(index++)
            require(row.get("field") == field && row.optionalString("before") == before && row.optionalString("after") == after)
        }
        if (patch.removeDefinition) checkField("definition", patch.target.name, null)
        patch.description?.let { checkField("description", patch.target.description, it) }
        patch.readOnly?.let { checkField("readOnly", patch.target.diskFlags?.readOnly.toString(), it.toString()) }
        require(index == changes.length())
        val reasons = obj.getJSONArray("blockers")
        require(reasons.length() <= 32)
        val blockers = List(reasons.length()) { (reasons.get(it) as String).also { reason ->
            require(reason.matches(Regex("[a-z0-9_]{1,80}")))
        } }
        val action = obj.getJSONObject("apply")
        require(action.get("action") == "apply")
        require(action.get("availability") == if (blockers.isEmpty()) "requiresConfirmation" else "denied")
        require(action.get("reasonCode") == (blockers.firstOrNull() ?: "host_elevation"))
        return SmbPatchReview(patch, id, expires, obj.optionalFlag("reloadRequired"), blockers)
    }

    fun receipt(payload: String, expectedId: String): SmbPatchReceipt {
        val obj = JSONObject(payload)
        require(obj.get("operationId") == InstallationRoutes.canonicalId(expectedId) && obj.get("reobserve") == true)
        val records = setOf("pending", "notRequired", "recorded", "failed")
        fun field(key: String, allowed: Set<String>) = (obj.get(key) as String).also { require(it in allowed) }
        return SmbPatchReceipt(expectedId, field("stage", setOf("prepared", "dispatching", "nativeCommitted",
            "verified", "configurationOnly", "compensated", "conflict", "rejected", "unknown", "reconciliationRequired")),
            obj.optionalFlag("nativeCommitted"), field("ledgerState", records), field("auditState", records),
            field("verificationState", setOf("pending", "configurationOnly", "verified", "failed", "unknown")),
            field("recoveryObservation", setOf("none", "before", "expectedAfter", "different", "missing", "unavailable")))
    }
}
