package app.relaxkonos.mobile.ui.manage.operations

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.net.URL
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLHandshakeException

/** No UI or login data. The desktop tests bind a disposable HTTPS listener to loopback. */
class AlertSnapshotHandoffTest {
    @Test fun followGuardianRecoveryAcrossDesktopRefresh() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("snapshotPort"))
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        check(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val port = requireNotNull(args.getString("snapshotPort")).toInt()
        require(port in 1024..65535)
        val url = "https://127.0.0.1:$port"
        val pin = requireNotNull(args.getString("snapshotPin"))
        require(pin.matches(Regex("[A-F0-9]{64}")))
        val id = requireNotNull(args.getString("snapshotId"))
        val gateway = app.container.gateway
        runBlocking {
            withTimeout(60_000) {
                suspend fun read() = gateway.alerts(url, "alert-fixture", null, AlertQuery())
                val probe = URL(url).openConnection() as HttpsURLConnection
                val pending = try {
                    probe.connectTimeout = 6000
                    probe.readTimeout = 6000
                    ServerCertificateTrust.configure(probe)
                    probe.connect()
                    error("Expected a new self-signed certificate")
                } catch (error: SSLHandshakeException) {
                    ServerCertificateTrust.review(url) ?: throw error
                } finally { probe.disconnect() }
                check(pending.fingerprint == pin && pending.previous == null && pending.tunnelBinding == null)
                ServerCertificateTrust.trust(pending)
                suspend fun page() = when (val result = read()) {
                    is ApiResult.Success -> result.value
                    is ApiResult.Transport -> error("Test alert read failed: " + result.detail?.take(180))
                    is ApiResult.Problem -> error("Test alert read returned " + result.status)
                }
                val first = page()
                val incident = first.items.single { it.id == id }
                check(first.summary.openCount == 2 && first.summary.unacknowledgedCriticalCount == 1)
                check(incident.type == "guardian.agent_unavailable" && incident.status == "open")
                while (true) {
                    delay(500)
                    val page = page()
                    val current = page.items.single { it.id == id }
                    check(page.summary.openCount == page.items.count { it.status == "open" })
                    if (current.status == "open") continue
                    check(current.status == "resolved" && current.occurrenceCount == 1)
                    check(current.version == incident.version + 1)
                    check(current.lastEventId != incident.lastEventId && current.problemCode == "guardian.agent_recovered")
                    check(page.summary.openCount == 1 && page.summary.unacknowledgedCriticalCount == 0)
                    val history = (gateway.operationalEvents(url, "alert-fixture", null,
                        EventQuery(source = EventSourceFilter.Guardian)) as ApiResult.Success).value
                    check(history.summary == page.summary && history.items.size == 2)
                    check(history.items.map { it.id }.toSet() == setOf(incident.lastEventId, current.lastEventId))
                    val deployment = page.items.single { it.type == "deployment.operation_failed" }
                    suspend fun acknowledge() = gateway.mutateAlert(url, "alert-fixture", deployment.id,
                        deployment.version, AlertMutation.Acknowledge, "reviewed", null)
                    val receipt = (acknowledge() as ApiResult.Success).value
                    check(receipt.id == deployment.id && receipt.status == "acknowledged" &&
                        receipt.version == deployment.version + 1)
                    val stale = acknowledge() as ApiResult.Problem
                    check(stale.status == 409 && stale.code == "event-alerts.version_conflict")
                    break
                }
            }
        }
    }
}
