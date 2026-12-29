package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONObject

sealed interface InboundRemovalTarget {
    val eligible get() = when (this) {
        is InboundLedgerTarget -> revision in 0 until Long.MAX_VALUE
        is InboundDraftTarget -> !draft.enabled && revision >= 0 && revision < Long.MAX_VALUE
        is ProxyServerSubscription -> revoked && validRevision
        is ProxyServerPrincipal -> credentialCount == 0 && validRevision
        is ProxyServerCredential -> !enabled && !applied && subscriptionsToRevoke == 0 && validRevision
    }
    val collection get() = when (this) {
        is InboundLedgerTarget -> ProxyServerRoutes.RETIREMENT
        is InboundDraftTarget -> ProxyServerRoutes.DRAFTS
        is ProxyServerSubscription -> ProxyServerRoutes.SUBSCRIPTIONS
        is ProxyServerPrincipal -> ProxyServerRoutes.PRINCIPALS
        is ProxyServerCredential -> ProxyServerRoutes.CREDENTIALS
    }
    val itemRoute get() = when (this) {
        is InboundLedgerTarget -> collection
        is InboundRecordTarget -> "$collection/" + InstallationRoutes.canonicalId(id)
    }
}

data class InboundLedgerTarget(val revision: Long) : InboundRemovalTarget

sealed interface InboundRecordTarget : InboundRemovalTarget {
    val id: String

    val label get() = when (this) {
        is InboundDraftTarget -> draft.name
        is ProxyServerSubscription -> formats.joinToString()
        is ProxyServerPrincipal -> displayName
        is ProxyServerCredential -> name
    }
}

sealed interface ReviewedInboundRecord : InboundRecordTarget {
    val removalRevision: String
    val validRevision get() = removalRevision.matches(Regex("[A-F0-9]{64}"))
}

data class InboundDraftTarget(val draft: ProxyServerInbound, val revision: Long) : InboundRecordTarget {
    override val id get() = draft.id
}

class InboundUninstallReview internal constructor(
    val target: InboundRemovalTarget, val plan: String, val expiry: Instant, private val payload: String,
    val removesKey: Boolean = false, val retainedReceipts: Int? = null,
) {
    val localDeadline = minOf(expiry, Instant.now().plusSeconds(300))
    internal fun request() = JsonBody().raw("review", payload).bool("confirmed", true)
    override fun toString() = "InboundUninstallReview(redacted)"
}

class InboundUninstallGrant internal constructor(val review: InboundUninstallReview, val id: String, val expiry: Instant) {
    override fun toString() = "InboundUninstallGrant(redacted)"
}

internal object InboundUninstallWire {
    fun review(body: String, target: InboundRemovalTarget): InboundUninstallReview = when (target) {
        is InboundLedgerTarget -> {
            val review = InboundRetirementWire.review(body, target.revision)
            InboundUninstallReview(target, review.plan, review.expiry, JSONObject(body).toString(), retainedReceipts = review.count)
        }
        is InboundRecordTarget -> recordReview(body, target)
    }

    private fun recordReview(body: String, target: InboundRecordTarget): InboundUninstallReview {
        val json = JSONObject(body)
        val plan = json.get("planId") as String
        val expiry = Instant.ofEpochSecond((json.get("expiresUnixSeconds") as Number).toString().toLong())
        val id = InstallationRoutes.canonicalId(target.id)
        val revision = json.get("removalRevision") as String
        val removesKey = if (target is InboundDraftTarget) json.get("removesKey") as Boolean else false
        when (target) {
            is InboundDraftTarget -> require(json.length() == 9 && json.get("draftId") == id &&
                json.get("name") == target.draft.name && json.get("certificateId") == (target.draft.certificateId ?: JSONObject.NULL) &&
                (json.get("configurationRevision") as Number).toString().toLong() == target.revision &&
                (target.draft.protocol != ProxyServerProtocol.VlessReality || removesKey))
            is ProxyServerSubscription -> require(json.length() == 6 && json.get("subscriptionId") == id &&
                json.get("credentialId") == InstallationRoutes.canonicalId(target.credentialId))
            is ProxyServerPrincipal -> require(json.length() == 7 && json.get("principalId") == id &&
                json.get("displayName") == target.displayName &&
                json.get("relaxKonOSUserId") == (target.userId ?: JSONObject.NULL))
            is ProxyServerCredential -> require(json.length() == 6 && json.get("credentialId") == id &&
                json.get("name") == target.name)
        }
        require(target.eligible && revision.matches(Regex("[A-F0-9]{64}")) &&
            (target !is ReviewedInboundRecord || revision == target.removalRevision) &&
            plan.matches(Regex("uplan-[a-f0-9]{32}")) && plan != "uplan-" + "0".repeat(32) &&
            (json.get("proof") as String).matches(Regex("[A-F0-9]{64}")) &&
            expiry > Instant.now() && expiry <= Instant.now().plusSeconds(305))
        return InboundUninstallReview(target, plan, expiry, json.toString(), removesKey)
    }

    fun grant(body: String, review: InboundUninstallReview): InboundUninstallGrant {
        val json = JSONObject(body)
        val id = json.get("authorizationId") as String
        val expiry = Instant.parse(json.get("expiresAt") as String)
        val target = review.target
        if (target is InboundLedgerTarget) {
            val key = review.plan.removePrefix("uplan-")
            require(json.length() == 3 && json.get("planId") == review.plan && key.matches(Regex("[0-9a-f]{32}")) &&
                id.matches(Regex("inr-$key-[a-f0-9]{64}")) && expiry <= review.expiry && expiry > Instant.now())
            return InboundUninstallGrant(review, id, minOf(expiry, review.localDeadline))
        }
        require(target is InboundRecordTarget)
        val record = InstallationRoutes.canonicalId(target.id)
        val (field, kind) = when (target) {
            is InboundDraftTarget -> "draftId" to "ind"
            is ProxyServerCredential -> "credentialId" to "inc"
            is ProxyServerSubscription -> "subscriptionId" to "ins"
            is ProxyServerPrincipal -> "principalId" to "inp"
        }
        val prefix = record.replace("-", "")
        require(json.length() == 4 && json.get("planId") == review.plan && json.get(field) == record &&
            id.matches(Regex("$kind-$prefix-[a-f0-9]{64}")) && expiry <= review.expiry && expiry > Instant.now())
        return InboundUninstallGrant(review, id, minOf(expiry, review.localDeadline))
    }
}

class InboundRetirementReview internal constructor(
    val plan: String, val revision: Long, val count: Int, val expiry: Instant, private val payload: String,
) {
    internal fun request() = JsonBody().raw("review", payload).bool("confirmed", true)
    override fun toString() = "InboundRetirementReview(redacted)"
}

internal object InboundRetirementWire {
    private val digest = Regex("[0-9A-F]{64}")
    private val planId = Regex("uplan-[a-f0-9]{32}")

    fun review(body: String, revision: Long): InboundRetirementReview {
        val value = JSONObject(body)
        val plan = value.get("planId") as String
        val count = (value.get("retainedReceiptCount") as Number).toString().toInt()
        val expiry = Instant.ofEpochSecond((value.get("expiresUnixSeconds") as Number).toString().toLong())
        val now = Instant.now()
        require(value.length() == 6 && planId.matches(plan) && plan != "uplan-" + "0".repeat(32) && count in 0..10000 &&
            revision in 0 until Long.MAX_VALUE && (value.get("configurationRevision") as Number).toString().toLong() == revision &&
            digest.matches(value.get("generation") as String) && digest.matches(value.get("proof") as String) &&
            expiry > now && expiry <= now.plusSeconds(305))
        return InboundRetirementReview(plan, revision, count, minOf(expiry, now.plusSeconds(300)), value.toString())
    }

    fun receipt(body: String, review: InboundRetirementReview) {
        val value = JSONObject(body)
        require(value.length() == 3 && value.get("planId") == review.plan &&
            (value.get("configurationRevision") as Number).toString().toLong() == review.revision + 1 &&
            (value.get("retainedReceiptCount") as Number).toString().toInt() == review.count)
    }
}
