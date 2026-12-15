package app.relaxkonos.mobile.ui.manage.components

import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ModulePackagePlan
import app.relaxkonos.mobile.core.net.ModuleStoreItem
import app.relaxkonos.mobile.core.net.ModuleStorePage
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import app.relaxkonos.mobile.core.net.ServerModuleFact
import app.relaxkonos.mobile.core.net.ServerModulePlan
import app.relaxkonos.mobile.core.net.ServerModuleResidencyPolicy
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ServerModuleBrowserTest {
    @Test fun factsDistinguishPendingChangesAndMissingMeasurements() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val policy = ServerModuleResidencyPolicy("KeepLoaded", 45)
        val fact = mutableStateOf(module("test", true).copy(desiredEnabled = false, desiredPolicy = policy))
        rule.setContent { androidx.compose.foundation.layout.Column { ServerModuleFacts(fact.value, true) } }
        val target = context.getString(R.string.server_modules_target, text(R.string.server_modules_disabled))
        val delay = context.getString(R.string.server_modules_delay, text(R.string.server_modules_strategy_keep_loaded), 45)
        val leases = context.getString(R.string.server_modules_leases, 0)
        rule.onNodeWithText(target, substring = true).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.server_modules_restart_needed), substring = true).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.server_modules_target_policy, delay)).assertIsDisplayed()
        rule.onNodeWithText(leases).assertDoesNotExist()
        rule.runOnIdle { fact.value = fact.value.copy(effectiveEnabled = false, restartRequired = false,
            activeLeases = 0, effectivePolicy = policy) }
        rule.onNodeWithText(text(R.string.server_modules_disabled)).assertIsDisplayed()
        rule.onNodeWithText(leases).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.server_modules_target_policy, delay)).assertDoesNotExist()
        rule.onNodeWithText(context.getString(R.string.server_modules_current_policy, delay)).assertIsDisplayed()
    }

    @Test fun mixedPoliciesRequireExplicitValuesAndDiscardCancelledEdits() {
        val first = module("one", false)
        val second = module("two", false).copy(desiredPolicy = ServerModuleResidencyPolicy("KeepLoaded", 60))
        val targets = mutableStateOf(listOf(first, second))
        var preview: Pair<String, Int>? = null
        rule.setContent {
            if (targets.value.isNotEmpty()) ServerModulePolicyDialog(targets.value, false,
                onDismiss = { targets.value = emptyList() }, onPreview = { strategy, grace -> preview = strategy to grace })
        }
        val field = rule.onNode(hasSetTextAction())
        val confirm = rule.onNodeWithText(text(R.string.server_modules_policy_preview))
        rule.onNodeWithText(text(R.string.server_modules_mixed_policy)).assertExists()
        field.performTextReplacement("0")
        confirm.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.server_modules_strategy_keep_loaded)).performScrollTo().performClick()
        confirm.assertIsEnabled()
        field.performTextReplacement("604801")
        confirm.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.server_modules_grace_range)).assertExists()
        field.performTextReplacement("604800")
        confirm.performClick()
        rule.runOnIdle { assertEquals("KeepLoaded" to 604800, preview) }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        field.assertDoesNotExist()
        rule.runOnIdle { targets.value = listOf(first) }
        field.assert(hasText("300"))
        rule.onNodeWithText(text(R.string.server_modules_strategy_idle_delayed)).assertIsSelected()
    }

    @Test fun reviewReflectsRestartAndGuardsConfirmation() {
        val plan = mutableStateOf(ServerModulePlan("id", "service", "2035-01-01T00:00:00Z",
            emptyList(), emptyList(), emptyList(), "{}", "Wake", listOf("module"), false))
        val expired = mutableStateOf(false)
        val busy = mutableStateOf(false)
        var calls = 0
        rule.setContent {
            ServerModuleReviewDialog(plan.value, busy.value, expired.value, onDismiss = {}) { calls++ }
        }
        val confirm = rule.onNodeWithText(text(R.string.server_modules_apply_wake))
        val restart = rule.onNodeWithText(text(R.string.server_modules_restart_note))
        restart.assertDoesNotExist()
        confirm.performClick()
        rule.runOnIdle {
            assertEquals(1, calls)
            busy.value = true
        }
        confirm.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsNotEnabled()
        rule.runOnIdle {
            busy.value = false
            plan.value = plan.value.copy(restartRequired = true, blockers = listOf("dependency"))
        }
        restart.performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("dependency", substring = true).assertExists()
        confirm.assertIsNotEnabled()
        rule.runOnIdle {
            plan.value = plan.value.copy(blockers = emptyList())
            expired.value = true
        }
        rule.onNodeWithText(text(R.string.server_modules_expired)).performScrollTo().assertIsDisplayed()
        confirm.assertIsNotEnabled()
    }

    @Test fun packageReviewShowsTrustDetailsAndPreventsResubmission() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val digest = "ac".repeat(32)
        val plan = mutableStateOf(ModulePackagePlan("id", "files", "2.3", "store", "owner", digest,
            "2035-01-01T00:00:00Z", "linux-x64", emptyList(), null, "{}"))
        val expired = mutableStateOf(false)
        var calls = 0
        rule.setContent {
            ModulePackageReviewDialog("service", plan.value, false, expired.value, onDismiss = {}) { calls++ }
        }
        val confirm = rule.onNodeWithText(context.getString(R.string.module_packages_apply_version, "2.3"))
        rule.onNodeWithText(context.getString(R.string.module_packages_source, "store")).assertExists()
        rule.onNodeWithText(context.getString(R.string.module_packages_publisher, "owner")).assertExists()
        rule.onNodeWithText(digest).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.module_packages_no_permissions)).performScrollTo().assertIsDisplayed()
        confirm.performClick()
        rule.runOnIdle { assertEquals(1, calls); expired.value = true }
        confirm.assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.server_modules_expired)).performScrollTo().assertIsDisplayed()
        rule.runOnIdle {
            expired.value = false
            plan.value = plan.value.copy(privileges = listOf("read-files"), operationId = "op1")
        }
        rule.onNodeWithText(text(R.string.module_packages_no_permissions)).assertDoesNotExist()
        rule.onNodeWithText("read-files").assertExists()
        rule.onNodeWithText(context.getString(R.string.module_packages_submitted, "op1")).performScrollTo().assertIsDisplayed()
        confirm.assertIsNotEnabled()
    }

    @Test fun trustedSearchUsesServerOffsetsAndDropsStaleResults() {
        val requests = mutableListOf<Pair<String, Int>>()
        lateinit var deliver: (ModuleStorePage) -> Unit
        val item = ModuleStoreItem("source", "release", "files", "1", "linux-x64", 2048, listOf("blocked"))
        val first = ModuleStorePage(listOf(item), 17, emptyList())
        val last = ModuleStorePage(emptyList(), null, emptyList())
        rule.setContent {
            androidx.compose.foundation.layout.Column(Modifier.verticalScroll(rememberScrollState())) {
                ModuleStoreBrowser(true, { query, offset, result ->
                    requests.add(query to offset)
                    deliver = result
                }, { fail("Blocked package") })
            }
        }
        val field = rule.onNode(hasSetTextAction())
        field.performTextReplacement(" files ")
        field.performImeAction()
        rule.runOnIdle { assertEquals("files" to 0, requests.last()); deliver(first) }
        rule.onNodeWithText(text(R.string.module_packages_preview)).assertIsNotEnabled()
        val next = rule.onNodeWithText(text(R.string.module_packages_more))
        val previous = rule.onNodeWithText(text(R.string.module_packages_previous))
        previous.assertIsNotEnabled()
        next.performScrollTo().performClick()
        rule.runOnIdle { assertEquals("files" to 17, requests.last()); deliver(last) }
        rule.onNodeWithText(text(R.string.module_packages_empty)).assertExists()
        next.assertIsNotEnabled()
        previous.performScrollTo().performClick()
        rule.runOnIdle { assertEquals("files" to 0, requests.last()) }
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performClick()
        rule.runOnIdle { deliver(first) }
        next.assertDoesNotExist()
        rule.onNodeWithText(text(R.string.module_packages_preview)).assertDoesNotExist()
    }

    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private fun module(id: String, pending: Boolean) = ServerModuleFact(
        id, "service", true, true, pending, "revision", "generation", "1.0", null, null, null,
        emptyList(), emptyList(), null, null, allowedActions = setOf("Wake"),
    )

    @Test fun wideCatalogKeepsListAndSelectedDetailsSeparate() {
        val rows = listOf(module("first", false), module("second", true))
        val detail = mutableStateOf<String?>("second")
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f)) {
                MaterialTheme {
                    ServerModuleBrowser(rows, false, emptySet(), detail.value, { detail.value = it },
                        {}, Modifier.size(800.dp, 500.dp), controls = {}, actions = {},
                        filters = androidx.compose.runtime.remember { ServerModuleFilters() })
                }
            }
        }
        rule.onAllNodesWithText("second").assertCountEquals(2)
        rule.onNode(hasSetTextAction()).performTextReplacement("first")
        rule.onAllNodes(hasText("first") and !hasSetTextAction()).assertCountEquals(2)
        rule.onNodeWithText("second").assertDoesNotExist()
        rule.runOnIdle { assertNull(detail.value) }
    }

    @Test fun headerAndSystemBackUnwindDetailsThenFiltersWithoutLeavingThePage() {
        val filters = ServerModuleFilters().apply { query = "test"; pending = true }
        val detail = mutableStateOf<String?>("test.monitor")
        val dialog = mutableStateOf(true)
        var exits = 0
        rule.setContent {
            MaterialTheme {
                androidx.activity.compose.BackHandler(dialog.value) { dialog.value = false }
                ServerModuleHeader(filters, detail.value, !dialog.value, { detail.value = null }, { exits++ })
            }
        }
        fun systemBack() = rule.runOnIdle { rule.activity.onBackPressedDispatcher.onBackPressed() }
        val back = rule.onNodeWithContentDescription(text(R.string.common_back))
        systemBack()
        rule.runOnIdle { assertFalse(dialog.value); assertEquals("test.monitor", detail.value) }
        back.performClick()
        rule.runOnIdle { assertNull(detail.value); assertEquals("test", filters.query) }
        systemBack()
        rule.runOnIdle { assertEquals("", filters.query); assertTrue(filters.pending) }
        back.performClick()
        rule.runOnIdle { assertFalse(filters.pending); assertEquals(0, exits) }
        back.performClick()
        rule.runOnIdle { assertEquals(1, exits) }
    }

    @Test fun searchLeavesDetailsAndClearsBothFiltersWithoutChangingSelection() {
        val rows = listOf(module("test.files", false), module("test.monitor", true))
        val detail = mutableStateOf<String?>("test.monitor")
        val selection = mutableStateOf(emptySet<String>())
        rule.setContent {
            MaterialTheme {
                ServerModuleBrowser(rows, false, selection.value, detail.value, { detail.value = it },
                    { selection.value = it }, Modifier.size(320.dp, 320.dp),
                    controls = { Text("controls") }, actions = { Text("actions") },
                    filters = androidx.compose.runtime.remember { ServerModuleFilters() })
            }
        }
        rule.onNodeWithText("test.files").assertDoesNotExist()
        rule.onNodeWithText("actions").assertDoesNotExist()
        val search = rule.onNode(hasSetTextAction())
        search.performTextReplacement("ＦＩＬＥＳ　test")
        rule.runOnIdle { assertNull(detail.value) }
        rule.onNodeWithText("test.files").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.server_modules_pending)).performScrollTo().performClick()
        rule.onNodeWithText(text(R.string.server_modules_no_matches)).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performClick()
        rule.onNodeWithText("test.files").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("test.monitor").performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertTrue(selection.value.isEmpty()); selection.value = setOf("test.monitor") }
        search.performTextReplacement("files")
        rule.onNodeWithText("actions").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText("test.monitor", substring = true).performScrollTo().assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(setOf("test.monitor"), selection.value)
            selection.value += "removed"
        }
        rule.onNodeWithText("actions").assertDoesNotExist()
    }
}
