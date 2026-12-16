package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

val SmbFacts.canCreateShare get() = capabilities.supported && capabilities.nativeSharesSupported &&
    capabilities.windowsShareSecuritySupported && capabilities.shareCreationSupported &&
    completeShares && status.state.manageable && !usersUnavailable

val SmbShareRequest.validCreation get() = enabled && SmbValidation.share(this, true) &&
    description.orEmpty().length <= 255 && (guestAllowed || permissions.isNotEmpty()) &&
    permissions.none { it.principal in setOf("S-1-5-7", "S-1-5-32-546") ||
        readOnly && it.access == SmbAccess.ReadWrite }

data class SmbCreationContext(val parent: String, val revision: String, val directory: String, val expiresAt: Long) {
    init {
        require(parent.matches(Regex("sc_[A-Za-z0-9_-]{118}")) && revision.matches(Regex("[A-F0-9]{64}")))
        require(directory.length in 41..40000 && directory.matches(Regex("sd_[A-Za-z0-9_-]+")))
    }
    companion object {
        fun read(payload: String) = JSONObject(payload).let {
            SmbCreationContext(it.get("parentRef") as String, it.get("expectedRevision") as String,
                it.get("directoryRef") as String, IsoInstant.requireEpochMillis(it.get("expiresAtUtc") as String))
        }
    }
}

data class SmbCreationIntent(val context: SmbCreationContext, val draft: SmbShareRequest) {
    init { require(draft.validCreation) }
    fun body() = JsonBody().string("kind", "create").string("parentRef", context.parent)
        .string("expectedRevision", context.revision).objectField("creation",
            JsonBody().string("directoryRef", context.directory).string("name", draft.name)
                .string("description", draft.description.orEmpty()).bool("readOnly", draft.readOnly)
                .bool("enabled", draft.enabled).bool("guestAllowed", draft.guestAllowed)
                .raw("permissions", JSONArray(draft.permissions.map {
                    JSONObject().put("principal", it.principal).put("access", it.access.wire)
                }).toString()))
}

data class SmbCreationReview(val intent: SmbCreationIntent, val id: String, val blocked: Boolean) : SmbReviewedChange {
    override fun applicable() = !blocked && intent.context.expiresAt > System.currentTimeMillis()
    fun body(operationId: String) = JsonBody().string("operationId", InstallationRoutes.canonicalId(operationId))
        .string("reviewId", id).objectField("intent", intent.body())

    companion object {
        fun read(payload: String, expected: SmbCreationIntent): SmbCreationReview {
            val root = JSONObject(payload)
            val key = root.get("reviewId") as String
            require(key.matches(Regex("sr_[A-Za-z0-9_-]{43}")) &&
                IsoInstant.requireEpochMillis(root.get("expiresAtUtc") as String) == expected.context.expiresAt)
            require(root.get("accessMayChange") == true && root.get("directoryPreserved") == true &&
                root.get("reloadRequired") == false)
            val changes = root.getJSONArray("differences")
            var index = 0
            fun difference(field: String, value: String) {
                val row = changes.getJSONObject(index++)
                require(row.get("field") == field && row.opt("before").let { it == null || it === JSONObject.NULL } &&
                    row.get("after") == value)
            }
            with(expected.draft) {
                difference("name", name)
                difference("directory", path)
                difference("description", description.orEmpty())
                difference("readOnly", readOnly.toString())
                difference("enabled", enabled.toString())
                difference("guestAllowed", guestAllowed.toString())
                permissions.forEach { difference("grant", it.principal + ":" + it.access.wire) }
            }
            require(index == changes.length())
            val blocked = root.getJSONArray("blockers").length() != 0
            val decision = root.getJSONObject("apply")
            require(decision.get("action") == "apply" && decision.get("availability") ==
                if (blocked) "denied" else "requiresConfirmation")
            require(blocked || decision.get("reasonCode") == "host_elevation")
            return SmbCreationReview(expected, key, blocked)
        }
    }
}
