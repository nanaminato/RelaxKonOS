package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.time.Instant

class TailscaleWireTest {
    private val id = "11111111-1111-1111-1111-111111111111"
    private val revision = "A".repeat(64)
    private val preferences = """{"acceptDns":true,"acceptRoutes":false,"shieldsUp":true,"exitNode":"100.64.0.9","exitNodeAllowLanAccess":true,"unattended":false,"autoUpdate":true,"advertiseExitNode":true}"""
    @Test fun `status decodes account tailnet os owner and exit node`() {
        val peer = """{"id":"node1","hostName":"host","dnsName":"host.example","addresses":["100.64.0.1"],"online":true,"exitNode":true,"os":"linux","tags":["server"],"exitNodeOption":true,"owner":"owner@example.com","lastSeen":"2026-10-29T12:00:00Z"}"""
        val raw = nodeObservation(self = peer.replace("node1", "self")
            .replace("\"exitNode\":true","\"exitNode\":false"), peers = "[$peer]",
            account = """{"loginName":"owner@example.com","displayName":"Owner"}""")
        val value = TailscaleWire.status(raw)
        assertEquals("example.ts.net",value.tailnetName); assertEquals("Owner",value.account?.displayName)
        assertEquals("owner@example.com",value.peers.single().owner); assertEquals("linux",value.peers.single().os)
        assertEquals(listOf("server"),value.peers.single().tags); assertEquals("node1",value.exitNode?.id)
    }
    @Test fun `paths reject non canonical IDs and injection`() {
        listOf("../other","$id/execute","00000000-0000-0000-0000-000000000000","1-1-1-1-1").forEach {
            assertTrue(runCatching { TailscaleWire.operationRoute(it) }.isFailure)
        }
        assertEquals("/api/v1.0/tailscale/operations/$id",TailscaleWire.operationRoute(id))
    }
    private val scope = "B".repeat(64)
    private val decisions = TailscaleWire.actions.joinToString(",") {
        if (it == "preferences") """{"action":"preferences","availability":"requiresConfirmation","reasonCode":"review_required"}"""
        else """{"action":"$it","availability":"denied","reasonCode":"control_unavailable"}"""
    }
    private val control = """{"scopeRef":"$scope","revision":"$revision","state":"connected","platform":"windows","preferences":$preferences,"actions":[$decisions]}"""
    @Test fun `control offers only reviewed actions`() {
        val value = TailscaleWire.control(control)
        assertTrue(value.connected && value.allows("preferences"))
        assertFalse(value.allows("logout"))
        assertEquals("windows",value.platform)
        assertEquals("100.64.0.9",value.preferences?.exitNode)
    }
    @Test fun `scope and distinct decisions are mandatory`() {
        listOf(control.replace(scope,"bad"),control.replace("logout","login"),
            control.replace("requiresConfirmation","allowed"),control.replace("connected","needsLogin"),
            control.replace("review_required","other"),control.replace("windows","unknown")).forEach {
            assertTrue(runCatching { TailscaleWire.control(it) }.isFailure)
        }
    }
    @Test fun `full reviewed plan is sent with confirmation`() {
        val prefs = requireNotNull(TailscaleWire.control(control).preferences)
        val request = TailscalePlanRequest(id,scope,revision,"preferences",prefs.copy(shieldsUp = false))
        val plan = TailscalePlan(request,"connected",prefs,Instant.parse("2026-10-29T12:00:00.0034567Z"),revision)
        val body = JSONObject(plan.execution().toByteArray().decodeToString())
        assertTrue(body.getBoolean("confirmed"))
        assertEquals(plan,TailscaleWire.plan(body.getJSONObject("plan").toString()))
        assertFalse(plan.toString().contains(revision))
    }
    @Test fun `preference presence must match action`() {
        val prefs = TailscaleWire.control(control).preferences
        listOf(TailscalePlanRequest(id,scope,revision,"preferences"),
            TailscalePlanRequest(id,scope,revision,"logout",prefs),
            TailscalePlanRequest(id,scope,revision,"Configure")).forEach {
            assertTrue(runCatching { it.body() }.isFailure)
        }
    }
    private val receipt = """{"operationId":"$id","action":"configurePreferences","state":"unknown","closed":true}"""
    @Test fun `closure remains separate from unknown result`() {
        val operation = TailscaleWire.operation(receipt)
        assertTrue(operation.closed)
        assertEquals(TailscaleOperationState.Unknown,operation.state)
        assertEquals(TailscaleAction.ConfigurePreferences,operation.action)
    }
    @Test fun `reject malformed receipts`() {
        listOf(receipt.replace("true","1"),receipt.replace("unknown","Unknown"),
            receipt.replace("unknown","applied"),receipt.replace("configurePreferences","preferences")).forEach {
            assertTrue(runCatching { TailscaleWire.operation(it) }.isFailure)
        }
    }
    @Test fun `recovery binds a fresh review and stable state`() {
        val raw = """{"operationId":"$id","login":false,"observedState":"Stopped","closed":false,"reviewId":"$revision","expiresAt":"2026-10-29T12:00:00Z"}"""
        assertTrue(TailscaleWire.recovery(raw).canClose)
        listOf(raw.replace(revision,"invalid"),raw.replace("Stopped","Unavailable"),raw.replace("expiresAt","other")).forEach {
            assertTrue(runCatching { TailscaleWire.recovery(it) }.isFailure)
        }
    }
}
