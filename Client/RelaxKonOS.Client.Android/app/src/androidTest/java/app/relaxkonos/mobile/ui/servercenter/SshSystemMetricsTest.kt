package app.relaxkonos.mobile.ui.servercenter

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.requiredWidth
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.servercenter.SshDiskSnapshot
import app.relaxkonos.mobile.servercenter.SshSystemSnapshot
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class SshSystemMetricsTest {
    @get:Rule val rule = createComposeRule()

    @Test fun narrowMetricsDistinguishZeroFromUnavailable() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val sample = SshSystemSnapshot(0.0, 0, 0, 60, "",
            listOf(SshDiskSnapshot("missing", 5, 0), SshDiskSnapshot("data", 50, 100)))
        rule.setContent {
            MaterialTheme {
                Column(Modifier.requiredWidth(240.dp)) { SystemMetrics(sample) }
            }
        }
        val cpu = rule.onNodeWithText(context.getString(R.string.home_label_cpu)).fetchSemanticsNode().boundsInRoot
        val memory = rule.onNodeWithText(context.getString(R.string.home_label_memory)).fetchSemanticsNode().boundsInRoot
        assertTrue(memory.top > cpu.bottom && memory.left == cpu.left)
        rule.onAllNodesWithText(context.getString(R.string.ssh_workspace_metric_unavailable)).assertCountEquals(2)
        rule.onNodeWithText(context.getString(R.string.home_value_percent, 0.0)).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.home_value_percent, 50.0)).assertIsDisplayed()
        rule.onAllNodes(SemanticsMatcher.keyIsDefined(SemanticsProperties.ProgressBarRangeInfo),
            useUnmergedTree = true).assertCountEquals(2)
    }
}
