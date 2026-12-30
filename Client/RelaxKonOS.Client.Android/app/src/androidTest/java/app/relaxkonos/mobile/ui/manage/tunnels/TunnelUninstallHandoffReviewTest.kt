package app.relaxkonos.mobile.ui.manage.tunnels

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
import app.relaxkonos.mobile.ui.manage.HandoffTransport
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.util.UUID
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class TunnelUninstallHandoffReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    private fun text(id: Int) = rule.activity.getString(id)
    private fun awaitOne(matcher: SemanticsMatcher): SemanticsNodeInteraction {
        rule.waitUntil(20_000) { rule.onAllNodes(matcher).fetchSemanticsNodes().size == 1 }
        return rule.onNode(matcher)
    }

    private fun button(id: Int) = hasText(text(id)) and hasClickAction()
    private fun selectProfile(name: String) {
        awaitOne(hasText(name) and hasClickAction() and isEnabled()).performScrollTo().performClick()
    }

    @Test fun system() {
        val name = InstrumentationRegistry.getArguments().getString("tunnelPipe")
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-tunnel-[a-f0-9]{32}")))
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val transport = HandoffTransport(app)
        val socket = LocalServerSocket(name)
        try {
            socket.accept().use { client ->
                require(client.peerCredentials.uid in setOf(0, 2000))
                client.soTimeout = 110_000
                exercise(app, client, name, transport)
            }
        } finally { socket.close() }
    }

    private fun exercise(app: RelaxKonApplication, client: LocalSocket, name: String, transport: HandoffTransport) {
        val input = client.inputStream.bufferedReader()
        val output = client.outputStream.bufferedWriter()
        fun send(line: String) { output.write(line); output.newLine(); output.flush() }
        send(name)
        val host = input.readLine().split(' ')
        require(host.size == (if (transport.tablet) 6 else 5))
        if (transport.tablet) require(host[1] == "rktest")
        if (host[1] == "rktest") require(host.last().matches(Regex("[A-Za-z0-9_-]{43}")))
        else require(host[1].matches(Regex("rkbook[a-f0-9]{12}")) && host.last().matches(Regex("Aa1![a-f0-9]{60}")))
        val profileId = UUID.fromString(host[host.size - 3]).toString()
        val record = UUID.fromString(host[host.size - 2]).toString()
        val profileOnly = profileId == record
        val c = app.container
        val logged = runBlocking {
            val url = transport.endpoint(host[0].toInt(), if (transport.tablet) host[2] else null)
            c.session.login(ServerConnectionIdentityRules.direct(url), host[1], host.last().toCharArray()) {}
        }
        check(logged is ApiResult.Success)
        val owner = c.session.state.value as SessionState.Active
        check(owner.controller && owner.privilegedOperations)
        send("LOGIN")
        lateinit var model: TunnelsViewModel
        rule.setContent {
            CompositionLocalProvider(LocalAppContainer provides c) {
                model = viewModel(factory = viewModelFactory {
                    initializer { TunnelsViewModel(c.session, c.tunnels, c.installations, c.operationIndex,
                        c.elevationAnswers, c.uploadDocuments) }
                })
                MaterialTheme { TunnelsContent(model, owner, {}) }
            }
        }
        rule.waitUntil(20_000) { model.sessionEpoch > 0 && !model.state.busy && model.state.facts != null }
        val facts = (model.state.facts as ApiResult.Success).value
        val profile = facts.profiles.single { it.id == profileId }
        check(profile.tokenConfigured && profile.token == null && profile.revision == 2L)
        val rows = facts.definitions.filter { it.profileId == profileId }
        check(rows.size == (if (profileOnly) 0 else 2))
        val index = if (profileOnly) 0 else rows.indices.single { rows[it].id == record }
        val target = if (profileOnly) TunnelRemovalTarget(profile) else TunnelRemovalTarget(rows[index])
        awaitOne(button(R.string.workspace_tunnels)).performClick()
        selectProfile(profile.name)
        send("INVENTORY")
        fun open(): TunnelUninstallGrant {
            val options = rule.onAllNodes(button(R.string.tunnels_uninstall) and isEnabled())
            options.assertCountEquals(if (profileOnly) 1 else 2)
            options[index].performScrollTo().performClick()
            rule.waitUntil(15_000) { model.handoff?.review != null || !model.state.busy }
            val review = requireNotNull(model.handoff?.review)
            check(review.target == target)
            rule.onNode(hasText(record) and hasAnyAncestor(isDialog())).assertExists()
            rule.onNodeWithText(text(if (profileOnly) R.string.tunnels_uninstall_profile else
                R.string.tunnels_uninstall_definition)).assertExists()
            awaitOne(button(R.string.tunnels_uninstall_issue)).performClick()
            rule.waitUntil(15_000) { model.handoff?.grant != null || !model.state.busy }
            val issued = requireNotNull(model.handoff?.grant)
            check(issued.review === review)
            awaitOne(button(R.string.tunnels_uninstall_show)).assertExists()
            check(rule.onAllNodesWithText(issued.code).fetchSemanticsNodes().isEmpty())
            return issued
        }
        val first = open()
        awaitOne(button(R.string.tunnels_uninstall_close)).performClick()
        rule.waitUntil(15_000) { !model.state.busy && model.handoff == null }
        check(model.state.handoffResult == TunnelHandoffResult.Revoked)
        awaitOne(hasText(text(R.string.tunnels_uninstall_revoked))).assertExists()
        awaitOne(button(R.string.common_dismiss)).performClick()
        send("REVOKED")
        val grant = open()
        check(first.review.operation != grant.review.operation && first.code != grant.code)
        awaitOne(button(R.string.tunnels_uninstall_show)).performScrollTo().performClick()
        awaitOne(button(R.string.tunnels_uninstall_hide)).assertExists()
        check(rule.onAllNodesWithText(grant.code).fetchSemanticsNodes().isEmpty())
        send(grant.review.operation + " " + first.code + " " + grant.code)
        check(input.readLine() == "REMOVED" && model.handoff?.grant === grant)
        awaitOne(button(R.string.tunnels_uninstall_close)).performClick()
        rule.waitUntil(15_000) { model.handoff == null && !model.state.busy }
        check(model.state.handoffResult == TunnelHandoffResult.Unknown)
        awaitOne(hasText(text(R.string.tunnels_uninstall_unknown))).assertExists()
        send("CLOSED")
    }
}
