package app.relaxkonos.mobile.ui.manage.components

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.foldSearchWidth
import app.relaxkonos.mobile.data.ComponentRead
import app.relaxkonos.mobile.ui.common.ClearSearchButton
import app.relaxkonos.mobile.ui.common.EmptyState
import app.relaxkonos.mobile.ui.common.FileSearchField
import app.relaxkonos.mobile.ui.common.FileSearchFocus
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.filterScrollKey
import app.relaxkonos.mobile.ui.common.searchTerms
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
internal fun ComponentBrowser(
    rows: List<ComponentRead>,
    modifier: Modifier = Modifier,
    onBack: () -> Unit,
    controls: @Composable () -> Unit,
    card: @Composable (ComponentRead) -> Unit,
) {
    var query by remember { mutableStateOf("") }
    val search = remember { FileSearchFocus() }
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    val catalogScroll = rememberScrollState()
    val terms = remember(query) { searchTerms(query.foldSearchWidth()) }
    val available = rows.isNotEmpty()
    val filtered = available && terms.isNotEmpty()
    val filterKey = remember(terms) { terms.filterScrollKey() }
    val scroll = if (filtered) key(filterKey) { rememberScrollState() } else catalogScroll
    val filtering = available && query.isNotEmpty()
    fun exitSearch() {
        keyboard?.hide()
        focus.clearFocus()
        query = ""
    }
    BackHandler(enabled = filtering, onBack = ::exitSearch)
    val keys = if (available) search.shortcuts(modifier, query) { query = it } else modifier
    Column(Modifier.imePadding().then(keys), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        ScreenHeader(stringResource(R.string.components_title), onBack = if (filtering) ::exitSearch else onBack)
        if (available) {
            FileSearchField(query, { query = it }, stringResource(R.string.components_search),
                Modifier.fillMaxWidth(), search = search)
        }
        Column(Modifier.weight(1f).verticalScroll(scroll), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
            controls()
            if (available && !filtered) {
                Text(stringResource(R.string.components_note), style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            var matched = false
            for (row in rows) {
                val title = ComponentCatalog.definition(row.componentId)?.let { stringResource(it.title) }.orEmpty()
                val name = title.foldSearchWidth()
                val id = row.componentId.foldSearchWidth()
                if (terms.all { name.contains(it, true) || id.contains(it, true) }) {
                    matched = true
                    key(row.componentId) { card(row) }
                }
            }
            if (available && !matched) {
                EmptyState(text = stringResource(R.string.components_no_matches), action = {
                    ClearSearchButton { refocus -> search.clear(refocus) { query = it } }
                })
            }
        }
    }
}
