package app.relaxkonos.mobile.ui.manage.deployments

import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.Lifecycle
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.time.Instant
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class CatalogRemovalFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    @After fun cleanup() { rule.runOnUiThread { scope.cancel() } }

    @Test fun pauseDropsApprovalAndLostResponseOnlyQueriesOriginalReceipt() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val application = context.applicationContext as RelaxKonApplication
        val app = DeploymentApplication("app-id", "retained-site", "image", "web", "retained", "stopped", "http",
            1, null, 80, null, "127.0.0.1", null, null, null, "site", "1.0", "/", DeploymentLimits(null, null, null),
            emptyList(), emptyList(), "2026-10-01T00:00:00Z",
            currentRevisionId = null, containerId = null)
        val revision = DeploymentRevision("rev", 1, "site", true, "site", "1.0")
        var reviews = 0
        var writes = 0
        var queries = 0
        val gateway = object : RelaxKonGateway by application.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("test", "test", ServerDescriptor("linux", setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS)),
                    AuthTokens("test", "test", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111", controller = true))
            override suspend fun deploymentApplications(serverUrl: String, accessToken: String) =
                ApiResult.Success(if (writes == 0) listOf(app) else emptyList())
            override suspend fun deploymentTemplates(serverUrl: String, accessToken: String) =
                ApiResult.Success(emptyList<DeploymentTemplate>())
            override suspend fun applicationCatalog(serverUrl: String, accessToken: String) =
                ApiResult.Success(emptyList<CatalogTemplate>())
            override suspend fun deploymentSnapshot(serverUrl: String, accessToken: String, applicationId: String) =
                ApiResult.Success(DeploymentSnapshot(app, listOf(revision), emptyList(), null))
            override suspend fun reviewCatalogRemoval(serverUrl: String, accessToken: String, id: String) =
                ApiResult.Success(CatalogRemovalReview(id, revision.id, app.name, "review-${++reviews}", 2, 3, 1,
                    Instant.now().plusSeconds(100).toString(), "hidden-proof"))
            override suspend fun applyCatalogRemoval(serverUrl: String, accessToken: String, review: CatalogRemovalReview): ApiResult<CatalogRemovalReceipt> {
                assertEquals("review-2", review.planId)
                writes++
                return ApiResult.Transport(null)
            }
            override suspend fun catalogRemovalReceipt(serverUrl: String, accessToken: String, id: String, planId: String): ApiResult<CatalogRemovalReceipt> {
                assertEquals("review-2", planId)
                queries++
                return ApiResult.Success(CatalogRemovalReceipt(id, planId))
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://review.invalid"), "test", charArrayOf('p')) {} }
        val owner = session.state.value as SessionState.Active
        lateinit var browser: DeploymentBrowser
        rule.runOnUiThread {
            browser = DeploymentBrowser(DeploymentRepository(gateway, session), session, scope)
            browser.select(app.id)
        }
        rule.waitUntil(5_000) { browser.state.value.detail is ApiResult.Success }
        rule.setContent { MaterialTheme { RetainedRemoval(browser, owner, app, revision.id, true) } }
        val action = hasText(context.getString(R.string.catalog_remove)) and hasClickAction()
        fun open() {
            rule.onNode(action).performClick()
            rule.onNodeWithText(app.name, substring = true).assertIsDisplayed()
            rule.onNodeWithText("hidden-proof", substring = true, useUnmergedTree = true).assertDoesNotExist()
        }
        open()
        // ON_PAUSE must revoke approval even if the activity stays visible.
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.onNodeWithText(app.name, substring = true).assertDoesNotExist()
        assertEquals(0, writes)
        open()
        rule.onNode(action and hasAnyAncestor(isDialog())).performClick()
        rule.waitUntil(5_000) { browser.state.value.removalOutcome == true }
        assertEquals(1, writes)
        assertEquals(1, queries)
        assertNull(browser.state.value.pendingRemoval)
    }
}
