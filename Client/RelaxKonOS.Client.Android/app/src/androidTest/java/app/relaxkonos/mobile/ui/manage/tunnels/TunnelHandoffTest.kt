package app.relaxkonos.mobile.ui.manage.tunnels

import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.Lifecycle
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import org.junit.Rule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.util.UUID
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class TunnelHandoffTest {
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

    private fun confirmDeletion(message: Int, target: String) {
        val delete = button(R.string.common_delete) and isEnabled()
        fun open() {
            awaitOne(delete).performScrollTo().performClick()
            rule.onNodeWithText(target).assertIsDisplayed()
            rule.onNodeWithText(text(message)).assertExists()
        }
        open()
        rule.onNode(button(R.string.common_cancel)).performClick()
        rule.onNodeWithText(target).assertDoesNotExist()
        open()
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.waitForIdle()
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.onNodeWithText(target).assertDoesNotExist()
        open()
        rule.onNode(button(R.string.tunnels_confirm)).performClick()
    }

    @Test fun takeControlAndUpdateDesktopProfile() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("tunnelHandoffPort"))
        val port = requireNotNull(args.getString("tunnelHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "tunnel-handoff")
        val (secret, id) = input.readLines()
        check(input.delete())
        val session = app.container.session
        val tunnels = app.container.tunnels
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            val status = (tunnels.frps(owner) as ApiResult.Success).value
            check(status.tokenConfigured && status.dashboardPasswordConfigured)
            check(status.token == null && status.dashboardPassword == null)
            val editing = (tunnels.frpsEditing(owner, status.revision) as ApiResult.Success).value
            try {
                check(editing.token?.size == 32 && editing.configuration.dashboardPassword?.length == 48)
            } finally { editing.token?.fill('\u0000') }
            val profile = (tunnels.facts(owner) as ApiResult.Success).value.profiles.single()
            check(profile.id == id && profile.port == 18085 && profile.revision == 2L)
            check(profile.token == null && profile.tokenConfigured)
            val token = (tunnels.tokenForEditing(owner, profile) as ApiResult.Success).value
            check(token.matches(Regex("[0-9a-f]{32}")))
            val request = TunnelProfileRequest(profile.name, profile.host, 18084, profile.auth, profile.tls,
                profile.runtimeMode, profile.externalPath, profile.revision)
            check(tunnels.saveProfile(owner, id, request) is ApiResult.Success)
            val updated = (tunnels.facts(owner) as ApiResult.Success).value.profiles.single()
            check(updated.id == id && updated.port == 18084 && updated.revision == 3L && updated.token == null)
            check(tunnels.tokenForEditing(owner, profile) is ApiResult.Problem)
            val next = UUID.randomUUID().toString()
            check(tunnels.setToken(owner, updated, next) is ApiResult.Success)
            val conflict = tunnels.setToken(owner, updated, UUID.randomUUID().toString()) as ApiResult.Problem
            check(conflict.status == 409 && conflict.code == "tunnel.revision_conflict")
            check(tunnels.tokenForEditing(owner, updated) is ApiResult.Problem)
            val rotated = (tunnels.facts(owner) as ApiResult.Success).value.profiles.single()
            check(rotated.revision == 4L && rotated.token == null)
            check((tunnels.tokenForEditing(owner, rotated) as ApiResult.Success).value == next)
            val draft = (tunnels.facts(owner) as ApiResult.Success).value.definitions.single()
            check(draft.profileId == id && draft.name == "android" && draft.revision == 1L)
            val temporary = (tunnels.saveProfile(owner, null, request.copy(name = "android-profile",
                port = 18089, expectedRevision = null)) as ApiResult.Success).value
            check(tunnels.setToken(owner, temporary, UUID.randomUUID().toString()) is ApiResult.Success)
            val selected = (tunnels.facts(owner) as ApiResult.Success).value.profiles.single { it.id == temporary.id }
            check(selected.tokenConfigured && selected.revision == 2L)

            rule.setContent {
                CompositionLocalProvider(LocalAppContainer provides app.container) {
                    MaterialTheme { TunnelsScreen(onBack = {}) }
                }
            }
            awaitOne(button(R.string.workspace_tunnels)).performClick()
            selectProfile(updated.name)
            rule.onNode(button(R.string.common_delete) and isNotEnabled()).assertExists()
            confirmDeletion(R.string.tunnels_definition_delete_confirm, "${draft.name} · ${draft.id} · r${draft.revision}")
            awaitOne(hasText(text(R.string.tunnels_definitions_empty)))
            check((tunnels.facts(owner) as ApiResult.Success).value.definitions.isEmpty())
            check((tunnels.tokenForEditing(owner, rotated) as ApiResult.Success).value == next)
            val back = button(R.string.common_back)
            if (rule.onAllNodes(back).fetchSemanticsNodes().isNotEmpty()) {
                rule.onNode(back).performScrollTo().performClick()
            }
            selectProfile(selected.name)
            confirmDeletion(R.string.tunnels_profile_delete_confirm, "${selected.name} · ${selected.id} · r${selected.revision}")
            awaitOne(hasText(updated.name) and hasClickAction() and isEnabled())
            rule.onNodeWithText(selected.name).assertDoesNotExist()
            rule.onNodeWithText(text(R.string.tunnels_missing)).assertDoesNotExist()
            check((tunnels.tokenForEditing(owner, rotated) as ApiResult.Success).value == next)
            check((tunnels.facts(owner) as ApiResult.Success).value.profiles.single().id == id)
            check(tunnels.pending(owner).isEmpty())
        }
    }
}
