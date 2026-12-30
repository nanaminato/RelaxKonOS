package app.relaxkonos.mobile.core.auth

import android.net.LocalServerSocket
import android.os.Build
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.ServerCertificateTrust
import app.relaxkonos.mobile.core.net.isSessionExpired
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assume
import org.junit.Test

/** Use only two disposable certificate fixtures and a fresh tablet pair. */
class CrossHostSessionTest {
    private class Host(line: String, linux: Boolean) {
        private val fields = line.split(' ')
        init {
            require(fields.size == 5 && fields[0].toInt() in 1024..65535)
            require(fields[1].matches(if (linux) Regex("rktest") else Regex("rkbook[a-f0-9]{12}")))
            require(fields[2].matches(Regex("[A-F0-9]{64}")))
            require(fields[3].matches(Regex("[a-f0-9-]{36},[a-f0-9-]{36}")))
            require(fields[4].matches(if (linux) Regex("[a-zA-Z0-9_-]{43}") else Regex("Aa1![a-f0-9]{60}")))
        }
        val url = "https://127.0.0.1:" + fields[0]
        val user = fields[1]
        val pin = fields[2]
        val ids = fields[3].split(',').toSet()
        fun password() = fields[4].toCharArray()
    }

    @Test fun switchHosts() {
        val name = InstrumentationRegistry.getArguments().getString("sessionPipe")
        Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-session-[a-f0-9]{32}")))
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(Build.MODEL == "SM-X510" && app.packageName == "app.relaxkonos.mobile.statelesscheck.tablet")
        val socket = LocalServerSocket(name)
        try {
            socket.accept().use { client ->
                require(client.peerCredentials.uid in setOf(0, 2000))
                client.soTimeout = 90_000
                val input = client.inputStream.bufferedReader()
                val output = client.outputStream.bufferedWriter()
                fun send(status: String) { output.write(status); output.newLine(); output.flush() }
                send(name)
                val linux = Host(input.readLine(), true)
                val windows = Host(input.readLine(), false)
                check(linux.pin != windows.pin && linux.url != windows.url && linux.ids.intersect(windows.ids).isEmpty())
                runBlocking { withTimeout(80_000) { exercise(app, linux, windows, ::send) } }
                send("DONE")
            }
        } finally { socket.close() }
    }

    private suspend fun exercise(app: RelaxKonApplication, linux: Host, windows: Host, send: (String) -> Unit) {
        val gateway = app.container.gateway
        val session = app.container.session
        suspend fun login(host: Host): SessionState.Active {
            check(session.login(ServerConnectionIdentityRules.direct(host.url), host.user, host.password()) {}
                is ApiResult.Success)
            val active = session.state.value as SessionState.Active
            check(active.controller && active.effectiveBaseUrl == host.url)
            val list = session.authenticated { url, token -> gateway.certificates(url, token) }
            check(list is ApiResult.Success && list.value.map { it.id }.containsAll(host.ids))
            return active
        }

        check(session.state.value === SessionState.SignedOut)
        for (host in listOf(linux, windows)) {
            check(gateway.hostOperatingSystem(host.url) is ApiResult.Transport)
            val tls = requireNotNull(ServerCertificateTrust.review(host.url))
            check(tls.fingerprint == host.pin && tls.previous == null && tls.tunnelBinding == null)
            ServerCertificateTrust.trust(tls)
        }
        try {
            val first = login(linux)
            send("LINUX")
            var calls = 0
            val denied = session.authenticated { url, token ->
                check(++calls == 1 && url == linux.url)
                session.logout()
                val revoked = gateway.certificates(url, token)
                check(revoked is ApiResult.Problem && revoked.isSessionExpired())
                send("REVOKED")
                login(windows)
                revoked
            }
            check(denied is ApiResult.Transport && calls == 1)
            send("WINDOWS")
            val stale = session.authenticated { url, token ->
                check(url == windows.url)
                val previous = gateway.certificates(url, token)
                check(previous is ApiResult.Success && previous.value.map { it.id }.containsAll(windows.ids))
                session.logout()
                val returned = login(linux)
                check(returned.sessionInstanceId != first.sessionInstanceId)
                previous
            }
            check(stale is ApiResult.Transport)
            check(session.renew() is ApiResult.Success)
            val current = session.authenticated { url, token -> gateway.certificates(url, token) }
            check(current is ApiResult.Success && current.value.map { it.id }.containsAll(linux.ids))
            send("RECONNECTED")
        } finally {
            session.logout()
        }
        check(session.state.value === SessionState.SignedOut && session.accessToken == null)
    }
}
