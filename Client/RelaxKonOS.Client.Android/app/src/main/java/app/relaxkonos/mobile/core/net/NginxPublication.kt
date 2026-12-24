package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import java.time.Instant

data class NginxPublicationRecords(val records: List<WebServerSite>, val revision: String?)

data class PublicationIntent(val instance: String, val revision: String, val definition: WebServerSiteRequest?,
    val withdrawn: WebServerSite?) {
    init {
        require((definition == null) != (withdrawn == null) && (withdrawn == null || withdrawn.serverId == instance))
        require(revision.matches(Regex("[0-9a-f]{64}")))
    }
    val id get() = definition?.id ?: requireNotNull(withdrawn).id
    val name get() = definition?.name ?: requireNotNull(withdrawn).name
    fun body() = JsonBody().string("expectedRevision", revision).apply {
        definition?.let { objectField("definition", it.body()) }
        withdrawn?.let { string("withdrawId", it.id).string("withdrawUpdatedAt", it.updatedAt) }
    }
}

data class PublicationReview(val intent: PublicationIntent, val reviewId: String, val expiry: Long) {
    fun current() = expiry in (Instant.now().epochSecond + 1)..(Instant.now().epochSecond + 360)
    fun commit(): JsonBody {
        require(current() && reviewId.matches(Regex("[0-9a-f]{64}")))
        return JsonBody().objectField("intent", intent.body()).bool("confirmed", true)
            .objectField("review", JsonBody().string("reviewId", reviewId).raw("expiresAtUnixSeconds", expiry.toString())
                .string("expectedRevision", intent.revision).string("siteId", intent.id).string("name", intent.name)
                .bool("withdraw", intent.withdrawn != null).bool("grantReadAccess", intent.definition?.grantNginxReadAccess == true))
    }
}

internal object PublicationWire {
    fun records(instance: String, payload: String): NginxPublicationRecords {
        val json = JSONObject(payload)
        val records = WebPublishingWire.sites(json.getJSONArray("records").toString())
        require(records.all { it.serverId == instance } && records.map { it.id }.distinct().size == records.size)
        val revision = if (json.isNull("revision")) null else json.getString("revision")
        require(revision == null || revision.matches(Regex("[0-9a-f]{64}")))
        return NginxPublicationRecords(records, revision)
    }

    fun review(intent: PublicationIntent, payload: String): PublicationReview {
        val json = JSONObject(payload)
        require(json.get("expectedRevision") == intent.revision && json.get("siteId") == intent.id &&
            json.get("name") == intent.name && json.get("withdraw") == (intent.withdrawn != null) &&
            json.get("grantReadAccess") == (intent.definition?.grantNginxReadAccess == true))
        val review = PublicationReview(intent, json.getString("reviewId"), json.getLong("expiresAtUnixSeconds"))
        require(review.current() && review.reviewId.matches(Regex("[0-9a-f]{64}")))
        return review
    }

    fun result(intent: PublicationIntent, payload: String): WebServerSite? {
        val json = JSONObject(payload)
        require(json.get("siteId") == intent.id && json.get("withdrawn") == (intent.withdrawn != null))
        if (intent.withdrawn != null) {
            require(json.isNull("record"))
            return null
        }
        return WebPublishingWire.site(json.getJSONObject("record").toString()).also {
            require(it.serverId == intent.instance && it.id == intent.id && it.updatedAt != intent.definition?.expectedUpdatedAt)
        }
    }
}
