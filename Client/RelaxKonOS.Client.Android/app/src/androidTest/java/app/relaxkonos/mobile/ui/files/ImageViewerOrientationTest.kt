package app.relaxkonos.mobile.ui.files

import android.content.pm.ActivityInfo
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Color
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.performKeyInput
import androidx.compose.ui.test.pressKey
import androidx.compose.ui.test.withKeyDown
import androidx.activity.compose.setContent
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.lifecycle.ViewModelProvider
import app.relaxkonos.mobile.MainActivity
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Rule
import org.junit.Test
import kotlin.math.min

@OptIn(ExperimentalTestApi::class)
class ImageViewerOrientationTest {
    @get:Rule val rule = createAndroidComposeRule<MainActivity>()

    @Test fun systemRotationKeepsTheDetailInTheFullScreenDialog() {
        val activity = rule.activity
        val original = activity.requestedOrientation
        val model = rule.runOnUiThread { ViewModelProvider(activity)[FilesViewModel::class.java] }
        // At 6x, offsets (+1/4, -1/3) of the fitted side put source point (198, 240) at center.
        val bitmap = Bitmap.createBitmap(432, 432, Bitmap.Config.ARGB_8888).apply {
            eraseColor(Color.BLACK)
            for (x in 196..200) for (y in 238..242) setPixel(x, y, Color.GREEN)
        }
        fun checkRenderedDetail() {
            val frame = rule.onNodeWithContentDescription("detail.png").captureToImage().asAndroidBitmap()
            assertEquals(Color.GREEN, frame.getPixel(frame.width / 2, frame.height / 2))
            assertEquals(Color.BLACK, frame.getPixel(frame.width / 4, frame.height / 2))
        }
        val viewport = model.viewerViewport
        fun orient(landscape: Boolean) {
            rule.runOnUiThread {
                activity.requestedOrientation = if (landscape) ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE
                    else ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
            }
            rule.waitUntil(10_000) {
                rule.runOnUiThread {
                    val expected = if (landscape) Configuration.ORIENTATION_LANDSCAPE else Configuration.ORIENTATION_PORTRAIT
                    activity.resources.configuration.orientation == expected && min(viewport.width, viewport.height) > 0 &&
                        (viewport.width > viewport.height) == landscape
                }
            }
            rule.waitForIdle()
            assertSame(activity, rule.activity)
            rule.onNodeWithContentDescription("detail.png").assertIsDisplayed()
        }
        try {
            rule.runOnUiThread {
                activity.setContent {
                    MaterialTheme {
                        ImageViewerDialog(model, "detail.png", ImagePreview.Ready(null, bitmap), 0, 1)
                    }
                }
            }
            orient(false)
            rule.runOnIdle {
                val side = min(viewport.width, viewport.height)
                model.changeViewerTransform(ViewerTransform(6f, x = side / 4, y = -side / 3))
            }
            rule.waitForIdle()
            checkRenderedDetail()
            for (landscape in listOf(true, false)) {
                orient(landscape)
                checkRenderedDetail()
                val image = rule.onNodeWithContentDescription("detail.png")
                image.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.DirectionRight) } }
                rule.waitForIdle()
                val shifted = image.captureToImage().asAndroidBitmap()
                assertEquals(Color.BLACK, shifted.getPixel(shifted.width / 2, shifted.height / 2))
                image.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.DirectionLeft) } }
                rule.waitForIdle()
                checkRenderedDetail()
                rule.runOnIdle {
                    val side = min(viewport.width, viewport.height)
                    assertEquals(6f, model.viewerTransform.zoom)
                    assertEquals(side / 4, model.viewerTransform.x, 1f)
                    assertEquals(-side / 3, model.viewerTransform.y, 1f)
                }
            }
        } finally {
            rule.runOnUiThread { activity.requestedOrientation = original }
        }
    }
}
