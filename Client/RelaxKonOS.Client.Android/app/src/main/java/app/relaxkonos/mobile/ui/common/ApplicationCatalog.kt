package app.relaxkonos.mobile.ui.common

import androidx.annotation.DrawableRes
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.input.key.*
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.CollectionInfo
import androidx.compose.ui.semantics.CollectionItemInfo
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.collectionInfo
import androidx.compose.ui.semantics.collectionItemInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Spacing

internal data class CatalogApplication(
    val id: String, val title: String, val description: String,
    @param:DrawableRes val icon: Int, val open: () -> Unit,
)

/** Search is local; capability-filtered applications are the only entries supplied by the caller. */
@Composable
internal fun ApplicationCatalog(applications: List<CatalogApplication>, modifier: Modifier = Modifier) {
    var query by rememberSaveable { mutableStateOf("") }
    val keyboard = LocalSoftwareKeyboardController.current
    val field = remember { FocusRequester() }
    val results = remember { FocusRequester() }
    val term = query.trim()
    val matches = if (term.isEmpty()) applications else applications.mapNotNull { app ->
        val rank = when {
            app.title.equals(term, ignoreCase = true) -> 0
            app.title.startsWith(term, ignoreCase = true) -> 1
            app.title.contains(term, ignoreCase = true) -> 2
            app.description.contains(term, ignoreCase = true) -> 3
            else -> return@mapNotNull null
        }
        rank to app
    }.sortedBy { it.first }.map { it.second }
    val scroll = rememberScrollState()
    var previousTerm by rememberSaveable { mutableStateOf(term) }
    LaunchedEffect(term) {
        if (term != previousTerm) {
            scroll.scrollTo(0)
            previousTerm = term
        }
    }
    if (applications.isEmpty()) {
        EmptyState(
            stringResource(R.string.catalog_no_applications),
            modifier.verticalScroll(rememberScrollState()),
            icon = DesktopIcons.navManage,
        )
        return
    }
    fun focusFirstResult() {
        if (matches.isNotEmpty()) results.requestFocus()
        keyboard?.hide()
    }
    fun clearSearch() {
        query = ""
        field.requestFocus()
    }
    Column(
        modifier.onPreviewKeyEvent { event ->
            if (event.type != KeyEventType.KeyDown || event.isAltPressed || event.isMetaPressed || event.isShiftPressed)
                return@onPreviewKeyEvent false
            when {
                event.isCtrlPressed && event.key == Key.F -> field.requestFocus()
                !event.isCtrlPressed && event.key == Key.Escape && query.isNotEmpty() -> {
                    clearSearch()
                    true
                }
                else -> false
            }
        },
        verticalArrangement = Arrangement.spacedBy(Spacing.lg),
    ) {
        OutlinedTextField(
            value = query, onValueChange = { query = it },
            modifier = Modifier.fillMaxWidth().focusRequester(field).onPreviewKeyEvent { event ->
                if (event.type != KeyEventType.KeyDown || event.key != Key.DirectionDown ||
                    event.isAltPressed || event.isMetaPressed || event.isCtrlPressed || event.isShiftPressed
                ) return@onPreviewKeyEvent false
                focusFirstResult()
                true
            },
            singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            keyboardActions = KeyboardActions(onSearch = { focusFirstResult() }),
            label = { Text(stringResource(R.string.manage_search_applications)) },
            leadingIcon = { DesktopIcon(DesktopIcons.search, size = 20.dp) },
            trailingIcon = {
                if (query.isNotEmpty()) {
                    TextButton(onClick = ::clearSearch) {
                        Text(stringResource(R.string.catalog_clear_search))
                    }
                }
            },
            shape = MaterialTheme.shapes.large,
        )
        if (matches.isEmpty()) {
            EmptyState(
                stringResource(R.string.manage_search_empty),
                Modifier.weight(1f).verticalScroll(rememberScrollState()),
                icon = DesktopIcons.search,
            )
        } else {
            Column(Modifier.weight(1f).verticalScroll(scroll)) {
                ApplicationTiles(matches, firstResult = results)
            }
        }
    }
}

/** Readable icon grid shared by home and search; font scaling reduces the column count. */
@Composable
internal fun ApplicationTiles(
    applications: List<CatalogApplication>,
    modifier: Modifier = Modifier,
    firstResult: FocusRequester? = null,
) {
    val fontScale = LocalDensity.current.fontScale.coerceAtLeast(1f)
    BoxWithConstraints(modifier.fillMaxWidth()) {
        val columns = (maxWidth.value / (78 * fontScale)).toInt().coerceIn(1, 8)
        val rows = applications.chunked(columns)
        Column(
            Modifier.semantics { collectionInfo = CollectionInfo(rows.size, minOf(columns, applications.size)) },
            verticalArrangement = Arrangement.spacedBy(Spacing.md),
        ) {
            rows.forEachIndexed { rowIndex, row ->
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                    row.forEachIndexed { columnIndex, app ->
                        val target = if (rowIndex == 0 && columnIndex == 0 && firstResult != null) {
                            Modifier.focusRequester(firstResult)
                        } else Modifier
                        Column(
                            target.weight(1f).clickable(role = Role.Button, onClick = app.open)
                                .semantics(mergeDescendants = true) {
                                    this[SemanticsProperties.ContentDescription] = listOf(app.title, app.description)
                                        .filter { it.isNotBlank() }.distinct()
                                    collectionItemInfo = CollectionItemInfo(rowIndex, 1, columnIndex, 1)
                                }
                                .padding(vertical = Spacing.sm),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(Spacing.sm),
                        ) {
                            Surface(shape = MaterialTheme.shapes.large, color = MaterialTheme.colorScheme.surfaceContainerLowest) {
                                Box(Modifier.size(56.dp), contentAlignment = Alignment.Center) { DesktopIcon(app.icon, size = 32.dp) }
                            }
                            Text(app.title, style = MaterialTheme.typography.labelLarge, textAlign = TextAlign.Center)
                        }
                    }
                    repeat(columns - row.size) { Spacer(Modifier.weight(1f)) }
                }
            }
        }
    }
}
