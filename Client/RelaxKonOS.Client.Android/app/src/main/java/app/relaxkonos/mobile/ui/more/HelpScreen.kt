package app.relaxkonos.mobile.ui.more

import app.relaxkonos.mobile.core.foldSearchWidth
import androidx.activity.compose.BackHandler
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.platform.LocalInputModeManager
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
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.layout.positionInParent
import kotlinx.coroutines.launch
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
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
    var input by rememberSaveable(stateSaver = TextFieldValue.Saver) { mutableStateOf(TextFieldValue()) }
    val query = input.text
    val search = remember(query) { CatalogSearch(query) }
    val terms = search.terms
    val term = search.term
    val focus = LocalFocusManager.current
    val inputMode = LocalInputModeManager.current
    val field = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    val directory = rememberScrollState()
    val scroll = if (term.isEmpty()) directory else key(search.scrollKey) { rememberScrollState() }
    fun exitSearch() {
        keyboard?.hide()
        focus.clearFocus()
        input = TextFieldValue()
    }
    var article by rememberSaveable { mutableStateOf<DockerGuide?>(null) }
    val installScroll = rememberScrollState()
    val uninstallScroll = rememberScrollState()
    val guideLabels = (stringResource(R.string.help_guides_title) + " " +
        stringResource(R.string.help_guides_body)).foldSearchWidth()
    val guides = DockerGuide.entries.mapNotNull { guide ->
        val content = rememberGuideArticle(guide)
        val title = stringResource(guide.title).foldSearchWidth()
        remember(content, terms, guideLabels, title) { content.match(terms, "$guideLabels $title") }
    }
    val selectedGuide = guides.firstOrNull { it.article.guide == article }
    if (article != null && selectedGuide == null) SideEffect { article = null }
    selectedGuide?.let { match ->
        val reading = if (match.target != null) rememberScrollState()
            else if (article == DockerGuide.Install) installScroll else uninstallScroll
        DockerGuideReader(match, reading, modifier) {
            article = null
        }
        return
    }
    BackHandler(enabled = query.isNotEmpty(), onBack = ::exitSearch)
    @Composable fun matches(vararg ids: Int): Boolean {
        if (terms.isEmpty()) return true
        val labels = ids.map { stringResource(it).foldSearchWidth() }
        return terms.all { word -> labels.any { it.contains(word, ignoreCase = true) } }
    }

    val connect = matches(R.string.help_connect_title, R.string.help_connect_body, R.string.server_center_open)
    val install = matches(R.string.help_install_title, R.string.help_install_body)
    val packages = matches(R.string.help_packages_title, R.string.help_packages_body)
    val recovery = matches(R.string.help_recovery_title, R.string.help_recovery_body)
    val ranked = if (capabilities == null) emptyList() else MobileFeatureCatalog.entries
        .filter { it.available(capabilities) }
        .mapNotNull { feature ->
            val details = stringResource(feature.description) + " " + stringResource(R.string.help_tasks_title)
            search.rank(stringResource(feature.title), details)?.let { it to feature }
        }.sortedBy { it.first }
    val features = ranked.map { it.second }
    val preferTasks = term.isNotEmpty() && ranked.firstOrNull()?.first?.let { it <= 1 } == true
    val tasks = features.isNotEmpty() || (capabilities == null && matches(R.string.help_tasks_title, R.string.help_sign_in))
    val firstTask = remember { FocusRequester() }
    val lastTask = remember { FocusRequester() }
    val taskSearch = term.isNotEmpty() && features.isNotEmpty() && (preferTasks || !(connect || install || packages))
    val resultCount = features.size + guides.size +
        listOf(connect, install, packages, recovery, tasks && capabilities == null).count { it }
    val noMatches = resultCount == 0
    val resultStatus = if (term.isEmpty()) null else stringResource(R.string.help_match_count, resultCount)
    BoxWithConstraints(modifier.fillMaxSize()) {
        val short = maxHeight < 240.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
        val scope = rememberCoroutineScope()
        var resultTop by remember { mutableIntStateOf(0) }
        var fieldTop by remember { mutableIntStateOf(0) }
        var refocusAfterClear by remember { mutableStateOf(false) }
        if (refocusAfterClear && scroll === directory) {
            // Restore focus on the guide, after the filtered scroll container has detached.
            LaunchedEffect(Unit) {
                field.requestFocus()
                if (short) directory.scrollTo(fieldTop)
                refocusAfterClear = false
            }
        }
        fun clearSearch() {
            input = TextFieldValue()
            refocusAfterClear = true
        }
        fun focusSearch() {
            field.requestFocus()
            if (short) scope.launch { scroll.scrollTo(fieldTop) }
            input = input.copy(selection = TextRange(0, query.length), composition = null)
        }
        var focusedRoute by remember { mutableStateOf<String?>(null) }
        if (focusedRoute != null && features.none { it.route == focusedRoute }) {
            SideEffect {
                focusedRoute = null
                focusSearch()
            }
        }
        val keys = Modifier.searchShortcuts(query, ::focusSearch, ::clearSearch)
        val page = if (short) keys.verticalScroll(scroll) else keys
        Column(page.fillMaxWidth().padding(horizontal = Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            ScreenHeader(stringResource(R.string.help_title),
                onBack = if (onBack != null && query.isNotEmpty()) ::exitSearch else onBack, compact = short)
            OutlinedTextField(
                input, { input = it }, Modifier.fillMaxWidth().semantics {
                    if (resultStatus != null) stateDescription = resultStatus
                }.focusRequester(field)
                    .onPlaced { fieldTop = it.positionInParent().y.toInt() }
                    .catalogNavigation(input, features.firstOrNull()?.route, features.lastOrNull()?.route,
                        enabled = taskSearch || noMatches) { last, _ ->
                        keyboard?.hide()
                        when {
                            noMatches -> focusSearch()
                            last && features.size > 1 -> lastTask.requestFocus()
                            else -> firstTask.requestFocus()
                        }
                    },
                singleLine = true, label = { Text(stringResource(R.string.help_search)) },
                leadingIcon = { SearchMatchIndicator(if (resultStatus == null) 0 else resultCount) },
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                keyboardActions = KeyboardActions(onSearch = {
                    keyboard?.hide()
                    if (noMatches) input = input.copy(selection = TextRange(0, query.length), composition = null)
                    if (short && term.isNotEmpty()) scope.launch {
                        scroll.scrollTo(if (noMatches && inputMode.inputMode == InputMode.Keyboard) fieldTop else resultTop)
                    }
                }),
                trailingIcon = searchClearIcon(query, onClear = ::clearSearch),
            )
            val results = if (short) Modifier else Modifier.weight(1f).verticalScroll(scroll)
            Column(results.onPlaced { resultTop = it.positionInParent().y.toInt() }.padding(bottom = Spacing.lg),
                verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                if (noMatches && short) {
                    Column(verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                        Text(stringResource(R.string.help_no_match), style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant)
                        ClearSearchButton { refocus ->
                            if (refocus) clearSearch() else input = TextFieldValue()
                        }
                    }
                } else if (noMatches) EmptyHint(stringResource(R.string.help_no_match))
                val setupGuides = @Composable {
                    if (connect) SectionCard(stringResource(R.string.help_connect_title)) {
                        Text(stringResource(R.string.help_connect_body))
                        TextButton(onClick = onOpenServerCenter) { Text(stringResource(R.string.server_center_open)) }
                    }
                    if (install) SectionCard(stringResource(R.string.help_install_title)) {
                        Text(stringResource(R.string.help_install_body))
                        if (!connect) {
                            TextButton(onClick = onOpenServerCenter) { Text(stringResource(R.string.server_center_open)) }
                        }
                    }
                    if (packages) SectionCard(stringResource(R.string.help_packages_title)) {
                        Text(stringResource(R.string.help_packages_body))
                    }
                }
                if (!preferTasks) setupGuides()
                if (tasks) SectionCard(stringResource(R.string.help_tasks_title), contentSpacing = Spacing.sm) {
                    if (capabilities == null) Text(stringResource(R.string.help_sign_in))
                    features.forEachIndexed { index, feature ->
                        key(feature.route) {
                            Column(
                                Modifier.fillMaxWidth()
                                    .then(when (index) {
                                        0 -> Modifier.focusRequester(firstTask)
                                        features.lastIndex -> Modifier.focusRequester(lastTask)
                                        else -> Modifier
                                    })
                                    .onFocusChanged {
                                        if (it.isFocused) focusedRoute = feature.route
                                        else if (focusedRoute == feature.route) focusedRoute = null
                                    }
                                    .clickable(role = Role.Button) { onFeature(feature) }
                                    .heightIn(min = 56.dp).padding(vertical = Spacing.sm),
                                verticalArrangement = Arrangement.spacedBy(Spacing.xs),
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                    DesktopIcon(feature.icon, size = 24.dp)
                                    Text(stringResource(feature.title), Modifier.weight(1f),
                                        style = MaterialTheme.typography.titleSmall)
                                    DesktopIcon(DesktopIcons.disclosure, size = 20.dp)
                                }
                                Text(stringResource(feature.description), style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                        }
                    }
                }
                if (preferTasks) setupGuides()
                if (recovery) SectionCard(stringResource(R.string.help_recovery_title)) {
                    Text(stringResource(R.string.help_recovery_body))
                }
                if (guides.isNotEmpty()) SectionCard(stringResource(R.string.help_guides_title)) {
                    Text(stringResource(R.string.help_guides_body))
                    guides.forEach { match ->
                        val guide = match.article.guide
                        OutlinedButton(onClick = {
                            keyboard?.hide()
                            focus.clearFocus()
                            article = guide
                        }, modifier = Modifier.fillMaxWidth()) { Text(stringResource(guide.title)) }
                    }
                }
            }
        }
    }
}
