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
        val lines = input.readLines()
        val (secret, operation) = lines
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

        if (args.getString("nginxPublication") == "true") {
            check(lines.size == 2)
            runBlocking {
                val servers = container.webServers.discover(owner)
                check(servers is ApiResult.Success) { "Managed discovery failed" }
                val instance = servers.value.single().id
                val sites = container.webSites
                val records = sites.sites(owner, instance)
                check(records is ApiResult.Success && records.value.pendingOperationId == null) { "Managed list unavailable" }
                val site = records.value.records.single()
                check(site.id == "handoff" && site.serverId == instance && site.rootPath == "/var/www/site")
                val saved = container.session.authenticated { url, token ->
                    container.gateway.publicationReceipt(url, token, instance, operation)
                }
                check(saved is ApiResult.Success && saved.value == PublicationReceipt(operation, "committed", false, site.updatedAt)) {
                    "Desktop publication receipt mismatch"
                }
                val intent = PublicationIntent(instance, requireNotNull(records.value.revision), null, site)
                val reviewed = sites.preview(owner, intent)
                check(reviewed is ApiResult.Success && reviewed.value.operationId != operation) { "Withdrawal preview failed" }
                val id = reviewed.value.operationId
                val removed = sites.delete(owner, reviewed.value, ElevationAnswerProvider.Declines)
                check(removed is ApiResult.Success && sites.pending(owner).isEmpty()) { "Withdrawal failed" }
                val proof = container.session.authenticated { url, token ->
                    container.gateway.publicationReceipt(url, token, instance, id)
                }
                check(proof is ApiResult.Success && proof.value == PublicationReceipt(id, "committed", true, null))
                val after = sites.sites(owner, instance)
                check(after is ApiResult.Success && after.value.records.isEmpty() && after.value.revision != null &&
                    after.value.pendingOperationId == null)
                File(app.filesDir, "nginx-withdrawal").writeText(id)
            }
            return
        }
        val certificateOperation = lines[2]
        val listener = when (args.getString("nginxBinding")) {
            "ula" -> "[fd87:3::1]"
            "private" -> "10.87.3.1"
            "loopback" -> "127.0.0.1"
            else -> error("Unknown test listener")
        }
        val joint = listener != "127.0.0.1"
        val originalName = "original.example.test"
        val movedName = "changed.example.test"
        fun observe(expected: String, slot: String) = runBlocking {
            val services = container.webServers.nativeNginx(owner)
            check(services is ApiResult.Success) { "Instance observation failed" }
            val nginx = services.value.rows.single()
            val sites = container.webServers.nativeSites(owner, nginx.ref)
            check(sites is ApiResult.Success) { "Site observation failed" }
            val name = if (joint && expected == "18085") movedName else originalName
            val site = sites.value.rows.single { it.names.singleOrNull() == name }
            check(site.explicitTls && site.listeners.single() == "$listener:$expected")
            if (joint) check(site.allowNamePort && site.targets.single { it.kind == NginxField.ServerName }.before == name)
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
        if (joint) {
            // Hold the exact reviewed configuration until the desktop proves it lost write access.
            val released = File(app.filesDir, "nginx-revoked")
            check(!released.exists())
            File(app.filesDir, "nginx-takeover").writeText(operation)
            rule.waitUntil(40_000) { released.exists() && released.length() == 36L }
            check(released.readText() == operation && released.delete())
            observe("18085", "alternate")
        }
        rule.setContent {
            MaterialTheme {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    NativeNginxScreen(owner, container.webServers, container.nativeNginx,
                        ElevationAnswerProvider { _, _, _ -> null })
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
        if (joint) {
            val singlePort = rule.onNode(edit).fetchSemanticsNode().id
            val name = hasSetTextAction() and hasText(app.getString(R.string.nginx_native_name))
            rule.onNode(name).performScrollTo().performTextReplacement(originalName)
            click(R.string.nginx_native_name_port)
            val combined = edit and SemanticsMatcher("port of combined edit") { it.id != singlePort }
            rule.onNode(combined).performScrollTo().performTextReplacement("18084")
        } else {
            rule.onNode(edit).performScrollTo().performTextReplacement("18084")
        }
        click(R.string.nginx_native_review)
        // The control site's own listener list contains both addresses too.
        val before = if (joint) "$movedName · $listener:18085" else "$listener:18085"
        val after = if (joint) "$originalName · $listener:18084" else "$listener:18084"
        val diff = hasAnyAncestor(isDialog()) and hasText(before, substring = true) and hasText(after, substring = true)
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
