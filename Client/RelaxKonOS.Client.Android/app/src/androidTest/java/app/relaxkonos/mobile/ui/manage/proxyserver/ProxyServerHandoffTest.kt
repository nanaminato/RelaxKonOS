package app.relaxkonos.mobile.ui.manage.proxyserver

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

class ProxyServerHandoffTest {
    @Test fun takeControlAndRestartPublishedInstance() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("proxyHandoffPort"))
        val port = requireNotNull(args.getString("proxyHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "proxy-handoff")
        val (secret, id) = input.readLines()
        check(input.delete())
        val session = app.container.session
        val proxy = app.container.proxyServer
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            val desktop = (proxy.operation(owner, id) as ApiResult.Success).value
            check(desktop.state == ProxyOperationState.Succeeded && desktop.kind == "proxy_server.runtime.action.restart")
            val snapshot = (proxy.snapshot(owner) as ApiResult.Success).value
            check(snapshot.credentials.size == 3)
            val live = snapshot.credentials.single { it.applied }
            for (item in snapshot.credentials) {
                val result = proxy.export(owner, item.id, ProxyServerExportRequest(item.id, ProxyServerExportFormats.URI))
                if (item == live) check(result is ApiResult.Success && result.value.content.startsWith("vless://"))
                else check(result is ApiResult.Problem)
            }
            var receipt = (proxy.runtime(owner, ProxyServerRuntimeAction.Restart) as ApiResult.Success).value
            kotlinx.coroutines.withTimeout(35_000) {
                while (receipt.state.active) {
                    kotlinx.coroutines.delay(300)
                    receipt = (proxy.operation(owner, receipt.operationId) as ApiResult.Success).value
                }
            }
            check(receipt.state == ProxyOperationState.Succeeded && receipt.operationId != desktop.operationId)
            File(app.filesDir, "proxy-handoff-result").writeText(UUID.fromString(receipt.operationId).toString())
        }
    }
}
