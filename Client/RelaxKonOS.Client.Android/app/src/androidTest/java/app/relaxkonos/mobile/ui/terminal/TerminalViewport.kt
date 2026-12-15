package app.relaxkonos.mobile.ui.terminal

import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue

// Fit the simulated tablet inside the activity. Real IME tests use the device density.
@Composable
internal fun terminalFixtureDensity(width: Dp, height: Dp, scale: Float): Density {
    val pixels = LocalWindowInfo.current.containerSize
    val density = LocalDensity.current.density
    val fit = if (width >= 840.dp && pixels.width > 0 && pixels.height > 0) {
        minOf(density, pixels.width / width.value, pixels.height / height.value)
    } else density
    return Density(fit, scale)
}

internal fun SemanticsNodeInteraction.assertTerminalViewport(width: Dp, height: Dp) {
    val node = fetchSemanticsNode()
    val bounds = node.boundsInRoot
    with(node.layoutInfo.density) {
        assertEquals("Visible tablet width", width.toPx(), bounds.width, 1f)
        assertEquals("Visible tablet height", height.toPx(), bounds.height, 1f)
    }
}

internal fun SemanticsNodeInteraction.assertAboveKeyboard(editor: SemanticsNodeInteraction, keyboard: Dp) {
    val window = fetchSemanticsNode()
    val keyboardTop = window.boundsInRoot.bottom - with(window.layoutInfo.density) { keyboard.toPx() }
    val bounds = editor.fetchSemanticsNode().boundsInRoot
    assertTrue("Editor bottom ${bounds.bottom} overlaps keyboard at $keyboardTop", bounds.bottom <= keyboardTop + 1f)
}
