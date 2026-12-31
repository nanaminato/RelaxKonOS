package app.relaxkonos.mobile.ui.manage.firewall

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.util.UUID
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class FirewallHandoffTest {
    @Test fun takeControlAndVerifyNativeChange() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("firewallHandoffPort"))
        val port = requireNotNull(args.getString("firewallHandoffPort")).toInt()
        require(port in 1024..65535)
        val scenario = args.getString("firewallDefaults")
        val direction = scenario?.removeSuffix("-reject")
        val rejectDefault = scenario?.endsWith("-reject") == true
        val ruleAction = args.getString("firewallRuleAction") ?: "deny"
        require(ruleAction == "deny" || direction == null && ruleAction == "reject")
        require(direction == null || direction == "incoming" || direction == "outgoing")
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val loopback = args.getString("useTestLoopback") == "true"
        val testPackage = "app.relaxkonos.mobile.statelesscheck"
        require(app.packageName == if (loopback) "$testPackage.tablet" else testPackage)
        val input = File(app.filesDir, "firewall-handoff")
        val (secret, id) = input.readLines()
        check(input.delete())
        val session = app.container.session
        val firewall = app.container.firewall
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val host = if (loopback) "127.0.0.1" else "10.0.2.2"
                val address = ServerConnectionIdentityRules.direct("http://$host:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        try {
            runBlocking {
                val gateway = app.container.gateway
                val token = requireNotNull(session.accessToken)
                val kind = if (direction == null) FirewallChangeKind.Create else FirewallChangeKind.Defaults
                val desktop = gateway.firewallReceipt(owner.effectiveBaseUrl, token, kind, UUID.fromString(id))
                check(desktop is ApiResult.Problem && desktop.status == 403) { "Expected receipt denial, got ${(desktop as? ApiResult.Problem)?.status}" }
                val initial = (firewall.facts(owner) as ApiResult.Success).value
                check(initial.policy.isEnabled && initial.policy.backend == "ufw")
                if (direction != null) {
                    check(initial.revisionFor(kind) != null)
                    val expected = if (rejectDefault) "reject" else if (direction == "incoming") "allow" else "deny"
                    check(initial.policy.defaultIncomingPolicy == if (direction == "incoming") expected else "deny")
                    check(initial.policy.defaultOutgoingPolicy == if (direction == "outgoing") expected else "allow")
                    val restore = FirewallChange(kind, incoming = "deny", outgoing = "allow")
                    val outcome = firewall.change(owner, initial, restore) { _, _, _ -> error("Expected exact grant") }
                    check((outcome.result as? ApiResult.Success)?.value?.success == true) {
                        "Defaults failed with ${(outcome.result as? ApiResult.Problem)?.status}"
                    }
                    val operation = requireNotNull(outcome.operationId)
                    val updated = (outcome.facts as ApiResult.Success).value
                    check(updated.policy.defaultIncomingPolicy == "deny" && updated.policy.defaultOutgoingPolicy == "allow")
                    check(updated.policy.revision != initial.policy.revision && updated.revisionFor(kind) != null)
                    check(operation.toString() != id && !outcome.storageFailed && firewall.pending(owner).isEmpty())
                    check(gateway.firewallReceipt(owner.effectiveBaseUrl, token, kind, operation) == outcome.result)
                    val stale = firewall.change(owner, initial, restore) { _, _, _ -> error("Stale policy reached elevation") }
                    check((stale.result as? ApiResult.Problem)?.status == 409 && stale.operationId == null)
                    check(firewall.pending(owner).isEmpty())
                    File(app.filesDir, "firewall-handoff-result").writeText(operation.toString())
                    return@runBlocking
                }
                val original = initial.rules.single { it.port == "18185" }
                check(original.source == "192.0.2.2" && original.action == "allow" && "remove" in original.actions)
                val edit = FirewallChange(FirewallChangeKind.Update, original, rule = original.editable().copy(action = ruleAction))
                val update = firewall.change(owner, initial, edit) { _, _, _ -> error("Expected an automatic exact grant") }
                check((update.result as? ApiResult.Success)?.value?.success == true) {
                    "Update failed with ${(update.result as? ApiResult.Problem)?.status}"
                }
                val updated = (update.facts as ApiResult.Success).value
                val denied = updated.rules.single { it.port == "18185" }
                check(denied.action == ruleAction && denied.revision != original.revision)
                val updateId = requireNotNull(update.operationId)
                check(updateId.toString() != id && !update.storageFailed && firewall.pending(owner).isEmpty())
                check(gateway.firewallReceipt(owner.effectiveBaseUrl, token, FirewallChangeKind.Update, updateId) == update.result)
                val next = File(app.filesDir, "firewall-handoff-next")
                next.delete()
                File(app.filesDir, "firewall-handoff-updated").writeText(updateId.toString())
                kotlinx.coroutines.withTimeout(45_000) {
                    while (!next.exists() || next.readText() != updateId.toString()) kotlinx.coroutines.delay(100)
                }
                check(next.delete())
                val stale = firewall.change(owner, updated, FirewallChange(FirewallChangeKind.Remove, original)) { _, _, _ ->
                    error("Retired identity reached elevation")
                }
                check((stale.result as? ApiResult.Problem)?.status == 409 && stale.operationId == null)
                val outcome = firewall.change(owner, updated, FirewallChange(FirewallChangeKind.Remove, denied)) { _, _, _ ->
                    error("Expected an automatic exact grant")
                }
                check((outcome.result as? ApiResult.Success)?.value?.success == true) {
                    "Removal failed with ${(outcome.result as? ApiResult.Problem)?.status}, ${(outcome.result as? ApiResult.Problem)?.code}"
                }
                val operation = requireNotNull(outcome.operationId)
                check(operation.toString() != id && operation != updateId)
                val current = (outcome.facts as ApiResult.Success).value
                check(current.rules.none { it.port == "18185" } && current.snapshot.revision != initial.snapshot.revision)
                check(!outcome.storageFailed && firewall.pending(owner).isEmpty())
                val receipt = gateway.firewallReceipt(owner.effectiveBaseUrl, token, FirewallChangeKind.Remove, operation)
                check(receipt == outcome.result)
                File(app.filesDir, "firewall-handoff-result").writeText(operation.toString())
            }
        } finally {
            runBlocking { session.logout() }
            check(app.container.activeSession == null)
        }
    }
}
