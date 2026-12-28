package app.relaxkonos.mobile.core.net

import org.junit.Assert.*
import org.junit.Test

class FirewallWireTest {
    @Test fun `windows complete ranges allow rule preview independently of unconfigured policy`() {
        val revision = "A".repeat(64)
        val key = "B".repeat(64)
        val policy = FirewallPolicy(null, false, listOf("domain", "public", "private").map {
            FirewallProfile(it, it == "domain", null, null)
        })
        val json = """{"ruleSetRevision":"$revision","create":{"action":"create","availability":"requiresConfirmation","reasonCode":"review_required"},
          "rules":{"summary":{"outcome":"complete"},"items":[{"resourceKey":"$key","revision":"$revision","origin":"local",
          "providerId":"firewall.windows","actions":[{"action":"update","availability":"denied"},{"action":"remove","availability":"denied"}],
          "value":{"action":"allow","direction":"in","ambiguous":false,"windows":{
          "application":{"restricted":false,"negated":null},"service":{"restricted":true,"negated":true},
          "ports":{"protocol":"TCP","local":["443"],"remote":["Any"],"negated":null},
          "addresses":{"local":["Any"],"remote":["192.0.2.1","192.0.2.2"],"negated":true},
          "interfaces":{"aliases":["Any"],"negated":false}}}}]}}"""
        val snapshot = FirewallWire.rules(json)
        val item = snapshot.items.single()
        val scope = requireNotNull(item.windows)
        assertEquals("tcp", item.protocol)
        assertEquals(listOf("443"), scope.localPort.values)
        assertEquals(WindowsIdentityFilter(false, null), scope.application)
        assertEquals(WindowsIdentityFilter(true, true), scope.service)
        for (bad in listOf(""""application":null""", """"application":{"restricted":false}""",
            """"application":{"restricted":false,"negated":"false"}""", """"hasApplicationConstraint":false""")) {
            assertTrue(runCatching { FirewallWire.rules(json.replace(""""application":{"restricted":false,"negated":null}""", bad)) }.isFailure)
        }
        assertNull(scope.localPort.negated)
        assertEquals(true, scope.remoteAddress.negated)
        assertEquals(listOf("192.0.2.1", "192.0.2.2"), scope.remoteAddress.values)
        assertTrue(item.actions.isEmpty())
        val facts = FirewallFacts(policy, snapshot)
        assertEquals(revision, facts.revisionFor(FirewallChangeKind.Create))
        assertNull(facts.revisionFor(FirewallChangeKind.Defaults))
        assertNull(facts.copy(policy = policy.copy(revision = key)).revisionFor(FirewallChangeKind.Create))
        assertNull(facts.copy(snapshot = snapshot.copy(canReview = false)).revisionFor(FirewallChangeKind.Create))
        assertTrue(runCatching { FirewallWire.rules(json.replace("[\"443\"]", "null")) }.isFailure)
        assertTrue(runCatching { FirewallWire.rules(json.replace("\"denied\"", "\"requiresConfirmation\",\"reasonCode\":\"review_required\"")) }.isFailure)
    }

    @Test fun `inactive missing and mixed profiles stay distinct and cannot invent a policy`() {
        val disabled = """{"summary":{"outcome":"unavailable"},"profiles":[{"profile":"ufw","enabled":false,"incoming":null,"outgoing":null}],"revision":null,"canReview":false}"""
        val policy = FirewallWire.policy(disabled)
        assertTrue(policy.isAvailable)
        assertFalse(policy.isEnabled)
        assertFalse(policy.canReview)
        assertNull(policy.defaultIncomingPolicy)
        assertFalse(FirewallWire.policy(disabled.substringBefore("[") + "[]" + disabled.substringAfter("]")).isAvailable)
        assertTrue(runCatching { FirewallWire.policy(disabled.replace("false}", "true}")) }.isFailure)
        val mixed = """{"summary":{"outcome":"complete"},"profiles":[
            {"profile":"public","enabled":true,"incoming":"deny","outgoing":"allow"},
            {"profile":"private","enabled":true,"incoming":"allow","outgoing":"allow"},
            {"profile":"domain","enabled":false,"incoming":"deny","outgoing":"allow"}],
            "revision":"${"A".repeat(64)}","canReview":true}"""
        val windows = FirewallWire.policy(mixed)
        assertNull(windows.defaultIncomingPolicy)
        assertEquals("allow", windows.defaultOutgoingPolicy)
        assertTrue(runCatching { FirewallWire.policy(mixed.replace("domain", "public")) }.isFailure)
        assertNull(FirewallFacts(windows, FirewallRules(emptyList(), "B".repeat(64), "complete", true))
            .revisionFor(FirewallChangeKind.Defaults))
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
