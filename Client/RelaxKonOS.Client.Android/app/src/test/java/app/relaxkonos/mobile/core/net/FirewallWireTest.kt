package app.relaxkonos.mobile.core.net

import org.junit.Assert.*
import org.junit.Test

class FirewallWireTest {
    @Test fun `current status keeps unavailable distinct from disabled and requires complete fields`() {
        val status = FirewallWire.status("""{"isAvailable":false,"isEnabled":false,"backend":"ufw","version":null,"defaultIncomingPolicy":null,"defaultOutgoingPolicy":null,"problemCode":"firewall.not_supported"}""")
        assertFalse(status.isAvailable); assertNull(status.defaultIncomingPolicy)
        assertTrue(runCatching { FirewallWire.status("""{"isAvailable":true,"isEnabled":false}""") }.isFailure)
    }
    @Test fun `wrong operation or missing checks cannot verify a receipt`() {
        val id = java.util.UUID.randomUUID()
        val json = """{"operationId":"$id","phase":"verified","updatedAt":"2026-01-01T00:00:00Z","checks":{"allowedPath":true,"deniedPath":true,"managementPath":false}}"""
        val restored = FirewallWire.result(json.replace("false", "true").replace("verified", "restored"), id)
        assertFalse(restored.success)
        assertTrue(restored.settled)
        assertTrue(runCatching { FirewallWire.result(json, id) }.isFailure)
        assertTrue(runCatching { FirewallWire.result(json.replace("false", "true"), java.util.UUID.randomUUID()) }.isFailure)
    }
    @Test fun `structured drafts reject hostnames shell syntax invalid CIDR and reversed ranges`() {
        listOf("192.168.1.4/24", "::1", "2001:db8::/32", "any").forEach { assertTrue(FirewallValues.endpoint(it)) }
        listOf("example.test", "1.2.3.4;reboot", "300.1.1.1", "::1/129", "1.2.3.4/33", "1.2.3.4/", "any/0").forEach { assertFalse(it, FirewallValues.endpoint(it)) }
        listOf("1", "65535", "80:443", "any", "").forEach { assertTrue(FirewallValues.port(it)) }
        listOf("0", "65536", "443:80", "80;shutdown", "80:81:82").forEach { assertFalse(FirewallValues.port(it)) }
        assertFalse(FirewallChange(FirewallChangeKind.Enabled, enabled = true).intent("A".repeat(64)).toString().contains("credentialConfirmation"))
    }
}
