package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.key
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
internal fun FileBrowserLayout(
    path: String,
    browsing: Boolean,
    scrollToTop: Boolean = false,
    modifier: Modifier = Modifier,
    controls: @Composable (inlineHistory: Boolean) -> Unit,
    entries: @Composable (Modifier) -> Unit,
) {
    val scroll = key(path, browsing) { rememberScrollState() }
    LaunchedEffect(scroll, scrollToTop) {
        if (browsing && scrollToTop) scroll.scrollTo(0)
    }
    BoxWithConstraints(modifier.fillMaxSize().padding(horizontal = Spacing.md, vertical = Spacing.sm)) {
        // Four 48 dp actions plus spacing leave at least 264 dp for the path.
        val inlineHistory = maxWidth >= 488.dp
        // Short windows keep both regions reachable. Roomy windows reserve at least two ordinary rows.
        val limit = if (browsing) maxHeight - minOf(144.dp, maxHeight * 0.45f) else maxHeight
        Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
            Column(Modifier.fillMaxWidth().heightIn(max = limit).verticalScroll(scroll),
                verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                controls(inlineHistory)
            }
            if (browsing) entries(Modifier.fillMaxWidth().weight(1f))
        }
    }
}
