package app.relaxkonos.mobile.ui.more

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.input.key.*
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import kotlinx.coroutines.launch
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.BuildConfig
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
fun MobileApplicationsScreen(onBack: (() -> Unit)?, onOpenRoute: (String) -> Unit, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val container = appContainer()
    val owner = container.session.state.collectAsStateValue() as? SessionState.Active
    MobileApplicationsContent(
        owner, onBack, modifier,
        openSettings = {
            val uri = Uri.fromParts("package", context.packageName, null)
            try {
                context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, uri))
                true
            } catch (_: ActivityNotFoundException) {
                false
            } catch (_: SecurityException) {
                false
            }
        },
        onFeature = { feature ->
            if (owner != null && container.activeSession === owner && feature.available(owner.capabilities)) {
                onOpenRoute(feature.route)
            }
        },
    )
}

@Composable
internal fun MobileApplicationsContent(
    owner: SessionState.Active?,
    onBack: (() -> Unit)?,
    modifier: Modifier = Modifier,
    openSettings: () -> Boolean,
    onFeature: (MobileFeature) -> Unit,
) {
    BoxWithConstraints(modifier.fillMaxSize()) {
        val wide = owner != null && maxWidth >= 680.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
        ApplicationsLayout(owner, onBack, wide, openSettings, onFeature)
    }
}

@Composable
private fun ApplicationsLayout(
    owner: SessionState.Active?,
    onBack: (() -> Unit)?,
    wide: Boolean,
    openSettings: () -> Boolean,
    onFeature: (MobileFeature) -> Unit,
) {
    var failed by remember { mutableStateOf(false) }
    val scroll = key(owner?.sessionInstanceId, wide) { rememberScrollState() }
    var input by key(owner?.sessionInstanceId) {
        rememberSaveable(stateSaver = TextFieldValue.Saver) { mutableStateOf(TextFieldValue()) }
    }
    val query = input.text
    var origin by rememberSaveable(owner?.sessionInstanceId, wide) { mutableStateOf<Int?>(null) }
    var focusedRoute by remember(owner?.sessionInstanceId) { mutableStateOf<String?>(null) }
    var originRoute by remember(owner?.sessionInstanceId) { mutableStateOf<String?>(null) }
    val originFocus = remember { FocusRequester() }
    var restore by remember(owner?.sessionInstanceId) { mutableStateOf<Int?>(null) }
    LaunchedEffect(restore, scroll) {
        val position = restore ?: return@LaunchedEffect
        // Wait for the full list to be measured before restoring a deep offset.
        withFrameNanos { }
        scroll.scrollTo(position)
        if (owner != null && MobileFeatureCatalog.entries.any { it.route == originRoute && it.available(owner.capabilities) }) {
            originFocus.requestFocus()
        }
        originRoute = null
        restore = null
    }
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    val inputMode = LocalInputModeManager.current
    fun exitSearch() {
        keyboard?.hide()
        focus.clearFocus()
        input = TextFieldValue()
        restore = origin
        origin = null
    }
    BackHandler(enabled = owner != null && query.isNotEmpty(), onBack = ::exitSearch)
    val field = remember { FocusRequester() }
    fun clearSearch() {
        originRoute = null
        origin = null
        input = TextFieldValue()
        field.requestFocus()
    }
    fun clearFromButton() {
        if (inputMode.inputMode == InputMode.Keyboard) clearSearch() else {
            originRoute = null
            exitSearch()
        }
    }
    fun focusSearch() {
        if (query.isEmpty()) {
            origin = scroll.value
            originRoute = focusedRoute
        }
        field.requestFocus()
        input = input.copy(selection = TextRange(0, query.length), composition = null)
    }
    val navigation = if (owner == null) Modifier else Modifier.searchShortcuts(query, ::focusSearch, ::clearSearch)
    val clientCard = @Composable {
        SectionCard(stringResource(R.string.about_client_title)) {
            KeyValueRow(stringResource(R.string.about_client_version), BuildConfig.VERSION_NAME)
            Text(stringResource(R.string.mobile_apps_package, LocalContext.current.packageName),
                style = MaterialTheme.typography.bodyMedium)
            Text(stringResource(R.string.mobile_apps_os_note), style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
            Button(onClick = { failed = !openSettings() }) {
                Text(stringResource(R.string.mobile_apps_os_open))
            }
            if (failed) {
                Text(stringResource(R.string.mobile_apps_os_failed),
                    modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                    style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.error)
            }
        }
    }
    val featuresCard = @Composable {
        SectionCard(
            title = stringResource(R.string.mobile_apps_builtin),
            subtitle = if (owner != null) stringResource(R.string.mobile_apps_builtin_note) else null,
            contentSpacing = Spacing.xs,
        ) {
            if (owner == null) {
                EmptyHint(stringResource(R.string.server_information_unavailable))
            } else {
                val search = remember(query) { CatalogSearch(query) }
                val matches = MobileFeatureCatalog.entries.filter { it.available(owner.capabilities) }.mapNotNull { feature ->
                    search.rank(stringResource(feature.title), stringResource(feature.description))?.let { it to feature }
                }.sortedBy { it.first }
                if (focusedRoute != null && matches.none { it.second.route == focusedRoute }) {
                    SideEffect {
                        focusedRoute = null
                        focusSearch()
                    }
                }
                val first = remember { FocusRequester() }
                val last = remember { FocusRequester() }
                val result = remember { BringIntoViewRequester() }
                val end = remember { BringIntoViewRequester() }
                var fieldFocused by remember { mutableStateOf(false) }
                var pending by remember(owner.sessionInstanceId, query, input.composition,
                    matches.firstOrNull()?.second?.route, matches.lastOrNull()?.second?.route) {
                    mutableStateOf<Pair<Key, Boolean>?>(null)
                }
                val scope = rememberCoroutineScope()
                fun showResults(fromEnd: Boolean = false) {
                    keyboard?.hide()
                    val useLast = fromEnd && matches.size > 1
                    when {
                        matches.isEmpty() -> focusSearch()
                        useLast -> last.requestFocus()
                        else -> first.requestFocus()
                    }
                    scope.launch { (if (useLast) end else result).bringIntoView() }
                }
                OutlinedTextField(
                    value = input,
                    onValueChange = {
                        if (it.text.isEmpty() && query.isNotEmpty()) {
                            origin = null
                            originRoute = null
                        }
                        else if (it.text.isNotEmpty() && origin == null) origin = scroll.value
                        input = it
                    },
                    modifier = Modifier.fillMaxWidth().focusRequester(field).onFocusChanged {
                        fieldFocused = it.isFocused
                        if (!it.isFocused) pending = null
                    }.onPreviewKeyEvent { event ->
                        if (!fieldFocused || input.composition != null) return@onPreviewKeyEvent false
                        val modified = event.isAltPressed || event.isCtrlPressed || event.isMetaPressed
                        if (event.key == Key.Enter || event.key == Key.NumPadEnter) {
                            val request = pending
                            if (event.type == KeyEventType.KeyUp && request?.first == event.key) {
                                pending = null
                                if (!modified) showResults(request.second)
                                return@onPreviewKeyEvent true
                            }
                            if (event.type != KeyEventType.KeyDown || modified) return@onPreviewKeyEvent false
                            if (event.nativeKeyEvent.repeatCount == 0) pending = event.key to event.isShiftPressed
                            return@onPreviewKeyEvent true
                        }
                        if (event.type != KeyEventType.KeyDown || modified || event.isShiftPressed ||
                            (event.key != Key.DirectionDown && event.key != Key.DirectionUp)
                        ) return@onPreviewKeyEvent false
                        if (event.nativeKeyEvent.repeatCount == 0) showResults(event.key == Key.DirectionUp)
                        true
                    },
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                    keyboardActions = KeyboardActions(onSearch = { showResults() }),
                    singleLine = true,
                    label = { Text(stringResource(R.string.mobile_apps_search)) },
                    leadingIcon = { DesktopIcon(DesktopIcons.search, size = 20.dp) },
                    trailingIcon = searchClearIcon(query, onClear = ::clearFromButton),
                )
                if (matches.isEmpty()) {
                    Column(Modifier.bringIntoViewRequester(result)) {
                        Text(stringResource(R.string.mobile_apps_no_matches),
                            modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                            style = MaterialTheme.typography.bodyMedium)
                        if (query.isNotEmpty()) {
                            TextButton(onClick = ::clearFromButton) { Text(stringResource(R.string.catalog_clear_search)) }
                        }
                    }
                }
                matches.forEachIndexed { index, (_, feature) ->
                    key(owner.sessionInstanceId, feature.route) {
                        ListRow(
                            title = stringResource(feature.title),
                            modifier = Modifier.onFocusChanged {
                                if (it.isFocused) focusedRoute = feature.route
                                else if (focusedRoute == feature.route) focusedRoute = null
                            }.then(when (index) {
                                0 -> Modifier.focusRequester(first).bringIntoViewRequester(result)
                                matches.lastIndex -> Modifier.focusRequester(last).bringIntoViewRequester(end)
                                else -> Modifier
                            })
                                .then(if (feature.route == originRoute) Modifier.focusRequester(originFocus) else Modifier),
                            leading = { IconBadge(icon = feature.icon) },
                            trailing = { DesktopIcon(DesktopIcons.disclosure, size = 20.dp) },
                            onClick = { onFeature(feature) },
                        )
                    }
                }
            }
        }
    }
    val remoteCard = @Composable {
        SectionCard(stringResource(R.string.mobile_apps_remote)) {
            Text(stringResource(R.string.mobile_apps_remote_note), style = MaterialTheme.typography.bodyMedium)
            Text(stringResource(R.string.mobile_apps_packages_note), style = MaterialTheme.typography.bodyMedium)
        }
    }
    val gap = Arrangement.spacedBy(Spacing.md)
    if (wide) {
        Column(navigation.fillMaxSize().padding(Spacing.lg), verticalArrangement = gap) {
            ScreenHeader(stringResource(R.string.mobile_apps_title), onBack = onBack)
            Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = gap) {
                Column(Modifier.weight(0.45f).verticalScroll(rememberScrollState()), verticalArrangement = gap) {
                    clientCard()
                    remoteCard()
                }
                Column(Modifier.weight(0.55f).verticalScroll(scroll)) {
                    featuresCard()
                }
            }
        }
    } else {
        Column(navigation.fillMaxSize().verticalScroll(scroll).padding(Spacing.lg), verticalArrangement = gap) {
            ScreenHeader(stringResource(R.string.mobile_apps_title), onBack = onBack)
            clientCard()
            featuresCard()
            remoteCard()
        }
    }
}
