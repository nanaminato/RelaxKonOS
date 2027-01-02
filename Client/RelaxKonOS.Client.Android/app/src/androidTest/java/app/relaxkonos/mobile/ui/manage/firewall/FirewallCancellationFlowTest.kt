package app.relaxkonos.mobile.ui.manage.firewall

import android.graphics.Bitmap
import java.io.File
import androidx.activity.ComponentActivity
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.Lifecycle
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
import app.relaxkonos.mobile.data.*
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class FirewallCancellationFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: FirewallViewModel
    private var cancelRead = false
    private var writes = 0
    private var successfulWrite = false
    private var failVerification = false
    private var readFailure: Exception? = null
    private var statusReads = 0
    private val visible = mutableStateOf(true)
    private var delayRules = false
    private var pendingRules: kotlin.coroutines.Continuation<ApiResult<FirewallRules>>? = null
    private var currentRules = emptyList<FirewallRule>()
    private var currentStatus = FirewallPolicy("A".repeat(64), true, listOf(FirewallProfile("ufw", true, "deny", "allow")))
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun text(id: Int) = context.getString(id)
    private class Storage : InstallationRequestStorage {
        private var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }
    private val facts = FirewallFacts(FirewallPolicy("A".repeat(64), true, listOf(FirewallProfile("ufw", true, "deny", "allow"))), FirewallRules(emptyList(), "A".repeat(64), "complete", true))
    private fun show() {
        val app = context.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.FIREWALL), true),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111"))
            override suspend fun firewallPolicy(serverUrl: String, accessToken: String): ApiResult<FirewallPolicy> {
                statusReads++
                readFailure?.let { throw it }
                if (cancelRead) throw CancellationException("private cancelled read")
                return ApiResult.Success(currentStatus)
            }
            override suspend fun firewallRules(serverUrl: String, accessToken: String): ApiResult<FirewallRules> =
                if (delayRules) kotlin.coroutines.suspendCoroutine { pendingRules = it }
                else ApiResult.Success(facts.snapshot.copy(items = currentRules))
            override suspend fun requestElevation(serverUrl: String, accessToken: String, capability: String,
                target: String, password: CharArray?, administratorUsername: String?) = ApiResult.Success(ElevationGrant(true, null))
            override suspend fun reviewFirewall(serverUrl: String, accessToken: String, change: FirewallChange, revision: String) =
                ApiResult.Success(FirewallReview(change, revision, "review", java.time.Instant.now().plusSeconds(60), emptyList()))
            override suspend fun firewallReceipt(serverUrl: String, accessToken: String, kind: FirewallChangeKind, id: java.util.UUID) =
                ApiResult.Success(FirewallResult(true, ""))
            override suspend fun changeFirewall(serverUrl: String, accessToken: String, review: FirewallReview, id: java.util.UUID): ApiResult<FirewallResult> {
                val change = review.change
                writes++
                if (!successfulWrite) throw CancellationException("private cancelled write")
                currentStatus = currentStatus.copy(profiles = listOf(currentStatus.profiles.single().copy(
                    incoming = change.incoming ?: currentStatus.defaultIncomingPolicy,
                    outgoing = change.outgoing ?: currentStatus.defaultOutgoingPolicy)))
                if (failVerification) readFailure = IllegalStateException("private verification failure")
                return ApiResult.Success(FirewallResult(true, ""))
            }
        }
        val session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://firewall-review.invalid"), "review", "test".toCharArray()) {} }
        val owner = session.state.value as SessionState.Active
        val elevation = ElevationRepository(gateway, session, app.container.vault, UsageMemoryStore(InMemoryUsageMemoryStorage()))
        rule.runOnUiThread {
            model = FirewallViewModel(session, FirewallRepository(gateway, session, elevation, FirewallMutationJournal(Storage())), ElevationAnswerProvider.Declines)
            store.put("firewall", model)
        }
        rule.setContent { MaterialTheme {
            if (visible.value) FirewallContent(model, owner, {}) else Text("Other page")
        } }
        rule.waitUntil(5_000) { model.state.facts != null && !model.state.busy }
    }
    @After fun cleanup() { rule.runOnUiThread { store.clear() } }
    private fun refresh() = rule.onNodeWithText(text(R.string.common_refresh)).performScrollTo().performClick()
    private fun dismissFailure() {
        rule.onNodeWithText(text(R.string.common_dismiss)).assertIsDisplayed().performClick()
        rule.onNodeWithText(text(R.string.firewall_unverified)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.firewall_disable)).assertDoesNotExist()
    }
    @Test fun pausedConfirmationCannotWriteAndFreshConfirmationSubmitsOnce() {
        show()
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().performClick()
        rule.onNode(isDialog()).assertExists()
        val old = requireNotNull(model.confirmation)
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { assertNull(model.confirmation); model.change(old) }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        } finally { rule.mainClock.autoAdvance = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, writes) }
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.firewall_submit)).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.runOnIdle { model.change(old); assertEquals(1, writes) }
    }
    @Test fun pausedPageRejectsLateActionBeforeAnotherComposeFrame() {
        show()
        val oldDisable = rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo()
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread {
                oldDisable()
                assertNull(model.confirmation)
                assertEquals(0, writes)
            }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            rule.runOnUiThread {
                oldDisable()
                assertNull("Pre-pause action must remain invalid after resume", model.confirmation)
                assertEquals(0, writes)
            }
        } finally { rule.mainClock.autoAdvance = true }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.firewall_submit)).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        rule.runOnIdle { assertEquals(1, writes) }
    }
    @Test fun cancelledRefreshRemovesOldActionsAndExplicitRefreshRecovers() {
        show()
        rule.runOnIdle { cancelRead = true }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts == null }
        dismissFailure()
        rule.runOnIdle { cancelRead = false }
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().assertIsEnabled()
        rule.runOnIdle { assertEquals(0, writes) }
    }
    @Test fun leavingAndReopeningRejectsNonCooperativeOldRead() {
        show()
        rule.runOnIdle { delayRules = true }
        refresh()
        rule.waitUntil(5_000) { pendingRules != null }
        rule.runOnIdle { visible.value = false }
        rule.onNodeWithText("Other page").assertIsDisplayed()
        rule.runOnIdle {
            assertNull(model.state.facts)
            delayRules = false
            currentStatus = currentStatus.copy(profiles = listOf(currentStatus.profiles.single().copy(incoming = "allow")))
            visible.value = true
        }
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts?.policy == currentStatus }
        rule.runOnUiThread { pendingRules!!.resumeWith(Result.success(ApiResult.Success(facts.snapshot))) }
        rule.waitForIdle()
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().assertIsEnabled()
        rule.runOnIdle {
            assertEquals(currentStatus, model.state.facts?.policy)
            assertNull(model.state.problem)
            assertEquals(0, writes)
        }
    }
    @Test fun cancelledChangeRetainsMarkerAndRefreshDoesNotReplayWrite() {
        show()
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().performClick()
        rule.onNode(hasClickAction() and hasText(text(R.string.firewall_submit))).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isNotEmpty() }
        dismissFailure()
        refresh()
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().assertIsNotEnabled()
        rule.runOnIdle { assertEquals(1, writes); assertEquals(1, model.state.pending.size) }
    }
    private fun openUnknownChangeRecovery() {
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.firewall_submit)).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.size == 1 }
        dismissFailure()
        rule.onNodeWithText(text(R.string.workspace_records_attention)).performScrollTo().performClick()
    }
    @Test fun recoveryActionRequiresCurrentLifecycleAndCannotAdoptLaterIdenticalChange() {
        show()
        openUnknownChangeRecovery()
        val oldAdopt = rule.onNodeWithText(text(R.string.firewall_accept_facts)).performScrollTo()
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        val reads = statusReads
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.runOnUiThread { oldAdopt(); assertFalse(model.state.busy); assertEquals(reads, statusReads) }
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            rule.runOnUiThread { oldAdopt(); assertFalse(model.state.busy); assertEquals(reads, statusReads) }
        } finally { rule.mainClock.autoAdvance = true }
        rule.runOnIdle { oldAdopt(); assertFalse(model.state.busy); assertEquals(reads, statusReads) }
        val previousMarkerAdopt = rule.onNodeWithText(text(R.string.firewall_accept_facts))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.onNodeWithText(text(R.string.firewall_accept_facts)).performScrollTo().performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isEmpty() }
        rule.runOnIdle { assertEquals(reads + 1, statusReads); assertNotNull(model.state.facts); assertNull(model.state.problem) }
        rule.onNodeWithText(text(R.string.workspace_overview)).performClick()
        openUnknownChangeRecovery()
        val laterReads = statusReads
        rule.runOnIdle { oldAdopt(); previousMarkerAdopt(); assertFalse(model.state.busy); assertEquals(laterReads, statusReads); assertEquals(1, model.state.pending.size) }
        rule.onNodeWithText(text(R.string.firewall_accept_facts)).performScrollTo().performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isEmpty() }
        rule.runOnIdle { assertEquals(2, writes); assertEquals(laterReads + 1, statusReads); assertNotNull(model.state.facts); assertNull(model.state.problem) }
    }
    @Test fun leavingDuringAdoptionKeepsMarkerWhenCancelledReadReturnsLate() {
        show()
        openUnknownChangeRecovery()
        rule.runOnIdle { delayRules = true }
        rule.onNodeWithText(text(R.string.firewall_accept_facts)).performScrollTo().performClick()
        rule.waitUntil(5_000) { pendingRules != null }
        rule.runOnIdle { visible.value = false }
        rule.onNodeWithText("Other page").assertIsDisplayed()
        rule.runOnIdle { delayRules = false; visible.value = true }
        rule.waitUntil(5_000) { !model.state.busy && model.state.facts != null }
        rule.runOnUiThread { pendingRules!!.resumeWith(Result.success(ApiResult.Success(facts.snapshot))) }
        rule.waitForIdle()
        rule.runOnIdle { assertEquals(1, model.state.pending.size); assertEquals(1, writes) }
        rule.onNodeWithText(text(R.string.workspace_records_attention)).performScrollTo().performClick()
        val readsBeforeAdoption = statusReads
        rule.onNodeWithText(text(R.string.firewall_accept_facts)).performScrollTo().performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isEmpty() }
        rule.runOnIdle { assertEquals(1, writes); assertEquals(readsBeforeAdoption + 1, statusReads); assertNotNull(model.state.facts); assertNull(model.state.problem) }
    }
    private fun submitChangedDefaults() {
        rule.onNodeWithText(text(R.string.firewall_defaults)).performScrollTo().performClick()
        rule.onAllNodesWithText(text(R.string.firewall_reject)).onFirst().performClick()
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        rule.onNodeWithText(text(R.string.firewall_submit)).performClick()
    }
    @Test fun resumedDefaultsKeepDraftButRejectPrePauseSave() {
        show()
        successfulWrite = true
        rule.onNodeWithText(text(R.string.firewall_defaults)).performScrollTo().performClick()
        rule.onAllNodesWithText(text(R.string.firewall_reject)).onFirst().performClick()
        val oldSave = rule.onNodeWithText(text(R.string.common_save))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.mainClock.autoAdvance = false
        try {
            rule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
            rule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
            rule.runOnUiThread { oldSave(); assertNull(model.confirmation); assertEquals(0, writes) }
        } finally { rule.mainClock.autoAdvance = true }
        rule.onAllNodesWithText(text(R.string.firewall_reject)).onFirst().assertIsSelected()
        rule.runOnIdle { oldSave(); assertNull(model.confirmation); assertEquals(0, writes) }
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        rule.runOnIdle { assertEquals("reject", model.confirmation?.change?.incoming) }
        rule.onNodeWithText(text(R.string.firewall_submit)).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.runOnIdle { assertEquals(1, writes); assertEquals("reject", model.state.facts?.policy?.defaultIncomingPolicy) }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { oldSave(); assertNull(model.confirmation); assertEquals(1, writes) }
    }
    @Test fun oldDiscardCallbacksCannotConsumeReopenedDraftDecision() {
        show()
        rule.onNodeWithText(text(R.string.firewall_defaults)).performScrollTo().performClick()
        rule.onAllNodesWithText(text(R.string.firewall_reject)).onFirst().performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        val oldDiscard = rule.onNodeWithText(text(R.string.firewall_discard_action))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        val oldContinue = rule.onNodeWithText(text(R.string.firewall_continue_editing))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.onNodeWithText(text(R.string.firewall_continue_editing)).performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { oldContinue() }
        rule.onNodeWithText(text(R.string.firewall_discard_help)).assertIsDisplayed()
        rule.runOnIdle { oldDiscard(); assertEquals(0, writes) }
        rule.onNodeWithText(text(R.string.firewall_discard_help)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.firewall_continue_editing)).performClick()
        rule.onAllNodesWithText(text(R.string.firewall_reject)).onFirst().assertIsSelected()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText(text(R.string.firewall_discard_action)).performClick()
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.runOnIdle { oldDiscard(); oldContinue(); assertNull(model.confirmation); assertEquals(0, writes) }
    }
    @Test fun successfulDefaultsCloseEditorUsingTheSingleVerification() {
        show()
        val initialReads = statusReads
        successfulWrite = true
        submitChangedDefaults()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.onNode(isDialog()).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.firewall_defaults)).performScrollTo().assertIsEnabled()
        rule.runOnIdle {
            assertEquals(3, statusReads - initialReads)
            assertEquals("reject", model.state.facts?.policy?.defaultIncomingPolicy)
            assertNull(model.state.problem)
            assertTrue(model.state.pending.isEmpty()); assertEquals(1, writes)
        }
    }
    @Test fun knownSuccessWithFailedVerificationClosesDraftAndRequiresExplicitAdoption() {
        show()
        successfulWrite = true; failVerification = true
        submitChangedDefaults()
        rule.waitUntil(5_000) { !model.state.busy && model.state.saved == 1 }
        rule.onNodeWithText(text(R.string.firewall_refresh_failed)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_save)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_dismiss)).performClick()
        rule.onNodeWithText(text(R.string.workspace_records_attention)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.firewall_accept_facts)).performScrollTo().assertIsEnabled()
        rule.runOnIdle { readFailure = null }
        rule.onNodeWithText(text(R.string.firewall_accept_facts)).performClick()
        rule.waitUntil(5_000) { !model.state.busy && model.state.pending.isEmpty() }
        rule.onNodeWithText(text(R.string.workspace_records_empty)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(1, writes); assertEquals("reject", model.state.facts?.policy?.defaultIncomingPolicy) }
    }
    @Test fun repeatedImmediateReadFailureReopensDismissedFeedback() {
        show()
        rule.runOnIdle { cancelRead = true; model.refresh() }
        rule.onNode(isDialog()).assertExists()
        val dismiss = rule.onNodeWithText(text(R.string.common_dismiss)).fetchSemanticsNode().config[SemanticsActions.OnClick].action!!
        rule.runOnIdle { dismiss(); model.refresh() }
        rule.onNode(isDialog()).assertExists()
        rule.onNodeWithText(text(R.string.common_dismiss)).assertIsDisplayed()
        rule.runOnIdle { assertNull(model.state.facts); assertFalse(model.state.busy); assertEquals(0, writes) }
    }

    @Test fun oldCancelCannotDismissReplacementOrReopenedConfirmation() {
        show()
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().performClick()
        val oldCancel = requireNotNull(rule.onNodeWithText(text(R.string.common_cancel))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        val original = requireNotNull(model.confirmation)
        rule.runOnIdle {
            model.requestChange(model.interactionVersion, original.owner, original.expected,
                FirewallChange(FirewallChangeKind.Defaults, incoming = "reject", outgoing = "allow"))
        }
        val replacement = requireNotNull(model.confirmation)
        rule.runOnIdle { oldCancel(); assertSame(replacement, model.confirmation); assertEquals(0, writes) }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertNull(model.confirmation) }
        rule.onNodeWithText(text(R.string.firewall_disable)).performScrollTo().performClick()
        val reopened = requireNotNull(model.confirmation)
        rule.runOnIdle { oldCancel(); assertSame(reopened, model.confirmation); assertEquals(0, writes) }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertNull(model.confirmation) }
    }

    @Test fun windowsRangesPreserveUnknownExclusionAndIndependentReview() {
        currentStatus = FirewallPolicy(null, false, listOf("domain", "public", "private").map {
            FirewallProfile(it, it == "domain", null, null)
        })
        val scope = WindowsFirewallScope(
            WindowsFirewallRange(listOf("Any"), false), WindowsFirewallRange(listOf("192.0.2.8"), true),
            WindowsFirewallRange(listOf("443"), null), WindowsFirewallRange(listOf("51302"), false),
            WindowsFirewallRange(listOf("Ethernet"), false),
            WindowsIdentityFilter(true, null), WindowsIdentityFilter(true, true))
        currentRules = listOf(FirewallRule(1, "allow", "in", "tcp", "—", "—", "—", "Windows",
            "B".repeat(64), "Windows range", "C".repeat(64), windows = scope))
        show()
        rule.onNodeWithText(text(R.string.firewall_defaults)).performScrollTo().assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.firewall_create)).performScrollTo().assertIsEnabled()
        rule.onNode(hasText("Windows range", substring = true)).performScrollTo().performClick()
        listOf(context.getString(R.string.firewall_excluded_range, "192.0.2.8"),
            context.getString(R.string.firewall_unknown_negation, "443"), "51302", "Ethernet",
            context.getString(R.string.firewall_unknown_negation, text(R.string.firewall_application_constraint)),
            context.getString(R.string.firewall_excluded_range, text(R.string.firewall_service_constraint))).forEach {
            rule.onNode(hasText(it, substring = true)).performScrollTo().assertIsDisplayed()
        }
        rule.onNodeWithText(text(R.string.common_delete)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, writes) }
    }

    @Test fun nativeRuleShowsEndpointsAndDoesNotOfferNumberBasedMutation() {
        val target = FirewallRule(7, "allow", "in", "tcp", "2001:db8:1234:5678::1/128", "2001:db8:abcd:ffff::2/128", "5000", "IPv6")
        currentRules = listOf(target)
        show()
        rule.onNode(hasText("7 ·", substring = true)).performScrollTo().performClick()
        listOf(target.source, target.destination, target.port, "TCP", target.addressFamily).forEach { value ->
            rule.onNode(hasText(value, substring = true)).performScrollTo().assertIsDisplayed()
        }
        rule.onNodeWithText(text(R.string.common_delete)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.firewall_submit)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(0, writes); assertNull(model.confirmation) }
    }

    @Test fun editAndRemovalConfirmTheSelectedNativeRuleAndRetireAfterRefresh() {
        verifyRuleReview(R.string.firewall_deny, "deny")
    }

    @Test fun rejectWithResponseReviewsTheResetAndRetiresStaleRemoval() {
        verifyRuleReview(R.string.firewall_reject, "reject")
    }

    private fun verifyRuleReview(choice: Int, action: String) {
        val target = FirewallRule(7, "allow", "in", "tcp", "192.0.2.2", "Anywhere", "18185", "IPv4",
            resourceKey = "A".repeat(64), revision = "B".repeat(64), actions = setOf("update", "remove"),
            native = """{"action":"allow"}""")
        currentRules = listOf(target)
        show()
        rule.onNode(hasText("7 ·", substring = true)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.firewall_edit)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.common_save)).assertIsNotEnabled()
        rule.onNode(hasText(text(choice)) and hasClickAction()).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.common_save)).performClick()
        rule.onNodeWithText(text(R.string.firewall_before)).assertExists()
        rule.onNodeWithText(text(R.string.firewall_after)).assertExists()
        rule.runOnIdle {
            val edit = requireNotNull(model.confirmation).change
            assertEquals(FirewallChangeKind.Update, edit.kind)
            assertEquals(target, edit.original)
            assertEquals(action, edit.rule?.action)
        }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText(text(R.string.firewall_discard_action)).performClick()
        rule.onNodeWithText(text(R.string.firewall_remove)).performScrollTo().performClick()
        val stale = rule.runOnIdle {
            val confirmation = requireNotNull(model.confirmation)
            assertEquals(FirewallChange(FirewallChangeKind.Remove, target), confirmation.change)
            currentRules = listOf(target.copy(resourceKey = "C".repeat(64), revision = "D".repeat(64)))
            model.refresh()
            confirmation
        }
        rule.waitUntil(5_000) { !model.state.busy }
        rule.runOnIdle {
            model.change(stale)
            assertEquals(0, writes)
            assertNull(model.confirmation)
        }
        rule.onNodeWithText(text(R.string.firewall_remove)).assertDoesNotExist()
    }

    private fun captureReview(name: String) {
        rule.onNodeWithText(text(R.string.firewall_confirm)).assertIsDisplayed()
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        automation.waitForIdle(500, 5_000)
        val root = requireNotNull(automation.rootInActiveWindow)
        assertEquals(context.packageName, root.packageName.toString())
        val bitmap = requireNotNull(automation.takeScreenshot())
        try {
            File(context.getExternalFilesDir(null), name).outputStream().use {
                assertTrue(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it))
            }
        } finally { bitmap.recycle() }
    }

}

