package app.relaxkonos.mobile.ui.manage.docker

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import app.relaxkonos.mobile.R
import org.junit.Rule
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class DockerResolutionLiveTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun reviewUnconfirmedRenameOnOriginalDevice() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("dockerResolutionPort"))
        val port = requireNotNull(args.getString("dockerResolutionPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "docker-resolution")
        val (secret, id) = input.readLines()
        check(input.delete())
        val session = app.container.session
        val resources = app.container.dockerResources
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        val operation = runBlocking {
            val facts = (resources.facts(owner) as ApiResult.Success).value
            val container = requireNotNull(facts.containers).single { it.names == "android-before" }
            val target = (resources.target(owner, DockerResourceKind.Containers, container.id) as ApiResult.Success).value
            val change = DockerResourceChange(DockerResourceAction.RenameContainer, container.id, "android-after")
            val proof = (resources.review(owner, target, change) as ApiResult.Success).value
            check(proof.operationId != id)
            resources.change(owner, facts, target, change.copy(review = proof))
            check(resources.pending(owner).single().markerId == proof.operationId)
            val row = DockerResolutionTarget("container", proof.operationId)
            kotlinx.coroutines.withTimeout(40000) {
                while (true) {
                    val readback = resources.reviewResolution(owner, row)
                    if (readback is ApiResult.Success && readback.value.effect == "diverged" &&
                        readback.value.observedName == "android-external") break
                    kotlinx.coroutines.delay(400)
                }
            }
            proof.operationId
        }
        val model = DockerResourceViewModel(session, resources, app.container.dockerMutationGate)
        rule.setContent {
            MaterialTheme { DockerResourceContent(model, owner, {}, {}, {}, {}) }
        }
        fun tap(label: Int) {
            val value = app.getString(label)
            rule.waitUntil(15000) { rule.onAllNodesWithText(value).fetchSemanticsNodes().isNotEmpty() }
            rule.onNodeWithText(value).performScrollTo().performClick()
        }
        rule.waitUntil(15000) { !model.state.busy && model.state.pending.size == 1 }
        tap(R.string.docker_resolution_find)
        tap(R.string.docker_resolution_review)
        rule.waitUntil(15000) { model.state.resolution != null }
        rule.onNodeWithText(app.getString(R.string.docker_resolution_diverged)).assertExists()
        rule.onNode(hasAnyAncestor(isDialog()) and hasText("android-external", substring = true) and
            hasText(operation, substring = true)).assertExists()
        rule.onNodeWithText(app.getString(R.string.docker_resolution_accept)).performClick()
        rule.waitUntil(15000) { !model.state.busy && model.state.accepted == operation }
        check(model.state.pending.isEmpty() && model.state.unresolved?.isEmpty() == true)
        check(model.state.facts?.containers?.any { it.names == "android-external" } == true)
        tap(R.string.docker_volumes)
        rule.waitUntil(15000) {
            !model.state.busy && model.state.facts?.volumes?.any { it.name == "rk-shared" && it.driver == "rkfixture" } == true
        }
        rule.onNodeWithText("rk-shared").performScrollTo().performClick()
        tap(R.string.docker_resources_delete_volume)
        rule.waitUntil(15000) { model.confirmation?.change?.review != null }
        rule.onNodeWithText(app.getString(R.string.docker_volume_plugin_warning)).assertExists()
        rule.onNode(hasAnyAncestor(isDialog()) and hasClickAction() and
            hasText(app.getString(R.string.docker_resources_delete_volume))).performClick()
        rule.waitUntil(15000) { !model.state.busy && model.state.facts?.volumes?.isEmpty() == true }
        File(app.filesDir, "docker-resolution-result").writeText(operation)
    }
}
