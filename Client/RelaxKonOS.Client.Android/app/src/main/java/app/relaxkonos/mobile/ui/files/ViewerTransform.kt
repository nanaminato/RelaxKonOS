package app.relaxkonos.mobile.ui.files

import kotlin.math.max
import kotlin.math.min

data class ViewerTransform(val zoom: Float = 1f, val turns: Int = 0, val x: Float = 0f, val y: Float = 0f) {
    fun fit() = ViewerTransform(turns = turns)
    fun rotate() = ViewerTransform(turns = (turns + 1) % 4)
    fun rotateLeft() = ViewerTransform(turns = (turns + 3) % 4)
    // Anchors are screen coordinates relative to the viewport center, even after rotation.
    internal fun zoomAt(target: Float, anchorX: Float = 0f, anchorY: Float = 0f): ViewerTransform {
        val scale = target.coerceIn(.25f, 8f)
        val ratio = scale / zoom
        return copy(
            zoom = scale,
            x = x * ratio + anchorX * (1f - ratio),
            y = y * ratio + anchorY * (1f - ratio),
        )
    }

    internal fun doubleTap(
        tapX: Float, tapY: Float, viewWidth: Float, viewHeight: Float, imageWidth: Int, imageHeight: Int,
    ): ViewerTransform {
        if (zoom > 1f || viewWidth <= 0 || viewHeight <= 0 || imageWidth <= 0 || imageHeight <= 0) return fit()
        val widthRatio = viewWidth / (if (turns % 2 == 0) imageWidth else imageHeight)
        val heightRatio = viewHeight / (if (turns % 2 == 0) imageHeight else imageWidth)
        val target = (max(widthRatio, heightRatio) / min(widthRatio, heightRatio)).coerceIn(2f, 8f)
        return zoomAt(target, tapX - viewWidth / 2, tapY - viewHeight / 2)
            .bounded(viewWidth, viewHeight, imageWidth, imageHeight)
    }

    internal fun resized(
        oldWidth: Float, oldHeight: Float, width: Float, height: Float, imageWidth: Int, imageHeight: Int,
    ): ViewerTransform {
        if (width <= 0 || height <= 0) return this
        if (oldWidth <= 0 || oldHeight <= 0 || imageWidth <= 0 || imageHeight <= 0 ||
            (oldWidth == width && oldHeight == height)) return bounded(width, height, imageWidth, imageHeight)
        val w = if (turns % 2 == 0) imageWidth else imageHeight
        val h = if (turns % 2 == 0) imageHeight else imageWidth
        val before = min(oldWidth / w, oldHeight / h)
        val after = min(width / w, height / h)
        fun move(offset: Float, pixels: Int, oldSize: Float, newSize: Float): Float {
            val limit = (pixels * before * zoom - oldSize) / 2
            // An axis with no scroll range was centered, not pinned to either edge.
            if (limit > .5f && kotlin.math.abs(offset) >= limit - .5f) {
                val edge = max(0f, (pixels * after * zoom - newSize) / 2)
                return if (offset < 0) -edge else edge
            }
            return offset * after / before
        }
        return copy(x = move(x, w, oldWidth, width), y = move(y, h, oldHeight, height))
            .bounded(width, height, imageWidth, imageHeight)
    }

    fun bounded(viewWidth: Float, viewHeight: Float, imageWidth: Int, imageHeight: Int): ViewerTransform {
        if (viewWidth <= 0 || viewHeight <= 0 || imageWidth <= 0 || imageHeight <= 0) return fit()
        val width = if (turns % 2 == 0) imageWidth.toFloat() else imageHeight.toFloat()
        val height = if (turns % 2 == 0) imageHeight.toFloat() else imageWidth.toFloat()
        val fit = min(viewWidth / width, viewHeight / height)
        val scale = zoom.takeIf { it.isFinite() }?.coerceIn(.25f, 8f) ?: 1f
        val maxX = max(0f, (width * fit * scale - viewWidth) / 2)
        val maxY = max(0f, (height * fit * scale - viewHeight) / 2)
        fun clamp(offset: Float, limit: Float) =
            if (limit == 0f || !offset.isFinite()) 0f else offset.coerceIn(-limit, limit)
        return copy(zoom = scale, x = clamp(x, maxX), y = clamp(y, maxY))
    }
}
