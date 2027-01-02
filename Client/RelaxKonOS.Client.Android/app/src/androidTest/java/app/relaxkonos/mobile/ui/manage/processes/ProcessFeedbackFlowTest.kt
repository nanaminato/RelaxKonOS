package app.relaxkonos.mobile.ui.manage.processes

import app.relaxkonos.mobile.core.auth.SessionState
import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.lifecycle.ViewModelStore
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.ElevationRepository
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import app.relaxkonos.mobile.data.SystemRepository
import app.relaxkonos.mobile.data.RecentOperationJournal
import app.relaxkonos.mobile.ui.manage.ManageViewModel
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.common.*
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ProcessFeedbackFlowTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val store = ViewModelStore()
    private lateinit var model: ManageViewModel
    private lateinit var inputMode: androidx.compose.ui.input.InputModeManager
    private lateinit var session: AuthSession
    private val recent = RecentOperationJournal { (session.state.value as? SessionState.Active)?.sessionInstanceId }
    private val currentOperations get() = recent.entriesFor((session.state.value as SessionState.Active).sessionInstanceId).value
    private val process = RemoteProcess(42, "review-process", 0.0, 10, null, 1, "2026-10-01T00:00:00Z")
    private var listedProcesses = listOf(process)
    private var total: Int? = null
    private val pages = mutableListOf<Int>()
    private var failFirstRead = true
    private var readError: Int? = null
    private var failPage: Int? = null
    private var reads = 0
    private val delayedSearch = kotlinx.coroutines.CompletableDeferred<Unit>()
    private val queries = mutableListOf<String?>()
    private var kills = 0
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private fun show(compact: Boolean = false, wide: Boolean = false, controller: Boolean = true, onBack: (() -> Unit)? = null) {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val gateway = object : RelaxKonGateway by app.container.gateway {
            override suspend fun login(serverUrl: String, identifier: String, password: CharArray) = ApiResult.Success(
                LoginSession("review", "review", ServerDescriptor("linux", setOf(ServerCapabilities.PROCESSES)),
                    AuthTokens("test-access", "test-refresh", null, null), userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111", controller = controller))
            override suspend fun queryProcesses(serverUrl: String, accessToken: String, page: Int, pageSize: Int,
                filter: String?, sort: ProcessSort, descending: Boolean, elevated: Boolean): ApiResult<ProcessPage> {
                pages.add(page)
                queries.add(filter)
                reads++
                if (filter == "pending-query") {
                    kotlinx.coroutines.withContext(kotlinx.coroutines.NonCancellable) { delayedSearch.await() }
                    return ApiResult.Success(ProcessPage(emptyList(), 0, process.startTime!!))
                }
                if (page == failPage) return ApiResult.Problem(503, "test", null)
                readError?.let { return ApiResult.Problem(it, "test", null) }
                if (reads == 1 && failFirstRead) error("private process provider detail")
                return ApiResult.Success(ProcessPage(listedProcesses, total ?: listedProcesses.size, process.startTime!!))
            }
            override suspend fun killProcess(serverUrl: String, accessToken: String, pid: Int, expectedStartTime: String, elevated: Boolean): ApiResult<ProcessKillResult> {
                assertEquals(42, pid); kills++; error("private process provider detail")
            }
        }
        session = AuthSession(gateway)
        runBlocking { session.login(ServerConnectionIdentityRules.direct("https://process-review.invalid"), "review", "test".toCharArray()) {} }
        rule.runOnUiThread {
            model = ManageViewModel(session, SystemRepository(gateway, session), recent, ElevationRepository(gateway, session, app.container.vault, app.container.usageMemory), ElevationAnswerProvider.Declines)
            store.put("manage", model)
        }
        rule.setContent { MaterialTheme {
            inputMode = androidx.compose.ui.platform.LocalInputModeManager.current
            if (wide) {
                CompositionLocalProvider(LocalDensity provides Density(1f, 1f)) {
                    Box(Modifier.requiredSize(960.dp, 640.dp)) { ProcessesContent(model, onBack) }
                }
            } else if (compact) {
                val density = LocalDensity.current
                CompositionLocalProvider(LocalDensity provides Density(density.density, 1.6f)) {
                    Box(Modifier.requiredSize(360.dp, 640.dp)) { ProcessesContent(model, null) }
                }
            } else ProcessesContent(model, null, Modifier.safeDrawingPadding())
        } }
    }
    @After fun cleanup() { rule.runOnUiThread { store.clear() } }
    @Test fun readExceptionCanRetryWithoutExposingPrivateDetailsOrEndingAProcess() {
        show()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processMessage != null }
        rule.waitUntil(5_000) { rule.onAllNodesWithText(text(R.string.common_retry)).fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithText("private process provider detail", substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.manage_processes_empty)).assertDoesNotExist()
        rule.runOnIdle { assertEquals(R.string.manage_processes_read_failed, model.processReadIssue) }
        rule.onNodeWithText(text(R.string.common_retry)).performClick()
        rule.waitUntil(5_000) { reads == 2 && model.processMessage == null && !model.processesLoading }
        rule.runOnIdle { assertEquals(0, kills) }
    }
    @Test fun failedRefreshWithdrawsConfirmationAndBlocksOldDetailsUntilRetry() {
        failFirstRead = false
        show(compact = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.runOnIdle { model.selectProcess(process); model.requestKill(process) }
        rule.onNodeWithText(confirmationSummary()).assertIsDisplayed()
        rule.runOnIdle { readError = 503; model.loadProcesses() }
        rule.waitUntil(5_000) { model.processMessage != null && !model.processesLoading }
        rule.onNodeWithText(confirmationSummary()).assertDoesNotExist()
        rule.runOnIdle {
            model.dismissProcessMessage()
            assertEquals(process, model.processSelected)
            model.requestKill(process)
            assertNull(model.killTarget)
            model.confirmKill()
            assertEquals(0, kills)
        }
        rule.onNodeWithText(text(R.string.manage_processes_stale)).assertIsDisplayed()
        val action = hasClickAction() and hasText(text(R.string.manage_processes_kill))
        rule.onNodeWithTag("process-details").performScrollToNode(action)
        rule.onNode(action).assertIsNotEnabled()
        rule.runOnIdle { readError = null; model.loadProcesses() }
        rule.waitUntil(5_000) { !model.processesLoading && model.processReadIssue == null }
        rule.onNodeWithTag("process-details").performScrollToNode(action)
        rule.onNode(action).assertIsEnabled()
        rule.onNodeWithText(text(R.string.manage_processes_stale)).assertDoesNotExist()
    }

    @Test fun deniedReadRemovesOldFactsAndDoesNotShowAnEmptySearch() {
        failFirstRead = false
        show()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.runOnIdle {
            model.selectProcess(process)
            readError = 403
            model.loadProcesses()
        }
        rule.waitUntil(5_000) { model.processMessage != null && !model.processesLoading }
        rule.runOnIdle {
            model.dismissProcessMessage()
            assertNull(model.processSelected)
            assertNull(model.processSampledAt)
            assertTrue(model.processItems.isEmpty())
            assertEquals(0, kills)
        }
        rule.onNodeWithText(text(R.string.manage_processes_access_denied)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.manage_processes_empty)).assertDoesNotExist()
    }

    @Test fun unknownTerminationFeedbackRetryOnlyReadsAndDoesNotRepeatTheWrite() {
        failFirstRead = false
        show()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.runOnIdle { model.requestKill(process); model.confirmKill() }
        rule.waitUntil(5_000) { model.killMessage != null }
        rule.waitUntil(5_000) { rule.onAllNodesWithText(text(R.string.manage_processes_kill_unknown)).fetchSemanticsNodes().isNotEmpty() }
        rule.onNodeWithText(text(R.string.manage_processes_kill_unknown)).assertIsDisplayed()
        rule.onNodeWithText("private process provider detail", substring = true).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.common_retry)).performClick()
        rule.waitUntil(5_000) { reads == 2 && !model.processesLoading }
        rule.runOnIdle { assertEquals(1, kills); assertNotNull(model.killMessage); assertTrue(currentOperations.isEmpty()) }
        rule.onNodeWithText(text(R.string.manage_processes_kill_unknown)).assertIsDisplayed()
    }
    @Test fun sameAccountReloginClosesSearchAndSortWithoutApplyingTheDraft() {
        failFirstRead = false
        show(wide = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.onNodeWithContentDescription(text(R.string.manage_processes_filter)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("old draft")
        rule.onNodeWithText(text(R.string.manage_processes_sort_cpu)).performClick()
        val sortOption = rule.onNodeWithText(text(R.string.manage_processes_sort_memory))
        sortOption.assertIsDisplayed()
        rule.runOnIdle {
            runBlocking { session.login(ServerConnectionIdentityRules.direct("https://process-review.invalid"), "review", "test".toCharArray()) {} }
        }
        rule.waitUntil(5_000) { model.processItems.isEmpty() }
        sortOption.assertDoesNotExist()
        field.assertDoesNotExist()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.onNodeWithContentDescription(text(R.string.manage_processes_filter)).performClick()
        field.assertTextContains("")
        rule.runOnIdle {
            assertEquals("", model.processFilter)
            assertNull(model.appliedFilter)
            assertEquals(listOf(null, null), queries)
        }
    }

    @Test fun sameAccountReloginClearsOldConfirmationAndFactsWithoutSending() {
        failFirstRead = false
        show()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        lateinit var previous: SessionState.Active
        rule.runOnIdle {
            model.requestKill(process); assertNotNull(model.killTarget)
            previous = session.state.value as SessionState.Active
            runBlocking { session.login(ServerConnectionIdentityRules.direct("https://process-review.invalid"), "review", "test".toCharArray()) {} }
        }
        rule.waitUntil(5_000) { model.killTarget == null && model.processItems.isEmpty() }
        rule.runOnIdle {
            model.confirmKill()
            assertNotEquals(previous.sessionInstanceId, (session.state.value as SessionState.Active).sessionInstanceId)
            assertEquals(0, kills); assertTrue(currentOperations.isEmpty())
        }
    }
    private fun confirmationSummary() = InstrumentationRegistry.getInstrumentation().targetContext.getString(
        R.string.manage_processes_kill_instance_message, process.name, process.pid, process.startTime)
    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardSearchOpensRefocusesAndClearsFromTheToolbar() {
        failFirstRead = false
        show(wide = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        val refresh = rule.onNodeWithContentDescription(text(R.string.common_refresh))
        val field = rule.onNode(hasSetTextAction())
        fun find() {
            rule.runOnIdle { inputMode.requestInputMode(androidx.compose.ui.input.InputMode.Keyboard) }
            refresh.performSemanticsAction(SemanticsActions.RequestFocus)
            refresh.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
            field.assertIsFocused()
        }
        find()
        field.performTextInput("app")
        find()
        field.performTextInput("replacement")
        rule.runOnIdle { assertEquals("replacement", model.processFilter); assertEquals(1, reads) }
        field.performKeyInput { pressKey(Key.Escape) }
        rule.runOnIdle { assertEquals("", model.processFilter); assertEquals(1, reads) }
        field.performTextInput("worker")
        field.performImeAction()
        rule.waitUntil(5_000) { reads == 2 && !model.processesLoading }
        find()
        field.performTextInput("other")
        rule.runOnIdle {
            assertEquals("other", model.processFilter)
            assertEquals("worker", model.appliedFilter)
            assertEquals(2, reads)
        }
        field.performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.F5) } }
        rule.runOnIdle { assertEquals(2, reads) }
        field.performKeyInput { pressKey(Key.F5) }
        rule.waitUntil(5_000) { reads == 3 && !model.processesLoading }
        field.assertIsFocused().assertTextContains("other")
        rule.runOnIdle {
            assertEquals("worker", model.appliedFilter)
            assertEquals(listOf(null, "worker", "worker"), queries)
        }
        refresh.performSemanticsAction(SemanticsActions.RequestFocus)
        refresh.performKeyInput { pressKey(Key.Escape) }
        rule.waitUntil(5_000) { reads == 4 && !model.processesLoading }
        field.assertIsFocused()
        rule.runOnIdle { assertEquals(listOf(null, "worker", "worker", null), queries) }
    }

    @Test fun changedQuerySupersedesAReadButRepeatedSubmitDoesNotRestartIt() {
        failFirstRead = false
        show(wide = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.onNodeWithContentDescription(text(R.string.manage_processes_filter)).performClick()
        val field = rule.onNode(hasSetTextAction())
        val submit = rule.onNodeWithText(text(R.string.common_search))
        field.performTextInput("pending-query")
        submit.performClick()
        try {
            rule.waitUntil(5_000) { reads == 2 && model.readingProcesses }
            field.performTextReplacement(" pending-query ")
            submit.assertIsNotEnabled()
            field.performImeAction()
            rule.runOnIdle { assertEquals(2, reads) }
            field.performTextReplacement("worker")
            submit.assertIsEnabled()
            field.performImeAction()
            rule.waitUntil(5_000) { reads == 3 && !model.processesLoading }
        } finally {
            delayedSearch.complete(Unit)
        }
        field.assertTextContains("worker")
        rule.runOnIdle {
            assertEquals(listOf(null, "pending-query", "worker"), queries)
            assertEquals("worker", model.appliedFilter)
            assertEquals(listedProcesses, model.processItems)
            assertNull(model.processSelected)
            assertEquals(0, kills)
        }
    }

    @Test fun backDuringSearchRestoresListAndIgnoresLateEmptyResult() {
        failFirstRead = false
        var exits = 0
        show(wide = true, onBack = { exits++ })
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.onNodeWithContentDescription(text(R.string.manage_processes_filter)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("pending-query")
        field.performImeAction()
        try {
            rule.waitUntil(5_000) { reads == 2 && model.readingProcesses }
            rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
            field.assertDoesNotExist()
            rule.waitUntil(5_000) { reads == 3 && !model.processesLoading }
        } finally {
            delayedSearch.complete(Unit)
        }
        rule.runOnIdle {
            assertEquals(listOf(null, "pending-query", null), queries)
            assertEquals(listedProcesses, model.processItems)
            assertEquals(null, model.appliedFilter)
            assertEquals(0, exits)
            assertEquals(0, kills)
        }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun backAndEscapeCollapseSearchBeforeLeavingProcesses() {
        failFirstRead = false
        var exits = 0
        show(wide = true, onBack = { exits++ })
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        val toggle = rule.onNodeWithContentDescription(text(R.string.manage_processes_filter))
        val field = rule.onNode(hasSetTextAction())
        val back = rule.onNodeWithContentDescription(text(R.string.common_back))
        toggle.performClick()
        rule.runOnIdle { inputMode.requestInputMode(androidx.compose.ui.input.InputMode.Keyboard) }
        field.assertIsFocused().performKeyInput { pressKey(Key.Escape) }
        field.assertDoesNotExist()
        toggle.assertIsFocused().performClick()
        field.performTextInput("draft")
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        field.assertDoesNotExist()
        rule.runOnIdle { assertEquals("", model.processFilter); assertEquals(1, reads) }
        toggle.performClick()
        field.performTextInput("worker")
        field.performImeAction()
        rule.waitUntil(5_000) { reads == 2 && !model.processesLoading }
        back.performClick()
        field.assertDoesNotExist()
        rule.waitUntil(5_000) { reads == 3 && !model.processesLoading }
        rule.runOnIdle { assertEquals(0, exits); assertEquals(listOf(null, "worker", null), queries) }
        back.performClick()
        rule.runOnIdle { assertEquals(1, exits); assertEquals(0, kills) }
    }

    @Test fun shrinkingResultKeepsTheLastSnapshotUntilCorrectedPageSucceeds() {
        failFirstRead = false
        total = 101
        show(wide = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.runOnIdle { model.loadProcesses(3) }
        rule.waitUntil(5_000) { model.processPage == 3 && !model.processesLoading }
        rule.runOnIdle {
            model.selectProcess(process)
            total = 51
            listedProcesses = emptyList()
            failPage = 2
            model.loadProcesses()
        }
        rule.waitUntil(5_000) { model.processMessage != null && !model.processesLoading }
        rule.runOnIdle {
            assertEquals(listOf(1, 3, 3, 2), pages)
            assertEquals(3, model.processPage)
            assertEquals(101, model.processTotalCount)
            assertEquals(listOf(process), model.processItems)
            assertEquals(process, model.processSelected)
            assertEquals(2, model.failedProcessPage)
            assertEquals(R.string.manage_processes_stale, model.processReadIssue)
            failPage = null
            listedProcesses = listOf(process.copy(pid = 77))
        }
        rule.onNodeWithText(text(R.string.common_retry)).performClick()
        rule.waitUntil(5_000) { model.processPage == 2 && !model.processesLoading }
        rule.runOnIdle {
            assertEquals(listOf(1, 3, 3, 2, 2), pages)
            assertEquals(51, model.processTotalCount)
            assertEquals(77, model.processItems.single().pid)
            assertNull(model.processSelected)
            assertNull(model.processReadIssue)
            assertNull(model.failedProcessPage)
            assertEquals(0, kills)
        }
    }

    @Test fun retryReadsTheFailedPageAndAnEmptySnapshotDoesNotReload() {
        failFirstRead = false
        total = 51
        show()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { reads == 1 && !model.processesLoading }
        readError = 503
        val next = text(R.string.manage_processes_next)
        rule.onNode(hasText(next) or hasContentDescription(next)).performClick()
        rule.waitUntil(5_000) { reads == 2 && !model.processesLoading }
        val error = InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.manage_processes_page_failed, 2)
        rule.onNodeWithText(error).assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(1, model.processPage)
            assertEquals(listOf(process), model.processItems)
            readError = null
            listedProcesses = listOf(process.copy(pid = 81))
        }
        rule.onNodeWithText(text(R.string.common_retry)).performClick()
        rule.waitUntil(5_000) { reads == 3 && !model.processesLoading }
        rule.onNodeWithText(error).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(listOf(1, 2, 2), pages)
            assertEquals(2, model.processPage)
            assertEquals(81, model.processItems.single().pid)
            total = 0
            listedProcesses = emptyList()
            model.loadProcesses()
        }
        rule.waitUntil(5_000) { !model.processesLoading }
        rule.runOnIdle {
            assertEquals(1, model.processPage)
            assertEquals(listOf(1, 2, 2, 2), pages)
            assertEquals(0, kills)
        }
        rule.onNodeWithText(text(R.string.manage_processes_empty)).assertIsDisplayed()
    }

    @Test fun filteredEmptyResultNamesTheAppliedQueryAndClearsOnlyOnce() {
        failFirstRead = false
        show(compact = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.onNodeWithContentDescription(text(R.string.manage_processes_filter)).performClick()
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("worker")
        rule.onNodeWithText(text(R.string.manage_processes_showing_all)).assertIsDisplayed()
        field.performImeAction()
        rule.waitUntil(5_000) { reads == 2 && !model.processesLoading }
        field.performTextReplacement("missing")
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        rule.onNodeWithText(context.getString(R.string.manage_processes_showing_filter, "worker")).assertIsDisplayed()
        listedProcesses = emptyList()
        field.performImeAction()
        rule.waitUntil(5_000) { reads == 3 && !model.processesLoading }
        field.performTextReplacement("draft")
        rule.onNodeWithText(context.getString(R.string.manage_processes_no_matches, "missing")).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.manage_processes_empty)).assertDoesNotExist()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performClick()
        rule.waitUntil(5_000) { reads == 4 && !model.processesLoading }
        field.assertIsFocused()
        rule.onNodeWithText(text(R.string.manage_processes_empty)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(listOf(null, "worker", "missing", null), queries)
            assertEquals("", model.processFilter)
            assertEquals(0, kills)
        }
    }

    @Test fun closingSearchDropsDraftAndOnlyReloadsAppliedFilters() {
        failFirstRead = false
        show(compact = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        val field = rule.onNode(hasSetTextAction())
        val open = rule.onNodeWithContentDescription(text(R.string.manage_processes_filter))
        val close = rule.onNodeWithContentDescription(text(R.string.taskmanager_close_filter))
        open.performClick()
        field.assertIsFocused().performTextInput("worker")
        field.performImeAction()
        rule.waitUntil(5_000) { reads == 2 && !model.processesLoading }
        field.performTextClearance()
        rule.onNodeWithContentDescription(text(R.string.catalog_clear_search)).performClick()
        rule.waitUntil(5_000) { reads == 3 && !model.processesLoading }
        field.assertIsFocused().performTextInput("draft")
        close.performClick()
        field.assertDoesNotExist()
        rule.runOnIdle { assertEquals("", model.processFilter); assertEquals(3, reads) }
        open.performClick()
        field.performTextInput("server")
        field.performImeAction()
        rule.waitUntil(5_000) { reads == 4 && !model.processesLoading }
        close.performClick()
        rule.waitUntil(5_000) { reads == 5 && !model.processesLoading }
        field.assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(listOf(null, "worker", null, "server", null), queries)
            assertEquals(0, kills)
        }
    }

    @Test fun compactPagerOnlyAppearsForMultiplePagesOutsideDetails() {
        failFirstRead = false
        total = 51
        show(compact = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        val next = rule.onNodeWithContentDescription(text(R.string.manage_processes_next))
        val previous = rule.onNodeWithContentDescription(text(R.string.manage_processes_previous))
        previous.assertIsDisplayed().assertIsNotEnabled()
        next.assertIsDisplayed().assertIsEnabled()
        rule.onNodeWithText(process.name).performClick()
        rule.onNodeWithTag("process-details").assertIsDisplayed()
        next.assertDoesNotExist()
        previous.assertDoesNotExist()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        next.performClick()
        rule.waitUntil(5_000) { model.processPage == 2 }
        next.assertIsNotEnabled()
        rule.runOnIdle { total = 1 }
        previous.performClick()
        rule.waitUntil(5_000) { model.processPage == 1 && !model.processesLoading }
        next.assertDoesNotExist()
        previous.assertDoesNotExist()
        rule.runOnIdle { assertEquals(listOf(1, 2, 1), pages) }
    }

    @Test fun clearingFilterReloadsTheBrowsedPageAndRestoresItsScrollWithoutSelecting() {
        failFirstRead = false
        total = 70
        val rows = (51..70).map { process.copy(pid = it, name = "worker-$it") }
        show(wide = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.runOnIdle { listedProcesses = rows; model.loadProcesses(2) }
        rule.waitUntil(5_000) { model.processPage == 2 }
        rule.onNodeWithContentDescription(text(R.string.manage_processes_filter)).performClick()
        val field = rule.onNode(hasSetTextAction())
        rule.onNode(hasScrollToIndexAction()).performScrollToNode(hasText("worker-68"))
        val row = rule.onNodeWithText("worker-68")
        row.performScrollTo().assertIsDisplayed()
        val top = row.fetchSemanticsNode().boundsInRoot.top
        rule.runOnIdle { listedProcesses = emptyList(); total = 0 }
        field.performTextInput("missing")
        field.performImeAction()
        rule.waitUntil(5_000) { model.appliedFilter == "missing" && !model.processesLoading }
        rule.runOnIdle { listedProcesses = rows; total = 70 }
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performClick()
        rule.waitUntil(5_000) { model.appliedFilter == null && !model.processesLoading }
        rule.runOnIdle {
            assertEquals(listOf(1, 2, 1, 2), pages)
            assertEquals(2, model.processPage)
            assertNull(model.processSelected)
            assertEquals(0, kills)
        }
        assertEquals(top, row.assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top, 2f)
        rule.onNodeWithText("worker-51").assertDoesNotExist()
    }

    @Test fun clearingSearchCorrectsAShrunkenPageAndForgetsItAfterSorting() {
        failFirstRead = false
        total = 101
        show(wide = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.runOnIdle { model.loadProcesses(3) }
        rule.waitUntil(5_000) { model.processPage == 3 }
        fun submit(query: String) {
            rule.runOnIdle { model.updateProcessFilter(query); model.searchProcesses() }
            rule.waitUntil(5_000) { !model.processesLoading }
        }
        submit("worker")
        rule.runOnIdle { total = 75 }
        submit("")
        rule.runOnIdle {
            assertEquals(listOf(3, 2), pages.takeLast(2))
            assertEquals(2, model.processPage)
        }
        submit("worker")
        rule.runOnIdle { model.toggleProcessDirection() }
        rule.waitUntil(5_000) { !model.processesLoading }
        submit("")
        rule.runOnIdle {
            assertEquals(1, pages.last())
            assertEquals(1, model.processPage)
            assertNull(model.processSelected)
            assertEquals(0, kills)
        }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun compactKeyboardEscapeReturnsToTheSameProcess() {
        failFirstRead = false
        listedProcesses = listOf(process, process.copy(pid = 43, name = "another-worker"))
        show(compact = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.size == 2 }
        rule.runOnIdle { inputMode.requestInputMode(androidx.compose.ui.input.InputMode.Keyboard) }
        val row = rule.onNodeWithText("another-worker")
        row.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
        row.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
        val details = rule.onNodeWithTag("process-details")
        details.assertIsDisplayed().performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.Escape) } }
        details.assertIsDisplayed().performKeyInput { pressKey(Key.Escape) }
        details.assertDoesNotExist()
        row.assertIsFocused().performKeyInput { pressKey(Key.DirectionUp) }
        rule.onNodeWithText(process.name).assertIsFocused()
        rule.runOnIdle { assertNull(model.processSelected); assertEquals(1, reads); assertEquals(0, kills) }
    }

    @Test fun returningFromProcessDetailsKeepsTheScrolledListPosition() {
        failFirstRead = false
        listedProcesses = (1..20).map { process.copy(pid = it, name = "worker-$it") }
        show(compact = true)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.size == 20 }
        rule.onNodeWithContentDescription(text(R.string.manage_processes_filter)).performClick()
        val draft = rule.onNode(hasSetTextAction())
        draft.assertIsDisplayed().performTextInput("worker")
        rule.onNode(hasScrollAction() and hasScrollToIndexAction()).performScrollToNode(hasText("worker-17"))
        val row = rule.onNodeWithText("worker-17")
        row.performScrollTo().assertIsDisplayed()
        val before = row.fetchSemanticsNode().boundsInRoot.top
        row.performClick()
        rule.onNodeWithTag("process-details").assertIsDisplayed()
        draft.assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.taskmanager_close_filter)).assertDoesNotExist()
        rule.onNodeWithContentDescription(text(R.string.common_refresh)).assertIsDisplayed()
        rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        draft.assertTextContains("worker").assertIsNotFocused()
        row.assertIsDisplayed()
        assertEquals(before, row.fetchSemanticsNode().boundsInRoot.top, 2f)
        rule.runOnIdle {
            assertNull(model.processSelected)
            assertEquals(0, kills)
            assertEquals(1, reads)
        }
        row.assertIsDisplayed()
        rule.runOnIdle { model.searchProcesses() }
        rule.waitUntil(5_000) { !model.processesLoading && model.appliedFilter == "worker" }
        rule.onNodeWithText("worker-1").assertIsDisplayed()
        row.assertDoesNotExist()
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun splitKeyboardCloseReturnsToTheOriginatingProcess() {
        failFirstRead = false
        listedProcesses = listOf(process, process.copy(pid = 43, name = "another-worker"))
        var exits = 0
        show(wide = true, onBack = { exits++ })
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.size == 2 }
        rule.runOnIdle { inputMode.requestInputMode(androidx.compose.ui.input.InputMode.Keyboard) }
        val row = rule.onNodeWithText("another-worker")
        row.performScrollTo().performSemanticsAction(SemanticsActions.RequestFocus)
        fun openAndClose(key: Key) {
            row.assertIsFocused().performKeyInput { pressKey(Key.Enter) }
            val close = rule.onNodeWithContentDescription(text(R.string.taskmanager_close_details))
            close.performSemanticsAction(SemanticsActions.RequestFocus)
            close.assertIsFocused().performKeyInput { withKeyDown(Key.ShiftLeft) { pressKey(Key.Escape) } }
            close.assertIsFocused().performKeyInput { pressKey(key) }
            rule.onNodeWithTag("process-details").assertDoesNotExist()
            row.assertIsFocused()
        }
        openAndClose(Key.Escape)
        openAndClose(Key.Enter)
        row.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        rule.onNode(hasSetTextAction()).assertIsFocused().performTextInput("worker")
        row.performSemanticsAction(SemanticsActions.RequestFocus)
        openAndClose(Key.Escape)
        rule.runOnIdle {
            assertEquals("worker", model.processFilter)
            assertNull(model.processSelected)
            assertEquals(0, exits)
            assertEquals(1, reads)
            assertEquals(0, kills)
        }
    }

    @Test fun splitProcessDetailsStartAtTopAndHeaderBackLeavesWorkspace() {
        failFirstRead = false
        listedProcesses = listOf(process, process.copy(pid = 43, name = "another-worker"))
        var exits = 0
        show(wide = true, onBack = { exits++ })
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.size == 2 }
        rule.onNodeWithText(process.name).performClick()
        rule.onNodeWithTag("process-details").performScrollToNode(hasText(text(R.string.manage_processes_kill)))
        val close = rule.onNodeWithContentDescription(text(R.string.taskmanager_close_details))
        close.assertIsDisplayed()
        rule.onNodeWithTag("process-identity").assertIsDisplayed().assertTextContains("42", substring = true)
        rule.onNodeWithText("another-worker").performClick()
        rule.onNodeWithTag("process-identity").assertTextContains("43", substring = true)
        rule.onNode(hasText("another-worker") and hasAnyAncestor(hasTestTag("process-details"))).assertIsDisplayed()
        close.performClick()
        rule.runOnIdle { assertNull(model.processSelected); assertEquals(0, exits) }
        rule.onNodeWithText("another-worker").performClick()
        rule.onNodeWithContentDescription(text(R.string.common_back)).performClick()
        rule.runOnIdle { assertEquals(1, exits); assertEquals(43, model.processSelected?.pid); assertEquals(0, kills) }
    }

    @Test fun observerCanInspectButCannotEnableAdministratorOrTerminate() {
        failFirstRead = false
        show(wide = true, controller = false)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.onNodeWithText(text(R.string.taskmanager_administrator_mode)).assertIsNotEnabled()
        rule.onNodeWithText(process.name).performClick()
        val kill = hasClickAction() and hasText(text(R.string.manage_processes_kill))
        rule.onNodeWithTag("process-details").performScrollToNode(kill)
        rule.onNode(kill).assertIsDisplayed().assertIsNotEnabled()
        rule.runOnIdle { assertNull(model.killTarget); assertEquals(0, kills) }
    }
    @Test fun listOpensDetailsAndCancellingTerminationReturnsWithoutWriting() {
        checkListDetailsAndCancel(compact = false)
    }
    @Test fun narrowLargeFontKeepsDetailsTerminationAndReturnReachable() {
        checkListDetailsAndCancel(compact = true)
    }
    private fun checkListDetailsAndCancel(compact: Boolean) {
        failFirstRead = false
        show(compact, wide = !compact)
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.onNodeWithText(process.name).performClick()
        val details = rule.onNodeWithTag("process-details")
        details.performScrollToNode(hasClickAction() and hasText(text(R.string.manage_processes_kill)))
        rule.onNode(hasClickAction() and hasText(text(R.string.manage_processes_kill))).performClick()
        rule.onNodeWithText(confirmationSummary()).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.waitUntil(5_000) { model.killTarget == null }
        rule.onNodeWithTag("process-identity").assertIsDisplayed().assertTextContains("42", substring = true)
        val close = rule.onNodeWithContentDescription(text(R.string.taskmanager_close_details))
        if (compact) {
            close.assertDoesNotExist()
            rule.onNodeWithContentDescription(text(R.string.common_back)).assertIsDisplayed().performClick()
        } else close.assertIsDisplayed().performClick()
        rule.runOnIdle { assertNull(model.processSelected); assertEquals(0, kills) }
        rule.onNodeWithText(process.name).assertIsDisplayed()
    }
    @Test fun refreshedMissingOrReusedProcessWithdrawsVisibleConfirmationWithoutSending() {
        failFirstRead = false
        show()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        for (replacement in listOf(emptyList(), listOf(process.copy(startTime = "2026-10-01T00:00:01Z")))) {
            rule.runOnIdle { listedProcesses = listOf(process); model.loadProcesses() }
            rule.waitUntil(5_000) { !model.processesLoading }
            rule.runOnIdle { model.requestKill(process) }
            rule.onNodeWithText(confirmationSummary()).assertIsDisplayed()
            rule.runOnIdle { listedProcesses = replacement; model.loadProcesses() }
            rule.waitUntil(5_000) { model.killTarget == null && !model.processesLoading }
            rule.onNodeWithText(confirmationSummary()).assertDoesNotExist()
            rule.runOnIdle { model.confirmKill(); assertEquals(0, kills) }
        }
    }
    @Test fun sameInstanceMetricsRefreshRetainsVisibleSummaryAndConfirmSendsOnce() {
        failFirstRead = false
        show()
        rule.runOnIdle { model.startProcessObserving() }
        rule.waitUntil(5_000) { model.processItems.isNotEmpty() }
        rule.runOnIdle { model.requestKill(process) }
        rule.onNodeWithText(confirmationSummary()).assertIsDisplayed()
        rule.runOnIdle { listedProcesses = listOf(process.copy(cpuPercent = 25.0)); model.loadProcesses() }
        rule.waitUntil(5_000) { !model.processesLoading && reads == 2 }
        rule.onNodeWithText(confirmationSummary()).assertIsDisplayed()
        rule.onNode(hasClickAction() and hasText(text(R.string.manage_processes_kill))).performClick()
        rule.waitUntil(5_000) { model.killMessage != null && !model.processesLoading }
        rule.onNodeWithText(confirmationSummary()).assertDoesNotExist()
        rule.runOnIdle { model.confirmKill(); assertEquals(1, kills); assertTrue(currentOperations.isEmpty()) }
    }
}
