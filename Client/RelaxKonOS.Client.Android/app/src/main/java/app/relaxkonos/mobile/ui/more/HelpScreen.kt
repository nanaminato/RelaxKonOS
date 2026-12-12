package app.relaxkonos.mobile.ui.more

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.foundation.clickable
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.ExternalServiceAddress
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.theme.Spacing

/** Local three-language guide; every task link names an implemented, currently available workflow. */
@Composable
fun HelpScreen(onBack:(()->Unit)?,onOpenRoute:((String)->Unit)?,onOpenServerCenter:()->Unit,modifier:Modifier=Modifier) {
    val container = appContainer()
    val owner = container.activeSession
    HelpContent(
        onBack, onOpenServerCenter, modifier,
        capabilities = if (onOpenRoute != null) owner?.capabilities else null,
    ) { feature ->
        if (owner != null && container.activeSession === owner && feature.available(container.capabilities)) {
            onOpenRoute?.invoke(feature.route)
        }
    }
}

@Composable
internal fun HelpContent(
    onBack: (() -> Unit)?,
    onOpenServerCenter: () -> Unit,
    modifier: Modifier = Modifier,
    capabilities: Set<String>?,
    onFeature: (MobileFeature) -> Unit,
) {
    var query by rememberSaveable { mutableStateOf("") }
    val term = query.trim()
    val field = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    val directory = rememberScrollState()
    val scroll = if (term.isEmpty()) directory else key(term) { rememberScrollState() }
    @Composable fun matches(vararg ids: Int) = ids.any { stringResource(it).contains(term, ignoreCase = true) }

    val connect = matches(R.string.help_connect_title, R.string.help_connect_body, R.string.server_center_open)
    val install = matches(R.string.help_install_title, R.string.help_install_body, R.string.help_packages_body)
    val recovery = matches(R.string.help_recovery_title, R.string.help_recovery_body)
    val guides = matches(R.string.help_guides_title, R.string.help_guides_body)
    val allTasks = matches(R.string.help_tasks_title)
    val features = if (capabilities == null) emptyList() else MobileFeatureCatalog.entries.filter {
        it.available(capabilities) && (allTasks || matches(it.title, it.description))
    }
    val tasks = features.isNotEmpty() || (capabilities == null && (allTasks || matches(R.string.help_sign_in)))
    Column(modifier.fillMaxSize().padding(horizontal = Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        ScreenHeader(stringResource(R.string.help_title), onBack = onBack)
        OutlinedTextField(
            query, { query = it }, Modifier.fillMaxWidth().focusRequester(field),
            singleLine = true, label = { Text(stringResource(R.string.help_search)) },
            leadingIcon = { DesktopIcon(DesktopIcons.search, size = 20.dp) },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
            trailingIcon = {
                if (query.isNotEmpty()) TextButton(onClick = {
                    query = ""
                    field.requestFocus()
                }) { Text(stringResource(R.string.catalog_clear_search)) }
            },
        )
        Column(Modifier.weight(1f).verticalScroll(scroll).padding(bottom = Spacing.lg),
            verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
            if (!connect && !install && !tasks && !recovery && !guides) EmptyHint(stringResource(R.string.help_no_match))
            if (connect) SectionCard(stringResource(R.string.help_connect_title)) {
                Text(stringResource(R.string.help_connect_body))
                TextButton(onClick = onOpenServerCenter) { Text(stringResource(R.string.server_center_open)) }
            }
            if (install) SectionCard(stringResource(R.string.help_install_title)) {
                Text(stringResource(R.string.help_install_body))
                Text(stringResource(R.string.help_packages_body))
            }
            if (tasks) SectionCard(stringResource(R.string.help_tasks_title), contentSpacing = Spacing.sm) {
                if (capabilities == null) Text(stringResource(R.string.help_sign_in))
                features.forEach { feature ->
                    key(feature.route) {
                        Row(
                            Modifier.fillMaxWidth().clickable(role = Role.Button) { onFeature(feature) }
                                .heightIn(min = 48.dp).padding(vertical = Spacing.sm),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                                Text(stringResource(feature.title), style = MaterialTheme.typography.titleSmall)
                                Text(stringResource(feature.description), style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                            DesktopIcon(DesktopIcons.disclosure, size = 20.dp)
                        }
                    }
                }
            }
            if (recovery) SectionCard(stringResource(R.string.help_recovery_title)) {
                Text(stringResource(R.string.help_recovery_body))
            }
            if (guides) SectionCard(stringResource(R.string.help_guides_title)) {
                Text(stringResource(R.string.help_guides_body))
                ServiceAccess(listOf(ExternalServiceAddress("https://github.com/nanaminato/RelaxKonOS/tree/master/examples/HelpCenter/content"))) { true }
            }
        }
    }
}
