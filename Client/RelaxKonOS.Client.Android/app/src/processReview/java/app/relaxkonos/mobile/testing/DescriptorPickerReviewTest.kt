package app.relaxkonos.mobile.testing

import app.relaxkonos.mobile.core.net.subscriptionFixture
import app.relaxkonos.mobile.core.net.guardianFixture
import app.relaxkonos.mobile.core.net.descriptorFixture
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
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.ui.manage.guardian.*
import app.relaxkonos.mobile.ui.manage.proxy.*
import androidx.lifecycle.ViewModelStore
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import org.junit.After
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
    private inner class LocalPicker(val activity: ComponentActivity, val fileName: String) : ActivityResultRegistryOwner {
        @Volatile var created: Uri? = null
        override val activityResultRegistry = object : ActivityResultRegistry() {
            override fun <I, O> onLaunch(requestCode: Int, contract: ActivityResultContract<I, O>,
                input: I, options: ActivityOptionsCompat?) {
                val intent = contract.createIntent(activity, input)
                check(intent.action == Intent.ACTION_OPEN_DOCUMENT || intent.action == Intent.ACTION_CREATE_DOCUMENT)
                if (intent.action == Intent.ACTION_CREATE_DOCUMENT) {
                    val suggested = requireNotNull(intent.getStringExtra(Intent.EXTRA_TITLE))
                    require(suggested.substringAfterLast('.') == fileName.substringAfterLast('.'))
                    intent.putExtra(Intent.EXTRA_TITLE, fileName)
                }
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
                val data = ByteArray(bytes.size)
                java.io.DataInputStream(stream).readFully(data)
                assertEquals(-1, stream.read())
                data
            }
            assertArrayEquals(bytes, data)
            assertTrue(DocumentsContract.deleteDocument(resolver, uri))
        }
    }

    private val exportFailure = java.util.concurrent.atomic.AtomicReference<String?>(null)

    private fun checkExport(result: ApiResult<*>) {
        when (result) {
            is ApiResult.Success -> Unit
            is ApiResult.Problem -> exportFailure.set("HTTP " + result.status)
            is ApiResult.Transport -> exportFailure.set(
                if (result.detail?.startsWith("Malformed ") == true) "invalid export response" else "export unavailable")
        }
    }

    private fun picker(block: (AccessibilityNodeInfo) -> Boolean) {
        val until = SystemClock.elapsedRealtime() + 12_000
        while (SystemClock.elapsedRealtime() < until) {
            exportFailure.get()?.let { fail(it) }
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

    private val id = UUID.randomUUID().toString()
    private val store = ViewModelStore()
    @After fun clear() = rule.activityRule.scenario.finishReviewHost(store)

    @Test fun localDocumentRoundTripRequiresConfirmation() {
        val fileName = "$id.rkdeploy"
        val review = reviewRoute()
        val applicationId = review?.first() ?: id
        val bytes = descriptorFixture(id, UUID.randomUUID().toString()).encodeToByteArray()
        val container = (rule.activity.application as RelaxKonApplication).container
        val restores = AtomicInteger()
        val exported = java.util.concurrent.atomic.AtomicReference(bytes)
        val refreshes = AtomicInteger()
        val gateway = object : RelaxKonGateway by container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS), true),
                    AuthTokens("test-access", "test-refresh", null, null), controller = true, userId = "22222222-2222-2222-2222-222222222222", workspaceId = UUID.randomUUID().toString()))
            override suspend fun exportDeploymentDescriptor(serverUrl: String, accessToken: String, id: String): ApiResult<DeploymentDescriptor> {
                assertEquals(applicationId, id)
                if (review == null) return ApiResult.Success(DeploymentDescriptor.read(bytes))
                val result = container.gateway.exportDeploymentDescriptor(
                    "http://${review[4]}:${review[1]}", "review-${review[3]}", id)
                checkExport(result)
                if (result is ApiResult.Success) exported.set(result.value.bytes())
                return result
            }
            override suspend fun restoreDeploymentDescriptor(serverUrl: String, accessToken: String, file: DeploymentDescriptor): ApiResult<DeploymentApplication> {
                assertEquals(applicationId, file.applicationId)
                assertArrayEquals(exported.get(), file.bytes())
                restores.incrementAndGet()
                if (review != null) return container.gateway.restoreDeploymentDescriptor(
                    "http://${review[4]}:${review[2]}", "review-${review[3]}", file)
                return ApiResult.Success(DeploymentApplication(id, "fixture", "image", "web", "stopped", "stopped", "http",
                    1, "fixture", 8080, 9080, "127.0.0.1", "Site01", "fixture.invalid", null, null, null,
                    "/ready", DeploymentLimits(1.0, 16777216, 512), emptyList(), emptyList(), "2026-10-01T00:00:00Z", null, null))
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        val repository = BackupRecoveryRepository(gateway, session, container.operationIndex,
            BackupRecoveryRequestJournal(FileBackupRecoveryRequestStorage(instrumentation.targetContext.noBackupFilesDir)))
        val local = LocalPicker(rule.activity, fileName)
        rule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides local) {
                MaterialTheme {
                    Column {
                        DescriptorTransfer(owner, true, exportId = applicationId, repository = repository)
                        DescriptorTransfer(owner, true, refresh = { refreshes.incrementAndGet() }, repository = repository)
                    }
                }
            }
        }
        try {
            exercise(fileName, restores, R.string.descriptor_export, R.string.descriptor_restore)
            rule.waitUntil(5_000) { refreshes.get() == 1 }
            assertNotNull(local.created)
        } finally {
            local.clean(exported.get())
        }
    }

    private val container get() = (instrumentation.targetContext.applicationContext as RelaxKonApplication).container

    private fun session(gateway: RelaxKonGateway): AuthSession = AuthSession(gateway).also {
        runBlocking { it.login(ServerConnectionIdentityRules.direct("https://review.invalid"), "review", "test".toCharArray()) {} }
    }
    private fun signedIn(controller: Boolean) = ApiResult.Success(LoginSession("review", "review",
        ServerDescriptor("linux", setOf(ServerCapabilities.PROXY), true),
        AuthTokens("test-access", "test-refresh", null, null), controller = controller, userId = "22222222-2222-2222-2222-222222222222", workspaceId = UUID.randomUUID().toString()))

    private fun reviewRoute(): List<String>? {
        val name = InstrumentationRegistry.getArguments().getString("recoveryInput") ?: return null
        require(name.matches(Regex("review-[a-f0-9]{32}")))
        require(instrumentation.targetContext.packageName == "app.relaxkonos.mobile.statelesscheck.recovery")
        val input = java.io.File(instrumentation.targetContext.noBackupFilesDir, name)
        val route = try { input.readText().trim() } finally { check(input.delete()) }
        return route.split(',').also {
            require(it.size == 5 && UUID.fromString(it[0]).toString() == it[0])
            require(it[1].toInt() in 1024..65535 && it[2].toInt() in 1024..65535 && it[1] != it[2])
            require(it[3].matches(Regex("[0-9a-f]{32}")))
            val octets = it[4].split('.').map(String::toInt)
            require(octets.size == 4 && octets.all { part -> part in 0..255 } && octets.joinToString(".") == it[4])
            require(octets[0] == 10 || octets[0] == 172 && octets[1] in 16..31 ||
                octets[0] == 192 && octets[1] == 168)
        }
    }

    @Test fun guardianRequiresSelectionAndStoppedReadback() {
        val bytes = guardianFixture()
        val restores = AtomicInteger()
        val review = reviewRoute()
        val exported = java.util.concurrent.atomic.AtomicReference(bytes)
        val readbacks = AtomicInteger()
        val row = GuardianWorkload(review?.first() ?: id, "Job", "Stopped", "Stopped", null, 0, null, 0, "/bin/job", "/tmp", false, "review", null, null)
        val gateway = object : RelaxKonGateway by container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = signedIn(controller = true)
            override suspend fun guardianStatus(serverUrl: String, accessToken: String) = ApiResult.Success(GuardianStatus(true, true, "", "test"))
            override suspend fun guardianWorkloads(serverUrl: String, accessToken: String): ApiResult<List<GuardianWorkload>> {
                if (review == null || restores.get() == 0) return ApiResult.Success(listOf(row))
                val result = container.gateway.guardianWorkloads("http://${review[4]}:${review[2]}", "review-${review[3]}")
                if (result is ApiResult.Success) {
                    assertEquals(row.id, result.value.single().id)
                    readbacks.incrementAndGet()
                }
                return result
            }
            override suspend fun guardianLogs(serverUrl: String, accessToken: String, id: String) = ApiResult.Success(emptyList<GuardianLog>())
            override suspend fun guardianDefinition(serverUrl: String, accessToken: String, id: String) =
                ApiResult.Success(GuardianDefinitionResult(true, "", GuardianDefinition(row.id, "Job", "/bin/job", emptyList(),
                    "/tmp", false, 15, 3, null, "review", "uid:1000")))
            override suspend fun guardianBackup(serverUrl: String, accessToken: String, id: String): ApiResult<ByteArray> {
                assertEquals(row.id, id)
                if (review == null) return ApiResult.Success(bytes.copyOf())
                val result = container.gateway.guardianBackup("http://${review[4]}:${review[1]}", "review-${review[3]}", id)
                checkExport(result)
                if (result is ApiResult.Success) exported.set(result.value.copyOf())
                return result
            }
            override suspend fun guardianRestore(serverUrl: String, accessToken: String, data: ByteArray): ApiResult<String> {
                assertArrayEquals(exported.get(), data)
                val result = if (review == null) ApiResult.Success(row.id)
                    else container.gateway.guardianRestore("http://${review[4]}:${review[2]}", "review-${review[3]}", data)
                if (result is ApiResult.Success) {
                    assertEquals(row.id, result.value)
                    restores.incrementAndGet()
                }
                return result
            }
        }
        val session = session(gateway)
        val owner = session.state.value as SessionState.Active
        lateinit var model: GuardianViewModel
        rule.runOnUiThread {
            model = GuardianViewModel(session, GuardianRepository(gateway, session))
            store.put("guardian", model)
            model.load(owner)
        }
        rule.waitUntil(5_000) { model.canTransfer(owner) }
        rule.runOnUiThread { model.select(row.id) }
        rule.waitUntil(5_000) { model.canTransfer(owner, row) }
        val local = LocalPicker(rule.activity, "$id.rkguardian")
        rule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides local) {
                MaterialTheme {
                    val state by model.state.collectAsState()
                    if (state.selectedId == null) GuardianRestoreButton(model, owner, state)
                    else GuardianBackupButton(model, owner, state, row)
                }
            }
        }
        try {
            exercise(local.fileName, restores, R.string.guardian_transfer_export, R.string.guardian_transfer_import,
                afterSaving = { rule.runOnIdle { model.select(null) } })
            rule.waitUntil(5_000) { !model.state.value.loading }
            assertFalse(model.state.value.error || model.state.value.unknown)
            if (review != null) assertTrue(readbacks.get() > 0)
        } finally { local.clean(exported.get()) }
    }

    @Test fun proxyRequiresFreshSourceBeforeRestore() {
        val bytes = subscriptionFixture()
        val restores = AtomicInteger()
        val review = reviewRoute()
        val source = if (review == null) "https://review.invalid/new-feed" else "https://feed.example.test/device"
        val row = ProxySubscription(review?.first() ?: id, "Review", UUID.randomUUID().toString(), false, null)
        val exported = java.util.concurrent.atomic.AtomicReference(bytes)
        val gateway = object : RelaxKonGateway by container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = signedIn(controller = true)
            override suspend fun proxyOverview(serverUrl: String, accessToken: String) = ApiResult.Success(
                ProxyOverview(ProxyRuntime("managed", ProxyRuntimeState.Running, "1", null, true, ""),
                    null, false, true, "healthy", "", false, true, false, "linux", false,
                    ProxySystemProxyCapabilities(true, false, true, false)))
            override suspend fun proxyProfiles(serverUrl: String, accessToken: String) = ApiResult.Success(emptyList<ProxyProfile>())
            override suspend fun proxySubscriptions(serverUrl: String, accessToken: String) = ApiResult.Success(listOf(row))
            override suspend fun proxySettings(serverUrl: String, accessToken: String) =
                ApiResult.Success(ProxySettings(false, false, true, false, false, "info", 7890, false, "127.0.0.1", null, null))
            override suspend fun proxyDownloadOptions(serverUrl: String, accessToken: String) = ApiResult.Success(false)
            override suspend fun proxyRecovery(serverUrl: String, accessToken: String) = ApiResult.Success(ProxyRecovery(false, false, null, ""))
            override suspend fun runtimeResources(serverUrl: String, accessToken: String) =
                ApiResult.Success(ManagedRuntimeResources(null, emptyList(), "runtime.installation_absent"))
            override suspend fun activeInstallation(serverUrl: String, accessToken: String, service: InstallationService): ApiResult<InstallationOperation?> =
                ApiResult.Success(null)
            override suspend fun backupProxySubscription(serverUrl: String, accessToken: String, id: String): ApiResult<ByteArray> {
                assertEquals(row.id, id)
                if (review == null) return ApiResult.Success(bytes.copyOf())
                val result = container.gateway.backupProxySubscription(
                    "http://${review[4]}:${review[1]}", "review-${review[3]}", id)
                checkExport(result)
                if (result is ApiResult.Success) exported.set(result.value.copyOf())
                return result
            }
            override suspend fun restoreProxySubscription(serverUrl: String, accessToken: String, request: SubscriptionRestore): ApiResult<ProxySubscription> {
                assertArrayEquals(SubscriptionRestore(exported.get(), source).body().toByteArray(), request.body().toByteArray())
                val result = if (review == null) ApiResult.Success(row.copy(id = UUID.randomUUID().toString()))
                    else container.gateway.restoreProxySubscription(
                        "http://${review[4]}:${review[2]}", "review-${review[3]}", request)
                if (result is ApiResult.Success) {
                    assertNotEquals(row.id, result.value.id)
                    assertFalse(result.value.active)
                    assertNull(result.value.lastUpdatedAtMillis)
                    restores.incrementAndGet()
                }
                return result
            }
        }
        val session = session(gateway)
        val owner = session.state.value as SessionState.Active
        val index = container.operationIndex
        val elevation = ElevationRepository(gateway, session, container.vault, UsageMemoryStore(InMemoryUsageMemoryStorage()))
        fun storage() = object : InstallationRequestStorage {
            var data: ByteArray? = null
            override fun read() = data
            override fun write(bytes: ByteArray) { data = bytes.copyOf() }
        }
        lateinit var model: ProxyViewModel
        rule.runOnUiThread {
            model = ProxyViewModel(session, ProxyRepository(gateway, session, index, ProxyRequestJournal(storage())),
                InstallationRepository(gateway, session, elevation, index, InstallationRequestJournal(storage())),
                index, ElevationAnswerProvider.Declines)
            store.put("proxy", model)
            model.setInteractionActive(true)
            model.refresh()
        }
        rule.waitUntil(5_000) { !model.state.busy && model.state.subscriptions is ApiResult.Success }
        val local = LocalPicker(rule.activity, "$id.rksub")
        rule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides local) {
                MaterialTheme {
                    Column {
                        val version = model.state.requestVersion
                        SubscriptionTransfer(model, owner, version, true, row)
                        SubscriptionTransfer(model, owner, version, true)
                    }
                }
            }
        }
        try {
            exercise(local.fileName, restores, R.string.mihomo_backup, R.string.mihomo_restore, beforeConfirm = {
                rule.onNode(hasClickAction() and hasAnyAncestor(isDialog()) and
                    hasText(instrumentation.targetContext.getString(R.string.mihomo_restore))).assertIsNotEnabled()
                rule.onNode(hasSetTextAction()).performTextReplacement(source)
            })
            rule.waitUntil(5_000) { !model.state.busy }
            assertFalse(model.state.uncertain)
        } finally { local.clean(exported.get()) }
    }

    private fun exercise(fileName: String, restores: AtomicInteger, saveLabel: Int, restoreLabel: Int,
        afterSaving: () -> Unit = {}, beforeConfirm: () -> Unit = {}) {
        require(instrumentation.targetContext.packageName == "app.relaxkonos.mobile.statelesscheck.recovery")
        fun label(key: Int) = instrumentation.targetContext.getString(key)
        rule.onNodeWithText(label(saveLabel)).performClick()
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
        val restore = hasText(label(restoreLabel)) and hasClickAction()
        rule.waitUntil(12_000) { automation.rootInActiveWindow?.packageName == instrumentation.targetContext.packageName }
        rule.waitUntil(8_000) { rule.onAllNodes(hasText(label(saveLabel)) and isEnabled()).fetchSemanticsNodes().isNotEmpty() }
        afterSaving()
        rule.onNode(restore).performClick()
        // The new file can be below the fold in a populated, name-sorted Downloads folder.
        // Search only for our generated name. Never select a partial or positional match.
        val opened = SystemClock.elapsedRealtime()
        var searching = false
        var submitted = false
        picker { root ->
            if (click(root.findAccessibilityNodeInfosByText(fileName).firstOrNull {
                    it.text?.toString() == fileName && it.isVisibleToUser
                })) return@picker true
            if (SystemClock.elapsedRealtime() - opened < 1_500) return@picker false
            if (!searching) {
                searching = click(root.findAccessibilityNodeInfosByViewId(
                    root.packageName.toString() + ":id/option_menu_search").firstOrNull())
            } else if (!submitted) {
                val field = root.findAccessibilityNodeInfosByViewId(
                    root.packageName.toString() + ":id/search_src_text")
                    .firstOrNull { it.isEditable && it.isFocused && it.isVisibleToUser } ?: return@picker false
                if (field.text?.toString() != id) {
                    field.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, android.os.Bundle().apply {
                        putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, id)
                    })
                } else {
                    submitted = true
                    instrumentation.sendKeyDownUpSync(android.view.KeyEvent.KEYCODE_ENTER)
                }
            }
            false
        }
        val confirm = restore and hasAnyAncestor(isDialog())
        rule.waitUntil(10_000) { rule.onAllNodes(confirm).fetchSemanticsNodes().size == 1 }
        beforeConfirm()
        assertEquals(0, restores.get())
        rule.onNode(confirm).performClick()
        rule.waitUntil(5_000) { restores.get() == 1 }
        assertEquals(1, restores.get())
    }
}
