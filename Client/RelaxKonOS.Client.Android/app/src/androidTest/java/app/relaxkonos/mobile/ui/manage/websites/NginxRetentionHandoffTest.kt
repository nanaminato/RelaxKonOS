package app.relaxkonos.mobile.ui.manage.websites

import android.net.LocalServerSocket
import android.net.LocalSocket
import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.Modifier
import app.relaxkonos.mobile.core.net.ServerCertificateTrust
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.NginxRetentionGrant
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test

/** Private TLS handoff for the dedicated tablet or a disposable emulator. */
class NginxRetentionHandoffTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private fun action(id: Int) = rule.onNode(hasClickAction() and hasText(rule.activity.getString(id)))

    @Test fun windowsSystem() = reviewHost(linux = false)
    @Test fun linuxSystem() = reviewHost(linux = true)

    private fun reviewHost(linux: Boolean) {
        val name = InstrumentationRegistry.getArguments().getString("nginxPipe")
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-nginx-[a-f0-9]{32}")))
        val app = rule.activity.application as RelaxKonApplication
        val tablet = InstrumentationRegistry.getArguments().getString("tabletReview")
        require(if (tablet == null) app.packageName == "app.relaxkonos.mobile.statelesscheck"
                else tablet == "true" && android.os.Build.MODEL == "SM-X510" &&
                    app.packageName == "app.relaxkonos.mobile.statelesscheck.tablet")
        val socket = LocalServerSocket(name)
        try {
            socket.accept().use { client ->
                require(client.peerCredentials.uid in setOf(0, 2000))
                client.soTimeout = 160_000
                exercise(app, client, name, linux)
            }
        } finally { socket.close() }
    }

    private fun exercise(app: RelaxKonApplication, client: LocalSocket, name: String, linux: Boolean) {
        val input = client.inputStream.bufferedReader()
        val output = client.outputStream.bufferedWriter()
        fun send(line: String) { output.write(line); output.newLine(); output.flush() }
        send(name)
        val host = input.readLine().split(' ')
        require(host.size == 5 && host[0].toInt() in 1024..65535 &&
            host[2].matches(Regex("[A-F0-9]{64}")) && host[3].matches(Regex("[0-9a-f-]{36}")))
        if (linux) require(host[1] == "rktest" && host[4].matches(Regex("[A-Za-z0-9_-]{43}")))
        else require(host[1].matches(Regex("rkbook[a-f0-9]{12}")) && host[4].matches(Regex("Aa1![0-9a-f]{60}")))
        val session = app.container.session
        val url = "https://127.0.0.1:" + host[0]
        run {
            // Exercise the normal app trust review without sending credentials to an unverified peer.
            check(runBlocking { app.container.gateway.hostOperatingSystem(url) } is ApiResult.Transport)
            val tls = requireNotNull(ServerCertificateTrust.review(url))
            check(tls.fingerprint == host[2] && tls.previous == null && tls.tunnelBinding == null)
            ServerCertificateTrust.trust(tls)
            val logged = runBlocking {
                session.login(ServerConnectionIdentityRules.direct(url), host[1], host[4].toCharArray()) {}
            }
            val owner = session.state.value as? SessionState.Active
            check(logged is ApiResult.Success && owner != null && owner.controller)
            check(owner.serverPlatform.equals(if (linux) "linux" else "windows", ignoreCase = true))
            send("LOGIN")
            lateinit var model: RetentionSession
            rule.setContent {
                val scope = androidx.compose.runtime.rememberCoroutineScope()
                model = androidx.compose.runtime.remember { RetentionSession(owner, app.container.webServers, scope) }
                MaterialTheme {
                    Column(Modifier.verticalScroll(rememberScrollState())) {
                        NginxRetentionPanel(model, true)
                    }
                }
            }
            action(R.string.ngx_ret_title).performClick()
            action(R.string.ngx_ret_list).performClick()
            rule.waitUntil(20_000) { !model.busy && (model.rows.isNotEmpty() || model.notice != 0) }
            val target = model.rows.single()
            check(target.id == host[3] && target.recovery == null)
            send("INVENTORY")
            fun review() {
                rule.onNode(hasClickAction() and hasText(target.id)).performScrollTo().performClick()
                rule.waitUntil(20_000) { model.review != null || !model.busy && model.notice != 0 }
                check(requireNotNull(model.review).target == target)
                rule.onNodeWithText(target.revision, substring = true).assertExists()
            }
            fun issue(): NginxRetentionGrant {
                review()
                action(R.string.ngx_ret_issue).performClick()
                rule.waitUntil(20_000) { model.grant != null || !model.busy && model.notice != 0 }
                val issued = requireNotNull(model.grant)
                rule.onNodeWithText(if (linux) "--nginx-retention-authorization" else "-NginxRetentionAuthorization").assertExists()
                action(R.string.certificates_uninstall_reveal).assertExists()
                return issued
            }
            review()
            action(R.string.common_cancel).performClick()
            rule.waitUntil(5_000) { model.review == null }
            check(model.grant == null && model.plan.isEmpty())
            val cancelled = issue()
            action(R.string.certificates_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { model.grant == null && model.notice == R.string.ngx_ret_revoked }
            send("REVOKED")
            val grant = issue()
            check(cancelled.code != grant.code && cancelled.review.plan != grant.review.plan)
            action(R.string.certificates_uninstall_reveal).performScrollTo().performClick()
            action(R.string.certificates_uninstall_hide).assertExists()
            check(model.grant === grant)
            send(grant.review.plan + " " + cancelled.code + " " + grant.code)
            check(input.readLine() == "REMOVED" && model.grant === grant)
            action(R.string.certificates_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { model.grant == null && model.notice == R.string.ngx_ret_uncertain }
            send("CLOSED")
        }
    }
}
