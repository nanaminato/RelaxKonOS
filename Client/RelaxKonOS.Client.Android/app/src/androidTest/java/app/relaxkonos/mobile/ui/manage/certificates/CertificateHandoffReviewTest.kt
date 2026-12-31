package app.relaxkonos.mobile.ui.manage.certificates

import android.net.LocalServerSocket
import android.net.LocalSocket
import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelStore
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import app.relaxkonos.mobile.data.ElevationAnswer
import app.relaxkonos.mobile.core.net.ServerCertificateTrust
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.CertificateUninstallGrant
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test

/** Private handoff for the isolated emulator or the dedicated tablet build. */
class CertificateHandoffReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private fun action(id: Int) = rule.onNode(hasClickAction() and hasText(rule.activity.getString(id)))

    @Test fun windowsSystem() = handoff(windows = true)
    @Test fun linuxSystem() = handoff(windows = false)

    private fun handoff(windows: Boolean) {
        val name = InstrumentationRegistry.getArguments().getString("certificatePipe")
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-certificate-[a-f0-9]{32}")))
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
                exercise(app, client, name, windows)
            }
        } finally { socket.close() }
    }

    private fun exercise(app: RelaxKonApplication, client: LocalSocket, name: String, windows: Boolean) {
        val input = client.inputStream.bufferedReader()
        val output = client.outputStream.bufferedWriter()
        fun send(line: String) { output.write(line); output.newLine(); output.flush() }
        send(name)
        val host = input.readLine().split(' ')
        require(host.size == 5 && host[0].toInt() in 1024..65535 &&
            host[2].matches(Regex("[A-F0-9]{64}")) && host[3].matches(Regex("[0-9a-f-]{36}(,[0-9a-f-]{36})?")))
        val ids = host[3].split(',')
        check(ids.distinct().size == ids.size && ids.all { java.util.UUID.fromString(it).toString() == it })
        if (windows) {
            require(host[1].matches(Regex("rkbook[a-f0-9]{12}")) && host[4].matches(Regex("Aa1![0-9a-f]{60}")))
        } else {
            require(host[1] == "rktest" && host[4].matches(Regex("[A-Za-z0-9_-]{43}")))
        }
        val session = app.container.session
        val url = "https://127.0.0.1:" + host[0]
        val store = ViewModelStore()
        try {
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
            send("LOGIN")
            lateinit var model: CertificatesViewModel
            rule.runOnUiThread {
                model = CertificatesViewModel(session, app.container.certificates, app.container.operationIndex,
                    ElevationAnswerProvider { _, capability, target ->
                        val scope = "certificates/(" + ids.joinToString("|") + ")/uninstall/uplan-[a-f0-9]{32}/[A-F0-9]{64}"
                        if (capability == "certificateDelete" && target.matches(Regex(scope)) && session.state.value === owner)
                            ElevationAnswer(host[1], host[4].toCharArray()) else null
                    })
                store.put("certificates", model)
            }
            rule.setContent { CompositionLocalProvider(LocalAppContainer provides app.container) {
                MaterialTheme { CertificatesContent(model, owner, {}, true) }
            } }
            rule.waitUntil(25_000) { !model.state.busy && model.state.list != null }
            check((model.state.list as ApiResult.Success).value.size == ids.size + 1)
            rule.onAllNodesWithText(rule.activity.getString(R.string.workspace_certificates))
                .filter(hasClickAction()).onFirst().performClick()
            rule.onNodeWithText("localhost").performScrollTo().performClick()
            rule.waitUntil(20_000) { !model.state.busy && model.state.detail != null }
            val leaf = (model.state.detail as ApiResult.Success).value
            check(leaf.id == ids.last() && leaf.fingerprintSha256?.replace(":", "") == host[2] && leaf.deletionReview?.isDefault == true)
            send("INVENTORY")
            fun review() {
                if (ids.size == 1) {
                    action(R.string.certificates_uninstall_source).performScrollTo().assertIsEnabled().performClick()
                } else {
                    action(R.string.certificates_uninstall_batch).performScrollTo().assertIsEnabled().performClick()
                    action(R.string.certificates_uninstall_review).assertIsNotEnabled()
                    ids.forEach { id ->
                        rule.onNode(isToggleable() and hasText(id, substring = true)).assertIsOff().performScrollTo().performClick()
                    }
                    action(R.string.certificates_uninstall_review).performClick()
                }
                ids.forEachIndexed { index, id ->
                    rule.waitUntil(15_000) { model.uninstallReview?.certificate?.id == id || model.uninstallMessage != null }
                    val current = requireNotNull(model.uninstallReview)
                    check(current.certificate.id == id && model.uninstallGrants.isEmpty())
                    rule.onNodeWithText(current.plan).assertExists()
                    if (index != ids.lastIndex) action(R.string.certificates_uninstall_next).performClick()
                    else check(current.certificate == leaf)
                }
            }
            fun issue(): List<CertificateUninstallGrant> {
                review()
                action(R.string.certificates_uninstall_issue).performClick()
                rule.waitUntil(30_000) { model.uninstallGrants.isNotEmpty() || model.uninstallMessage != null }
                action(R.string.certificates_uninstall_reveal).assertExists()
                return model.uninstallGrants.also { check(it.map { grant -> grant.review.certificate.id } == ids) }
            }
            review()
            action(R.string.common_cancel).performClick()
            rule.waitUntil(5_000) { !model.state.busy && model.uninstallReview == null }
            val cancelled = issue()
            action(R.string.certificates_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { !model.state.busy && model.uninstallMessage == R.string.certificates_uninstall_closed }
            check(model.uninstallGrants.isEmpty())
            send("REVOKED")
            val grants = issue()
            check(grants.none { item -> cancelled.any { it.id == item.id || it.review.plan == item.review.plan } })
            action(R.string.certificates_uninstall_reveal).performScrollTo().performClick()
            action(R.string.certificates_uninstall_hide).assertExists()
            check(model.uninstallGrants == grants)
            send(grants.joinToString(",") { it.review.plan } + " " + cancelled.joinToString(",") { it.id } +
                " " + grants.joinToString(",") { it.id })
            check(input.readLine() == "REMOVED" && model.uninstallGrants == grants)
            action(R.string.certificates_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { model.uninstallGrants.isEmpty() && model.uninstallMessage == R.string.certificates_uninstall_uncertain }
            send("CLOSED")
        } finally {
            rule.runOnUiThread { store.clear() }
        }
    }
}
