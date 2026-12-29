package app.relaxkonos.mobile.ui.manage.deployments

import android.net.LocalServerSocket
import android.net.LocalSocket
import java.util.UUID
import androidx.activity.ComponentActivity
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Disposable emulator only. Raw codes and credentials never enter instrumentation arguments or results. */
class BackupHandoffReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private fun action(id: Int) = rule.onNode(hasClickAction() and hasText(rule.activity.getString(id)))

    @After fun close() { rule.runOnUiThread { scope.cancel() } }

    @Test fun windowsSystem() = handoff(linux = false)

    @Test fun linuxSystem() = handoff(linux = true)

    private fun handoff(linux: Boolean) {
        val name = InstrumentationRegistry.getArguments().getString(if (linux) "linuxBackupPipe" else "backupPipe")
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-backup-[a-f0-9]{32}")))
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val socket = LocalServerSocket(name)
        try {
            socket.accept().use { client ->
                require(client.peerCredentials.uid in setOf(0, 2000))
                client.soTimeout = 110_000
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
        require(host.size == 5 && host[0].toInt() in 1024..65535)
        if (linux) require(host[1] == "rktest" && host[4].matches(Regex("[A-Za-z0-9_-]{43}")))
        else require(host[1].matches(Regex("rkbook[a-f0-9]{12}")))
        val applicationId = UUID.fromString(host[2]).toString()
        val backupId = UUID.fromString(host[3]).toString()
        val session = app.container.session
        val logged = runBlocking {
            session.login(ServerConnectionIdentityRules.direct("http://10.0.2.2:" + host[0]), host[1], host[4].toCharArray()) {}
        }
        check(logged is ApiResult.Success)
        val owner = session.state.value as SessionState.Active
        val editor = BackupRecoveryEditor(session, app.container.backupRecovery, owner, applicationId, scope)
        try {
            check(editor.canRemove)
            send("LOGIN")
            rule.setContent { MaterialTheme { Column(Modifier.verticalScroll(rememberScrollState())) { BackupRecoveryContent(editor) } } }
            rule.waitUntil(15_000) { !editor.state.loading && editor.state.manifests != null }
            val manifests = (editor.state.manifests as ApiResult.Success).value
            check(linux || manifests.size == 1)
            check(manifests.all { it.applicationId == applicationId && it.state.equals("verified", true) })
            val selected = manifests.indices.single { manifests[it].backupId == backupId }
            send("INVENTORY")
            fun open(): BackupUninstallGrant {
                val options = rule.onAllNodes(hasClickAction() and hasText(rule.activity.getString(R.string.backup_uninstall)))
                options.assertCountEquals(manifests.size)
                options[selected].performScrollTo().performClick()
                rule.waitUntil(10_000) { editor.state.uninstallReview != null }
                check(editor.state.uninstallReview?.backupId == backupId)
                rule.onNodeWithText(backupId, substring = true).assertExists()
                action(R.string.backup_uninstall_issue).performClick()
                rule.waitUntil(10_000) { editor.state.grant != null }
                return requireNotNull(editor.state.grant).also { check(it.backupId == backupId) }
            }
            val previous = open()
            action(R.string.common_close).performClick()
            rule.waitUntil(10_000) { editor.state.handoff == BackupHandoffResult.Revoked }
            send("REVOKED")
            val issued = open()
            check(issued.planId != previous.planId && issued.authorizationId != previous.authorizationId)
            action(R.string.backup_uninstall_show).performClick()
            action(R.string.backup_uninstall_hide).assertExists()
            check(editor.state.grant === issued)
            send(issued.planId + " " + issued.authorizationId)
            check(input.readLine() == "REMOVED")
            check(editor.state.grant === issued)
            action(R.string.common_close).performClick()
            rule.waitUntil(10_000) { editor.state.grant == null && !editor.state.removing }
            check(editor.state.handoff == BackupHandoffResult.Uncertain)
            send("CLOSED")
        } finally { rule.runOnUiThread { editor.close() } }
    }
}
