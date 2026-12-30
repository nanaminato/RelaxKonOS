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
        val ids = host[3].split(',').map { UUID.fromString(it).toString() }
        require(ids.size in 1..2 && ids.distinct().size == ids.size)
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
            check(linux || manifests.size == if (ids.size == 2) 3 else 1)
            check(manifests.all { it.applicationId == applicationId && it.state.equals("verified", true) })
            check(ids.all { id -> manifests.count { it.backupId == id } == 1 })
            check(ids.size == 1 || manifests.size == 3)
            send("INVENTORY")
            fun open(): List<BackupUninstallGrant> {
                action(R.string.backup_uninstall).performScrollTo().performClick()
                if (manifests.size > 1) {
                    ids.forEach { id ->
                        rule.onNode(hasText(id) and isToggleable()).assertIsOff().performScrollTo().performClick()
                    }
                    action(R.string.backup_uninstall_review).performClick()
                }
                ids.forEachIndexed { index, id ->
                    rule.waitUntil(10_000) { editor.state.uninstallReview?.backupId == id }
                    check(editor.state.grants.isEmpty())
                    rule.onNodeWithText(id, substring = true).assertExists()
                    action(if (index == ids.lastIndex) R.string.backup_uninstall_issue else
                        R.string.backup_uninstall_next).performClick()
                }
                rule.waitUntil(10_000) { editor.state.grants.size == ids.size }
                return editor.state.grants.also { check(it.map { grant -> grant.backupId } == ids) }
            }
            val previous = open()
            action(R.string.common_close).performClick()
            rule.waitUntil(10_000) { editor.state.handoff == BackupHandoffResult.Revoked }
            send("REVOKED")
            val issued = open()
            check(issued.none { item -> previous.any { it.planId == item.planId || it.authorizationId == item.authorizationId } })
            action(R.string.backup_uninstall_show).performScrollTo().performClick()
            action(R.string.backup_uninstall_hide).assertExists()
            check(editor.state.grants == issued)
            send(issued.joinToString(",") { it.planId } + " " + issued.joinToString(",") { it.authorizationId })
            check(input.readLine() == "REMOVED")
            check(editor.state.grants == issued)
            action(R.string.common_close).performClick()
            rule.waitUntil(10_000) { editor.state.grants.isEmpty() && !editor.state.removing }
            check(editor.state.handoff == BackupHandoffResult.Uncertain)
            send("CLOSED")
        } finally { rule.runOnUiThread { editor.close() } }
    }
}
