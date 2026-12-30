package app.relaxkonos.mobile.ui.manage.deployments

import android.net.LocalServerSocket
import android.net.LocalSocket
import java.util.UUID
import java.time.Instant
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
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

/** Dedicated test packages only. Raw codes and credentials never enter instrumentation arguments or results. */
class CatalogHandoffReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private fun action(id: Int) = rule.onNode(hasClickAction() and hasText(rule.activity.getString(id)))

    @After fun close() { rule.runOnUiThread { scope.cancel() } }

    @Test fun linuxSystem() {
        val name = InstrumentationRegistry.getArguments().getString("deploymentPipe")
        org.junit.Assume.assumeTrue(name != null)
        require(name != null && name.matches(Regex("rk-(deployment|volume)-[a-f0-9]{32}")))
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tablet = InstrumentationRegistry.getArguments().getString("tabletReview")
        require(if (tablet == null) app.packageName == "app.relaxkonos.mobile.statelesscheck"
                else tablet == "true" && android.os.Build.MODEL == "SM-X510" &&
                    app.packageName == "app.relaxkonos.mobile.statelesscheck.tablet")
        val socket = LocalServerSocket(name)
        try {
            socket.accept().use { client ->
                require(client.peerCredentials.uid in setOf(0, 2000))
                client.soTimeout = 110_000
                exercise(app, client, name, tablet != null)
            }
        } finally { socket.close() }
    }

    private fun exercise(app: RelaxKonApplication, client: LocalSocket, name: String, tablet: Boolean) {
        val input = client.inputStream.bufferedReader()
        val output = client.outputStream.bufferedWriter()
        fun send(line: String) { output.write(line); output.newLine(); output.flush() }
        send(name)
        val host = input.readLine().split(' ')
        require(host.size == (if (tablet) 5 else 4) && host[0].toInt() in 1024..65535 && host[1] == "rktest" &&
            host.last().matches(Regex("[A-Za-z0-9_-]{43}")))
        if (tablet) require(host[2].matches(Regex("[A-F0-9]{64}")))
        val applicationId = UUID.fromString(host[host.size - 2]).toString()
        val session = app.container.session
        val logged = runBlocking {
            val url = if (tablet) "https://127.0.0.1:" + host[0] else "http://10.0.2.2:" + host[0]
            if (tablet) {
                check(app.container.gateway.hostOperatingSystem(url) is ApiResult.Transport)
                val tls = requireNotNull(ServerCertificateTrust.review(url))
                check(tls.fingerprint == host[2] && tls.previous == null && tls.tunnelBinding == null)
                ServerCertificateTrust.trust(tls)
            }
            session.login(ServerConnectionIdentityRules.direct(url), host[1], host.last().toCharArray()) {}
        }
        check(logged is ApiResult.Success)
        val owner = session.state.value as SessionState.Active
        check(owner.controller)
        send("LOGIN")
        lateinit var browser: DeploymentBrowser
        rule.runOnUiThread {
            browser = DeploymentBrowser(app.container.deployments, session, scope)
            if (!name.startsWith("rk-volume-")) browser.select(applicationId)
        }
        if (name.startsWith("rk-volume-")) {
            rule.waitUntil(15_000) { browser.state.value.applications is ApiResult.Success }
            check((browser.state.value.applications as ApiResult.Success).value.isEmpty())
            rule.setContent { MaterialTheme { RetainedVolumeAction(browser, owner, true) } }
            fun waitFor(id: Int) {
                rule.waitUntil(15_000) {
                    rule.onAllNodesWithText(rule.activity.getString(id)).fetchSemanticsNodes().isNotEmpty()
                }
            }
            val original = (runBlocking { browser.retainedVolumes(owner) } as ApiResult.Success).value.single()
            val compact = applicationId.replace("-", "")
            check(original.applicationId == applicationId && original.key == "content" && original.lastAttempt == null)
            check(original.name == "relaxkonos-ad-" + compact.take(12) + "-content" ||
                original.name == "relaxkonos-ca-${compact}_content")
            fun preview() {
                action(R.string.volume_title).performClick()
                waitFor(R.string.volume_review)
                rule.onNodeWithText(applicationId).assertExists()
                action(R.string.volume_review).performScrollTo().performClick()
                waitFor(R.string.volume_delete)
                rule.onNodeWithText(applicationId, substring = true).assertExists()
                rule.onNodeWithText(original.name, substring = true).assertExists()
            }
            preview()
            send("INVENTORY")
            rule.activityRule.scenario.moveToState(Lifecycle.State.CREATED)
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            action(R.string.volume_delete).assertDoesNotExist()
            preview()
            send("CANCELLED")
            action(R.string.volume_delete).performClick()
            waitFor(R.string.volume_done)
            action(R.string.common_close).performClick()
            action(R.string.volume_title).performClick()
            waitFor(R.string.volume_done)
            action(R.string.volume_review).assertDoesNotExist()
            val row = (runBlocking { browser.retainedVolumes(owner) } as ApiResult.Success).value.single()
            val receipt = requireNotNull(row.lastAttempt)
            check(row.applicationId == applicationId && receipt.outcome == VolumeOutcome.Removed)
            rule.onNodeWithText(receipt.plan).assertExists()
            send(receipt.plan)
            return
        }
        rule.waitUntil(15_000) { browser.state.value.detail is ApiResult.Success }
        val snapshot = (browser.state.value.detail as ApiResult.Success).value
        check(snapshot.application.id == applicationId && snapshot.application.desiredState == "retained")
        val revision = snapshot.revisions.single { it.isCurrent }.id
        val editor = CatalogUninstall(browser, owner, applicationId, revision, scope)
        rule.setContent { MaterialTheme { Column { CatalogUninstallAction(editor, true) } } }
        send("INVENTORY")
        fun open(): CatalogUninstallGrant {
            action(R.string.catalog_grant).performClick()
            rule.waitUntil(12_000) { editor.review != null }
            check(editor.review?.applicationId == applicationId && editor.review?.revisionId == revision)
            rule.onNodeWithText(applicationId, substring = true).assertExists()
            action(R.string.backup_uninstall_issue).performClick()
            rule.waitUntil(12_000) { editor.grant != null }
            return requireNotNull(editor.grant).also { check(it.applicationId == applicationId) }
        }

        val previous = open()
        rule.activityRule.scenario.moveToState(Lifecycle.State.CREATED)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.waitUntil(12_000) { editor.message == R.string.backup_uninstall_revoked && editor.grant == null }
        send("REVOKED")
        var paused = false
        val activity = rule.activity
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) paused = true
        }
        rule.runOnUiThread { activity.lifecycle.addObserver(observer) }
        val issued = open()
        check(issued.planId != previous.planId && issued.authorizationId != previous.authorizationId)
        action(R.string.backup_uninstall_show).performScrollTo().performClick()
        action(R.string.backup_uninstall_hide).assertExists()
        check(editor.grant === issued)
        send(issued.planId + " " + issued.authorizationId)
        check(input.readLine() == "REMOVED")
        // The driver exposes only frame numbers. Keep these on separate lines to
        // distinguish a foreground interruption, expiry and a changed owner/revision.
        rule.runOnIdle {
            activity.lifecycle.removeObserver(observer)
            check(!paused)
            check(activity.lifecycle.currentState == Lifecycle.State.RESUMED)
            check(Instant.parse(issued.expiresAt).isAfter(Instant.now()))
            check(session.state.value === owner)
            val state = browser.state.value
            check(state.owner === owner)
            check(state.selectedId == applicationId)
            check(!state.submitting && !state.controlBlocked && state.pendingRemoval == null)
            check(!state.detailLoading && (state.detail as? ApiResult.Success)?.value === snapshot)
            check(editor.grant === issued)
        }
        action(R.string.backup_uninstall_hide).assertExists()
        action(R.string.common_close).performClick()
        rule.waitUntil(12_000) { editor.grant == null && !editor.busy }
        check(editor.message == R.string.backup_uninstall_uncertain)
        send("CLOSED")
    }
}
