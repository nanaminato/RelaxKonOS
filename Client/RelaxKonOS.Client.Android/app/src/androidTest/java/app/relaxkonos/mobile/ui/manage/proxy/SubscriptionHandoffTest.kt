package app.relaxkonos.mobile.ui.manage.proxy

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

class SubscriptionHandoffTest {
    @Test fun reviewRemoveAndReadBack() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("subscriptionHandoffPort"))
        val port = requireNotNull(args.getString("subscriptionHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "subscription-handoff")
        val (secret, id) = input.readLines()
        check(input.delete() && UUID.fromString(id).toString() == id)
        val session = app.container.session
        val proxy = app.container.proxy
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            check(proxy.canTransfer(owner))
            val row = (proxy.subscriptions(owner) as ApiResult.Success).value.single()
            check(row.id == id && !row.active)
            check((proxy.orphans(owner) as ApiResult.Success).value.isEmpty())
            val target = SubscriptionTarget(row.id, row.profileId, false)
            val plan = (proxy.reviewRemoval(owner, target) as ApiResult.Success).value
            val result = (proxy.remove(owner, plan) as ApiResult.Success).value
            check(result.matches(plan) && proxy.pending(owner).isEmpty())
            val receipt = app.container.gateway.proxySubscriptionRemovalReceipt(owner.effectiveBaseUrl,
                requireNotNull(session.accessToken), plan.planId)
            check(receipt is ApiResult.Success && receipt.value == result)
            check((proxy.subscriptions(owner) as ApiResult.Success).value.isEmpty())
            check((proxy.profiles(owner) as ApiResult.Success).value.any { it.id == row.profileId && !it.active })
            File(app.filesDir, "subscription-handoff-result").writeText(result.planId)
        }
    }
}
