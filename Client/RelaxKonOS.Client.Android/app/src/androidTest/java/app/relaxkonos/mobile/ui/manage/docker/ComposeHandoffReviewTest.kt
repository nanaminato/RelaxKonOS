package app.relaxkonos.mobile.ui.manage.docker

import android.net.LocalServerSocket
import android.net.LocalSocket
import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelStore
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.ServerCertificateTrust
import app.relaxkonos.mobile.core.net.ComposeUninstallGrant
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test

/** Use a disposable emulator or a dedicated tablet with the installed Linux TLS pin. */
class ComposeHandoffReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private fun action(id: Int) = rule.onNode(hasClickAction() and hasText(rule.activity.getString(id)))

    @Test fun linuxSystem() = handoff(windows = false)
    @Test fun windowsSystem() = handoff(windows = true)

    private fun handoff(windows: Boolean) {
        val key = if (windows) "windowsComposePipe" else "composePipe"
        val name = InstrumentationRegistry.getArguments().getString(key)
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-compose-[a-f0-9]{32}")))
        val app = rule.activity.application as RelaxKonApplication
        val tablet = InstrumentationRegistry.getArguments().getString("tabletReview")
        require(if (tablet == null) app.packageName == "app.relaxkonos.mobile.statelesscheck"
                else !windows && tablet == "true" && android.os.Build.MODEL == "SM-X510" &&
                    app.packageName == "app.relaxkonos.mobile.statelesscheck.tablet")
        val socket = LocalServerSocket(name)
        try {
            socket.accept().use { client ->
                require(client.peerCredentials.uid in setOf(0, 2000))
                client.soTimeout = 115_000
                exercise(app, client, name, windows, tablet != null)
            }
        } finally { socket.close() }
    }

    private fun exercise(app: RelaxKonApplication, client: LocalSocket, name: String, windows: Boolean, tablet: Boolean) {
        val input = client.inputStream.bufferedReader()
        val output = client.outputStream.bufferedWriter()
        fun send(line: String) { output.write(line); output.newLine(); output.flush() }
        send(name)
        val host = input.readLine().split(' ')
        require(host.size == (if (windows || tablet) 4 else 3) && host[0].toInt() in 1024..65535)
        if (tablet) {
            require(host[1].matches(Regex("[A-F0-9]{64}")) &&
                host[2].matches(Regex("rkhttp[a-f0-9]{32},rkhttp[a-f0-9]{32}")) &&
                host[3].matches(Regex("[A-Za-z0-9_-]{43}")))
        } else if (windows) {
            require(host[1].matches(Regex("rkbook[a-f0-9]{12}")) && host[3].matches(Regex("Aa1![0-9a-f]{60}")) &&
                host[2] in setOf("retired", "second,retired"))
        } else {
            require(host[1].matches(Regex("rkhttp[a-f0-9]{32}(?:,rkhttp[a-f0-9]{32})?")) && host[2].matches(Regex("[A-Za-z0-9_-]{43}")))
        }
        val project = if (windows || tablet) host[2] else host[1]
        val projects = project.split(',')
        check(projects.distinct().size == projects.size)
        val user = if (windows) host[1] else "rktest"
        val session = app.container.session
        val logged = runBlocking {
            val url = if (tablet) "https://127.0.0.1:" + host[0] else "http://10.0.2.2:" + host[0]
            if (tablet) {
                check(app.container.gateway.hostOperatingSystem(url) is ApiResult.Transport)
                val tls = requireNotNull(ServerCertificateTrust.review(url))
                check(tls.fingerprint == host[1] && tls.previous == null && tls.tunnelBinding == null)
                ServerCertificateTrust.trust(tls)
            }
            session.login(ServerConnectionIdentityRules.direct(url), user, host.last().toCharArray()) {}
        }
        check(logged is ApiResult.Success && (session.state.value as? SessionState.Active)?.controller == true)
        send("LOGIN")
        val store = ViewModelStore()
        lateinit var model: DockerViewModel
        rule.runOnUiThread {
            model = DockerViewModel(session, app.container.docker)
            store.put("compose", model)
        }
        try {
            rule.setContent { CompositionLocalProvider(LocalAppContainer provides app.container) {
                MaterialTheme { DockerContent(model, null, true, section = "compose") }
            } }
            rule.waitUntil(25_000) { !model.state.loading && model.state.stacks != null }
            check((model.state.stacks as? ApiResult.Success)?.value?.none { it.name in projects } == true)
            check(model.state.inventory is ApiResult.Success)
            check(model.canAuthorizeSource)
            send("INVENTORY")
            rule.onNodeWithText(rule.activity.getString(R.string.docker_uninstall_name))
                .performScrollTo().performTextInput(project)
            Espresso.closeSoftKeyboard()
            fun issue(): List<ComposeUninstallGrant> {
                rule.onNodeWithText(project).assertExists()
                action(R.string.docker_uninstall_source).performScrollTo().assertIsEnabled().performClick()
                val reviews = projects.map { target ->
                    rule.waitUntil(15_000) { model.uninstallReview != null ||
                        model.state.message?.resId == R.string.docker_uninstall_failed }
                    val review = requireNotNull(model.uninstallReview)
                    check(review.project == target && model.uninstallGrants == null)
                    rule.onNodeWithText(review.plan, substring = true).assertExists()
                    action(R.string.docker_uninstall_issue).performClick()
                    review
                }
                rule.waitUntil(15_000) { model.uninstallGrants != null }
                action(R.string.docker_uninstall_reveal).assertExists()
                return requireNotNull(model.uninstallGrants).also { check(it.map { g -> g.review } == reviews) }
            }
            val cancelled = issue()
            action(R.string.docker_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { model.state.message?.resId == R.string.docker_uninstall_closed }
            check(model.uninstallGrants == null)
            send("REVOKED")
            val grants = issue()
            val all = cancelled + grants
            check(all.distinctBy { it.id }.size == all.size && all.distinctBy { it.review.plan }.size == all.size)
            action(R.string.docker_uninstall_reveal).performScrollTo().performClick()
            action(R.string.docker_uninstall_hide).assertExists()
            check(model.uninstallGrants === grants)
            send(cancelled.joinToString(",") { it.id } + " " + grants.joinToString(",") { it.id })
            check(input.readLine() == "REMOVED")
            check(model.uninstallGrants === grants)
            action(R.string.docker_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { model.uninstallGrants == null && model.state.message?.resId == R.string.docker_uninstall_uncertain }
            send("CLOSED")
        } finally { rule.runOnUiThread { store.clear() } }
    }
}
