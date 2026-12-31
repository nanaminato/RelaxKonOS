package app.relaxkonos.mobile.ui.manage.guardian

import androidx.activity.ComponentActivity
import app.relaxkonos.mobile.testing.finishReviewHost
import app.relaxkonos.mobile.testing.IsolatedDocumentPicker
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.Lifecycle
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.height
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.GuardianRepository
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import org.junit.*

class GuardianCancellationFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: GuardianViewModel
    private lateinit var owner: SessionState.Active
    private var cancelRead = false
    private var failDefinition = false
    private var actions = 0
    private val deletions = mutableListOf<String>()
    private val workload = GuardianWorkload("job", "Job", "running", "running", 10, 0, null, 0,
        "/bin/job", "/tmp", false, "review", null, null)
    private var payload = ByteArray(12_347) { (it * 31).toByte() }
    private val restores = mutableListOf<ByteArray>()
    private class AgentPair(val id: String, val source: String, val target: String, val token: String)
    private var agents: AgentPair? = null
    private var restored = workload.copy(id = "restored", name = "Restored", desiredState = "stopped",
        actualState = "stopped", processId = null, enabledOnBoot = false)
    private val visible = mutableStateOf(true)
    private val compact = mutableStateOf(false)
    private var delayWorkloads = false
    private var pendingWorkloads: kotlin.coroutines.Continuation<ApiResult<List<GuardianWorkload>>>? = null
    private val definition = GuardianDefinition("job", "Job", "/bin/job", emptyList(), "/tmp", false, 15, 3, null, "review", "uid:1000")
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    @After fun cleanup() = rule.activityRule.scenario.finishReviewHost(store)
    private fun show(withWorkload: Boolean = false, jobs: Int = 0, wide: Boolean = false) {
        val rows = when {
            jobs > 0 -> (1..jobs).map {
                workload.copy(id = "job$it", name = "Job $it",
                    executablePath = if (wide) "/service".repeat(180) else "/bin/job")
            }
            withWorkload -> listOf(workload)
            else -> emptyList()
        }
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", emptySet(), true),
                    AuthTokens("test-access", "test-refresh", null, null), controller = true, workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun guardianStatus(serverUrl: String, accessToken: String): ApiResult<GuardianStatus> {
                delay(100)
                if (cancelRead) throw CancellationException("private guardian detail")
                return ApiResult.Success(GuardianStatus(true, true, "", "test"))
            }
            override suspend fun guardianWorkloads(serverUrl: String, accessToken: String): ApiResult<List<GuardianWorkload>> =
                if (delayWorkloads) kotlin.coroutines.suspendCoroutine { pendingWorkloads = it }
                else ApiResult.Success(if (restores.isEmpty()) rows else rows + restored)
            override suspend fun guardianBackup(serverUrl: String, accessToken: String, id: String): ApiResult<ByteArray> {
                check(id == workload.id)
                agents?.let { pair ->
                    val response = app.container.gateway.guardianBackup(pair.source, pair.token, pair.id)
                    if (response is ApiResult.Success) payload = response.value.copyOf()
                    return response
                }
                return ApiResult.Success(payload.copyOf())
            }
            override suspend fun guardianRestore(serverUrl: String, accessToken: String, data: ByteArray): ApiResult<String> {
                restores.add(data.copyOf())
                agents?.let { pair ->
                    val live = app.container.gateway
                    check(data.contentEquals(payload))
                    val result = live.guardianRestore(pair.target, pair.token, data)
                    check(result is ApiResult.Success && result.value == pair.id)
                    val rows = live.guardianWorkloads(pair.target, pair.token) as ApiResult.Success
                    val row = rows.value.single()
                    check(row.id == pair.id && row.actualState.equals("stopped", true) &&
                        row.desiredState.equals("stopped", true) && row.processId == null && !row.enabledOnBoot)
                    restored = row
                    return result
                }
                return ApiResult.Success(restored.id)
            }
            override suspend fun guardianLogs(serverUrl: String, accessToken: String, id: String): ApiResult<List<GuardianLog>> = ApiResult.Success(emptyList())
            override suspend fun guardianDelete(serverUrl: String, accessToken: String, id: String): ApiResult<GuardianOperation> {
                deletions.add(id)
                return ApiResult.Success(GuardianOperation(true, ""))
            }
            override suspend fun guardianAction(serverUrl: String, accessToken: String, id: String, action: String): ApiResult<GuardianOperation> {
                actions++; return ApiResult.Success(GuardianOperation(true, ""))
            }
            override suspend fun guardianDefinition(serverUrl: String, accessToken: String, id: String): ApiResult<GuardianDefinitionResult> =
                if (failDefinition) ApiResult.Transport(null) else ApiResult.Success(GuardianDefinitionResult(true, "", definition.copy(id = id)))
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://guardian-review.invalid"), "review", "test".toCharArray()) {} }
        owner = session.state.value as SessionState.Active
        rule.runOnUiThread { model = GuardianViewModel(session, GuardianRepository(gateway, session)); store.put("guardian", model) }
        rule.setContent { MaterialTheme {
            if (!visible.value) Text("Other page")
            else if (wide) CompositionLocalProvider(LocalDensity provides Density(1f, 1f)) {
                GuardianContent(owner, {}, model, Modifier.width(if (compact.value) 360.dp else 960.dp).height(540.dp))
            } else GuardianContent(owner, {}, model)
        } }
        rule.waitUntil(5_000) { !model.state.value.loading && !model.state.value.stale }
    }
    @OptIn(ExperimentalTestApi::class)
    @Test fun workloadSearchReturnsToResultsThenRestoresTheOriginalList() {
        show(jobs = 30)
        val anchor = rule.onNodeWithText("Job 20")
        rule.onNode(hasScrollAction()).performScrollToNode(hasText("Job 20"))
        anchor.performScrollTo().assertIsDisplayed()
        val top = anchor.fetchSemanticsNode().boundsInRoot.top
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.assertIsFocused().performTextInput("missing")
        rule.onNodeWithText(text(R.string.manage_search_empty)).assertIsDisplayed()
        field.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        field.performTextInput("also missing")
        field.performImeAction()
        field.assertIsFocused().performTextInput("ＪＯＢ２９　／bin  review 10")
        field.performImeAction()
        rule.onNodeWithText("Job 29").assertIsDisplayed().performClick()
        rule.waitUntil(5_000) { model.state.value.definition?.id == "job29" }
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        field.assertTextContains("ＪＯＢ２９　／bin  review 10")
        rule.onNodeWithText("Job 29").assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performClick()
        field.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        field.assertDoesNotExist()
        Assert.assertEquals(top, anchor.assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top, 2f)
        rule.runOnIdle { Assert.assertEquals(0, actions); Assert.assertTrue(deletions.isEmpty()) }
    }

    @Test fun isolatedDocumentPickerRoundTripRequiresExplicitRestore() {
        pickerRoundTrip(IsolatedDocumentPicker())
    }

    @Test fun encryptedDocumentPickerRestoresToFreshAgent() {
        Assume.assumeTrue(InstrumentationRegistry.getArguments().getString("guardianAgents") == "true")
        val picker = IsolatedDocumentPicker()
        val input = java.io.File(context.filesDir, "guardian-picker")
        val parts = input.readText().trim().split(' ')
        check(input.delete() && parts.size == 4)
        val (id, source, target, grant) = parts
        require(java.util.UUID.fromString(id).toString() == id && grant.matches(Regex("[0-9a-f]{32}")))
        require(source != target && listOf(source, target).all { it.toInt() in 1024..65535 })
        agents = AgentPair(id, "http://10.0.2.2:$source", "http://10.0.2.2:$target", "review-$grant")
        pickerRoundTrip(picker)
        check(restored.id == id)
    }

    private fun pickerRoundTrip(picker: IsolatedDocumentPicker) {
        show(withWorkload = true)
        rule.onNodeWithText("Job").performClick()
        rule.waitUntil(5_000) { model.state.value.definition?.id == "job" && !model.state.value.loading }
        rule.onNodeWithText(text(R.string.guardian_transfer_export)).performScrollTo().assertIsEnabled().performClick()
        picker.save("workload.rkguardian")
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        rule.waitUntil(5_000) { model.canTransfer(owner) }
        fun selectFile() {
            // The model can be ready one frame before the button recomposes.
            val button = hasText(text(R.string.guardian_transfer_import)) and isEnabled() and !hasAnyAncestor(isDialog())
            rule.waitUntil(5_000) {
                model.canTransfer(owner) && rule.onAllNodes(button).fetchSemanticsNodes().size == 1
            }
            rule.onNode(button).assertIsEnabled().performClick()
            picker.open("rkguardian")
            rule.waitUntil(5_000) {
                rule.onAllNodesWithText(text(R.string.guardian_transfer_import_title)).fetchSemanticsNodes().isNotEmpty()
            }
            rule.runOnIdle { Assert.assertTrue(restores.isEmpty()) }
        }
        selectFile()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.waitUntil(5_000) { model.canTransfer(owner) }
        selectFile()
        rule.onNode(hasText(text(R.string.guardian_transfer_import)) and hasAnyAncestor(isDialog()))
            .assertIsEnabled().performClick()
        rule.waitUntil(5_000) { model.state.value.workloads.any { it.id == restored.id } && !model.state.value.loading }
        rule.runOnIdle {
            Assert.assertArrayEquals(payload, restores.single())
            Assert.assertEquals(listOf(workload, restored), model.state.value.workloads)
            Assert.assertFalse(model.state.value.unknown || model.state.value.error)
        }
    }

    @Test fun detailBackRestoresScrolledWorkloadForBothBackActions() {
        show(jobs = 30)
        val target = rule.onNodeWithText("Job 20")
        rule.onNode(hasScrollAction()).performScrollToNode(hasText("Job 20"))
        target.performScrollTo().assertIsDisplayed()
        val top = target.fetchSemanticsNode().boundsInRoot.top
        for (system in listOf(false, true)) {
            target.performClick()
            rule.waitUntil(5_000) { model.state.value.definition?.id == "job20" }
            rule.onNodeWithText(text(R.string.common_delete)).performScrollTo().assertIsDisplayed()
            if (system) rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
            else rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
            target.assertIsDisplayed().assertIsNotSelected()
            Assert.assertEquals(top, target.fetchSemanticsNode().boundsInRoot.top, 2f)
        }
    }

    @Test fun resizingDuringSearchKeepsTheConfirmationBoundToTheOriginalTask() {
        show(jobs = 3, wide = true)
        rule.onNodeWithText("Job 1").performClick()
        rule.waitUntil(5_000) { model.state.value.definition?.id == "job1" }
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("job")
        openAction(R.string.guardian_restart)
        val review = requireNotNull(model.actionReview)
        rule.runOnIdle { compact.value = true }
        rule.onNode(isDialog()).assertIsDisplayed()
        rule.runOnIdle {
            Assert.assertSame(review, model.actionReview)
            Assert.assertEquals("job1", review.target.id)
        }
        rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
        field.assertTextContains("job")
        rule.waitUntil(5_000) { model.state.value.selectedId == null }
        rule.runOnIdle { Assert.assertNull(model.actionReview); Assert.assertEquals(0, actions) }
    }

    @Test fun resizingKeepsActiveSearchButHonorsAnExplicitResultChoice() {
        show(jobs = 4, wide = true)
        fun row(i: Int) = rule.onNode(hasText("Job $i") and hasClickAction())
        row(1).performClick()
        rule.waitUntil(5_000) { model.state.value.definition?.id == "job1" }
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("job")
        rule.runOnIdle { compact.value = true }
        field.assertIsDisplayed().assertTextContains("job")
        row(1).assertIsNotSelected()
        rule.onNodeWithText(text(R.string.guardian_restart)).assertDoesNotExist()
        field.performTextReplacement("job2")
        rule.runOnIdle { compact.value = false }
        row(2).assertIsDisplayed().performClick()
        rule.waitUntil(5_000) { model.state.value.definition?.id == "job2" }
        rule.runOnIdle { compact.value = true }
        field.assertDoesNotExist()
        rule.onNodeWithText("Job 2").assertIsDisplayed()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        field.assertTextContains("job2")
        row(2).assertIsDisplayed()
        rule.runOnIdle { Assert.assertEquals(0, actions); Assert.assertTrue(deletions.isEmpty()) }
    }

    @Test fun wideWorkloadSelectionStartsEachTaskAtTheTop() {
        show(jobs = 4, wide = true)
        rule.onNodeWithText(text(R.string.guardian_select_workload)).assertIsDisplayed()
        fun row(i: Int) = rule.onNode(hasText("Job $i") and hasClickAction())
        fun title(i: Int) = rule.onNode(hasText("Job $i") and !hasClickAction())
        row(1).performClick()
        rule.waitUntil(5_000) { model.state.value.definition?.id == "job1" }
        row(1).assertIsSelected()
        val initial = title(1).assertIsDisplayed().fetchSemanticsNode().positionInRoot.y
        rule.onNode(hasScrollAction() and hasAnyDescendant(hasText(text(R.string.common_delete))))
            .performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, 120f) }
        val offset = title(1).fetchSemanticsNode().positionInRoot.y
        Assert.assertTrue(offset < initial - 2f)
        row(1).performClick()
        Assert.assertEquals(offset, title(1).fetchSemanticsNode().positionInRoot.y, 2f)
        row(2).performClick()
        rule.waitUntil(5_000) { model.state.value.definition?.id == "job2" }
        row(1).assertIsNotSelected()
        row(2).assertIsSelected()
        Assert.assertEquals(initial, title(2).assertIsDisplayed().fetchSemanticsNode().positionInRoot.y, 2f)
        rule.onNodeWithContentDescription(text(R.string.common_search)).performClick()
        rule.onNodeWithText(text(R.string.guardian_search_workloads)).performTextInput("job3")
        rule.waitUntil(5_000) { model.state.value.selectedId == null }
        title(2).assertDoesNotExist()
        row(3).assertIsDisplayed().assertIsNotSelected()
        rule.onNodeWithText(text(R.string.guardian_restart)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.guardian_select_workload)).assertIsDisplayed()
    }

    @Test fun healthChipsPreserveTargetsAndExplainInvalidLimits() {
        val draft = GuardianDraft(definition, false)
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                MaterialTheme {
                    Column(Modifier.width(280.dp).height(420.dp).verticalScroll(rememberScrollState())) { GuardianLimits(draft, true) }
                }
            }
        }
        fun choose(label: Int) {
            val chip = rule.onNodeWithText(text(label))
            chip.performScrollTo()
            rule.waitForIdle()
            chip.assertIsDisplayed().performClick()
            chip.assertIsSelected()
        }
        choose(R.string.guardian_health_http)
        rule.onNodeWithText(text(R.string.guardian_http_hint)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.guardian_health_target)).performTextReplacement("https://host/check")
        rule.onNodeWithText(text(R.string.guardian_http_hint)).assertDoesNotExist()
        choose(R.string.guardian_health_tcp)
        rule.onNodeWithText(text(R.string.guardian_tcp_hint)).performScrollTo().assertIsDisplayed()
        choose(R.string.guardian_health_process)
        rule.onNodeWithText(text(R.string.guardian_health_target)).assertDoesNotExist()
        choose(R.string.guardian_health_none)
        choose(R.string.guardian_health_http)
        rule.onNodeWithText("https://host/check").assertExists()
        rule.onNodeWithText(text(R.string.guardian_health_timeout)).performScrollTo().performTextReplacement("61")
        val hint = rule.onNodeWithText(context.getString(R.string.guardian_number_range, 1, 60))
        hint.performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.guardian_health_timeout)).performTextReplacement("60")
        hint.assertDoesNotExist()
    }

    @Test fun narrowActionsWrapAndStatusOnlyAddsTheDesiredStateWhenDifferent() {
        val enabled = mutableStateOf(true)
        val target = workload.copy(actualState = "Running", desiredState = "Running", healthStatus = "Healthy")
        val calls = mutableListOf<String>()
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                MaterialTheme {
                    Column(Modifier.width(280.dp)) {
                        Text(guardianStateSummary(target))
                        Text(guardianStateSummary(target.copy(actualState = "Stopped")))
                        GuardianActions(enabled.value, true, { calls.add("edit") }, calls::add)
                    }
                }
            }
        }
        val health = context.getString(R.string.guardian_state_health, text(R.string.guardian_state_healthy))
        rule.onNodeWithText(health).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.guardian_state_summary, text(R.string.guardian_state_running), health)).assertIsDisplayed()
        val buttons = listOf(R.string.guardian_start, R.string.guardian_stop, R.string.guardian_restart,
            R.string.guardian_edit, R.string.common_delete).map { rule.onNodeWithText(text(it)) }
        buttons.forEach { it.assertIsDisplayed().performClick() }
        rule.runOnIdle {
            Assert.assertEquals(listOf("start", "stop", "restart", "edit", "delete"), calls)
            enabled.value = false
        }
        buttons.forEach { it.assertIsNotEnabled() }
    }

    @Test fun logDisplayFreezesFiltersAndClearsOnDenialOrTargetChange() {
        fun snapshot(message: String, id: String = "job") = GuardianLogState(
            GuardianLogPhase.Live, listOf(GuardianLog("12:00", "out", message)), workloadId = id)
        val live = mutableStateOf(snapshot("Error one"))
        var retries = 0
        rule.setContent { MaterialTheme { GuardianLogPanel(live.value) { retries++ } } }
        rule.onNodeWithText(text(R.string.guardian_logs_pause)).performClick()
        rule.runOnIdle { live.value = snapshot("Error two") }
        rule.onNodeWithText("12:00 [out] Error one").assertIsDisplayed()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput(" TWO ")
        rule.onNodeWithText(text(R.string.manage_search_empty)).assertExists()
        rule.onNodeWithText(text(R.string.guardian_logs_resume)).performClick()
        rule.onNodeWithText("12:00 [out] Error two").assertExists()
        rule.onNodeWithText(text(R.string.guardian_logs_pause)).performClick()
        rule.runOnIdle { live.value = snapshot("new", "other") }
        rule.onNodeWithText("12:00 [out] new").assertExists()
        rule.onNodeWithText(text(R.string.guardian_logs_pause)).performClick()
        rule.runOnIdle { live.value = GuardianLogState(GuardianLogPhase.Failed, workloadId = "other", denied = true) }
        rule.onNodeWithText("12:00 [out] new").assertDoesNotExist()
        rule.onNodeWithText(text(R.string.guardian_logs_denied)).assertExists()
        rule.onNodeWithText(text(R.string.guardian_logs)).performClick()
        rule.runOnIdle { Assert.assertEquals(1, retries) }
    }

    @Test fun cancelledRefreshDisablesCreationAndExplicitRefreshRecovers() {
        show()
        rule.onNodeWithText(text(R.string.guardian_empty)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.guardian_create)).assertIsEnabled()
        rule.runOnIdle { cancelRead = true }
        rule.onNodeWithText(text(R.string.common_refresh)).performClick()
        rule.waitUntil(5_000) { !model.state.value.loading && model.state.value.error }
        rule.onNodeWithText(text(R.string.guardian_failed)).assertIsDisplayed()
        rule.onNodeWithText("private guardian detail", substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText(text(R.string.guardian_stale)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.guardian_empty)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.guardian_create)).assertIsNotEnabled()
        rule.runOnIdle { cancelRead = false; model.load(owner, reconcile = false) }
        rule.waitUntil(5_000) { !model.state.value.loading }
        rule.onNodeWithText(text(R.string.guardian_create)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.guardian_stale)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_dismiss)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_refresh)).performClick()
        rule.waitUntil(5_000) { !model.state.value.loading && !model.state.value.stale }
        rule.onNodeWithText(text(R.string.guardian_create)).assertIsEnabled()
        rule.onNodeWithText(text(R.string.guardian_empty)).assertIsDisplayed()
    }
    private fun openAction(label: Int) {
        val button = rule.onNodeWithText(text(label))
        button.performScrollTo()
        rule.waitUntil(5_000) { !model.state.value.loading && !model.state.value.stale }
        button.assertIsEnabled().assertIsDisplayed().performClick()
        rule.onNode(isDialog()).assertExists()
    }

    @Test fun actionReviewsDescribeTheTargetAndImpactBeforeAnyWrite() {
        show(withWorkload = true)
        rule.runOnIdle { model.select("job") }
        rule.waitUntil(5_000) { model.state.value.definition != null }
        listOf(
            R.string.guardian_start to R.string.guardian_start_message,
            R.string.guardian_stop to R.string.guardian_stop_message,
            R.string.guardian_restart to R.string.guardian_restart_message,
        ).forEach { (label, message) ->
            openAction(label)
            rule.onNodeWithText(context.getString(message, "Job", "job")).assertIsDisplayed()
            rule.onNode(hasText(text(label)) and hasAnyAncestor(isDialog()) and hasClickAction()).assertIsDisplayed()
            rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
            rule.runOnIdle {
                Assert.assertNull(model.actionReview)
                Assert.assertEquals(0, actions)
                Assert.assertTrue(deletions.isEmpty())
            }
        }
    }

    @Test fun deletionNamesTheTargetAndOnlySubmitsTheCurrentReviewOnce() {
        show(withWorkload = true)
        rule.runOnIdle { model.select("job") }
        rule.waitUntil(5_000) { model.state.value.definition != null }
        fun openReview(): GuardianActionReview {
            openAction(R.string.common_delete)
            rule.runOnIdle { Assert.assertEquals("delete", model.actionReview?.action) }
            rule.onNode(isDialog()).assertExists()
            rule.onNodeWithText(text(R.string.guardian_delete_title)).assertExists().assertIsDisplayed()
            rule.onNodeWithText(context.getString(R.string.guardian_delete_message, "Job", "job")).assertIsDisplayed()
            return requireNotNull(model.actionReview)
        }
        val cancelled = openReview()
        rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog())).performClick()
        val current = openReview()
        rule.runOnIdle {
            model.confirmAction(cancelled)
            org.junit.Assert.assertTrue(deletions.isEmpty())
            org.junit.Assert.assertSame(current, model.actionReview)
        }
        rule.onNode(hasText(text(R.string.common_delete)) and hasAnyAncestor(isDialog()) and hasClickAction()).performClick()
        rule.waitUntil(5_000) { deletions.isNotEmpty() && !model.state.value.loading }
        rule.runOnIdle {
            model.confirmAction(current)
            org.junit.Assert.assertEquals(listOf("job"), deletions)
            org.junit.Assert.assertEquals(0, actions)
        }
    }

    @Test fun pausedActionReviewIsWithdrawnAndFreshConfirmationExecutesOnce() {
        show(withWorkload = true)
        rule.runOnIdle { model.select("job") }
        rule.waitUntil(5_000) { model.state.value.definition != null }
        openAction(R.string.guardian_restart)
        rule.onNode(isDialog()).assertExists()
        val old = model.actionReview!!
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { org.junit.Assert.assertNull(model.actionReview); model.confirmAction(old) }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.waitUntil(5_000) { !model.state.value.loading && !model.state.value.stale }
        rule.runOnIdle { org.junit.Assert.assertEquals(0, actions) }
        openAction(R.string.guardian_restart)
        rule.onNode(hasText(text(R.string.guardian_restart)) and hasAnyAncestor(isDialog()) and hasClickAction()).performClick()
        rule.waitUntil(5_000) { actions == 1 && !model.state.value.loading }
        rule.runOnIdle { model.confirmAction(old); org.junit.Assert.assertEquals(1, actions) }
    }
    @Test fun oldCancelCallbackCannotDismissReopenedActionReview() {
        show(withWorkload = true)
        rule.runOnIdle { model.select("job") }
        rule.waitUntil(5_000) { model.state.value.definition != null }
        openAction(R.string.guardian_restart)
        val cancel = rule.onNode(hasText(text(R.string.common_cancel)) and hasAnyAncestor(isDialog()) and hasClickAction())
        val oldCancel = requireNotNull(cancel.fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        cancel.performClick()
        openAction(R.string.guardian_restart)
        val fresh = requireNotNull(model.actionReview)
        rule.runOnIdle { oldCancel(); org.junit.Assert.assertSame(fresh, model.actionReview) }
        rule.onNode(isDialog()).assertExists()
        rule.onNode(hasText(text(R.string.guardian_restart)) and hasAnyAncestor(isDialog()) and hasClickAction()).performClick()
        rule.waitUntil(5_000) { actions == 1 && !model.state.value.loading }
        rule.runOnIdle { oldCancel(); model.confirmAction(fresh); org.junit.Assert.assertEquals(1, actions) }
    }
    @Test fun leavingDuringNonCooperativeReadAllowsFreshPageToRecover() {
        show()
        rule.runOnIdle { delayWorkloads = true }
        rule.onNodeWithText(text(R.string.common_refresh)).performClick()
        rule.waitUntil(5_000) { pendingWorkloads != null }
        rule.runOnIdle { visible.value = false }
        rule.onNodeWithText("Other page").assertIsDisplayed()
        rule.runOnIdle {
            org.junit.Assert.assertFalse(model.state.value.loading)
            org.junit.Assert.assertNull(model.state.value.status)
            delayWorkloads = false
            visible.value = true
        }
        rule.waitUntil(5_000) { model.state.value.loading }
        rule.runOnUiThread { pendingWorkloads!!.resumeWith(Result.success(ApiResult.Success(emptyList()))) }
        rule.waitUntil(5_000) { !model.state.value.loading && !model.state.value.stale }
        rule.onNodeWithText(text(R.string.guardian_create)).assertIsEnabled()
        rule.onNodeWithText(text(R.string.common_dismiss)).assertDoesNotExist()
        rule.runOnIdle { org.junit.Assert.assertFalse(model.state.value.error) }
    }
    @Test fun pausedActivityRevokesReadAndResumingRestoresCreation() {
        show()
        rule.runOnIdle { delayWorkloads = true }
        rule.onNodeWithText(text(R.string.common_refresh)).performClick()
        rule.waitUntil(5_000) { pendingWorkloads != null }
        rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        rule.waitUntil(5_000) { !model.state.value.loading && model.state.value.status == null }
        rule.runOnUiThread { delayWorkloads = false }
        rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        rule.waitUntil(5_000) { model.state.value.loading }
        rule.runOnUiThread { pendingWorkloads!!.resumeWith(Result.success(ApiResult.Success(emptyList()))) }
        rule.waitUntil(5_000) { !model.state.value.loading && !model.state.value.stale }
        rule.onNodeWithText(text(R.string.guardian_create)).assertIsEnabled()
        rule.onNodeWithText(text(R.string.common_dismiss)).assertDoesNotExist()
        rule.runOnIdle { org.junit.Assert.assertFalse(model.state.value.error) }
    }
    @Test fun failedEditorReadDisablesSaveUntilActualReadButtonRecovers() {
        show()
        rule.runOnIdle { model.beginEdit(definition, false) }
        rule.waitUntil(5_000) { model.editing != null }
        val draft = model.editing
        rule.runOnIdle { failDefinition = true; model.readEditor() }
        rule.waitUntil(5_000) { !model.state.value.loading && model.state.value.stale }
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.runOnIdle { org.junit.Assert.assertSame(draft, model.editing); failDefinition = false }
        rule.onNodeWithText(text(R.string.guardian_read_current)).performScrollTo().performClick()
        rule.waitUntil(5_000) { !model.state.value.loading && !model.state.value.stale }
        rule.onNodeWithText(text(R.string.common_save)).assertIsEnabled()
    }
}
