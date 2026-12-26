package app.relaxkonos.mobile.testing

import android.app.UiAutomation
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import android.os.SystemClock
import android.view.accessibility.AccessibilityNodeInfo
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultLauncher
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.CompositionLocalProvider
import androidx.core.app.ActivityOptionsCompat
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.BackupRecoveryRepository
import app.relaxkonos.mobile.data.BackupRecoveryRequestJournal
import app.relaxkonos.mobile.data.FileBackupRecoveryRequestStorage
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.manage.deployments.DescriptorTransfer
import java.util.UUID
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

/** Opt-in physical-device check. Only synthetic data and a local DocumentsUI Downloads folder. */
class DescriptorPickerReviewTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val instrumentation get() = InstrumentationRegistry.getInstrumentation()
    private val automation: UiAutomation get() = instrumentation.uiAutomation

    // Dispatch the real contracts through the Activity. Pin the starting folder
    // and retain the returned create URI only to clean up our exact test bytes.
    private inner class LocalPicker(val activity: ComponentActivity) : ActivityResultRegistryOwner {
        @Volatile var created: Uri? = null
        override val activityResultRegistry = object : ActivityResultRegistry() {
            override fun <I, O> onLaunch(requestCode: Int, contract: ActivityResultContract<I, O>,
                input: I, options: ActivityOptionsCompat?) {
                val intent = contract.createIntent(activity, input)
                check(intent.action == Intent.ACTION_OPEN_DOCUMENT || intent.action == Intent.ACTION_CREATE_DOCUMENT)
                intent.putExtra(DocumentsContract.EXTRA_INITIAL_URI,
                    DocumentsContract.buildDocumentUri("com.android.externalstorage.documents", "primary:Download"))
                lateinit var launcher: ActivityResultLauncher<Intent>
                launcher = activity.activityResultRegistry.register(UUID.randomUUID().toString(),
                    ActivityResultContracts.StartActivityForResult()) { result ->
                    launcher.unregister()
                    if (intent.action == Intent.ACTION_CREATE_DOCUMENT) created = result.data?.data
                    dispatchResult(requestCode, result.resultCode, result.data)
                }
                launcher.launch(intent, options)
            }
        }

        fun clean(bytes: ByteArray) {
            val uri = created ?: return
            require(uri.authority in setOf("com.android.externalstorage.documents", "com.android.providers.downloads.documents"))
            val resolver = activity.contentResolver
            val data = requireNotNull(resolver.openInputStream(uri)).use { stream ->
                app.relaxkonos.mobile.ui.manage.deployments.readDescriptorFile(stream).bytes()
            }
            assertArrayEquals(bytes, data)
            assertTrue(DocumentsContract.deleteDocument(resolver, uri))
        }
    }

    private fun picker(block: (AccessibilityNodeInfo) -> Boolean) {
        val until = SystemClock.elapsedRealtime() + 12_000
        while (SystemClock.elapsedRealtime() < until) {
            val root = automation.rootInActiveWindow
            if (root?.packageName?.toString() in setOf("com.android.documentsui", "com.google.android.documentsui")
                && root != null && block(root)) return
            SystemClock.sleep(200)
        }
        fail("Expected system picker control was unavailable")
    }

    private fun click(node: AccessibilityNodeInfo?): Boolean {
        var current = node
        while (current != null) {
            if (current.isClickable && current.isEnabled && current.isVisibleToUser)
                return current.performAction(AccessibilityNodeInfo.ACTION_CLICK)
            current = current.parent
        }
        return false
    }

    @Test fun localDocumentRoundTripRequiresConfirmation() {
        val args = InstrumentationRegistry.getArguments()
        val id = UUID.fromString(requireNotNull(args.getString("reviewId"))).toString()
        require(instrumentation.targetContext.packageName == "app.relaxkonos.mobile.statelesscheck")
        val fileName = "$id.rkdeploy"
        val bytes = """{"Manifest":{"Domain":"application-deployments.descriptor.$id","BundleId":"${UUID.randomUUID()}","SchemaVersion":1},"Fixture":true}""".encodeToByteArray()
        val container = (rule.activity.application as RelaxKonApplication).container
        val restores = AtomicInteger()
        val refreshes = AtomicInteger()
        val gateway = object : RelaxKonGateway by container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS), true),
                    AuthTokens("test-access", "test-refresh", null, null), workspaceId = UUID.randomUUID().toString()))
            override suspend fun exportDeploymentDescriptor(serverUrl: String, accessToken: String, id: String) =
                ApiResult.Success(DeploymentDescriptor.read(bytes))
            override suspend fun restoreDeploymentDescriptor(serverUrl: String, accessToken: String, file: DeploymentDescriptor): ApiResult<DeploymentApplication> {
                assertEquals(id, file.applicationId)
                assertArrayEquals(bytes, file.bytes())
                restores.incrementAndGet()
                return ApiResult.Success(DeploymentApplication(id, "fixture", "image", "web", "stopped", "stopped", "http",
                    1, "fixture", 8080, 9080, "127.0.0.1", "Site01", "fixture.invalid", null, null, null,
                    "/ready", DeploymentLimits(1.0, 16777216, 512), emptyList(), emptyList(), "2026-10-01T00:00:00Z"))
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        val repository = BackupRecoveryRepository(gateway, session, container.operationIndex,
            BackupRecoveryRequestJournal(FileBackupRecoveryRequestStorage(instrumentation.targetContext.noBackupFilesDir)))
        val local = LocalPicker(rule.activity)
        rule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides local) {
                MaterialTheme {
                    Column {
                        DescriptorTransfer(owner, true, exportId = id, repository = repository)
                        DescriptorTransfer(owner, true, refresh = { refreshes.incrementAndGet() }, repository = repository)
                    }
                }
            }
        }
        try {
            exercise(fileName, restores, refreshes)
            assertNotNull(local.created)
        } finally {
            local.clean(bytes)
        }
    }

    private fun exercise(fileName: String, restores: AtomicInteger, refreshes: AtomicInteger) {
        fun label(key: Int) = instrumentation.targetContext.getString(key)
        rule.onNodeWithText(label(R.string.descriptor_export)).performClick()
        picker { root ->
            if (root.findAccessibilityNodeInfosByText(fileName).none { it.text?.toString() == fileName }) return@picker false
            if (listOf("Download", "Downloads", "下载", "下载内容", "ダウンロード").none { title ->
                    root.findAccessibilityNodeInfosByText(title).any { it.text?.toString() == title && it.isVisibleToUser }
                }) return@picker false
            val save = listOf("保存", "Save", "SAVE").firstNotNullOfOrNull { name ->
                root.findAccessibilityNodeInfosByText(name).firstOrNull { it.text?.toString() == name && it.isVisibleToUser }
            }
            click(save)
        }
        val restore = hasText(label(R.string.descriptor_restore)) and hasClickAction()
        rule.waitUntil(12_000) { rule.onAllNodes(restore and isEnabled()).fetchSemanticsNodes().size == 1 &&
            automation.rootInActiveWindow?.packageName == instrumentation.targetContext.packageName }
        rule.waitUntil(8_000) { rule.onAllNodes(hasText(label(R.string.descriptor_export)) and isEnabled()).fetchSemanticsNodes().isNotEmpty() }
        rule.onNode(restore).performClick()
        picker { root -> click(root.findAccessibilityNodeInfosByText(fileName).firstOrNull { it.text?.toString() == fileName }) }
        val confirm = restore and hasAnyAncestor(isDialog())
        rule.waitUntil(10_000) { rule.onAllNodes(confirm).fetchSemanticsNodes().size == 1 }
        assertEquals(0, restores.get())
        rule.onNode(confirm).performClick()
        rule.waitUntil(5_000) { refreshes.get() == 1 }
        assertEquals(1, restores.get())
    }
}
