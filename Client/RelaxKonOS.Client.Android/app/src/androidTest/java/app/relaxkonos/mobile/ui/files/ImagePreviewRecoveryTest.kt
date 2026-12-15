package app.relaxkonos.mobile.ui.files

import android.graphics.Bitmap
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.foundation.layout.requiredWidth
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.UiMessage
import kotlinx.coroutines.*
import org.junit.After
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class ImagePreviewRecoveryTest {
    @get:Rule val rule = createComposeRule()
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var preview: ImagePreview by mutableStateOf(ImagePreview.Hidden)
    private val requests = mutableListOf<Boolean>()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun node(id: Int) = rule.onNodeWithText(context.getString(id))
    @After fun cleanup() { rule.runOnUiThread { scope.cancel() } }

    @Test fun changingPaneSizeKeepsTheSameImageDetailAcrossRecomposition() {
        val bitmap = Bitmap.createBitmap(200, 200, Bitmap.Config.ARGB_8888)
        val viewport = ViewerViewport()
        var wide by mutableStateOf(false)
        var transform by mutableStateOf(ViewerTransform(4f, x = 60f, y = -80f))
        rule.setContent {
            BoxWithConstraints(Modifier.requiredSize(if (wide) 300.dp else 100.dp, if (wide) 150.dp else 200.dp)) {
                viewport.layout(constraints.maxWidth.toFloat(), constraints.maxHeight.toFloat(), bitmap, transform) {
                    transform = it
                }
            }
        }
        rule.runOnIdle { wide = true }
        rule.runOnIdle {
            assertEquals(90f, transform.x, 1f)
            assertEquals(-120f, transform.y, 1f)
            wide = false
        }
        rule.runOnIdle {
            assertEquals(60f, transform.x, 1f)
            assertEquals(-80f, transform.y, 1f)
        }
    }

    @Test fun pinchKeepsTheDetailAtTheFingerMidpoint() {
        val bitmap = Bitmap.createBitmap(200, 200, Bitmap.Config.ARGB_8888)
        var transform by mutableStateOf(ViewerTransform())
        rule.setContent {
            Box(Modifier.requiredSize(240.dp).testTag("photo").viewerGestures(bitmap,
                { transform }, { transform = it }, { error("Unexpected image switch") }))
        }
        var anchorY = 0f
        rule.onNodeWithTag("photo").performTouchInput {
            anchorY = -center.y / 2
            val pivot = center.copy(y = center.y + anchorY)
            val span = androidx.compose.ui.geometry.Offset(center.x / 5, 0f)
            pinch(start0 = pivot - span, end0 = pivot - span * 4f,
                start1 = pivot + span, end1 = pivot + span * 4f)
        }
        rule.runOnIdle {
            assertTrue(transform.zoom > 1.5f)
            assertEquals(transform.toString(), anchorY, (anchorY - transform.y) / transform.zoom, 1f)
        }
    }

    @Test fun swipeSwitchesOnlyAfterOneHorizontalTouchAtFit() {
        val bitmap = Bitmap.createBitmap(240, 240, Bitmap.Config.ARGB_8888)
        var transform by mutableStateOf(ViewerTransform())
        val switches = mutableListOf<Int>()
        rule.setContent {
            Box(Modifier.requiredSize(240.dp).testTag("page").viewerGestures(bitmap,
                { transform }, { transform = it }, { switches.add(it) }))
        }
        val page = rule.onNodeWithTag("page")
        page.performTouchInput {
            swipeUp()
            swipe(center, center.copy(x = center.x * .8f))
            down(centerRight)
            moveTo(center)
        }
        rule.runOnIdle { assertTrue(switches.isEmpty()) }
        page.performTouchInput { up() }
        rule.runOnIdle { assertEquals(listOf(1), switches) }
        page.performTouchInput { swipeRight() }
        rule.runOnIdle {
            assertEquals(listOf(1, -1), switches)
            transform = ViewerTransform(3f)
        }
        page.performTouchInput { swipeLeft() }
        rule.runOnIdle {
            assertTrue(transform.x < 0f)
            assertEquals(listOf(1, -1), switches)
        }
    }

    @Test fun doubleTapZoomsAtTheTouchedRowAndRestoresFit() {
        val bitmap = Bitmap.createBitmap(100, 400, Bitmap.Config.ARGB_8888)
        var transform by mutableStateOf(ViewerTransform())
        rule.setContent {
            Box(Modifier.requiredSize(200.dp).testTag("canvas").viewerGestures(bitmap,
                { transform }, { transform = it }, { error("Unexpected image switch") }))
        }
        rule.onNodeWithTag("canvas").performTouchInput { doubleClick(center.copy(y = center.y / 2)) }
        rule.runOnIdle {
            assertEquals(4f, transform.zoom)
            assertTrue(transform.y > 0f)
        }
        val beforeDrag = rule.runOnIdle { transform.y }
        rule.onNodeWithTag("canvas").performTouchInput { swipeUp() }
        rule.runOnIdle {
            assertTrue(transform.y < beforeDrag)
            assertEquals(4f, transform.zoom)
        }
        rule.onNodeWithTag("canvas").performTouchInput { doubleClick() }
        rule.runOnIdle { assertEquals(ViewerTransform(), transform) }
    }

    @Test fun switchingImagesReplacesTheThumbnailAndPreservesDownloadProgress() {
        val bitmap = Bitmap.createBitmap(16, 12, Bitmap.Config.ARGB_8888)
        var name by mutableStateOf("first.png")
        var transfer by mutableStateOf(ImagePreview.Downloading(25, 100, bitmap))
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1.6f)) {
                MaterialTheme {
                    Box(Modifier.requiredSize(280.dp, 104.dp)) { DownloadingImage(name, transfer) }
                }
            }
        }
        rule.onNodeWithContentDescription("first.png").assertIsDisplayed().assertHasNoClickAction()
        rule.onNode(hasProgressBarRangeInfo(ProgressBarRangeInfo(.25f, 0f..1f))).assertIsDisplayed()
        rule.runOnIdle { transfer = ImagePreview.Downloading(99_999_999, 100_000_000, bitmap) }
        rule.onNode(hasProgressBarRangeInfo(ProgressBarRangeInfo(Math.nextDown(1f), 0f..1f))).assertIsDisplayed()
        rule.runOnIdle {
            name = "second.png"
            transfer = ImagePreview.Downloading(0, 200)
        }
        rule.onNodeWithContentDescription("first.png").assertDoesNotExist()
        rule.onNodeWithContentDescription("second.png").assertDoesNotExist()
        node(R.string.files_preview_loading).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { transfer = ImagePreview.Downloading(150, 200, bitmap) }
        rule.onNodeWithContentDescription("second.png").assertIsDisplayed().assertHasNoClickAction()
        node(R.string.files_preview_loading).assertDoesNotExist()
        rule.onNode(hasProgressBarRangeInfo(ProgressBarRangeInfo(.75f, 0f..1f))).assertIsDisplayed()
    }

    @Test fun largeTextKeepsAllTransformTargetsAndShortFailuresReachable() {
        var failure by mutableStateOf(false)
        var elevation by mutableStateOf(true)
        var transform by mutableStateOf(ViewerTransform(zoom = 8f))
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 2f)) {
                MaterialTheme {
                    if (failure) {
                        Column(Modifier.requiredSize(280.dp, 104.dp)) {
                            ViewerFailure(ImagePreview.Unavailable(UiMessage(R.string.files_preview_failed), elevation)) {
                                requests.add(it)
                            }
                        }
                    } else {
                        Column(Modifier.requiredWidth(280.dp)) {
                            ViewerCommands("preview.png", 0, 1, transform, true, {}, { transform = it }, {})
                        }
                    }
                }
            }
        }
        fun action(id: Int) = rule.onNodeWithContentDescription(context.getString(id))
        val commands = listOf(R.string.files_image_zoom_out, R.string.files_image_zoom_in,
            R.string.files_image_fit, R.string.files_image_rotate_left, R.string.files_image_rotate)
        val bounds = commands.map { action(it).assertIsDisplayed().fetchSemanticsNode().boundsInRoot }
        assertTrue(bounds.all { it.width >= 48f && it.height >= 48f })
        assertTrue(bounds.last().right - bounds.first().left <= 280f)
        rule.onNodeWithContentDescription(context.getString(R.string.files_image_zoom, 800)).assertIsDisplayed()
        action(R.string.files_image_rotate_left).performClick()
        rule.runOnIdle { assertEquals(ViewerTransform(turns = 3), transform) }
        action(R.string.files_image_rotate).performClick()
        rule.runOnIdle { assertEquals(ViewerTransform(), transform) }
        action(R.string.files_image_rotate).performClick()
        rule.runOnIdle {
            assertEquals(1, transform.turns)
            failure = true
        }
        node(R.string.files_preview_failed).performScrollTo().assertIsDisplayed()
        node(R.string.files_preview_authorize).performScrollTo().assertIsDisplayed()
        rule.runOnIdle { assertTrue(requests.isEmpty()) }
        node(R.string.files_preview_authorize).performClick()
        rule.runOnIdle {
            assertEquals(listOf(true), requests)
            elevation = false
        }
        node(R.string.files_preview_authorize).assertDoesNotExist()
        node(R.string.common_retry).performScrollTo().assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(listOf(true, false), requests) }
    }

    @Test fun wideToolbarSharesOneRowAndKeepsKeyboardFocusWhenStacked() {
        var width by mutableStateOf(720.dp)
        var ready by mutableStateOf(true)
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1f)) {
                MaterialTheme {
                    Column(Modifier.requiredWidth(width)) {
                        ViewerCommands("very-long-name".repeat(10), 1, 3, ViewerTransform(), ready, {}, {}, {})
                    }
                }
            }
        }
        fun action(id: Int) = rule.onNodeWithContentDescription(context.getString(id))
        val rotate = action(R.string.files_image_rotate)
        val previous = action(R.string.files_image_previous)
        val close = action(R.string.common_close)
        fun bounds(node: SemanticsNodeInteraction) = node.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        assertEquals(bounds(rotate).center.y, bounds(close).center.y, 1f)
        assertTrue(bounds(rotate).right <= bounds(previous).left)
        val edge = bounds(close).right
        rotate.performSemanticsAction(androidx.compose.ui.semantics.SemanticsActions.RequestFocus)
        rule.runOnIdle { width = 400.dp }
        assertTrue(bounds(rotate).top >= bounds(close).bottom)
        rotate.assertIsFocused()
        rule.runOnIdle { width = 720.dp }
        rotate.assertIsFocused()
        assertEquals(bounds(rotate).center.y, bounds(close).center.y, 1f)
        rule.runOnIdle { ready = false }
        rotate.assertDoesNotExist()
        assertEquals(edge, bounds(close).right, 1f)
    }

    @Test fun toolbarReflowsWithoutLosingRotationOrHidingTheLastAction() {
        var width by mutableStateOf(400.dp)
        var transform by mutableStateOf(ViewerTransform())
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(1f, 1f)) {
                MaterialTheme {
                    Column(Modifier.requiredWidth(width)) {
                        ViewerCommands("image.png", 0, 2, transform, true, {}, { transform = it }, {})
                    }
                }
            }
        }
        fun action(id: Int) = rule.onNodeWithContentDescription(context.getString(id))
        val zoom = rule.onNodeWithContentDescription(context.getString(R.string.files_image_zoom, 100))
        val left = action(R.string.files_image_rotate_left)
        val right = action(R.string.files_image_rotate)
        val start = action(R.string.files_image_zoom_out).fetchSemanticsNode().boundsInRoot.left
        val end = right.fetchSemanticsNode().boundsInRoot.right
        val closeEdge = action(R.string.common_close).fetchSemanticsNode().boundsInRoot.right
        assertEquals(closeEdge - 200f, (start + end) / 2, 1f)
        assertEquals(left.fetchSemanticsNode().boundsInRoot.center.y, zoom.fetchSemanticsNode().boundsInRoot.center.y, 1f)
        left.performClick()
        rule.runOnIdle { width = 260.dp }
        assertTrue(zoom.fetchSemanticsNode().boundsInRoot.bottom <= left.fetchSemanticsNode().boundsInRoot.top)
        right.assertIsDisplayed()
        rule.runOnIdle { width = 210.dp }
        right.performScrollTo().assertIsDisplayed().performClick()
        rule.runOnIdle { assertEquals(ViewerTransform(), transform) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun keyboardControlsWorkFromTheViewerAndItsButtons() {
        var transform by mutableStateOf(ViewerTransform())
        var ready by mutableStateOf(true)
        val switches = mutableListOf<Int>()
        val jumps = mutableListOf<Boolean>()
        val viewport = ViewerViewport()
        val bitmap = Bitmap.createBitmap(200, 100, Bitmap.Config.ARGB_8888)
        var closed = 0
        rule.setContent {
            MaterialTheme {
                Column(Modifier.testTag("viewer").viewerShortcuts(ready, viewport, { transform }, { transform = it },
                    { switches.add(it) }, { jumps.add(it) }, { closed++ })) {
                    viewport.layout(200f, 100f, bitmap, transform) { transform = it }
                    ViewerCommands("test.png", 1, 3, transform, ready, { switches.add(it) }, { transform = it }, { closed++ })
                }
            }
        }
        val viewer = rule.onNodeWithTag("viewer")
        viewer.assertIsFocused().performKeyInput { pressKey(Key.Equals) }
        rule.runOnIdle { assertEquals(1.25f, transform.zoom, .001f) }
        viewer.performKeyInput { pressKey(Key.Minus) }
        rule.runOnIdle { assertEquals(1f, transform.zoom, .001f) }
        val close = rule.onNodeWithContentDescription(context.getString(R.string.common_close))
        close.performSemanticsAction(androidx.compose.ui.semantics.SemanticsActions.RequestFocus)
        close.assertIsFocused().performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.R) } }
        rule.runOnIdle { assertEquals(1, transform.turns) }
        close.performKeyInput { pressKey(Key.Equals); pressKey(Key.F) }
        rule.runOnIdle { assertEquals(ViewerTransform(turns = 1), transform) }
        close.performKeyInput { withKeyDown(Key.CtrlLeft) { withKeyDown(Key.ShiftLeft) { pressKey(Key.R) } } }
        rule.runOnIdle { assertEquals(ViewerTransform(), transform); transform = ViewerTransform(4f, turns = 1) }
        close.performKeyInput {
            withKeyDown(Key.CtrlLeft) {
                pressKey(Key.DirectionRight)
                pressKey(Key.DirectionDown)
            }
        }
        rule.runOnIdle {
            assertEquals(0f, transform.x, .01f)
            assertEquals(-12.5f, transform.y, .01f)
        }
        close.performKeyInput {
            withKeyDown(Key.CtrlLeft) { withKeyDown(Key.ShiftLeft) { pressKey(Key.DirectionUp) } }
        }
        rule.runOnIdle {
            assertEquals(150f, transform.y, .01f)
        }
        close.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.Zero) } }
        rule.runOnIdle {
            assertEquals(ViewerTransform(turns = 1), transform)
            transform = ViewerTransform()
            ready = false
        }
        close.performKeyInput {
            withKeyDown(Key.CtrlLeft) { pressKey(Key.R) }
            pressKey(Key.Equals)
            pressKey(Key.PageDown)
            pressKey(Key.PageUp)
            pressKey(Key.MoveEnd)
            pressKey(Key.MoveHome)
            withKeyDown(Key.ShiftLeft) { pressKey(Key.MoveHome) }
            pressKey(Key.Escape)
        }
        rule.runOnIdle {
            assertEquals(ViewerTransform(), transform)
            assertEquals(listOf(1, -1), switches)
            assertEquals(listOf(true, false), jumps)
            assertEquals(1, closed)
        }
    }

    @Test fun narrowViewerKeepsCommandsVisibleAndRespectsBounds() {
        var transform by mutableStateOf(ViewerTransform(zoom = 8f, x = 100f, y = -50f))
        var index by mutableStateOf(0)
        var count by mutableStateOf(2)
        var ready by mutableStateOf(true)
        var closed = false
        rule.setContent {
            CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                MaterialTheme {
                    Column(Modifier.requiredWidth(320.dp)) {
                        ViewerCommands("Image".repeat(40), index, count, transform, ready,
                            { index += it }, { transform = it }, { closed = true })
                    }
                }
            }
        }
        fun action(id: Int) = rule.onNodeWithContentDescription(context.getString(id))
        action(R.string.files_image_previous).assertIsNotEnabled()
        action(R.string.files_image_zoom_in).assertIsNotEnabled()
        action(R.string.files_image_zoom_out).performClick()
        rule.runOnIdle {
            assertEquals(80f, transform.x, .01f)
            assertEquals(-40f, transform.y, .01f)
        }
        rule.onNodeWithContentDescription(context.getString(R.string.files_image_zoom, 640)).assertIsDisplayed()
        action(R.string.files_image_fit).performClick().assertIsNotEnabled()
        action(R.string.files_image_rotate).assertIsDisplayed().performClick()
        rule.runOnIdle {
            assertEquals(ViewerTransform(turns = 1), transform)
            transform = ViewerTransform(zoom = .25f)
        }
        action(R.string.files_image_zoom_out).assertIsNotEnabled()
        action(R.string.files_image_next).performClick().assertIsNotEnabled()
        rule.runOnIdle { ready = false }
        action(R.string.files_image_rotate).assertDoesNotExist()
        action(R.string.files_image_rotate_left).assertDoesNotExist()
        action(R.string.files_image_previous).assertIsEnabled()
        rule.runOnIdle { index = -1 }
        rule.onNodeWithText(context.getString(R.string.files_image_position, 0, 2)).assertDoesNotExist()
        action(R.string.files_image_next).assertDoesNotExist()
        rule.runOnIdle { index = 0; count = 1 }
        action(R.string.files_image_previous).assertDoesNotExist()
        action(R.string.files_image_next).assertDoesNotExist()
        action(R.string.common_close).assertIsDisplayed().performClick()
        rule.runOnIdle { assertTrue(closed) }
    }

    private fun show(onRead: suspend (Boolean) -> Unit) {
        rule.setContent {
            MaterialTheme {
                PreviewActions(preview, {}, { authorize ->
                    requests += authorize
                    preview = ImagePreview.Downloading(0, null)
                    scope.launch {
                        ImagePreviewRequest({ true }, {
                            preview = ImagePreview.Unavailable(UiMessage(R.string.files_preview_failed), false)
                        }).run { onRead(authorize) }
                    }
                })
            }
        }
    }

    @Test fun cancelledRetryReturnsActionAndNeverAuthorizesOrReplaysAutomatically() {
        rule.runOnUiThread {
            preview = ImagePreview.Unavailable(UiMessage(R.string.files_preview_failed), false)
        }
        show { throw CancellationException("private detail") }
        node(R.string.common_retry).assertIsDisplayed().performClick()
        rule.waitUntil(5_000) { requests.size == 1 && preview is ImagePreview.Unavailable }
        node(R.string.common_retry).assertIsDisplayed()
        node(R.string.files_preview_authorize).assertDoesNotExist()
        rule.onNodeWithText("private detail", substring = true).assertDoesNotExist()
        rule.runOnIdle { assertEquals(listOf(false), requests) }
        node(R.string.common_retry).performClick()
        rule.waitUntil(5_000) { requests.size == 2 && preview is ImagePreview.Unavailable }
        rule.runOnIdle { assertEquals(listOf(false, false), requests) }
    }

    @Test fun authorizationRequiresItsButtonAndLoadingRemovesSubmissionActions() {
        val pending = CompletableDeferred<Unit>()
        rule.runOnUiThread {
            preview = ImagePreview.Unavailable(UiMessage(R.string.files_preview_elevation), true)
        }
        show { pending.await() }
        node(R.string.common_retry).assertDoesNotExist()
        rule.runOnIdle { assertTrue(requests.isEmpty()) }
        node(R.string.files_preview_authorize).assertIsDisplayed().performClick()
        rule.waitUntil(5_000) { preview is ImagePreview.Downloading }
        node(R.string.files_preview_authorize).assertDoesNotExist()
        node(R.string.common_retry).assertDoesNotExist()
        rule.runOnIdle { assertEquals(listOf(true), requests) }
        rule.runOnUiThread { pending.completeExceptionally(CancellationException()) }
        rule.waitUntil(5_000) { preview is ImagePreview.Unavailable }
        node(R.string.common_retry).assertIsDisplayed()
        node(R.string.files_preview_authorize).assertDoesNotExist()
        rule.runOnIdle { assertEquals(listOf(true), requests) }
    }
}
