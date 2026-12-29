package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONObject

class CertificateUninstallReview internal constructor(
    val certificate: ManagedCertificate, val plan: String, val expiry: Instant, private val payload: String,
) {
    val localDeadline = minOf(expiry, Instant.now().plusSeconds(300))
    internal fun request() = JsonBody().raw("review", payload).bool("confirmed", true)
    override fun toString() = "CertificateUninstallReview(redacted)"
}

class CertificateUninstallGrant internal constructor(val review: CertificateUninstallReview, val id: String, val expiry: Instant) {
    override fun toString() = "CertificateUninstallGrant(redacted)"
}

internal object CertificateUninstallWire {
    fun review(body: String, certificate: ManagedCertificate): CertificateUninstallReview {
        val json = JSONObject(body)
        val plan = json.get("planId") as String
        val expiry = Instant.ofEpochSecond((json.get("expiresUnixSeconds") as Number).toString().toLong())
        val material = json.getJSONObject("material")
        require(json.length() == 7 && material.length() == 4 && plan.matches(Regex("uplan-[a-f0-9]{32}")) &&
            plan != "uplan-" + "0".repeat(32) && json.get("certificateId") == InstallationRoutes.canonicalId(certificate.id) &&
            json.get("primaryDomain") == certificate.primaryDomain && !certificate.fingerprintSha256.isNullOrBlank() &&
            json.get("fingerprintSha256") == certificate.fingerprintSha256 &&
            (json.get("proof") as String).matches(Regex("[A-F0-9]{64}")) &&
            expiry > Instant.now() && expiry <= Instant.now().plusSeconds(305) &&
            certificate.deletionReview == CertificateDeletionReview(material.get("revision") as String,
                material.get("versionCount") as Int, material.get("registered") as Boolean, material.get("isDefault") as Boolean))
        return CertificateUninstallReview(certificate, plan, expiry, json.toString())
    }

    fun grant(body: String, review: CertificateUninstallReview): CertificateUninstallGrant {
        val json = JSONObject(body)
        val id = json.get("authorizationId") as String
        val expiry = Instant.parse(json.get("expiresAt") as String)
        val certificate = InstallationRoutes.canonicalId(review.certificate.id)
        val prefix = certificate.replace("-", "")
        require(json.length() == 4 && json.get("planId") == review.plan && json.get("certificateId") == certificate &&
            id.matches(Regex("crt-$prefix-[a-f0-9]{64}")) && expiry <= review.expiry && expiry > Instant.now())
        return CertificateUninstallGrant(review, id, minOf(expiry, review.localDeadline))
    }
}
