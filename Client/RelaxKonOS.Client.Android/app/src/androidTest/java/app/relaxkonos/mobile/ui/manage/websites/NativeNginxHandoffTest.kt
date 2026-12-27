package app.relaxkonos.mobile.ui.manage.websites

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test

// Opt-in only, with a disposable LinuxSystem fixture and an isolated application ID.
class NativeNginxHandoffTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun takeControlAndVerifyRemotePort() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("nginxHandoffPort"))
        val port = requireNotNull(args.getString("nginxHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = rule.activity.application as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "nginx-handoff")
        val (secret, operation, certificateOperation) = input.readLines()
        val password = secret.toCharArray()
        check(input.delete())
        val container = app.container
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(container.session.login(address, "rktest", password) {} is ApiResult.Success) { "Fixture login failed" }
                container.session.state.value as SessionState.Active
            }
        } finally { password.fill('0') }

        fun observe(expected: String, slot: String) = runBlocking {
            val services = container.webServers.nativeNginx(owner)
            check(services is ApiResult.Success) { "Instance observation failed" }
            val nginx = services.value.rows.single()
            val sites = container.webServers.nativeSites(owner, nginx.ref)
            check(sites is ApiResult.Success) { "Site observation failed" }
            val site = sites.value.rows.single { "original.example.test" in it.names }
            check(site.explicitTls && site.listeners.single() == "127.0.0.1:$expected")
            check(site.targets.any { it.kind == NginxField.ListenPort })
            check(site.targets.single { it.kind == NginxField.Certificate }.before == slot)
            check(container.nativeNginx.pending(owner) == null)
        }
        observe("18085", "alternate")
        runBlocking {
            for (id in listOf(operation, certificateOperation)) {
                val proof = container.session.authenticated { url, token ->
                    container.gateway.nativeFieldReceipt(url, token, id)
                }
                check(proof is ApiResult.Success && proof.value == NginxFieldReceipt(id, "verified")) {
                    "Same workspace could not verify the desktop receipt"
                }
            }
        }
        rule.setContent {
            MaterialTheme {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    NativeNginxScreen(owner, container.webServers, container.nativeNginx,
                        ElevationAnswerProvider { _, _ -> null })
                }
            }
        }
        fun click(label: Int) {
            val matcher = hasText(app.getString(label)) and hasClickAction() and isEnabled()
            rule.waitUntil(30_000) { rule.onAllNodes(matcher).fetchSemanticsNodes().size == 1 }
            if (label != R.string.nginx_native_confirm) rule.onNode(matcher).performScrollTo()
            rule.onNode(matcher).performClick()
        }
        val primary = app.getString(R.string.nginx_native_primary)
        val alternate = app.getString(R.string.nginx_native_alternate)
        click(R.string.nginx_native_certificate_review)
        val certificate = hasAnyAncestor(isDialog()) and hasText(alternate, substring = true) and
            hasText(primary, substring = true)
        rule.waitUntil(20_000) { rule.onAllNodes(certificate).fetchSemanticsNodes().size == 1 }
        rule.onNode(certificate).assertIsDisplayed()
        click(R.string.nginx_native_confirm)
        rule.waitUntil(45_000) {
            rule.onAllNodesWithText(app.getString(R.string.nginx_native_verified)).fetchSemanticsNodes().size == 1 &&
                rule.onAllNodesWithText("$primary → $alternate").fetchSemanticsNodes().size == 1
        }
        observe("18085", "primary")
        val edit = hasSetTextAction() and hasText(app.getString(R.string.nginx_native_port))
        rule.waitUntil(20_000) { rule.onAllNodes(edit).fetchSemanticsNodes().size == 1 }
        rule.onNode(edit).performScrollTo().performTextReplacement("18084")
        click(R.string.nginx_native_review)
        // The control site's own listener list contains both addresses too.
        val diff = hasAnyAncestor(isDialog()) and hasText("127.0.0.1:18085", substring = true) and
            hasText("127.0.0.1:18084", substring = true)
        rule.waitUntil(20_000) {
            check(rule.onAllNodesWithText(app.getString(R.string.nginx_native_failed)).fetchSemanticsNodes().isEmpty()) {
                "Remote review rejected"
            }
            rule.onAllNodes(diff).fetchSemanticsNodes().size == 1
        }
        rule.onNode(diff).assertIsDisplayed()
        click(R.string.nginx_native_confirm)
        rule.waitUntil(45_000) {
            rule.onAllNodesWithText(app.getString(R.string.nginx_native_verified)).fetchSemanticsNodes().size == 1
        }
        observe("18084", "primary")
    }
}
