package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class NginxRetentionTest {
    private val id = "d2674d3d-e85a-4fc2-80f6-c1c227b993bb"
    private val original = "uplan-" + "1".repeat(32)
    private val plan = "uplan-" + "2".repeat(32)
    private val revision = "A".repeat(64)
    private val wire = NginxRetentionWire
    private val target = JSONObject().put("id", id).put("files", 20).put("directories", 3)
        .put("bytes", 34567).put("revision", revision).put("recovery", JSONObject.NULL)

    @Test fun originalInventoryAndScopeChanges() {
        val row = wire.inventory("[$target]").single()
        assertNull(row.recovery)
        assertEquals("/api/v1.0/webservers/nginx/retained/$id/uninstall", wire.targetPath(row))
        assertTrue(runCatching { wire.inventory("[$target,$target]") }.isFailure)
        assertTrue(runCatching { wire.receiptPath("$original/other") }.isFailure)
        assertTrue(runCatching { wire.inventory("[${target.put("bytes", -1)}]") }.isFailure)
    }

    @Test fun authorizeOnlyMatchingReviewAndReadOriginalReceipt() {
        val expiry = Instant.ofEpochSecond(Instant.now().epochSecond + 240)
        val recovery = JSONObject().put("originalPlanId", original).put("digest", revision).put("receiptCommitted", true)
        target.put("recovery", recovery)
        val row = wire.inventory("[$target]").single()
        val response = JSONObject().put("planId", plan).put("target", target)
            .put("expiresUnixSeconds", expiry.epochSecond).put("proof", revision)
        val review = wire.review(response.toString(), row)
        assertEquals(original, review.receiptPlan)
        assertFalse(review.toString().contains(revision))
        val code = "ngx-" + id.replace("-", "") + "-" + "b".repeat(64)
        val issued = JSONObject().put("planId", plan).put("id", id).put("authorizationId", code).put("expiresAt", expiry.toString())
        val grant = wire.grant(issued.toString(), review)
        assertEquals(code, grant.code)
        assertFalse(grant.toString().contains(code))
        recovery.put("receiptCommitted", false)
        assertTrue(runCatching { wire.review(response.toString(), row) }.isFailure)
        assertTrue(runCatching { wire.grant(issued.put("planId", original).toString(), review) }.isFailure)
        val receipt = JSONObject().put("planId", original).put("id", id).put("revision", revision).toString()
        assertEquals(id, wire.receipt(receipt, review.receiptPlan).id)
        assertTrue(runCatching { wire.receipt(receipt, plan) }.isFailure)
    }
}
