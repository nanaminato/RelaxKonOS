package app.relaxkonos.mobile.ui.manage.websites

import androidx.activity.ComponentActivity
import androidx.test.platform.app.InstrumentationRegistry
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.time.Instant
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

private class PortFixture(val app: RelaxKonApplication, val finalOutcome: String = "verified") {
    val folder = File(app.cacheDir, "nginx-" + UUID.randomUUID())
    init { check(folder.mkdir()) }
    val originalWorkspace = "11111111-1111-1111-1111-111111111111"
    var workspace = originalWorkspace
    var authorized = true
    val instance = "ni_" + "a".repeat(64)
    val target = NginxFieldTarget("b".repeat(64), "ns_" + "c".repeat(64), "nf_" + "d".repeat(64),
        NginxField.ListenPort, "127.0.0.1:18084")
    val submitted = CopyOnWriteArrayList<String>()
    val queries = CopyOnWriteArrayList<String>()
    val grants = CopyOnWriteArrayList<Pair<String,String>>()
    val gateway = object : RelaxKonGateway by app.container.gateway {
        override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
            LoginSession(identifier, "review", ServerDescriptor("linux", setOf(ServerCapabilities.WEB_SERVER), authorized),
                AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = workspace))
        override suspend fun hostOperatingSystem(serverUrl: String) = ApiResult.Success(HostOperatingSystemKind.Linux)
        override suspend fun nativeNginx(serverUrl: String, accessToken: String) =
            ApiResult.Success(NginxObservation("complete", listOf(NginxInstance(instance, "running"))))
        override suspend fun nativeNginxSites(serverUrl: String, accessToken: String, ref: String) =
            ApiResult.Success(NginxObservation("complete", listOf(NginxSite(listOf("test.invalid"),
                listOf(target.before), finalOutcome != "verified", listOf(target)))))
        override suspend fun previewNativeField(serverUrl: String, accessToken: String, intent: NginxFieldIntent): ApiResult<NginxFieldReview> {
            check(intent == NginxFieldIntent(instance, target, "18085"))
            return ApiResult.Success(NginxFieldReview(intent, "nr_" + "e".repeat(80), Instant.now().plusSeconds(180), true, 3, 3))
        }
        override suspend fun requestElevation(serverUrl: String, accessToken: String, capability: String,
            target: String, password: CharArray?, administratorUsername: String?) : ApiResult<ElevationGrant> {
            grants += capability to target
            return ApiResult.Success(ElevationGrant(true, null))
        }
        override suspend fun applyNativeField(serverUrl: String, accessToken: String, review: NginxFieldReview, id: String): ApiResult<NginxFieldReceipt> {
            check(review.intent == NginxFieldIntent(instance, target, "18085"))
            submitted += id
            return ApiResult.Transport(null)
        }
        override suspend fun nativeFieldReceipt(serverUrl: String, accessToken: String, id: String): ApiResult<NginxFieldReceipt> {
            queries += id
            return if (queries.size == 1) ApiResult.Transport(null) else ApiResult.Success(NginxFieldReceipt(id, finalOutcome))
        }
    }
    val session = AuthSession(gateway)
    suspend fun login(user: String = "review", host: String = "nginx-review.invalid"): SessionState.Active {
        session.clearSession()
        session.login(ServerConnectionIdentityRules.direct("https://$host"), user, "test".toCharArray()) {}
        return session.state.value as SessionState.Active
    }
    fun changes() = NativeNginxRepository(gateway, session, elevation, folder)
    val index = OperationIndex(object : OperationIndexStorage {
        override fun read(): ByteArray? = null
        override fun write(bytes: ByteArray) = Unit
    })
    val elevation = ElevationRepository(gateway, session, app.container.vault, UsageMemoryStore(InMemoryUsageMemoryStorage()))
    val repository = WebServerRepository(gateway, session, elevation, index, WebServerRequestJournal(object : InstallationRequestStorage {
        override fun read(): ByteArray? = null
        override fun write(bytes: ByteArray) = Unit
    }))
}

class NativeNginxRecoveryTest {
    @Test fun encryptedReceiptRequiresSameServiceAccountWorkspaceAndPermission() = runBlocking {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        with(PortFixture(app)) {
            val first = login()
            val repo = changes()
            val draft = NginxFieldIntent(instance, target, "18085")
            val review = (repo.preview(first, draft) as ApiResult.Success).value
            val answer = ElevationAnswerProvider { _, _, _ -> null }
            assertTrue(repo.confirm(first, review, answer) is ApiResult.Transport)
            val id = submitted.single()
            val encrypted = folder.listFiles()!!.single()
            val bytes = encrypted.readBytes()
            assertEquals(64, bytes.size)
            assertFalse(bytes.decodeToString().contains(id))
            assertEquals(id, changes().pending(first))
            assertTrue(runCatching { changes().confirm(first, review, answer) }.isFailure)
            assertNull(changes().pending(login(user = "other")))
            assertTrue(runCatching { repo.query(first) }.isFailure)
            assertNull(changes().pending(login(host = "other.invalid")))
            workspace = UUID.randomUUID().toString()
            assertNull(changes().pending(login()))
            workspace = originalWorkspace
            authorized = false
            assertTrue(runCatching { changes().pending(login()) }.isFailure)
            assertArrayEquals(bytes, encrypted.readBytes())
            assertEquals(listOf(id), queries)
            authorized = true
            val owner = login()
            assertEquals(id, changes().pending(owner))
            val receipt = (changes().query(owner) as ApiResult.Success).value
            assertEquals(NginxFieldReceipt(id, "verified"), receipt)
            assertEquals(listOf(id, id), queries)
            assertEquals(listOf(id), submitted)
            assertNull(changes().pending(owner))
            assertTrue(folder.delete())
        }
    }
}

class NativeNginxPortFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun portReviewCancellationAndLostResponse() = exercise("verified", R.string.nginx_native_verified)

    @Test fun httpsCandidateReconciled() = exercise("reconciledCandidate", R.string.nginx_native_reconciled_candidate)

    @Test fun httpsOriginalReconciled() = exercise("reconciledOriginal", R.string.nginx_native_reconciled_original)

    private fun exercise(outcome: String, expected: Int) = with(PortFixture(rule.activity.application as RelaxKonApplication, outcome)) {
        val owner = runBlocking { login() }
        val screen = mutableIntStateOf(0)
        rule.setContent {
            MaterialTheme {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    key(screen.intValue) {
                        val changes = androidx.compose.runtime.remember { changes() }
                        NativeNginxScreen(owner, repository, changes, ElevationAnswerProvider { _, _, _ -> null })
                    }
                }
            }
        }
        fun button(id: Int) = hasText(app.getString(id)) and hasClickAction()
        fun await(matcher: SemanticsMatcher) {
            rule.waitUntil(10_000) { rule.onAllNodes(matcher).fetchSemanticsNodes().size == 1 }
        }
        val edit = hasSetTextAction()
        val preview = button(R.string.nginx_native_review)
        val confirm = button(R.string.nginx_native_confirm)
        val lookup = button(R.string.nginx_native_query)
        await(edit)
        val tls = rule.onNodeWithText(app.getString(R.string.nginx_native_tls))
        if (outcome == "verified") tls.assertDoesNotExist() else tls.assertExists()
        rule.onNodeWithText(app.getString(R.string.nginx_native_name)).assertDoesNotExist()
        rule.onNode(edit).performScrollTo().performTextReplacement("18084")
        rule.onNode(preview).assertIsNotEnabled()
        rule.onNode(edit).performTextReplacement("18085")
        rule.onNode(preview).performScrollTo().performClick()
        await(confirm)
        rule.onNode(hasText(target.before, substring = true) and hasText("127.0.0.1:18085", substring = true)).assertIsDisplayed()
        rule.onNode(button(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertTrue(submitted.isEmpty() && grants.isEmpty()) }
        rule.onNode(preview).performScrollTo().performClick()
        await(confirm)
        rule.onNode(confirm).performClick()
        await(lookup and isEnabled())
        assertEquals(listOf("nginxConfigurationWrite" to instance), grants)
        val id = submitted.single()
        assertEquals(listOf(id), queries)
        val pending = folder.listFiles()!!.single().readBytes()
        assertEquals(64, pending.size)
        assertFalse(pending.decodeToString().contains(id))
        rule.runOnIdle { screen.intValue++ }
        await(lookup and isEnabled())
        rule.onNode(edit).assertDoesNotExist()
        rule.onNode(lookup).performScrollTo().performClick()
        await(hasText(app.getString(expected)))
        await(edit)
        rule.onNode(lookup).assertDoesNotExist()
        if (outcome != "verified") rule.onNodeWithText(app.getString(R.string.nginx_native_verified)).assertDoesNotExist()
        assertEquals(listOf(id, id), queries)
        assertEquals(listOf(id), submitted)
        assertTrue(folder.delete())
    }
}
