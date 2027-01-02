package app.relaxkonos.mobile.ui.manage.docker

import androidx.activity.ComponentActivity
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.AuthTokens
import app.relaxkonos.mobile.core.net.DockerInventory
import app.relaxkonos.mobile.core.net.DockerImageArchive
import app.relaxkonos.mobile.core.net.DockerResourceAction
import app.relaxkonos.mobile.core.net.DockerResourceChange
import app.relaxkonos.mobile.core.net.exportedImageFixture
import app.relaxkonos.mobile.core.net.LoginSession
import app.relaxkonos.mobile.core.net.RelaxKonGateway
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.core.net.ServerDescriptor
import app.relaxkonos.mobile.data.DockerRepository
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DockerEngineAction
import app.relaxkonos.mobile.core.net.ServerCertificateTrust
import java.io.File
import java.net.URL
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLHandshakeException
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test

/** Opt in with linux_system_authenticated.py --docker-tablet against a dedicated LinuxSystem. */
class DockerInventoryHandoffTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    private var temporaryOrigin: String? = null

    @org.junit.After fun removeTemporaryPin() {
        val origin = temporaryOrigin ?: return
        val app = InstrumentationRegistry.getInstrumentation().targetContext
        check(app.getSharedPreferences("server-certificate-pins", 0).edit().remove(origin).commit())
    }

    @Test fun inventoryAndReviewAfterTakeover() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("dockerTabletEndpoint"))
        val app = rule.activity.application as RelaxKonApplication
        check(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val address = requireNotNull(args.getString("dockerTabletEndpoint"))
        val pin = requireNotNull(args.getString("dockerTabletPin"))
        val expected = requireNotNull(args.getString("dockerTabletCounts")).split(',').map { it.toInt() }
        val url = URL(address)
        check(url.protocol == "https" && url.port in 1024..65535 && pin.matches(Regex("[0-9a-f]{64}")))
        val input = File(app.filesDir, "docker-handoff")
        val ticket = try { input.readText().trim() } finally { check(input.delete()) }
        check(ticket.matches(Regex("[0-9a-f]{64}")))
        // Trigger certificate review before attaching any credential.
        val probe = url.openConnection() as HttpsURLConnection
        try {
            probe.connectTimeout = 6000
            probe.readTimeout = 6000
            ServerCertificateTrust.configure(probe)
            probe.connect()
            error("Expected a fresh self-signed certificate")
        } catch (_: SSLHandshakeException) {
            val review = checkNotNull(ServerCertificateTrust.review(address))
            check(review.previous == null && review.fingerprint.equals(pin, ignoreCase = true))
            temporaryOrigin = review.origin
            ServerCertificateTrust.trust(review)
        } finally { probe.disconnect() }

        val gateway = app.container.gateway
        fun observe() = runBlocking {
            val response = gateway.dockerInventory(address, ticket)
            check(response is ApiResult.Success) { "Inventory failed: ${response.javaClass.simpleName}" }
            val result = response.value
            check(result.resourceCoverage == "complete" && result.projectCoverage == "complete")
            val counts = listOf("container", "image", "network", "volume").map { kind ->
                result.resources.values.count { it.kind == kind }
            }
            check(counts == expected) { "CLI counts differ" }
            response
        }
        val initial = observe()
        val project = args.getString("dockerTabletProject")
        val screen = mutableStateOf(initial)
        val selected = mutableStateOf<DockerInventory.Project?>(null)
        // Authentication is performed on the installed host. Only this login response is local.
        val session = AuthSession(object : RelaxKonGateway by gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) =
                ApiResult.Success(LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.DOCKER), true),
                    AuthTokens(ticket, "unused", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111", controller = true))
        })
        runBlocking { session.login(ServerConnectionIdentityRules.direct(address), "review", charArrayOf()) {} }
        val owner = session.state.value as SessionState.Active
        val repository = DockerRepository(gateway, session, app.container.operationIndex, app.container.dockerMutationGate)
        rule.setContent {
            MaterialTheme {
                LazyColumn(Modifier.testTag("inventory")) {
                    dockerInventory(screen.value, if (project != null && screen.value === initial) ({ selected.value = it }) else null)
                }
                selected.value?.let { row ->
                    ComposeSourceDialog(row, { repository.reviewSource(owner, requireNotNull(row.sourceTarget), it) },
                        { selected.value = null })
                }
            }
        }
        val list = rule.onNodeWithTag("inventory")
        if (project != null) {
            require(project.matches(Regex("rktablet[0-9a-f]{24}")))
            val open = hasText(app.getString(R.string.docker_source_open, project))
            list.performScrollToNode(open)
            rule.onNode(open).performClick()
            rule.onNode(hasText(app.getString(R.string.docker_source_root)) and hasSetTextAction())
                .performTextReplacement("/var/tmp/$project")
            fun preview(label: String) {
                rule.onNodeWithText(app.getString(R.string.docker_preview)).performClick()
                rule.waitUntil(20_000) {
                    rule.onAllNodesWithText(label).fetchSemanticsNodes().isNotEmpty()
                }
                rule.onNodeWithText(label).assertIsDisplayed()
            }
            preview(app.getString(R.string.docker_source_stale))
            preview(app.getString(R.string.docker_source_replace, "cache"))
            rule.onNodeWithText(app.getString(R.string.docker_source_counts, 1, 0, 0)).performScrollTo().assertIsDisplayed()
            rule.onNode(hasText(app.getString(R.string.docker_source_files)) and hasSetTextAction())
                .performScrollTo().performTextReplacement("../compose.yaml")
            rule.onNodeWithText(app.getString(R.string.docker_source_replace, "cache")).assertDoesNotExist()
            rule.onNodeWithText(app.getString(R.string.docker_preview)).assertIsNotEnabled()
            rule.onNodeWithText(app.getString(R.string.common_close)).performClick()
            rule.waitForIdle()
        }
        val archive = if (args.getString("dockerTabletArchive") == "true") {
            val fixture = DockerImageArchive.read(exportedImageFixture().inputStream())
            val request = DockerResourceChange(DockerResourceAction.ImportImage, archive = fixture)
            val result = runBlocking { gateway.dockerImportReview(address, ticket, request) }
            check(result is ApiResult.Success && result.value.matches(request)) { "Archive review failed" }
            val missing = runBlocking { gateway.dockerExport(address, ticket, fixture.imageId) }
            check(missing is ApiResult.Problem && missing.status == 404) { "Review loaded an image" }
            request
        } else null
        val action = DockerEngineAction.Restart
        val accepted = runBlocking { gateway.dockerEngineReview(address, ticket, action) }
        check(accepted is ApiResult.Success && accepted.value.action == action && accepted.value.current()) {
            "Controller review failed"
        }
        val after = observe()
        check(initial.value.resources.values.groupingBy { it }.eachCount() ==
            after.value.resources.values.groupingBy { it }.eachCount()) { "Resources changed during handover" }
        rule.runOnIdle { screen.value = after }
        for (title in listOf(R.string.docker_containers, R.string.docker_images, R.string.docker_networks,
            R.string.docker_volumes, R.string.docker_inventory_projects)) {
            val label = app.getString(title)
            list.performScrollToNode(hasText(label))
            rule.onNodeWithText(label).assertIsDisplayed()
        }
        for (resource in after.value.resources.values) {
            val name = hasText(resource.name, substring = true)
            list.performScrollToNode(name)
            check(rule.onAllNodes(name).fetchSemanticsNodes().isNotEmpty())
        }
        if (archive != null) {
            val refused = runBlocking { gateway.dockerImportReview(address, ticket, archive) }
            check(refused is ApiResult.Problem && refused.status == 403) { "Lost controller may review an import" }
            val deniedExport = runBlocking { gateway.dockerExport(address, ticket, requireNotNull(archive.archive).imageId) }
            check(deniedExport is ApiResult.Problem && deniedExport.status == 403) { "Lost controller may export" }
        }
        val denied = runBlocking { gateway.dockerEngineReview(address, ticket, action) }
        check(denied is ApiResult.Problem && denied.status == 403) { "Observer review was not denied" }
        val revoked = runBlocking { gateway.dockerInventory(address, ticket) }
        // Logout expires the workspace session while the signed access token is still current.
        check(revoked is ApiResult.Problem && revoked.status == 401) { "Logged-out session remained usable" }
    }
}
