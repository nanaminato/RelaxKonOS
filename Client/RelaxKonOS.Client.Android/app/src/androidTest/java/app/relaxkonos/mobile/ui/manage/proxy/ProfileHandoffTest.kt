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

class ProfileHandoffTest {
    @Test fun reviewRemoveAndReadBack() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("profileHandoffPort"))
        val port = requireNotNull(args.getString("profileHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "profile-handoff")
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
            check((proxy.subscriptions(owner) as ApiResult.Success).value.isEmpty())
            val draft = (proxy.profiles(owner) as ApiResult.Success).value.single()
            check(draft.id == id && !draft.active && draft.revision == 1L && draft.name == "Handoff")
            val plan = (proxy.reviewProfileRemoval(owner, draft) as ApiResult.Success).value
            check(plan.matches(draft))
            val result = (proxy.removeProfile(owner, plan) as ApiResult.Success).value
            check(result.matches(plan) && proxy.pending(owner).isEmpty())
            val receipt = app.container.gateway.proxyProfileRemovalReceipt(owner.effectiveBaseUrl,
                requireNotNull(session.accessToken), plan.planId)
            check(receipt is ApiResult.Success && receipt.value == result)
            check((proxy.profiles(owner) as ApiResult.Success).value.isEmpty())
            File(app.filesDir, "profile-handoff-result").writeText(result.planId)
        }
    }
}
