package app.relaxkonos.mobile.ui.more

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.key
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.ImeAction
import app.relaxkonos.mobile.ui.common.searchClearIcon
import app.relaxkonos.mobile.ui.common.searchShortcuts
import app.relaxkonos.mobile.core.foldSearchWidth
import app.relaxkonos.mobile.ui.common.filterScrollKey
import app.relaxkonos.mobile.ui.common.searchTerms
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.FilledTonalButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.Alignment
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.BuildConfig
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.theme.Spacing

/** Client version and third-party licences. */
@Composable
fun AboutScreen(
    onBack: (() -> Unit)?,
    modifier: Modifier = Modifier,
    active: Boolean = true,
) {
    var showLicenses by rememberSaveable { mutableStateOf(false) }
    if (showLicenses) {
        LicenseNoticesScreen(onBack = { showLicenses = false }, modifier = modifier, active = active)
        return
    }
    Column(
        modifier = modifier.fillMaxSize().padding(Spacing.lg),
        verticalArrangement = Arrangement.spacedBy(Spacing.lg),
    ) {
        ScreenHeader(
            title = stringResource(R.string.about_title),
            onBack = onBack,
        )

        Column(
            modifier = Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(Spacing.md),
        ) {
            Spacer(Modifier.padding(top = Spacing.lg))
            Text(stringResource(R.string.app_name), style = MaterialTheme.typography.headlineMedium,
                textAlign = TextAlign.Center)
            Text(
                "${stringResource(R.string.about_client_version)} ${BuildConfig.VERSION_NAME}",
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(stringResource(R.string.about_client_platform_value),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        FilledTonalButton(
            onClick = { showLicenses = true },
            modifier = Modifier.align(Alignment.CenterHorizontally).widthIn(max = 360.dp).fillMaxWidth(),
        ) {
            Text(stringResource(R.string.about_licenses_title), modifier = Modifier.padding(Spacing.sm))
        }
    }
}

@Composable
private fun LicenseNoticesScreen(onBack: () -> Unit, modifier: Modifier, active: Boolean) {
    val context = LocalContext.current
    val notices = remember(context) {
        context.assets.open("THIRD_PARTY_NOTICES.md").bufferedReader(Charsets.UTF_8).use { parseLicenseNotices(it.readText()) }
    }
    var searching by rememberSaveable { mutableStateOf(false) }
    var input by rememberSaveable(stateSaver = TextFieldValue.Saver) { mutableStateOf(TextFieldValue()) }
    val query = input.text
    val keyboard = LocalSoftwareKeyboardController.current
    val searchButton = remember { FocusRequester() }
    var restoreFocus by remember { mutableStateOf(false) }
    val terms = remember(query) { searchTerms(query.foldSearchWidth()).filterScrollKey() }
    val matches = remember(notices, terms) { notices.filter { it.matches(terms) } }
    val reading = rememberScrollState()
    val scroll = if (terms.isEmpty()) reading else key(terms) { rememberScrollState() }
    val field = remember { FocusRequester() }
    val focus = LocalFocusManager.current
    fun openSearch() {
        if (searching) {
            input = input.copy(selection = TextRange(0, query.length), composition = null)
            field.requestFocus()
        } else searching = true
    }
    fun clearSearch() {
        input = TextFieldValue()
        field.requestFocus()
    }
    fun closeSearch() {
        focus.clearFocus()
        input = TextFieldValue()
        restoreFocus = true
        searching = false
    }
    BackHandler(enabled = active) { if (searching) closeSearch() else onBack() }
    Column(
        modifier = modifier.fillMaxSize().padding(Spacing.lg)
            .searchShortcuts(query, ::openSearch, ::clearSearch, if (searching) ::closeSearch else null),
        verticalArrangement = Arrangement.spacedBy(Spacing.md),
    ) {
        if (searching) {
            OutlinedTextField(
                value = input, onValueChange = { input = it },
                modifier = Modifier.fillMaxWidth().focusRequester(field),
                label = { Text(stringResource(R.string.about_licenses_search)) },
                leadingIcon = {
                    IconButton(onClick = ::closeSearch) {
                        DesktopIcon(DesktopIcons.back, size = 22.dp, contentDescription = stringResource(R.string.common_back))
                    }
                },
                trailingIcon = searchClearIcon(query, onClear = ::clearSearch),
                singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
            )
            LaunchedEffect(Unit) { if (active) field.requestFocus() }
        } else {
            ScreenHeader(title = stringResource(R.string.about_licenses_title), onBack = onBack, compact = true,
                inlineTrailing = true, trailing = {
                    if (restoreFocus) LaunchedEffect(Unit) {
                        if (active) searchButton.requestFocus()
                        restoreFocus = false
                    }
                    IconButton(onClick = ::openSearch, modifier = Modifier.focusRequester(searchButton)) {
                        DesktopIcon(DesktopIcons.search, size = 22.dp, contentDescription = stringResource(R.string.common_search))
                    }
                })
        }
        if (matches.isEmpty()) Text(stringResource(R.string.about_licenses_empty))
        SelectionContainer(modifier = Modifier.weight(1f).verticalScroll(scroll)) {
            Column(verticalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                matches.forEach { notice ->
                    Column(verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                        if (notice.title.isNotBlank()) Text(
                            text = notice.title,
                            style = MaterialTheme.typography.titleSmall,
                            modifier = Modifier.semantics { heading() },
                        )
                        notice.blocks.forEach { block ->
                            Text(
                                text = block.text,
                                style = if (block.heading) MaterialTheme.typography.titleSmall
                                    else MaterialTheme.typography.bodySmall.copy(fontFamily = FontFamily.Monospace),
                            )
                        }
                    }
                }
            }
        }
    }
}
