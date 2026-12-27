package app.relaxkonos.mobile.ui.manage.squid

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

class SquidHandoffTest {
    @Test fun takeControlAndChangeNativeListener() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("squidHandoffPort"))
        val port = requireNotNull(args.getString("squidHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "squid-handoff")
        val (secret, id) = input.readLines()
        check(input.delete())
        val session = app.container.session
        val squid = app.container.squid
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            val gateway = app.container.gateway
            val token = requireNotNull(session.accessToken)
            val desktop = gateway.squidListenerReceipt(owner.effectiveBaseUrl, token, id)
            // Listener receipts are scoped to the issuing device, even for a new controller.
            check(desktop is ApiResult.Success && desktop.value.outcome == "reconcile")
            suspend fun target() = requireNotNull((squid.nativeConfiguration(owner) as ApiResult.Success).value.target)
            val initial = target()
            check(initial.port == 18085 && initial.running)
            val review = (squid.previewListener(owner, initial, 18084) as ApiResult.Success).value
            val report = (squid.validateListener(owner, review) as ApiResult.Success).value
            val result = (squid.publishListener(owner, report) as ApiResult.Success).value
            check(result.outcome == "verified" && result.operationId != id && result.operationId == report.operationId)
            check(squid.pendingListener(owner) == null)
            val again = gateway.squidListenerReceipt(owner.effectiveBaseUrl, token, result.operationId)
            check(again is ApiResult.Success && again.value == result)
            val current = target()
            check(current.port == 18084 && current.revision != initial.revision)
            File(app.filesDir, "squid-handoff-result").writeText(UUID.fromString(result.operationId).toString())
        }
    }
}
