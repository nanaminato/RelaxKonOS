package app.relaxkonos.mobile.ui.more

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.ScrollState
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

@Composable
internal fun DockerGuideReader(guide: DockerGuide, scroll: ScrollState, modifier: Modifier, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val language = when (LocalConfiguration.current.locales[0].language) {
        "zh" -> "zh-CN"
        "ja" -> "ja-JP"
        else -> "en"
    }
    val path = "$language/docker/${guide.file}"
    val assets = LocalContext.current.assets
    val lines = remember(path, assets) {
        try {
            assets.open("guides/$path").bufferedReader().use { it.readLines() }
        } catch (_: IOException) { emptyList() }
    }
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
                    lines.forEach { line ->
                        when {
                            line.startsWith("```") -> code = !code
                            line.isBlank() || line.startsWith("# ") -> Unit
                            code -> Surface(color = MaterialTheme.colorScheme.surfaceContainer,
                                shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                                Text(line, Modifier.padding(12.dp), fontFamily = FontFamily.Monospace,
                                    style = MaterialTheme.typography.bodyMedium)
                            }
                            line.startsWith("## ") -> Text(line.removePrefix("## "),
                                Modifier.padding(top = Spacing.sm).semantics { heading() },
                                style = MaterialTheme.typography.titleMedium)
                            else -> Text(if (line.startsWith("- ")) "• " + line.drop(2) else line,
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
