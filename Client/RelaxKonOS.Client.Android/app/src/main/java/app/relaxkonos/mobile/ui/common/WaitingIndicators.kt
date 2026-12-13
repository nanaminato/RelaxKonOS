package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.progressSemantics
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

@Composable
internal fun waitingMotionEnabled(): Boolean =
    rememberCoroutineScope().coroutineContext[MotionDurationScale]?.scaleFactor != 0f

/** Keep waiting distinct from a measured percentage even with system animations disabled. */
@Composable
internal fun WaitingBar(modifier: Modifier) {
    if (waitingMotionEnabled()) {
        LinearProgressIndicator(modifier)
        return
    }
    val color = MaterialTheme.colorScheme.primary
    val track = MaterialTheme.colorScheme.secondaryContainer
    Canvas(modifier.height(4.dp).progressSemantics()) {
        drawRect(track)
        val radius = minOf(size.height / 2, size.width / 12)
        for (index in -1..1) drawCircle(color, radius, center + Offset(index * radius * 4, 0f))
    }
}

@Composable
internal fun WaitingSpinner(
    modifier: Modifier = Modifier,
    color: Color = MaterialTheme.colorScheme.primary,
    strokeWidth: Dp = 4.dp,
) {
    if (waitingMotionEnabled()) {
        CircularProgressIndicator(modifier, color, strokeWidth)
        return
    }
    Canvas(modifier.size(40.dp).progressSemantics()) {
        val stroke = strokeWidth.toPx()
        val radius = (size.minDimension - stroke) / 2
        if (radius <= 0f) return@Canvas
        drawCircle(color, radius, style = Stroke(width = stroke, cap = StrokeCap.Round))
        drawCircle(color, radius * 0.25f)
    }
}
