package app.relaxkonos.mobile.ui.common

import android.os.Bundle
import android.view.accessibility.AccessibilityNodeInfo
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.unit.dp
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.more.HelpContent
import app.relaxkonos.mobile.ui.more.MobileApplicationsContent
import app.relaxkonos.mobile.ui.more.MobileFeatureCatalog
import org.junit.Rule
import org.junit.Test

/** Verify the Android bridge independently of the Compose semantics matcher. */
@SdkSuppress(minSdkVersion = 30)
class CatalogAccessibilityTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val size = Modifier.requiredSize(320.dp, 420.dp)
    private val capabilities = setOf(ServerCapabilities.FILES)

    @Test fun applications() {
        val item = CatalogApplication("files", "Files", "Remote files", DesktopIcons.navFiles) { error("Opened app") }
        verify("Files", rule.activity.getString(R.string.catalog_match_count, 0, 1),
            rule.activity.getString(R.string.catalog_match_count, 1, 1)) {
            ApplicationCatalog(listOf(item), size)
        }
    }

    @Test fun features() {
        val owner = SessionState.Active("server", "https://example.invalid", "alice", "Work",
            capabilities, "Linux", ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "a")
        val total = MobileFeatureCatalog.entries.count { it.available(capabilities) }
        verify(rule.activity.getString(R.string.help_files), rule.activity.getString(R.string.mobile_apps_match_count, 0, total),
            rule.activity.getString(R.string.mobile_apps_match_count, 1, total)) {
            MobileApplicationsContent(owner, null, size, { error("Opened settings") }) { error("Opened feature") }
        }
    }

    @Test fun help() {
        val total = MobileFeatureCatalog.entries.count { it.available(capabilities) }
        verify(rule.activity.getString(R.string.help_tasks_title), rule.activity.getString(R.string.help_match_count, 0),
            rule.activity.getString(R.string.help_match_count, total)) {
            HelpContent(null, { error("Opened server center") }, size, capabilities) { error("Opened feature") }
        }
    }

    private fun verify(query: String, emptyStatus: String, status: String, content: @Composable () -> Unit) {
        rule.setContent { MaterialTheme { content() } }
        rule.verifySearchAccessibility(query, emptyStatus, status)
    }
}

internal fun androidx.compose.ui.test.junit4.ComposeContentTestRule.verifySearchAccessibility(
    query: String, emptyStatus: String, status: String,
) {
    // AccessibilityNodeInfo.stateDescription is available from Android 11.
    if (android.os.Build.VERSION.SDK_INT < 30) return
    val instrumentation = InstrumentationRegistry.getInstrumentation()
    val automation = instrumentation.uiAutomation
    val packageName = instrumentation.targetContext.packageName
    val clearLabel = instrumentation.targetContext.getString(R.string.catalog_clear_search)
    onNode(hasSetTextAction()).let { if (!it.isDisplayed()) it.performScrollTo() }
    fun nodes(): List<AccessibilityNodeInfo> = buildList {
        fun visit(node: AccessibilityNodeInfo) {
            if (!node.refresh()) return
            if (node.isVisibleToUser) add(node)
            repeat(node.childCount) { node.getChild(it)?.let(::visit) }
        }
        automation.rootInActiveWindow?.takeIf { it.packageName == packageName }?.let(::visit)
    }
    waitUntil(5_000) { nodes().any { it.isEditable } }
    val field = nodes().single { it.isEditable }
    check(field.performAction(AccessibilityNodeInfo.ACTION_FOCUS) || field.isFocused)
    fun replace(text: String, expected: String) {
        val current = nodes().single { it.isEditable }
        check(current.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
            putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, text)
        }))
        waitForIdle()
        automation.waitForIdle(300, 5_000)
        onNode(hasSetTextAction()).assertTextContains(text)
        val visible = nodes()
        check(visible.single { it.isEditable }.text?.contains(text) == true)
        check(visible.count { it.stateDescription?.toString() == expected } == 1) {
            "Expected one status: $expected, found " + visible.mapNotNull { it.stateDescription }
        }
    }
    replace("no-such-result-7842", emptyStatus)
    replace(query, status)
    val results = nodes()
    check(results.none { it.stateDescription?.toString() == emptyStatus })
    val icon = results.single { it.contentDescription?.toString() == clearLabel }
    val clear = generateSequence(icon) { it.parent }.first { it.isClickable }
    check(clear.performAction(AccessibilityNodeInfo.ACTION_CLICK))
    waitUntil(5_000) {
        val after = nodes()
        after.any { it.isEditable && it.text?.contains(query) != true && it.stateDescription == null } &&
            after.none { it.contentDescription?.toString() == clearLabel || it.stateDescription?.toString() == status }
    }
}
