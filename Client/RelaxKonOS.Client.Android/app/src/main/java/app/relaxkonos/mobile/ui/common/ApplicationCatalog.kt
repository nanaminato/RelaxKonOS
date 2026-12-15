package app.relaxkonos.mobile.ui.common

import app.relaxkonos.mobile.core.foldSearchWidth
import android.icu.text.BreakIterator
import androidx.activity.compose.BackHandler
import androidx.annotation.DrawableRes
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.input.key.*
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.input.InputMode
import android.content.ClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import kotlinx.coroutines.launch
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.LayoutCoordinates
import androidx.compose.ui.layout.onPlaced
import androidx.compose.foundation.relocation.BringIntoViewRequester
import androidx.compose.foundation.relocation.bringIntoViewRequester
import androidx.compose.foundation.verticalScroll
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.stateDescription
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

private fun String.matchesWordStart(term: String): Boolean {
    var index = indexOf(term, ignoreCase = true)
    while (index > 0) {
        val before = this[index - 1]
        if (before.isWhitespace() || before.category in CharCategory.DASH_PUNCTUATION..CharCategory.OTHER_PUNCTUATION ||
            before.category == CharCategory.INITIAL_QUOTE_PUNCTUATION || before.category == CharCategory.FINAL_QUOTE_PUNCTUATION
        ) return true
        index = indexOf(term, index + 1, ignoreCase = true)
    }
    return index == 0
}

internal class CatalogSearch(query: String) {
    val terms = searchTerms(query.foldSearchWidth())
    val term = terms.joinToString(" ")
    val scrollKey = term.searchCaseKey()

    fun rank(name: String, details: String): Int? {
        if (terms.isEmpty()) return 0
        val title = name.foldSearchWidth()
        return when {
            title.equals(term, ignoreCase = true) -> 0
            title.startsWith(term, ignoreCase = true) -> 1
            title.matchesWordStart(term) -> 2
            terms.size > 1 && terms.all { title.matchesWordStart(it) } -> 3
            title.contains(term, ignoreCase = true) -> 4
            terms.all { title.contains(it, ignoreCase = true) } -> 5
            else -> {
                val description = details.foldSearchWidth()
                if (terms.all { title.contains(it, ignoreCase = true) || description.contains(it, ignoreCase = true) }) 6 else null
            }
        }
    }
}

/** Search is local; capability-filtered applications are the only entries supplied by the caller. */
@Composable
internal fun ApplicationCatalog(applications: List<CatalogApplication>, modifier: Modifier = Modifier) {
    var input by rememberSaveable(stateSaver = TextFieldValue.Saver) { mutableStateOf(TextFieldValue()) }
    val query = input.text
    val keyboard = LocalSoftwareKeyboardController.current
    val field = remember { FocusRequester() }
    val results = remember { CatalogGridFocus() }
    val search = remember(query) { CatalogSearch(query) }
    val term = search.term
    val matches = if (term.isEmpty()) applications else applications.mapNotNull { app ->
        search.rank(app.title, app.description)?.let { it to app }
    }.sortedBy { it.first }.map { it.second }
    val directory = rememberScrollState()
    val scroll = if (term.isEmpty()) directory else key(search.scrollKey) { rememberScrollState() }
    // Keep the pending launcher ID registered even if this visit has no tiles to focus.
    val returnTarget = rememberSaveable { mutableStateOf<String?>(null) }
    if (applications.isEmpty()) {
        EmptyState(
            stringResource(R.string.catalog_no_applications),
            modifier.verticalScroll(rememberScrollState()),
            icon = DesktopIcons.navManage,
        )
        return
    }
    val inputMode = LocalInputModeManager.current
    val focus = LocalFocusManager.current
    fun exitSearch() {
        keyboard?.hide()
        focus.clearFocus()
        input = TextFieldValue()
    }
    var resumeGrid by remember { mutableStateOf(false) }
    BackHandler(enabled = query.isNotEmpty()) {
        resumeGrid = inputMode.inputMode == InputMode.Keyboard
        exitSearch()
    }
    if (resumeGrid) {
        LaunchedEffect(Unit) {
            // Wait for the unfiltered grid to measure against the restored directory scroll.
            withFrameNanos { }
            resumeGrid = false
            if (inputMode.inputMode == InputMode.Keyboard && input.text.isEmpty()) {
                results.request?.invoke(CatalogEntry.Visible)
            }
        }
    }
    BoxWithConstraints(modifier) {
        val short = maxHeight < 160.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
        val scope = rememberCoroutineScope()
        val gridGap = with(LocalDensity.current) { Spacing.sm.roundToPx() }
        var fieldHeight by remember { mutableIntStateOf(0) }
        fun focusResults(target: CatalogEntry = CatalogEntry.First) {
            keyboard?.hide()
            if (matches.isEmpty()) {
                if (short) scope.launch { scroll.scrollTo(0) }
                return
            }
            results.request?.invoke(target)
            if (short) scope.launch {
                scroll.scrollTo(if (target == CatalogEntry.Last) scroll.maxValue else fieldHeight + gridGap)
            }
        }
        fun focusSearch() {
            field.requestFocus()
            input = input.copy(selection = TextRange(0, query.length), composition = null)
            if (short) scope.launch { scroll.scrollTo(0) }
        }
        fun clearSearch() {
            input = TextFieldValue()
            field.requestFocus()
            if (short) scope.launch { directory.scrollTo(0) }
        }
        fun clearFromButton() {
            if (inputMode.inputMode == InputMode.Keyboard) clearSearch() else exitSearch()
        }
        var focusedId by remember { mutableStateOf<String?>(null) }
        if (focusedId != null && matches.none { it.id == focusedId }) {
            SideEffect {
                focusedId = null
                focusSearch()
            }
        }
        fun submit(target: CatalogEntry) {
            if (matches.isEmpty()) {
                keyboard?.hide()
                focusSearch()
            } else focusResults(target)
        }
        var fieldFocused by remember { mutableStateOf(false) }
        var pendingEnter by remember(query, input.composition, matches.firstOrNull()?.id, matches.lastOrNull()?.id) {
            mutableStateOf<Pair<Key, CatalogEntry>?>(null)
        }
        val keys = Modifier.searchShortcuts(query, ::focusSearch, ::clearSearch)
        Column(
            if (short) keys.verticalScroll(scroll) else keys,
            verticalArrangement = Arrangement.spacedBy(if (short) Spacing.sm else Spacing.lg),
        ) {
            val resultStatus = if (term.isEmpty()) null else
                stringResource(R.string.catalog_match_count, matches.size, applications.size)
            OutlinedTextField(
                value = input, onValueChange = { input = it },
                modifier = Modifier.fillMaxWidth().semantics {
                    if (resultStatus != null) stateDescription = resultStatus
                }.onSizeChanged { fieldHeight = it.height }.focusRequester(field).onFocusChanged {
                    fieldFocused = it.isFocused
                    if (!it.isFocused) pendingEnter = null
                }.onPreviewKeyEvent { event ->
                    // Keep repeats on the field until release so a held Enter cannot launch a tile.
                    if (fieldFocused && (event.key == Key.Enter || event.key == Key.NumPadEnter)) {
                        val pending = pendingEnter
                        if (event.type == KeyEventType.KeyUp && pending?.first == event.key) {
                            val target = pending.second
                            pendingEnter = null
                            submit(target)
                            return@onPreviewKeyEvent true
                        }
                        if (event.type == KeyEventType.KeyDown && !event.isAltPressed &&
                            !event.isMetaPressed && !event.isCtrlPressed && input.composition == null
                        ) {
                            if (event.nativeKeyEvent.repeatCount == 0)
                                pendingEnter = event.key to if (event.isShiftPressed) CatalogEntry.Last else CatalogEntry.First
                            return@onPreviewKeyEvent true
                        }
                    }
                    if (event.type != KeyEventType.KeyDown ||
                        event.isAltPressed || event.isMetaPressed || event.isCtrlPressed || event.isShiftPressed
                    ) return@onPreviewKeyEvent false
                    val target = when (event.key) {
                        Key.DirectionUp -> CatalogEntry.Last
                        Key.DirectionDown -> if (short || (term.isNotEmpty() && input.selection.length == query.length))
                            CatalogEntry.First else CatalogEntry.Visible
                        else -> return@onPreviewKeyEvent false
                    }
                    if (event.nativeKeyEvent.repeatCount == 0) focusResults(target)
                    true
                },
                singleLine = true,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                keyboardActions = KeyboardActions(onSearch = { submit(CatalogEntry.First) }),
                label = { Text(stringResource(R.string.manage_search_applications)) },
                leadingIcon = { SearchMatchIndicator(if (resultStatus == null) 0 else matches.size) },
                trailingIcon = searchClearIcon(query, onClear = ::clearFromButton),
                shape = MaterialTheme.shapes.large,
            )
            val body = if (short) Modifier else Modifier.weight(1f).verticalScroll(scroll)
            if (matches.isEmpty()) {
                LaunchedEffect(Unit) {
                    if (returnTarget.value != null && inputMode.inputMode == InputMode.Keyboard) focusSearch()
                    returnTarget.value = null
                }
                if (short) {
                    EmptyState(stringResource(R.string.manage_search_empty), body) {
                        TextButton(onClick = ::clearFromButton) {
                            Text(stringResource(R.string.catalog_clear_search))
                        }
                    }
                } else {
                    EmptyState(stringResource(R.string.manage_search_empty), body, icon = DesktopIcons.search)
                }
            } else {
                val context = LocalContext.current
                val grid = body.onPreviewKeyEvent { event ->
                    if (event.type != KeyEventType.KeyDown || event.isAltPressed || event.isMetaPressed ||
                        event.key == Key.Spacebar
                    ) return@onPreviewKeyEvent false
                    if (event.isCtrlPressed && !event.isShiftPressed && event.key == Key.A && query.isNotEmpty()) {
                        focusSearch()
                        return@onPreviewKeyEvent true
                    }
                    val paste = (event.isCtrlPressed && !event.isShiftPressed && event.key == Key.V) ||
                        (!event.isCtrlPressed && event.isShiftPressed && event.key == Key.Insert)
                    val next = if (paste) {
                        val clip = context.getSystemService(ClipboardManager::class.java)?.primaryClip
                        val text = clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.text
                            ?.toString()?.replace(Regex("[\r\n\t]+"), " ")
                        if (text.isNullOrBlank()) return@onPreviewKeyEvent false
                        query + text
                    } else if (event.key == Key.Backspace) {
                        if (query.isEmpty() || event.isShiftPressed) return@onPreviewKeyEvent false
                        if (event.isCtrlPressed) {
                            // Match the original term so width folding never rewrites the remaining query.
                            searchTerms(query).lastOrNull()?.let { query.substringBeforeLast(it) }.orEmpty()
                        } else {
                            val boundary = BreakIterator.getCharacterInstance().apply { setText(query) }
                            query.take(boundary.preceding(query.length))
                        }
                    } else {
                        if (event.isCtrlPressed) return@onPreviewKeyEvent false
                        val code = event.utf16CodePoint
                        if (!Character.isValidCodePoint(code) || Character.isISOControl(code) ||
                            Character.isWhitespace(code)
                        ) return@onPreviewKeyEvent false
                        query + String(Character.toChars(code))
                    }
                    if (!field.requestFocus()) return@onPreviewKeyEvent false
                    input = TextFieldValue(next, TextRange(next.length))
                    if (short) scope.launch { (if (next.isBlank()) directory else scroll).scrollTo(0) }
                    true
                }
                ApplicationTiles(
                    matches, grid, gridFocus = results, scroll = scroll,
                    gridTop = if (short) fieldHeight + gridGap else 0,
                    returnTarget = returnTarget, onMissingReturn = ::focusSearch, onReturnToSearch = ::focusSearch,
                ) { id, focused ->
                    if (focused) focusedId = id else if (focusedId == id) focusedId = null
                }
            }
        }
    }
}

internal enum class CatalogEntry { First, Visible, Last }

internal class CatalogGridFocus {
    var request: ((target: CatalogEntry) -> Unit)? = null
}

/** Manual scrolling can leave keyboard focus outside the viewport. Reveal before activating. */
@Composable
private fun Modifier.keyboardTile(
    focused: Boolean, columns: Int, row: Int, requester: BringIntoViewRequester,
): Modifier {
    if (!focused) return this
    val scope = rememberCoroutineScope()
    var coordinates by remember { mutableStateOf<LayoutCoordinates?>(null) }
    var revealing by remember { mutableStateOf<Key?>(null) }
    // A keyed tile keeps focus when it moves, so Compose won't reveal it again.
    LaunchedEffect(columns, row) { requester.bringIntoView() }
    return bringIntoViewRequester(requester).onPlaced { coordinates = it }.onPreviewKeyEvent { event ->
        when (event.key) {
            Key.Enter, Key.NumPadEnter, Key.Spacebar, Key.DirectionCenter -> Unit
            else -> return@onPreviewKeyEvent false
        }
        if (event.type == KeyEventType.KeyUp) {
            if (revealing != event.key) return@onPreviewKeyEvent false
            revealing = null
            return@onPreviewKeyEvent true
        }
        if (event.nativeKeyEvent.repeatCount > 0) return@onPreviewKeyEvent revealing == event.key
        val tile = coordinates ?: return@onPreviewKeyEvent false
        if (!tile.isAttached || !tile.boundsInWindow().isEmpty) return@onPreviewKeyEvent false
        revealing = event.key
        scope.launch { requester.bringIntoView() }
        true
    }
}

/** Readable icon grid shared by home and search; font scaling reduces the column count. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun ApplicationTiles(
    applications: List<CatalogApplication>,
    modifier: Modifier = Modifier,
    gridFocus: CatalogGridFocus? = null,
    scroll: ScrollState? = null,
    gridTop: Int = 0,
    returnTarget: MutableState<String?> = rememberSaveable { mutableStateOf(null) },
    onMissingReturn: (() -> Unit)? = null,
    onReturnToSearch: (() -> Unit)? = null,
    onTileFocus: ((String, Boolean) -> Unit)? = null,
) {
    val inputMode = LocalInputModeManager.current
    var returnId by returnTarget
    val fontScale = LocalDensity.current.fontScale.coerceAtLeast(1f)
    BoxWithConstraints(modifier.fillMaxWidth()) {
        val columns = (maxWidth.value / (78 * fontScale)).toInt().coerceIn(1, 8)
        val rowCount = (applications.size + columns - 1) / columns
        val targets = remember(applications.size) { List(applications.size) { FocusRequester() } }
        val focusedTile = remember { BringIntoViewRequester() }
        val scope = rememberCoroutineScope()
        // Consume the saved target only when the grid re-enters the composition.
        LaunchedEffect(Unit) {
            val id = returnId ?: return@LaunchedEffect
            returnId = null
            if (inputMode.inputMode != InputMode.Keyboard) return@LaunchedEffect
            val index = applications.indexOfFirst { it.id == id }
            if (index >= 0) targets[index].requestFocus() else onMissingReturn?.invoke()
        }
        val heights = remember(rowCount, columns) { IntArray(rowCount) }
        val gap = with(LocalDensity.current) { Spacing.md.roundToPx() }
        if (gridFocus != null && scroll != null) {
            DisposableEffect(gridFocus, scroll, heights, targets, gap, gridTop) {
                gridFocus.request = { target ->
                    var row = 0
                    if (target == CatalogEntry.Visible && scroll.value > 0) {
                        var top = gridTop - scroll.value
                        var largest = 0
                        for ((index, height) in heights.withIndex()) {
                            val visible = minOf(top + height, scroll.viewportSize) - maxOf(top, 0)
                            if (height > 0 && visible == height) {
                                row = index
                                break
                            }
                            if (visible > largest) {
                                row = index
                                largest = visible
                            }
                            top += height + gap
                            if (top >= scroll.viewportSize) break
                        }
                    }
                    val index = if (target == CatalogEntry.Last) targets.lastIndex else row * columns
                    targets.getOrNull(index)?.requestFocus()
                }
                onDispose { gridFocus.request = null }
            }
        }
        // Preserve the intended column while a short final row forces focus left.
        var clampedColumn by remember(columns, applications.size) { mutableIntStateOf(-1) }
        fun pageRow(index: Int, direction: Int): Int {
            val viewport = scroll?.viewportSize ?: return index / columns
            val start = index / columns
            var row = start
            var distance = 0
            while (row + direction in heights.indices) {
                distance += heights[minOf(row, row + direction)] + gap
                if (distance > viewport && row != start) break
                row += direction
            }
            return row
        }
        FlowRow(
            Modifier.semantics { collectionInfo = CollectionInfo(rowCount, minOf(columns, applications.size)) },
            maxItemsInEachRow = columns,
            horizontalArrangement = Arrangement.spacedBy(Spacing.xs),
            verticalArrangement = Arrangement.spacedBy(Spacing.md),
        ) {
            applications.forEachIndexed { index, app ->
                key(app.id) {
                    val rowIndex = index / columns
                    val columnIndex = index % columns
                    var focused by remember { mutableStateOf(false) }
                    Column(
                        Modifier.weight(1f).fillMaxRowHeight().clip(MaterialTheme.shapes.medium)
                            .onSizeChanged { heights[rowIndex] = it.height }
                            .keyboardTile(focused && inputMode.inputMode == InputMode.Keyboard, columns, rowIndex, focusedTile)
                            .focusRequester(targets[index])
                            .onFocusChanged {
                                if (focused && !it.isFocused && index == applications.lastIndex) clampedColumn = -1
                                focused = it.isFocused
                                onTileFocus?.invoke(app.id, it.isFocused)
                            }
                            .onPreviewKeyEvent { event ->
                                if (event.type != KeyEventType.KeyDown || event.isAltPressed || event.isMetaPressed ||
                                    event.isCtrlPressed || event.isShiftPressed
                                ) return@onPreviewKeyEvent false
                                val leavesGrid = (event.key == Key.DirectionUp && rowIndex == 0) ||
                                    (event.key == Key.DirectionDown && rowIndex == rowCount - 1)
                                if (leavesGrid && onReturnToSearch != null) {
                                    if (event.nativeKeyEvent.repeatCount == 0) onReturnToSearch()
                                    return@onPreviewKeyEvent true
                                }
                                val column = if (index == applications.lastIndex && clampedColumn >= 0)
                                    clampedColumn else columnIndex
                                val requested = when (event.key) {
                                    Key.MoveHome -> 0
                                    Key.MoveEnd -> applications.lastIndex
                                    Key.PageUp -> pageRow(index, -1) * columns + column
                                    Key.PageDown -> pageRow(index, 1) * columns + column
                                    Key.DirectionUp -> if (rowIndex > 0) (rowIndex - 1) * columns + column
                                        else return@onPreviewKeyEvent false
                                    Key.DirectionDown -> if (rowIndex + 1 < rowCount) (rowIndex + 1) * columns + column
                                        else return@onPreviewKeyEvent false
                                    else -> return@onPreviewKeyEvent false
                                }
                                val next = requested.coerceAtMost(applications.lastIndex)
                                if (next == index || targets[next].requestFocus()) {
                                    clampedColumn = if (requested > next) column else -1
                                    // Boundary keys do not trigger a focus change after manual scrolling.
                                    if (next == index) scope.launch { focusedTile.bringIntoView() }
                                }
                                true
                            }
                            .then(if (focused) Modifier.border(2.dp, MaterialTheme.colorScheme.primary,
                                MaterialTheme.shapes.medium) else Modifier)
                            .clickable(role = Role.Button) {
                                returnId = app.id.takeIf { focused && inputMode.inputMode == InputMode.Keyboard }
                                app.open()
                            }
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
            }
            repeat(rowCount * columns - applications.size) { Spacer(Modifier.weight(1f)) }
        }
    }
}
