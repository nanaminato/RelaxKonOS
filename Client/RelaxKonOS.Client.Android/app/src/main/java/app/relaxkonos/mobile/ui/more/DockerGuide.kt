package app.relaxkonos.mobile.ui.more

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.layout.positionInParent
import app.relaxkonos.mobile.core.foldSearchWidth
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.OperationMessageDialog
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.theme.Spacing
import java.io.IOException

internal enum class DockerGuide(val title: Int, val file: String) {
    Install(R.string.help_docker_install, "install.md"),
    Uninstall(R.string.help_docker_uninstall, "uninstall.md"),
}

internal data class GuideArticle(val guide: DockerGuide, val path: String, val lines: List<String>) {
    private val searchable = lines.map { line ->
        if (line.startsWith("```") || line.startsWith("# ")) "" else line.removePrefix("## ").removePrefix("- ").foldSearchWidth()
    }

    // A title match should resume reading. For body matches, prefer the first passage
    // containing the most remaining terms, without combining unrelated guides.
    fun match(terms: List<String>, labels: String): GuideMatch? {
        val remaining = terms.distinct().filterNot { labels.contains(it, ignoreCase = true) }
        if (remaining.isEmpty()) return GuideMatch(this, null)
        val missing = remaining.toMutableSet()
        var best = 0
        var target = 0
        searchable.forEachIndexed { index, line ->
            val count = remaining.count { word ->
                val found = line.contains(word, ignoreCase = true)
                if (found) missing.remove(word)
                found
            }
            if (count > best) {
                target = index
                best = count
            }
        }
        return if (missing.isEmpty()) GuideMatch(this, target) else null
    }
}

internal data class GuideMatch(val article: GuideArticle, val target: Int?)

@Composable
internal fun rememberGuideArticle(guide: DockerGuide): GuideArticle {
    val language = when (LocalConfiguration.current.locales[0].language) {
        "zh" -> "zh-CN"
        "ja" -> "ja-JP"
        else -> "en"
    }
    val path = "$language/docker/${guide.file}"
    val assets = LocalContext.current.assets
    return remember(path, assets) {
        val lines = try {
            assets.open("guides/$path").bufferedReader().use { it.readLines() }
        } catch (_: IOException) { emptyList() }
        GuideArticle(guide, path, lines)
    }
}

@Composable
internal fun DockerGuideReader(match: GuideMatch, scroll: ScrollState, modifier: Modifier, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val (guide, path, lines) = match.article
    var targetTop by remember(match) { mutableStateOf<Int?>(null) }
    LaunchedEffect(targetTop) { targetTop?.let { scroll.scrollTo(it) } }
    val browser = LocalUriHandler.current
    var failed by remember(path) { mutableStateOf(false) }
    Column(modifier.fillMaxSize().padding(horizontal = Spacing.lg)) {
        ScreenHeader(stringResource(guide.title), onBack = onBack, compact = true)
        Column(Modifier.fillMaxWidth().verticalScroll(scroll).padding(bottom = Spacing.lg)) {
            if (lines.isEmpty()) Text(stringResource(R.string.help_guide_unavailable))
            SelectionContainer {
                Column(verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    // The bundled articles contain headings, lists, paragraphs and fenced command blocks.
                    var code = false
                    lines.forEachIndexed { index, line ->
                        val passage = if (index == match.target) Modifier
                            .onPlaced { targetTop = it.positionInParent().y.toInt() }
                            .background(MaterialTheme.colorScheme.secondaryContainer, MaterialTheme.shapes.small)
                        else Modifier
                        when {
                            line.startsWith("```") -> code = !code
                            line.isBlank() || line.startsWith("# ") -> Unit
                            code -> Surface(
                                color = if (index == match.target) MaterialTheme.colorScheme.secondaryContainer
                                    else MaterialTheme.colorScheme.surfaceContainer,
                                shape = MaterialTheme.shapes.small, modifier = passage.fillMaxWidth(),
                            ) {
                                Text(line, Modifier.padding(12.dp), fontFamily = FontFamily.Monospace,
                                    style = MaterialTheme.typography.bodyMedium)
                            }
                            line.startsWith("## ") -> Text(line.removePrefix("## "),
                                passage.padding(top = Spacing.sm).semantics { heading() },
                                style = MaterialTheme.typography.titleMedium)
                            else -> Text(if (line.startsWith("- ")) "• " + line.drop(2) else line, passage,
                                style = MaterialTheme.typography.bodyMedium)
                        }
                    }
                }
            }
            TextButton(onClick = {
                try {
                    browser.openUri("https://github.com/nanaminato/RelaxKonOS/blob/master/examples/HelpCenter/content/$path")
                } catch (_: Exception) { failed = true }
            }) { Text(stringResource(R.string.help_guide_source)) }
        }
    }
    OperationMessageDialog(if (failed) stringResource(R.string.service_access_failed) else null, onDismiss = { failed = false })
}
