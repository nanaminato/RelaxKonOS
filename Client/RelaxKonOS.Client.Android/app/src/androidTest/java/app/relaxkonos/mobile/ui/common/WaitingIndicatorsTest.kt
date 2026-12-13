package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import org.junit.Rule
import org.junit.Test

@OptIn(ExperimentalTestApi::class)
class WaitingIndicatorsTest {
    private val scale = mutableFloatStateOf(1f)
    @get:Rule val rule = createComposeRule(effectContext = object : MotionDurationScale {
        override val scaleFactor get() = scale.floatValue
    })

    @Test fun motionChangesKeepWaitingSemanticsAndDimensions() {
        rule.setContent {
            MaterialTheme {
                Column(Modifier.testTag(if (waitingMotionEnabled()) "animated" else "static")) {
                    Box(Modifier.testTag("barSlot")) {
                        WaitingBar(Modifier.width(128.dp).testTag("bar"))
                    }
                    WaitingSpinner(Modifier.size(14.dp).testTag("spinner"), strokeWidth = 2.dp)
                }
            }
        }
        for (value in listOf(1f, 0f, 0.5f)) {
            rule.runOnIdle { scale.floatValue = value }
            rule.onNodeWithTag(if (value == 0f) "static" else "animated").assertIsDisplayed()
            val waiting = hasProgressBarRangeInfo(ProgressBarRangeInfo.Indeterminate)
            rule.onNodeWithTag("bar").assert(waiting)
            rule.onNodeWithTag("barSlot").assertHeightIsEqualTo(4.dp)
            rule.onNodeWithTag("spinner").assert(waiting).assertWidthIsEqualTo(14.dp)
        }
    }
}
