package app.relaxkonos.mobile.ui.files

import org.junit.Assert.*
import org.junit.Test

class ViewerTransformTest {
    @Test fun leftRotationFitsAndReversesClockwiseRotation() {
        for (turns in 0..3) {
            val original = ViewerTransform(zoom = 4f, turns = turns, x = 40f, y = -70f)
            assertEquals(ViewerTransform(turns = (turns + 3) % 4), original.rotateLeft())
            assertEquals(original.fit(), original.rotateLeft().rotate())
        }
    }

    @Test fun resizeKeepsTheSameDetailAndNeverPinsAnInitiallyCenteredAxis() {
        val start = ViewerTransform(4f, x = 60f, y = -80f)
        val wide = start.resized(200f, 400f, 600f, 300f, 400, 400)
        assertEquals(ViewerTransform(4f, x = 90f, y = -120f), wide)
        assertEquals(start, wide.resized(600f, 300f, 200f, 400f, 400, 400))
        assertEquals(start, start.resized(200f, 400f, 0f, 0f, 400, 400))
        val centered = ViewerTransform(2f)
        assertEquals(centered, centered.resized(400f, 200f, 200f, 400f, 400, 400))
    }

    @Test fun resizeKeepsRotatedEdgesAndClampsWhenThePictureFits() {
        val end = ViewerTransform(4f, turns = 1, x = -300f)
        // At 4x the rotated 400:100 image spans 2400 px inside a 600 px viewport.
        val edge = (2400f - 600f) / 2
        assertEquals(end.copy(x = -edge), end.resized(200f, 200f, 600f, 200f, 100, 400))
        assertEquals(end.copy(x = edge), end.copy(x = 300f).resized(200f, 200f, 600f, 200f, 100, 400))
        assertEquals(end.copy(x = 0f), end.resized(200f, 200f, 800f, 50f, 100, 400))
        assertEquals(ViewerTransform(), ViewerTransform(x = 20f).resized(200f, 200f, 400f, 400f, 400, 400))
    }

    @Test fun zoomUsesTheActualClampedRatioAroundTheScreenAnchor() {
        val before = ViewerTransform(4f, turns = 1, x = 35f, y = -40f)
        val after = before.zoomAt(12f, 10f, -20f)
        assertEquals(ViewerTransform(8f, turns = 1, x = 60f, y = -60f), after)
        assertEquals(after, after.zoomAt(10f, 200f, 300f))
        assertEquals(before, after.zoomAt(4f, 10f, -20f))
    }

    @Test fun doubleTapFillsTheShortAxisAndAnchorsTheTappedDetail() {
        val tall = ViewerTransform().doubleTap(100f, 50f, 200f, 200f, 100, 400)
        assertEquals(ViewerTransform(4f, y = 150f), tall)
        val wide = ViewerTransform(turns = 1).doubleTap(150f, 100f, 200f, 200f, 100, 400)
        assertEquals(ViewerTransform(4f, turns = 1, x = -150f), wide)
        assertEquals(wide.fit(), wide.doubleTap(10f, 10f, 200f, 200f, 100, 400))
        assertEquals(8f, ViewerTransform().doubleTap(0f, 0f, 100f, 100f, 10, 200).zoom)
        assertEquals(2f, ViewerTransform().doubleTap(0f, 0f, 100f, 100f, 100, 100).zoom)
    }

    @Test fun `pan clamps to displayed image not the whole viewport`() {
        val t = ViewerTransform(2f, x = 10000f, y = -10000f).bounded(1000f, 500f, 1000, 1000)
        assertEquals(0f, t.x); assertEquals(-250f, t.y)
        val fit = t.fit().bounded(1000f, 500f, 1000, 1000)
        assertEquals(0f, fit.x); assertEquals(0f, fit.y)
    }
    @Test fun `quarter turns refit and repeated turns return to upright`() {
        var t = ViewerTransform(8f, x = 100f, y = 50f)
        repeat(4) { t = t.rotate(); assertEquals(1f, t.zoom); assertEquals(0f, t.x) }
        assertEquals(0, t.turns)
        assertEquals(250f, ViewerTransform(2f, 1, x = 10000f).bounded(500f, 1000f, 1000, 500).x)
    }
    @Test fun `invalid geometry and extreme gesture values cannot lose the image`() {
        assertEquals(ViewerTransform(turns = 1), ViewerTransform(8f, 1, 100f, 100f).bounded(0f, 0f, 100, 100))
        assertEquals(8f, ViewerTransform(100f).bounded(100f, 100f, 100, 100).zoom)
        assertEquals(.25f, ViewerTransform(-1f).bounded(100f, 100f, 100, 100).zoom)
        assertEquals(ViewerTransform(), ViewerTransform(Float.NaN, x = Float.NaN, y = Float.POSITIVE_INFINITY).bounded(100f, 100f, 100, 100))
    }
}
