package app.relaxkonos.mobile.ui.manage.firewall

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.net.URL
import java.util.UUID
import java.security.MessageDigest
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLHandshakeException
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assume.assumeTrue
import org.junit.Test

/** Direct TLS test driven by Tests/Server/windows_firewall_handoff.py on an isolated device. */
class WindowsFirewallHandoffTest {
    private fun digest(rows: List<FirewallRule>): String {
        val hash = MessageDigest.getInstance("SHA-256")
        fun field(s: String) {
            hash.update(s.toByteArray())
            hash.update(0.toByte())
        }
        rows.forEach { row ->
            field(row.action)
            field(row.direction)
            field(row.protocol)
            val w = requireNotNull(row.windows)
            listOf(w.localAddress, w.remoteAddress, w.localPort, w.remotePort, w.interfaces).forEach { range ->
                field(when (range.negated) { null -> "?"; true -> "-"; false -> "+" })
                range.values.forEach(::field)
                field("")
            }
            listOf(requireNotNull(w.application), requireNotNull(w.service)).forEach { filter ->
                field(when (filter.negated) { null -> "?"; true -> "-"; false -> "+" })
                field(if (filter.restricted) "restricted" else "any")
                field("")
            }
        }
        return hash.digest().joinToString("") { "%02X".format(it) }
    }

    @Test fun directWindowsTakeover() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("windowsFirewallEndpoint"))
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tablet = args.getString("windowsTablet") == "true"
        val testPackage = "app.relaxkonos.mobile.statelesscheck"
        check(app.packageName == if (tablet) "$testPackage.tablet" else testPackage)
        val address = args.getString("windowsFirewallEndpoint")!!
        val url = URL(address)
        require(url.protocol == "https" && url.port in 1024..65535 && url.userInfo == null && url.file.isEmpty())
        val input = File(app.filesDir, "windows-firewall-input")
        val data = try { input.readLines() } finally { check(input.delete()) }
        check(data.size == 6)
        val (pin, account, secret, oldRevision, expectedDigest) = data
        val count = data.last().toInt()
        val createdId = args.getString("windowsFirewallCreated")?.let { UUID.fromString(it) }
        val probe = url.openConnection() as HttpsURLConnection
        val review = try {
            probe.connectTimeout = 6000
            probe.readTimeout = 6000
            ServerCertificateTrust.configure(probe)
            probe.connect()
            error("Expected a new self-signed certificate")
        } catch (_: SSLHandshakeException) {
            checkNotNull(ServerCertificateTrust.review(address))
        } finally { probe.disconnect() }
        check(review.previous == null && review.fingerprint == pin)
        ServerCertificateTrust.trust(review)
        val session = app.container.session
        val password = secret.toCharArray()
        try {
            runBlocking {
                val login = session.login(ServerConnectionIdentityRules.direct(address), account, password) {}
                check(login is ApiResult.Success) { "Login rejected" }
                val owner = session.state.value as SessionState.Active
                val firewall = app.container.firewall
                val gateway = app.container.gateway
                val token = requireNotNull(session.accessToken)
                val result = firewall.facts(owner)
                check(result is ApiResult.Success) { "Inventory unavailable" }
                val facts = result.value
                check(facts.rules.size == count && digest(facts.rules) == expectedDigest) { "Range mismatch" }
                check(facts.policy.profiles.size == 3 && facts.revisionFor(FirewallChangeKind.Defaults) == null)
                val revision = requireNotNull(facts.revisionFor(FirewallChangeKind.Create))
                check(revision != oldRevision)
                if (createdId != null) {
                    val source = requireNotNull(args.getString("windowsFirewallSource"))
                    val desktop = gateway.firewallReceipt(owner.effectiveBaseUrl, token, FirewallChangeKind.Create, createdId)
                    check(desktop is ApiResult.Problem && desktop.status == 403)
                    val original = facts.rules.single { it.displayName == "RelaxKonOS TCP 48585" }
                    check(original.source == source && original.port == "48585" && original.action == "allow")
                    check(original.editable().destination == "any" && original.direction == "in" && original.protocol == "tcp")
                    val edit = FirewallChange(FirewallChangeKind.Update, original, rule = original.editable().copy(action = "deny"))
                    val stale = gateway.reviewFirewall(owner.effectiveBaseUrl, token, edit, oldRevision)
                    check(stale is ApiResult.Problem && stale.status == 409)
                    val outcome = firewall.change(owner, facts, edit) { _, _, _ -> error("Expected exact grant") }
                    check((outcome.result as? ApiResult.Success)?.value?.success == true)
                    val id = requireNotNull(outcome.operationId)
                    check(id != createdId && !outcome.storageFailed && firewall.pending(owner).isEmpty())
                    check(gateway.firewallReceipt(owner.effectiveBaseUrl, token, FirewallChangeKind.Update, id) == outcome.result)
                    val updated = (outcome.facts as ApiResult.Success).value
                    val denied = updated.rules.single { it.displayName == original.displayName }
                    check(denied.action == "deny" && denied.source == source && denied.revision != original.revision)
                    check(denied.port == "48585" && "remove" in denied.actions)
                    val ready = File(app.filesDir, "windows-firewall-ready")
                    val done = File(app.filesDir, "windows-firewall-done")
                    check(!done.exists() && !ready.exists())
                    ready.writeText("$id " + digest(updated.rules))
                    try {
                        withTimeout(150_000) { while (!done.exists()) delay(150) }
                        val finalDigest = done.readText()
                        check(done.delete())
                        val after = (firewall.facts(owner) as ApiResult.Success).value
                        check(after.rules.none { it.displayName == original.displayName } && digest(after.rules) == finalDigest)
                        check(!after.snapshot.canReview && after.rules.all { it.actions.isEmpty() })
                        val receipt = gateway.firewallReceipt(owner.effectiveBaseUrl, token, FirewallChangeKind.Update, id)
                        check(receipt is ApiResult.Problem && receipt.status == 403)
                        val remove = FirewallChange(FirewallChangeKind.Remove, denied)
                        val revoked = gateway.reviewFirewall(owner.effectiveBaseUrl, token, remove,
                            requireNotNull(updated.revisionFor(remove.kind)))
                        check(revoked is ApiResult.Problem && revoked.status == 403 && firewall.pending(owner).isEmpty())
                    } finally { ready.delete() }
                    return@runBlocking
                }
                check(facts.rules.all { it.actions.isEmpty() })
                val change = FirewallChange(FirewallChangeKind.Create,
                    rule = FirewallRule(0, "deny", "in", "tcp", "192.0.2.1", "any", "49251", "IPv4"))
                val stale = gateway.reviewFirewall(owner.effectiveBaseUrl, token, change, oldRevision)
                check(stale is ApiResult.Problem && stale.status == 409) { "Old revision was not rejected" }
                val preview = gateway.reviewFirewall(owner.effectiveBaseUrl, token, change, revision)
                check(preview is ApiResult.Success && preview.value.reviewId == null &&
                    "evidence_unavailable" in preview.value.blockers) { "Unverified review" }
                check(firewall.pending(owner).isEmpty())
                val ready = File(app.filesDir, "windows-firewall-ready")
                val done = File(app.filesDir, "windows-firewall-done")
                check(!done.exists() && ready.createNewFile())
                try {
                    withTimeout(75_000) { while (!done.exists()) delay(150) }
                    check(done.delete())
                    val after = firewall.facts(owner)
                    check(after is ApiResult.Success && digest(after.value.rules) == expectedDigest)
                    check(!after.value.snapshot.canReview && !after.value.policy.canReview)
                    check(after.value.revisionFor(FirewallChangeKind.Create) == null)
                    val enable = FirewallChange(FirewallChangeKind.Enabled, enabled = true)
                    for (intent in listOf(change, enable)) {
                        val denied = gateway.reviewFirewall(owner.effectiveBaseUrl, token, intent, revision)
                        check(denied is ApiResult.Problem && denied.status == 403) { "Old phone kept review access" }
                    }
                    check(firewall.pending(owner).isEmpty())
                } finally { ready.delete() }
            }
        } finally {
            password.fill('\u0000')
            try { runBlocking { session.logout() } }
            finally { check(app.getSharedPreferences("server-certificate-pins", 0).edit().remove(review.origin).commit()) }
        }
    }
}
