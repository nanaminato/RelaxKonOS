package app.relaxkonos.mobile.ui.manage.proxyserver

import android.net.LocalServerSocket
import android.net.LocalSocket
import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelStore
import app.relaxkonos.mobile.core.net.ServerCertificateTrust
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.InboundDraftTarget
import app.relaxkonos.mobile.core.net.InboundLedgerTarget
import app.relaxkonos.mobile.core.net.InboundUninstallGrant
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test

/** Private handoff for the isolated emulator or the dedicated tablet build. */
class InboundHandoffReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private fun action(id: Int) = rule.onNode(hasClickAction() and hasText(rule.activity.getString(id)))

    @Test fun windowsSystem() = handoff(windows = true)
    @Test fun linuxSystem() = handoff(windows = false)

    private fun handoff(windows: Boolean) {
        val name = InstrumentationRegistry.getArguments().getString("inboundPipe")
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-inbound-[a-f0-9]{32}")))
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
            host[2].matches(Regex("[A-F0-9]{64}")) && (host[3] in setOf("retire:1", "retire-uninstall:1") || host[3].matches(Regex("[0-9a-f-]{36}"))))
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
            lateinit var model: ProxyServerViewModel
            rule.runOnUiThread {
                model = ProxyServerViewModel(session, app.container.proxyServer, app.container.operationIndex)
                store.put("inbound", model)
            }
            rule.setContent { CompositionLocalProvider(LocalAppContainer provides app.container) {
                MaterialTheme { ProxyServerContent(model, owner, {}) }
            } }
            rule.waitUntil(25_000) { !model.state.busy && model.state.facts != null }
            if (host[3] == "retire:1") {
                check(model.showRetirement && model.state.facts?.configuration?.revision == 1L)
                rule.onAllNodesWithText(rule.activity.getString(R.string.proxy_server_inbounds_title))
                    .filter(hasClickAction()).onFirst().performScrollTo().performClick()
                send("INVENTORY")
                fun openReview(): String {
                    action(R.string.proxy_server_retire).performScrollTo().performClick()
                    rule.waitUntil(15_000) { model.retirementReview != null }
                    val item = requireNotNull(model.retirementReview)
                    check(item.revision == 1L && item.count == 1)
                    rule.onNodeWithText(rule.activity.getString(R.string.proxy_server_retire_confirm, 1L, 1)).assertExists()
                    rule.onNodeWithText(item.plan).assertExists()
                    return item.plan
                }
                val cancelled = openReview()
                action(R.string.common_cancel).performClick()
                rule.waitUntil(5_000) { !model.state.busy && model.retirementReview == null }
                check(model.showRetirement && model.state.facts?.configuration?.revision == 1L)
                send("CANCELLED")
                val plan = openReview()
                check(plan != cancelled)
                rule.onNode(hasClickAction() and hasText(rule.activity.getString(R.string.proxy_server_retire)) and
                    hasAnyAncestor(isDialog())).performClick()
                rule.waitUntil(20_000) { !model.state.busy && model.uninstallMessage == R.string.proxy_server_retire_done }
                check(model.state.facts?.configuration?.revision == 2L && !model.showRetirement && model.retirementReview == null)
                send("$cancelled $plan")
                return
            }
            val credentials = requireNotNull(model.state.facts).credentials
            val principal = requireNotNull(model.state.facts).principals.singleOrNull { it.id == host[3] }
            val subscription = requireNotNull(model.state.facts).subscriptions.singleOrNull { it.id == host[3] }
            val config = requireNotNull(model.state.facts).configuration
            val draft = config.inbounds.singleOrNull { it.id == host[3] }?.let { InboundDraftTarget(it, config.revision) }
            val ledger = if (host[3] == "retire-uninstall:1") InboundLedgerTarget(1) else null
            val record = draft ?: subscription ?: principal ?: credentials.singleOrNull { it.id == host[3] }
            val selected = ledger ?: requireNotNull(record)
            check(selected.eligible)
            if (ledger != null) {
                check(model.showRetirement && config.revision == 1L && credentials.isEmpty())
            } else check(credentials.size == 2)
            if (draft != null) {
                check(draft.label == "Retired" && draft.draft.certificateId != null && config.inbounds.size == 2)
                check(credentials.none { draft.id in it.inboundIds })
            } else if (subscription != null) {
                check(principal == null && credentials.single { it.id == subscription.credentialId }.name == "retained")
            } else if (principal != null) {
                check(principal.userId == "linked" && principal.displayName == "Offline" && credentials.none { it.id == host[3] })
            } else if (ledger == null) check(record?.label == "offline")
            rule.onAllNodesWithText(rule.activity.getString(
                if (ledger != null || draft != null) R.string.proxy_server_inbounds_title
                else if (subscription != null) R.string.proxy_server_subscriptions_title else R.string.proxy_server_access_title))
                .filter(hasClickAction()).onFirst().performScrollTo().performClick()
            send("INVENTORY")
            fun review() {
                action(if (ledger != null) R.string.proxy_server_uninstall_retirement
                    else if (draft != null) R.string.proxy_server_uninstall_draft
                    else if (subscription != null) R.string.proxy_server_uninstall_subscription
                    else if (principal != null) R.string.proxy_server_uninstall_principal
                    else R.string.proxy_server_uninstall_source).performScrollTo().assertIsEnabled().performClick()
                rule.waitUntil(15_000) { model.uninstallReview != null || model.uninstallMessage != null }
                check(model.uninstallReview?.target == selected)
                if (ledger != null) {
                    val prompt = rule.activity.getString(R.string.proxy_server_uninstall_retirement_confirm, 1L, 1)
                    rule.waitUntil(5_000) { rule.onAllNodesWithText(prompt).fetchSemanticsNodes().isNotEmpty() }
                    rule.onNodeWithText(prompt).assertExists()
                }
                if (draft != null) {
                    val prompt = rule.activity.getString(R.string.proxy_server_uninstall_draft_confirm, draft.label, draft.id,
                        draft.revision, draft.draft.certificateId)
                    rule.waitUntil(5_000) { rule.onAllNodesWithText(prompt).fetchSemanticsNodes().isNotEmpty() }
                    rule.onNodeWithText(prompt).assertExists()
                }
                if (subscription != null) {
                    val prompt = rule.activity.getString(R.string.proxy_server_uninstall_subscription_confirm, subscription.credentialId)
                    rule.waitUntil(5_000) { rule.onAllNodesWithText(prompt).fetchSemanticsNodes().isNotEmpty() }
                    rule.onNodeWithText(prompt).assertExists()
                }
                if (principal != null) rule.onNodeWithText("linked", substring = true).assertExists()
                rule.onNodeWithText(requireNotNull(model.uninstallReview).plan).assertExists()
            }
            fun issue(): InboundUninstallGrant {
                review()
                action(R.string.proxy_server_uninstall_issue).performClick()
                rule.waitUntil(20_000) { model.uninstallGrant != null || model.uninstallMessage != null }
                check(model.uninstallMessage != R.string.proxy_server_uninstall_failed)
                check(model.uninstallMessage != R.string.proxy_server_uninstall_uncertain)
                check(model.uninstallGrant != null)
                val reveal = rule.activity.getString(R.string.proxy_server_uninstall_reveal)
                rule.waitUntil(5_000) { rule.onAllNodesWithText(reveal).fetchSemanticsNodes().isNotEmpty() }
                action(R.string.proxy_server_uninstall_reveal).assertExists()
                return requireNotNull(model.uninstallGrant)
            }
            review()
            action(R.string.common_cancel).performClick()
            rule.waitUntil(5_000) { !model.state.busy && model.uninstallReview == null }
            val cancelled = issue()
            action(R.string.proxy_server_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { !model.state.busy && model.uninstallMessage == R.string.proxy_server_uninstall_closed }
            check(model.uninstallGrant == null)
            send("REVOKED")
            val grant = issue()
            check(cancelled.id != grant.id && cancelled.review.plan != grant.review.plan)
            action(R.string.proxy_server_uninstall_reveal).performScrollTo().performClick()
            action(R.string.proxy_server_uninstall_hide).assertExists()
            check(model.uninstallGrant === grant)
            send(grant.review.plan + " " + cancelled.id + " " + grant.id)
            check(input.readLine() == "REMOVED" && model.uninstallGrant === grant)
            action(R.string.proxy_server_uninstall_revoke).performClick()
            rule.waitUntil(15_000) { model.uninstallGrant == null && model.uninstallMessage == R.string.proxy_server_uninstall_uncertain }
            send("CLOSED")
        } finally {
            rule.runOnUiThread { store.clear() }
        }
    }
}
