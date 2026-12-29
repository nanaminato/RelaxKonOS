package app.relaxkonos.mobile.ui.manage.proxy

import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import android.net.LocalServerSocket
import android.net.LocalSocket
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import org.junit.Rule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.util.UUID
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class ProxyUninstallHandoffReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    private fun text(id: Int) = rule.activity.getString(id)
    private fun awaitOne(matcher: SemanticsMatcher): SemanticsNodeInteraction {
        rule.waitUntil(20_000) { rule.onAllNodes(matcher).fetchSemanticsNodes().size == 1 }
        return rule.onNode(matcher)
    }

    private fun button(id: Int) = hasText(text(id)) and hasClickAction()

    @Test fun system() {
        val name = InstrumentationRegistry.getArguments().getString("proxyPipe")
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-proxy-[a-f0-9]{32}")))
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val socket = LocalServerSocket(name)
        try {
            socket.accept().use { client ->
                require(client.peerCredentials.uid in setOf(0, 2000))
                client.soTimeout = 110_000
                exercise(app, client, name)
            }
        } finally { socket.close() }
    }

    private fun exercise(app: RelaxKonApplication, client: LocalSocket, name: String) {
        val input = client.inputStream.bufferedReader()
        val output = client.outputStream.bufferedWriter()
        fun send(line: String) { output.write(line); output.newLine(); output.flush() }
        send(name)
        val host = input.readLine().split(' ')
        require(host.size == 5 && host[0].toInt() in 1024..65535)
        if (host[1] == "rktest") require(host[4].matches(Regex("[A-Za-z0-9_-]{43}")))
        else require(host[1].matches(Regex("rkbook[a-f0-9]{12}")) && host[4].matches(Regex("Aa1![a-f0-9]{60}")))
        val profileId = UUID.fromString(host[2]).toString()
        val record = UUID.fromString(host[3]).toString()
        check(profileId != record)
        val c = app.container
        val logged = runBlocking {
            c.session.login(ServerConnectionIdentityRules.direct("http://10.0.2.2:" + host[0]), host[1], host[4].toCharArray()) {}
        }
        check(logged is ApiResult.Success)
        val owner = c.session.state.value as SessionState.Active
        check(owner.controller && owner.privilegedOperations)
        send("LOGIN")
        lateinit var model: ProxyViewModel
        rule.setContent {
            CompositionLocalProvider(LocalAppContainer provides c) {
                model = viewModel(factory = viewModelFactory {
                    initializer { ProxyViewModel(c.session, c.proxy, c.installations, c.operationIndex,
                        c.elevationAnswers) }
                })
                MaterialTheme { ProxyContent(model, owner, {}) }
            }
        }
        rule.waitUntil(20_000) { model.sessionEpoch > 0 && !model.state.busy && model.state.profiles != null }
        check(model.state.readyForChange)
        val rows = (model.state.profiles as ApiResult.Success).value
        check(rows.size == 2 && rows.single { it.id == profileId }.let { !it.active && it.name == "Selected" })
        awaitOne(button(R.string.workspace_profiles)).performClick()
        send("INVENTORY")
        fun review(): List<ProxyUninstallReview> {
            awaitOne(button(R.string.mihomo_handoff) and isEnabled()).performScrollTo().performClick()
            rule.waitUntil(15_000) { model.handoff?.choices != null || !model.state.busy }
            val batch = requireNotNull(model.handoff)
            check(batch.choices?.size == 3 && batch.selected.isEmpty())
            for (id in listOf(record, profileId)) {
                awaitOne(hasText(id) and isToggleable()).performScrollTo().performClick()
            }
            val label = rule.activity.getString(R.string.mihomo_handoff_review, 2)
            awaitOne(hasText(label) and hasClickAction()).performClick()
            rule.waitUntil(15_000) { batch.reviews != null || !model.state.busy }
            val plans = requireNotNull(batch.reviews)
            check(plans.map { it.target.id } == listOf(record, profileId))
            check((plans.first().target as ProxyUninstallTarget.Subscription).row.missing)
            check((plans.last().target as ProxyUninstallTarget.Profile).row == rows.single { it.id == profileId })
            return plans
        }
        review()
        awaitOne(button(R.string.common_cancel) and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(15_000) { !model.state.busy && model.handoff == null }
        check(model.state.handoffResult == ProxyHandoffResult.Cancelled)
        fun open(): List<ProxyUninstallGrant> {
            val plans = review()
            awaitOne(button(R.string.mihomo_handoff_issue)).performClick()
            rule.waitUntil(15_000) { model.handoff?.grants != null || !model.state.busy }
            val grants = requireNotNull(model.handoff?.grants)
            check(grants.map { it.review } == plans)
            awaitOne(button(R.string.mihomo_handoff_show)).assertExists()
            return grants
        }
        val first = open()
        awaitOne(button(R.string.mihomo_handoff_close)).performClick()
        rule.waitUntil(15_000) { !model.state.busy && model.handoff == null }
        check(model.state.handoffResult == ProxyHandoffResult.Revoked)
        awaitOne(hasText(text(R.string.mihomo_handoff_revoked))).assertExists()
        awaitOne(button(R.string.common_dismiss)).performClick()
        send("REVOKED")
        val grants = open()
        check(first.zip(grants).all { (a, b) -> a.review.planId != b.review.planId && a.code != b.code })
        awaitOne(button(R.string.mihomo_handoff_show)).performScrollTo().performClick()
        awaitOne(button(R.string.mihomo_handoff_hide)).assertExists()
        for (item in grants) check(rule.onAllNodesWithText(item.code, substring = true).fetchSemanticsNodes().isEmpty())
        send((grants.map { it.review.planId } + (first + grants).map { it.code }).joinToString(" "))
        check(input.readLine() == "REMOVED" && model.handoff?.grants === grants)
        awaitOne(button(R.string.mihomo_handoff_close)).performClick()
        rule.waitUntil(15_000) { model.handoff == null && !model.state.busy }
        check(model.state.handoffResult == ProxyHandoffResult.Unknown)
        awaitOne(hasText(text(R.string.mihomo_handoff_unknown))).assertExists()
        send("CLOSED")
    }
}
