package app.relaxkonos.mobile.ui.more

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.viewmodel.compose.viewModel
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.EmptyHint
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionGroup
import app.relaxkonos.mobile.ui.common.SectionLabel
import app.relaxkonos.mobile.ui.theme.Spacing

/**
 * Diagnostics.
 *
 * The page exists to answer "is this connection actually healthy", so it reports transport failures as
 * transport failures — a green result that hides a timeout would defeat the purpose.
 */
@Composable
fun DiagnosticsScreen(
    onBack: (() -> Unit)?,
    active: Boolean,
    modifier: Modifier = Modifier,
) {
    val model: DiagnosticsViewModel = viewModel()
    DiagnosticsContent(model.diagnostics, onBack, active, modifier)
}

@Composable
internal fun DiagnosticsContent(
    viewModel: DiagnosticsController,
    onBack: (() -> Unit)?,
    active: Boolean,
    modifier: Modifier = Modifier,
) {

    Column(
        modifier = modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(Spacing.lg),
        verticalArrangement = Arrangement.spacedBy(Spacing.lg),
    ) {
        ScreenHeader(
            title = stringResource(R.string.diagnostics_title),
            onBack = onBack,
        )

        Column {
            SectionLabel(stringResource(R.string.diagnostics_self_check))
            SectionGroup {
                Button(onClick = viewModel::run, enabled = !viewModel.running, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.diagnostics_run))
                }
                val lines = viewModel.lines
                when {
                    viewModel.running -> {
                        LinearProgressIndicator(Modifier.fillMaxWidth())
                        EmptyHint(stringResource(R.string.common_loading))
                    }
                    lines.isEmpty() -> EmptyHint(stringResource(R.string.diagnostics_not_run))
                    else -> lines.forEach { line ->
                        Text(line, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(Spacing.xs))
                    }
                }
            }
        }

        Column {
            SectionLabel(stringResource(R.string.diagnostics_export_title))
            SectionGroup {
                Text(
                    stringResource(R.string.diagnostics_export_note),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(Spacing.xs),
                )
                TextButton(onClick = viewModel::buildExport, enabled = !viewModel.running) {
                    Text(stringResource(R.string.diagnostics_export))
                }
            }
        }

        Column {
            SectionLabel(stringResource(R.string.diagnostics_saved_records))
            SectionGroup {
                Text(viewModel.vaultSummary, style = MaterialTheme.typography.bodyMedium, modifier = Modifier.padding(Spacing.xs))
            }
        }
    }

    if (active) viewModel.export?.let { report ->
        AlertDialog(
            onDismissRequest = { viewModel.dismissExport() },
            title = { Text(stringResource(R.string.diagnostics_export_title)) },
            text = {
                androidx.compose.foundation.text.selection.SelectionContainer {
                    Text(report, modifier = Modifier.verticalScroll(rememberScrollState()),
                        style = MaterialTheme.typography.bodySmall)
                }
            },
            confirmButton = {
                TextButton(onClick = { viewModel.dismissExport() }) { Text(stringResource(R.string.common_close)) }
            },
        )
    }
}
