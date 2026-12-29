package app.relaxkonos.mobile.ui.manage.tunnels

import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.TunnelFacts
import kotlinx.coroutines.*
import kotlinx.coroutines.test.*
import org.junit.Assert.*
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class TunnelUninstallTest {
    private val profile = TunnelWire.profile(TUNNEL_PROFILE_JSON)
    private val definition = TunnelWire.definition(TUNNEL_JSON)
    private val plan = TunnelUninstallReview(TunnelRemovalTarget(definition), "operation",
        System.currentTimeMillis() + 60000, JsonBody())
    private val issued = TunnelUninstallGrant(plan, "private-code", plan.expires)

    @Test fun onlyCurrentStoppedCandidatesAndEmptyProfiles() {
        val facts = TunnelFacts(listOf(profile), listOf(definition), 0)
        assertTrue(facts.canUninstall(profile, definition))
        assertFalse(facts.canUninstall(profile, null))
        assertFalse(facts.canUninstall(profile.copy(), definition))
        assertFalse(facts.canUninstall(profile, definition.copy()))
        assertTrue(facts.copy(definitions = emptyList()).canUninstall(profile, null))
        for (state in listOf(TunnelConnectionState.Starting, TunnelConnectionState.Connected)) {
            val sibling = definition.copy(id = "other", state = state)
            assertFalse(facts.copy(definitions = listOf(definition, sibling)).canUninstall(profile, definition))
        }
    }

    @Test fun closeExpiryOwnerLossAndAmbiguousResponsesNeverReplay() = runTest {
        for (scenario in listOf("close", "expiry", "owner", "late", "lost", "revokeLost", "ok", "timeout")) {
            var valid = true
            var requests = 0
            var revoked = 0
            val handoff = TunnelUninstall("session", "name")
            val result = async {
                handoff.run(plan, { valid }, {
                    requests++
                    if (scenario == "late") handoff.close()
                    if (scenario == "lost") ApiResult.Transport(null) else ApiResult.Success(issued)
                }, {
                    revoked++
                    assertSame(issued, it)
                    assertNull(handoff.grant)
                    if (scenario == "revokeLost") ApiResult.Transport(null) else ApiResult.Success(Unit)
                })
            }
            runCurrent()
            assertSame(plan, handoff.review)
            if (scenario == "owner") valid = false
            when (scenario) {
                "close" -> handoff.close()
                "expiry" -> advanceUntilIdle()
                else -> { handoff.confirm(plan); handoff.confirm(plan) }
            }
            runCurrent()
            val cancelled = scenario in setOf("owner", "close", "expiry")
            if (scenario in setOf("ok", "timeout", "revokeLost")) assertSame(issued, handoff.grant)
            else assertNull(handoff.grant)
            if (scenario != "timeout") handoff.close()
            val expected = when {
                cancelled -> TunnelHandoffResult.Cancelled
                scenario in setOf("lost", "revokeLost") -> TunnelHandoffResult.Unknown
                else -> TunnelHandoffResult.Revoked
            }
            assertEquals(expected, result.await())
            assertEquals(if (cancelled) 0 else 1, requests)
            assertEquals(if (cancelled || scenario == "lost") 0 else 1, revoked)
            assertNull(handoff.grant)
        }
    }
}
