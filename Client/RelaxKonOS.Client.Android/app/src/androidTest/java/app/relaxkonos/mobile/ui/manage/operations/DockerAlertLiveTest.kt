package app.relaxkonos.mobile.ui.manage.operations

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.manage.HandoffTransport
import java.io.File
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assume.assumeTrue
import org.junit.Test

/** Only the private watch-api boot supplies this login and controls the real Engine outage. */
class DockerAlertLiveTest {
    @Test fun acknowledgeOfflineIncidentThenObserveAutomaticRecovery() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("dockerAlertPort"))
        val port = requireNotNull(args.getString("dockerAlertPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val transport = HandoffTransport(app)
        val input = File(app.filesDir, "docker-alert")
        val lines = input.readLines()
        check(input.delete() && lines.size == if (transport.tablet) 2 else 1)
        require(lines.first().matches(Regex("[0-9a-f]{64}")))
        val password = lines.first().toCharArray()
        val session = app.container.session
        val alerts = app.container.eventAlerts
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct(transport.endpoint(port, lines.getOrNull(1)))
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        val probe = requireNotNull(args.getString("dockerProbe"))
        require(probe in setOf("ping", "network_inspect", "container_inspect", "image_inspect", "target_network_inspect", "volume_inspect"))
        val type = "docker.${probe}_timeout"
        val recovery = "docker.${probe}_recovered"
        runBlocking {
            try {
                suspend fun history() = (alerts.events(owner, query = EventQuery(source = EventSourceFilter.Docker,
                    type = type)) as ApiResult.Success).value.items
                val open = (alerts.page(owner, query = AlertQuery(AlertStatusFilter.Open)) as ApiResult.Success)
                    .value.items.single { it.type == type }
                check(open.targetKind == "dockerOverview" && open.occurrenceCount == 1 && open.status == "open")
                val timeout = history().single()
                check(timeout.id == open.lastEventId && timeout.problemCode == type && timeout.evidence == null)
                val acknowledged = alerts.mutate(owner, open, AlertMutation.Acknowledge)
                val receipt = (acknowledged.result as ApiResult.Success).value
                check(receipt.alert.status == "acknowledged" && receipt.actions.single().kind == "acknowledged")
                val stale = alerts.mutate(owner, open, AlertMutation.Acknowledge)
                check((stale.result as ApiResult.Problem).status == 409)
                withTimeout(45000) {
                    while (true) {
                        val detail = (alerts.detail(owner, open.id) as ApiResult.Success).value
                        if (detail.alert.status == "resolved") {
                            check(detail.alert.occurrenceCount == 1 && detail.alert.type == type)
                            check(detail.actions.count { it.kind == "acknowledged" } == 1)
                            check(detail.events.size == 2 && history().map { it.id }.toSet() == detail.events.map { it.id }.toSet())
                            check(detail.events.single { it.id != timeout.id }.problemCode == recovery)
                            break
                        }
                        check(detail.alert.status == "acknowledged")
                        delay(500)
                    }
                }
            } finally {
                session.logout()
            }
            check(runCatching { alerts.page(owner) }.exceptionOrNull() is CancellationException)
        }
    }
}
