package app.relaxkonos.mobile.ui.manage.proxy

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.util.Base64
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class SubscriptionRecoveryLiveTest {
    @Test fun recoverOnlyTheDestinationEnvelope() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("subscriptionRecoveryPort"))
        val port = requireNotNull(args.getString("subscriptionRecoveryPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val loopback = args.getString("useTestLoopback") == "true"
        val testPackage = "app.relaxkonos.mobile.statelesscheck"
        require(app.packageName == if (loopback) "$testPackage.tablet" else testPackage)
        val input = File(app.filesDir, "subscription-recovery")
        val lines = input.readLines()
        check(input.delete() && lines.size == 4)
        val session = app.container.session
        val proxy = app.container.proxy
        val password = lines.first().toCharArray()
        val owner = try {
            runBlocking {
                val host = if (loopback) "127.0.0.1" else "10.0.2.2"
                val address = ServerConnectionIdentityRules.direct("http://$host:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            try {
                check(proxy.canTransfer(owner))
                val url = "https://feed.example.test/new?token=secret-renewed"
                suspend fun restore(index: Int, source: String = url) =
                    proxy.restore(owner, SubscriptionRestore(Base64.getDecoder().decode(lines[index]), source))
                val rejected = restore(1)
                check(rejected is ApiResult.Problem && rejected.status == 400)
                // The transit domain cannot be sent to the application restore route.
                check(runCatching { SubscriptionRestore(Base64.getDecoder().decode(lines[2]), url) }
                    .exceptionOrNull() is IllegalArgumentException)
                val wrongOrigin = restore(3, "https://other.example.test/feed")
                check(wrongOrigin is ApiResult.Problem && wrongOrigin.status == 400)
                check((proxy.subscriptions(owner) as ApiResult.Success).value.isEmpty())
                check(proxy.pending(owner).isEmpty())
                val feed = (restore(3) as ApiResult.Success).value
                check(feed.name == "Feed" && !feed.active && feed.lastUpdatedAtMillis == null)
                val conflict = restore(3)
                check(conflict is ApiResult.Problem && conflict.status == 409)
                check((proxy.subscriptions(owner) as ApiResult.Success).value.single() == feed)
                val draft = (proxy.profiles(owner) as ApiResult.Success).value.single { it.id == feed.profileId }
                check(!draft.active && proxy.pending(owner).isEmpty())
                val bytes = (proxy.backup(owner, feed.id) as ApiResult.Success).value
                check(!bytes.contentEquals(Base64.getDecoder().decode(lines[3])))
                File(app.filesDir, "subscription-recovery-export").writeBytes(bytes)
            } finally {
                session.logout()
            }
            check(!proxy.canTransfer(owner))
        }
    }
}
