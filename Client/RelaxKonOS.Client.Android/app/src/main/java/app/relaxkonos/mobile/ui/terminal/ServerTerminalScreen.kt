package app.relaxkonos.mobile.ui.terminal

import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.InlineTextContent
import androidx.compose.foundation.text.appendInlineContent
import androidx.compose.ui.text.Placeholder
import androidx.compose.ui.text.PlaceholderVerticalAlign
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.selection.DisableSelection
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.input.key.*
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.IconButton
import androidx.compose.material3.Icon
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.KeyboardArrowUp
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.runtime.SideEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.viewmodel.compose.viewModel
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.ui.theme.Radius
import app.relaxkonos.mobile.ui.theme.Spacing
import app.relaxkonos.mobile.ui.theme.TerminalType
import app.relaxkonos.mobile.ui.common.appContainer
import kotlinx.coroutines.launch
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.activity.compose.BackHandler
import androidx.lifecycle.compose.LifecycleStartEffect

@Composable
fun ServerTerminalScreen(owner: SessionState.Active, modifier: Modifier = Modifier) {
    val model: ServerTerminalViewModel = viewModel()
    val state by model.state.collectAsStateWithLifecycle()
    val inputSessionId = state.sessionId
    val generation = state.connectionGeneration
    var chrome by rememberSaveable { mutableStateOf(TerminalChrome.Compact) }
    var inputCollapsed by rememberSaveable { mutableStateOf(false) }
    LifecycleStartEffect(owner) {
        model.connect(owner)
        onStopOrDispose { model.detach() }
    }
    ServerTerminalContent(owner, state, { model.connect(owner) }, { model.attach(it, generation) },
        { model.send(inputSessionId, generation, it) }, model::resize,
        { model.close(it, generation) }, { model.closeSessions(it, generation) }, modifier,
        presentation = model.presentation, onClearOutput = model::clearOutput,
        onReadSettings = { model.readSettings(owner) }, onSaveSettings = { model.saveSettings(owner, it) },
        terminalType = appContainer().appearance.terminalType,
        chrome = chrome, onChromeChange = { chrome = it },
        inputCollapsed = inputCollapsed, onInputCollapsedChange = { inputCollapsed = it })
}

@Composable
internal fun ServerTerminalContent(
    owner: SessionState.Active,
    state: ServerTerminalState,
    onConnect: () -> Unit,
    onAttach: (String?) -> Unit,
    onSend: (String) -> Boolean,
    onResize: (Int, Int) -> Unit,
    onCloseSession: (String) -> Unit,
    onCloseSessions: (List<String>) -> Unit,
    modifier: Modifier = Modifier,
    imeInsets: WindowInsets = WindowInsets.ime,
    presentation: TerminalPresentation = remember(owner) { TerminalPresentation().apply { bindOwner(owner) } },
    onClearOutput: () -> Unit = {},
    onReadSettings: () -> Unit = {},
    onSaveSettings: (app.relaxkonos.mobile.core.net.TerminalSettings) -> Unit = {},
    terminalType: TerminalType = TerminalType.Native,
    chrome: TerminalChrome = TerminalChrome.Compact,
    onChromeChange: (TerminalChrome) -> Unit = {},
    inputCollapsed: Boolean = false,
    onInputCollapsedChange: (Boolean) -> Unit = {},
) {
    val input = presentation.input
    val commandFocus = remember { FocusRequester() }
    var returnToCommand by remember(owner, state.sessionId, state.connectionGeneration) { mutableStateOf(false) }
    LaunchedEffect(presentation.searchOpen) {
        if (!presentation.searchOpen && returnToCommand) {
            returnToCommand = false
            if (state.canInput && !inputCollapsed) commandFocus.requestFocus()
        }
    }
    val fontSize = presentation.localFontSize ?: presentation.settings.fontSize
    // The Server terminal is a shell destination, so immersive also asks the shell to drop its bar.
    // A disconnected shell resolves back to Compact, and the bar must return with it.
    val immersiveSlot = LocalTerminalImmersive.current
    val immersive = chrome == TerminalChrome.Immersive && state.connected && !state.error
    SideEffect { immersiveSlot?.value = immersive }
    DisposableEffect(Unit) { onDispose { immersiveSlot?.value = false } }
    val waiting = state.connecting || state.busy && state.sessionId == null
    var outputReady by remember(owner) { mutableStateOf(false) }
    // Do not rebuild retained history behind a connection spinner, or build native glyphs for xterm.
    val renderFrame = if (outputReady && !waiting && terminalType == TerminalType.Native) state.frame else TerminalRenderFrame()
    val clipboard = LocalClipboard.current
    val clipboardContext = LocalContext.current
    var textLayout by remember { mutableStateOf<TextLayoutResult?>(null) }
    var xtermCount by remember(state.sessionId, terminalType, presentation.search) { mutableStateOf<Int?>(null) }
    val searchText = if (terminalType == TerminalType.Xterm || waiting || !outputReady) "" else state.frame.text
    val matches = remember(searchText, presentation.search) { TerminalInputPolicy.matches(searchText, presentation.search) }
    fun cellSpan(cell: TerminalCellStyle): SpanStyle {
        val normalForeground = cell.foreground?.let { Color(0xff000000L or it.toLong()) } ?: terminalColor(presentation.settings.foregroundColor)
        val normalBackground = cell.background?.let { Color(0xff000000L or it.toLong()) } ?: terminalColor(presentation.settings.backgroundColor)
        val background = if (cell.inverse) normalForeground else normalBackground
        val foreground = if (cell.concealed) background else if (cell.inverse) normalBackground else normalForeground
        val decorations = listOfNotNull(TextDecoration.Underline.takeIf { cell.underline }, TextDecoration.LineThrough.takeIf { cell.strike })
        return SpanStyle(color = foreground.copy(alpha = if (cell.faint) 0.6f else 1f), background = background,
            fontWeight = if (cell.bold) FontWeight.Bold else FontWeight.Normal,
            fontStyle = if (cell.italic) FontStyle.Italic else FontStyle.Normal,
            textDecoration = if (decorations.isEmpty()) TextDecoration.None else TextDecoration.combine(decorations))
    }
    fun searchSpan(index: Int) = SpanStyle(background = if (index == presentation.searchIndex) Color(0xFFFFCC66) else Color(0xFF665500),
        color = if (index == presentation.searchIndex) Color.Black else Color.White)
    val highlighted = remember(renderFrame, presentation.settings, matches, presentation.searchIndex) { buildAnnotatedString {
        var offset = 0
        renderFrame.glyphs.forEach { glyph ->
            append(renderFrame.text.substring(offset, glyph.start))
            appendInlineContent("cell-${glyph.start}", renderFrame.text.substring(glyph.start, glyph.end))
            offset = glyph.end
        }
        append(renderFrame.text.substring(offset))
        renderFrame.styles.forEach { run -> addStyle(cellSpan(run.style), run.start, run.end) }
        if (terminalType == TerminalType.Native) matches.forEachIndexed { index, match -> addStyle(searchSpan(index), match.start, match.end) }
    } }
    fun fontChange(delta: Int) { presentation.localFontSize = (fontSize + delta).coerceIn(8.0, 40.0) }
    var menuOpen by remember(owner, state.connected, state.connectionGeneration) { mutableStateOf(false) }
    var closeReview by remember(owner, state.connected, state.connectionGeneration) { mutableStateOf<Pair<List<String>, String>?>(null) }
    val scroll = rememberScrollState()
    val outputHorizontal = rememberScrollState()
    val uiScope = rememberCoroutineScope()
    fun copyOutput() { uiScope.launch {
        runCatching { clipboard.setClipEntry(ClipEntry(android.content.ClipData.newPlainText("Terminal", state.output))) }
            .onFailure { if (presentation.matchesOwner(owner)) presentation.clipboardFailed = true }
    } }
    fun reviewClipboard() { uiScope.launch {
        presentation.readClipboard(owner, state.sessionId, state.connectionGeneration) {
            clipboard.getClipEntry()?.clipData?.getItemAt(0)?.coerceToText(clipboardContext)?.toString()
        }
    } }


    val density = LocalDensity.current
    val fontScale = density.fontScale
    val textMeasurer = rememberTextMeasurer()
    val terminalStyle = TextStyle(fontFamily = terminalFont(presentation.settings.fontFamily), fontSize = fontSize.toFloat().sp, lineHeight = (fontSize * 1.5).toFloat().sp, textDirection = TextDirection.Ltr)
    val cellAdvance = textMeasurer.measure("0", terminalStyle).getHorizontalPosition(1, true)
    val cellWidth = cellAdvance / density.density
    // Android fallback CJK/emoji fonts can have a different advance from the Latin monospace font.
    // Fixed-width placeholders keep VT cells aligned while alternate text remains selectable/copyable.
    val inlineCells = remember(renderFrame, terminalStyle, cellWidth, fontScale, matches, presentation.settings, presentation.searchIndex) {
        var matchIndex = 0
        renderFrame.glyphs.associate { glyph ->
            while (matchIndex < matches.size && matches[matchIndex].end <= glyph.start) matchIndex++
            val match = matches.getOrNull(matchIndex)?.takeIf { it.start < glyph.end }
            val cellStyle = terminalStyle.merge(cellSpan(glyph.style)).let { if (match == null) it else it.merge(searchSpan(matchIndex)) }
            "cell-${glyph.start}" to InlineTextContent(Placeholder((cellWidth * glyph.width / fontScale).sp,
                (fontSize * 1.5).toFloat().sp, PlaceholderVerticalAlign.TextCenter)) {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    DisableSelection { Text(renderFrame.text.substring(glyph.start, glyph.end), style = cellStyle, softWrap = false, maxLines = 1,
                        modifier = Modifier.clearAndSetSemantics {}) }
                }
            }
        }
    }

    val decreaseFontLabel = stringResource(R.string.terminal_font_smaller)
    val increaseFontLabel = stringResource(R.string.terminal_font_larger)
    val sessionActionsLabel = stringResource(R.string.terminal_session_actions)
    val inputGeneration = state.connectionGeneration.takeIf { state.connected && state.exitCode == null }
    LaunchedEffect(state.sessionId, inputGeneration) { presentation.bindSession(state.sessionId, inputGeneration) }
    LaunchedEffect(state.sessionId) { outputHorizontal.scrollTo(0) }
    val matchCount = if (terminalType == TerminalType.Xterm) xtermCount else matches.size
    LaunchedEffect(matchCount) {
        if (matchCount != null) presentation.searchIndex = presentation.searchIndex.coerceIn(0, (matchCount - 1).coerceAtLeast(0))
    }
    LaunchedEffect(presentation.searchIndex, presentation.search, textLayout) {
        val match = matches.getOrNull(presentation.searchIndex)
        val layout = textLayout
        if (presentation.searchOpen && match != null && layout != null && match.start < layout.layoutInput.text.length) {
            presentation.followOutput = false
            val bounds = layout.getBoundingBox(match.start)
            scroll.scrollTo(bounds.top.toInt().coerceAtLeast(0))
            outputHorizontal.scrollTo(bounds.left.toInt().coerceAtLeast(0))
        }
    }
    LaunchedEffect(scroll) {
        snapshotFlow { scroll.isScrollInProgress to scroll.value }.collect { (scrolling, value) ->
            if (scrolling) presentation.followOutput = value >= scroll.maxValue - 24
        }
    }
    LaunchedEffect(state.output, presentation.followOutput) { if (presentation.followOutput) scroll.scrollTo(scroll.maxValue) }
    fun sendLine() {
        if (!state.canInput || !presentation.matchesSession(state.sessionId)) return
        val payload = presentation.payload()
        if (TerminalInputPolicy.needsReview(input)) presentation.prepareDraftReview()
        else if (onSend(payload)) presentation.sent()
    }
    presentation.pasteReview?.takeIf { it.generation == inputGeneration && it.sessionId == state.sessionId }?.let { review -> AlertDialog(
        onDismissRequest = { presentation.pasteReview = null },
        title = { Text(stringResource(R.string.terminal_paste_title)) },
        text = { Column(Modifier.heightIn(max = 320.dp).verticalScroll(rememberScrollState())) { Text(stringResource(R.string.terminal_paste_target, stringResource(R.string.terminal_session_name, state.sessions.indexOfFirst { it.sessionId == review.sessionId } + 1)));
            SelectionContainer { Text(TerminalInputPolicy.boundedText(review.payload, 2000)) }
            if (review.payload.length > 2000) Text(stringResource(R.string.terminal_paste_truncated, review.payload.length))
        } },
        confirmButton = { TextButton(enabled = state.canInput && presentation.canPaste(state.sessionId), onClick = {
            if (state.canInput && presentation.pasteReview === review && presentation.canPaste(state.sessionId) && onSend(if (state.frame.bracketedPaste && !review.clearDraft) "\u001b[200~" + review.payload + "\u001b[201~" else review.payload)) presentation.acceptedPaste()
        }) { Text(stringResource(R.string.terminal_send)) } },
        dismissButton = { TextButton(onClick = { presentation.pasteReview = null }) { Text(stringResource(R.string.common_cancel)) } },
    ) }
    if (presentation.settingsOpen) TerminalAppearanceDialog(presentation, onReadSettings, onSaveSettings)
    val sessionNames = state.sessions.mapIndexed { index, session ->
        session.sessionId to stringResource(R.string.terminal_session_name, index + 1)
    }.toMap()
    val compactStatus = stringResource(when {
        state.connecting && state.retryAttempt > 0 -> R.string.terminal_recovering
        state.connecting -> R.string.terminal_connecting
        state.busy -> R.string.terminal_switching
        state.error -> R.string.terminal_failed
        state.sessionLost -> R.string.terminal_session_lost
        state.connected -> R.string.terminal_connected
        else -> R.string.terminal_detached
    })
    val expandChromeLabel = stringResource(R.string.terminal_chrome_expand)
    val collapseChromeLabel = stringResource(R.string.terminal_chrome_collapse)
    val immersiveChromeLabel = stringResource(R.string.terminal_chrome_immersive)
    val exitImmersiveLabel = stringResource(R.string.terminal_chrome_exit_immersive)
    val inputToggleLabel = stringResource(if (inputCollapsed) R.string.terminal_input_show else R.string.terminal_input_hide)
    BackHandler(enabled = chrome == TerminalChrome.Immersive) { onChromeChange(TerminalChrome.Compact) }

    /** The overflow carries what the full header draws as buttons, so the phone default can stay at 48dp. */
    val actions: @Composable (TerminalChrome, Boolean, Boolean) -> Unit = { mode, wide, compact ->
        Box {
            IconButton(onClick = { menuOpen = true }, modifier = Modifier.size(48.dp)) {
                Icon(Icons.Default.MoreVert, contentDescription = sessionActionsLabel, modifier = Modifier.size(24.dp))
            }
            DropdownMenu(expanded = menuOpen, onDismissRequest = { menuOpen = false }) {
                if (!state.connected && !state.connecting) DropdownMenuItem(
                    text = { Text(stringResource(R.string.terminal_reconnect)) },
                    onClick = { menuOpen = false; onConnect() })
                else DropdownMenuItem(
                    text = { Text(stringResource(R.string.terminal_new)) },
                    onClick = { menuOpen = false; onAttach(null) },
                    enabled = state.connected && !state.busy)
                if ((compact || inputCollapsed) && !presentation.searchOpen) DropdownMenuItem(
                    text = { Text(stringResource(R.string.terminal_search)) },
                    onClick = { menuOpen = false; presentation.searchOpen = true })
                state.sessions.forEach { session ->
                    val stamp = terminalSessionLabel(session.createdAt, sessionNames[session.sessionId].orEmpty(), System.currentTimeMillis())
                    DropdownMenuItem(text = { Text(stamp) }, enabled = state.connected && !state.busy, onClick = {
                        menuOpen = false
                        if (session.sessionId != state.sessionId) onAttach(session.sessionId)
                    })
                }
                if (state.sessions.size > 1 && state.sessions.any { it.sessionId == state.sessionId }) {
                    val targets = state.sessions.filter { it.sessionId != state.sessionId }
                    DropdownMenuItem(text = { Text(stringResource(R.string.terminal_close_others)) },
                        enabled = state.connected && !state.busy,
                        onClick = {
                            menuOpen = false
                            closeReview = targets.map { it.sessionId } to targets.joinToString("\n") {
                                terminalSessionLabel(it.createdAt, sessionNames[it.sessionId].orEmpty(), System.currentTimeMillis())
                            }
                        })
                }
                if (mode == TerminalChrome.Compact) DropdownMenuItem(
                    text = { Text(expandChromeLabel) },
                    onClick = { menuOpen = false; onChromeChange(TerminalChrome.Full) })
                DropdownMenuItem(text = { Text(stringResource(R.string.terminal_font_smaller)) },
                    onClick = { menuOpen = false; fontChange(-1) }, enabled = fontSize > 8)
                DropdownMenuItem(text = { Text(stringResource(R.string.terminal_font_larger)) },
                    onClick = { menuOpen = false; fontChange(1) }, enabled = fontSize < 40)
                if (mode == TerminalChrome.Full) DropdownMenuItem(
                    text = { Text(collapseChromeLabel) },
                    onClick = { menuOpen = false; onChromeChange(TerminalChrome.Compact) })
                if (mode != TerminalChrome.Immersive && !wide) DropdownMenuItem(
                    text = { Text(immersiveChromeLabel) },
                    onClick = { menuOpen = false; onChromeChange(TerminalChrome.Immersive) })
                if (!presentation.searchOpen) DropdownMenuItem(text = { Text(inputToggleLabel) },
                    onClick = { menuOpen = false; onInputCollapsedChange(!inputCollapsed) })
            }
        }
    }
    closeReview?.let { (ids, target) -> AlertDialog(
        onDismissRequest = { closeReview = null },
        title = { Text(stringResource(R.string.terminal_close)) },
        text = { Text(stringResource(R.string.terminal_close_confirm, target), modifier = Modifier.heightIn(max = 320.dp).verticalScroll(rememberScrollState())) },
        confirmButton = { TextButton(enabled = state.connected && !state.busy, onClick = {
            if (ids.size == 1) onCloseSession(ids.single()) else onCloseSessions(ids)
            closeReview = null
        }) { Text(stringResource(R.string.terminal_close)) } },
        dismissButton = { TextButton(onClick = { closeReview = null }) { Text(stringResource(R.string.common_cancel)) } },
    ) }
    TerminalScreenLayout(modifier = modifier, imeInsets = imeInsets,
        chrome = chrome,
        inputCollapsed = inputCollapsed || presentation.searchOpen,
        immersiveAllowed = state.connected && !state.error,
        sidebar = {
        Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
            Text(stringResource(R.string.terminal_sessions_title), style = MaterialTheme.typography.titleSmall)
            if (!state.connected && !state.connecting) Button(onClick = onConnect) { Text(stringResource(R.string.terminal_reconnect)) }
            else Button(onClick = { onAttach(null) }, enabled = state.connected && !state.busy) { Text(stringResource(R.string.terminal_new)) }
            LazyColumn(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                items(state.sessions, key = { it.sessionId }) { session ->
                    val active = session.sessionId == state.sessionId
                    val stamp = terminalSessionLabel(session.createdAt, sessionNames[session.sessionId].orEmpty(), System.currentTimeMillis())
                    TerminalSessionChip(if (active) "${stringResource(R.string.terminal_session_current)} · $stamp" else stamp,
                        active, "${stringResource(R.string.terminal_close)} · $stamp", state.connected && !state.busy,
                        { if (!active) onAttach(session.sessionId) }, { closeReview = listOf(session.sessionId) to stamp }, constrained = true)
                }
            }
        }
    }, header = { resolved, compact, wide ->
        when (resolved) {
            TerminalChrome.Immersive -> Unit
            TerminalChrome.Compact -> {
                TerminalTopBar(
                    title = "${owner.userName} · ${owner.effectiveBaseUrl}",
                    status = compactStatus,
                    connected = state.connected && !state.error && !state.sessionLost,
                    problem = state.error || state.sessionLost,
                    expandLabel = expandChromeLabel,
                    onExpand = { onChromeChange(TerminalChrome.Full) },
                    onRetry = if (!state.connected && !state.connecting) onConnect else null,
                    retryLabel = stringResource(R.string.terminal_reconnect),
                    actions = { actions(TerminalChrome.Compact, wide, compact) },
                )
                if (!inputCollapsed && !compact && !presentation.searchOpen) TerminalOutputToolbar(presentation, state, ::copyOutput, ::reviewClipboard, onClearOutput)
                state.exitCode?.let { Text(stringResource(R.string.terminal_exit_code, it), style = MaterialTheme.typography.bodySmall) }
            }
            TerminalChrome.Full -> {
        // Keep long server addresses to one line so they cannot consume the terminal viewport.
        if (compact) {
            val selectedSession = state.sessions.firstOrNull { it.sessionId == state.sessionId }
            val sessionLabel = selectedSession?.let {
                terminalSessionLabel(it.createdAt, sessionNames[it.sessionId].orEmpty(), System.currentTimeMillis())
            }
            Text(listOfNotNull(owner.userName, sessionLabel).joinToString(" · "), style = MaterialTheme.typography.bodySmall,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        } else Column {
            Text("${owner.userName} · ${owner.effectiveBaseUrl}", style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        if (!compact || !state.connected || state.error || state.sessionLost || state.busy) Text(stringResource(when {
            state.connecting && state.retryAttempt > 0 -> R.string.terminal_recovering
            state.connecting -> R.string.terminal_connecting
            state.busy -> R.string.terminal_switching
            state.error -> R.string.terminal_failed
            state.sessionLost -> R.string.terminal_session_lost
            state.connected -> R.string.terminal_connected
            else -> R.string.terminal_detached
        }), style = MaterialTheme.typography.bodySmall, maxLines = 1, overflow = TextOverflow.Ellipsis,
            color = if (state.error) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant)
        if (!compact) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                Box(Modifier.weight(1f)) {
                    if (!state.connected && !state.connecting) Button(onClick = { onConnect() }) {
                        Text(stringResource(R.string.terminal_reconnect), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    } else Button(onClick = { onAttach(null) }, enabled = state.connected && !state.busy) {
                        Text(stringResource(R.string.terminal_new), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
                TextButton(onClick = { fontChange(-1) }, enabled = fontSize > 8,
                    contentPadding = PaddingValues(horizontal = Spacing.xs),
                    modifier = Modifier.width(48.dp).semantics { contentDescription = decreaseFontLabel }) { Text("A−") }
                TextButton(onClick = { fontChange(1) }, enabled = fontSize < 40,
                    contentPadding = PaddingValues(horizontal = Spacing.xs),
                    modifier = Modifier.width(48.dp).semantics { contentDescription = increaseFontLabel }) { Text("A+") }
                IconButton(onClick = { onChromeChange(TerminalChrome.Compact) }, modifier = Modifier.size(48.dp)) {
                    Icon(Icons.Default.KeyboardArrowUp, contentDescription = collapseChromeLabel, modifier = Modifier.size(24.dp))
                }
                actions(TerminalChrome.Full, wide, compact)
            }
            if (!wide && state.sessions.isNotEmpty()) {
                // One scrolling row rather than a growing column. `Product.Design.md` gives a phone
                // a single focused session, so switching and pruning must never take rows away from the
                // terminal — which is exactly what a vertical session list did, one session at a time.
                Row(
                    Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
                ) {
                    state.sessions.forEach { session ->
                        val active = session.sessionId == state.sessionId
                        val stamp = terminalSessionLabel(session.createdAt, sessionNames[session.sessionId].orEmpty(), System.currentTimeMillis())
                        TerminalSessionChip(
                            label = if (active) "${stringResource(R.string.terminal_session_current)} · $stamp" else stamp,
                            active = active,
                            closeLabel = "${stringResource(R.string.terminal_close)} · $stamp",
                            enabled = state.connected && !state.busy,
                            onSelect = { if (!active) onAttach(session.sessionId) },
                            onClose = { closeReview = listOf(session.sessionId) to stamp },
                        )
                    }
                }
            }
        }
        if (!inputCollapsed && !compact && !presentation.searchOpen) TerminalOutputToolbar(presentation, state, ::copyOutput, ::reviewClipboard, onClearOutput)
        state.exitCode?.let { Text(stringResource(R.string.terminal_exit_code, it), style = MaterialTheme.typography.bodySmall) }
            }
        }
    }, output = {
        TerminalEntry(owner, Modifier.fillMaxSize().clipToBounds().testTag("terminal-output-region"), onReady = { outputReady = true }) {
        Box(Modifier.fillMaxSize()) {
            if (terminalType == TerminalType.Xterm) {
                XtermTerminal(
                sessionId = state.sessionId.orEmpty(), output = state.rawOutput,
                appearance = presentation.settings,
                query = presentation.search, matchIndex = presentation.searchIndex, onMatches = { xtermCount = it },
                fontSize = fontSize.toFloat() * fontScale, connected = state.canInput,
                onSend = { onSend(it) }, onResize = onResize,
                onZoom = { step -> fontChange(step) }, modifier = Modifier.fillMaxSize(),
            )
            } else {
            BoxWithConstraints(Modifier.fillMaxSize()) {
                val width = maxWidth.value
                val height = maxHeight.value
                LaunchedEffect(width, height, fontSize, fontScale, cellWidth) {
                    // Text size is in scaled pixels; subtract the actual transcript padding first.
                    onResize(((width - 2 * Spacing.md.value) / cellWidth).toInt(),
                        ((height - 2 * Spacing.md.value) / (fontSize * fontScale * 1.5f)).toInt())
                }
                Surface(Modifier.fillMaxSize(), color = terminalColor(presentation.settings.backgroundColor), contentColor = terminalColor(presentation.settings.foregroundColor), shape = MaterialTheme.shapes.medium) {
                    Box {
                        SelectionContainer { Column(Modifier.fillMaxSize().verticalScroll(scroll)
                            .horizontalScroll(outputHorizontal).padding(Spacing.md)) {
                            if (state.output.isEmpty() && state.connected && !state.busy && state.sessionId == null)
                                Text(stringResource(R.string.terminal_empty), color = Color(0xFFB7C5D0))
                            else Text(highlighted, inlineContent = inlineCells, style = terminalStyle, softWrap = false, onTextLayout = { textLayout = it },
                                modifier = Modifier.testTag("terminal-output").drawBehind {
                                    val layout = textLayout
                                    val cursor = state.frame.cursor
                                    if (state.canInput && layout != null && cursor != null && cursor < layout.layoutInput.text.length) {
                                        val bounds = layout.getBoundingBox(cursor)
                                        drawRect(terminalColor(presentation.settings.cursorColor), Offset(bounds.left, bounds.top),
                                            Size(bounds.width.coerceAtLeast(cellWidth * density.density * state.frame.cursorWidth), bounds.height), style = Stroke(1.dp.toPx()))
                                    }
                                })
                        } }
                        if (!presentation.followOutput && state.output.isNotEmpty()) TextButton(
                            onClick = { presentation.followOutput = true; uiScope.launch { scroll.scrollTo(scroll.maxValue) } },
                            modifier = Modifier.align(Alignment.BottomEnd).background(MaterialTheme.colorScheme.surface, CircleShape),
                        ) { Text(stringResource(R.string.terminal_latest)) }
                    }
                }
            }
            }
            if (state.connecting || state.busy && state.sessionId == null) TerminalLoading(connecting = state.connecting)
        }
        }
    }, keys = { immersive ->
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            if (immersive) OutlinedButton(onClick = { onChromeChange(TerminalChrome.Compact) },
                modifier = Modifier.testTag("terminal-immersive-exit")) { Text(exitImmersiveLabel) }
            OutlinedButton(onClick = { presentation.ctrlNext = !presentation.ctrlNext }, enabled = state.canInput) {
                Text(if (presentation.ctrlNext) "Ctrl ✓" else "Ctrl")
            }
            OutlinedButton(onClick = { presentation.altNext = !presentation.altNext }, enabled = state.canInput) {
                Text(if (presentation.altNext) "Alt ✓" else "Alt")
            }
            TerminalExtendedKeys
                .forEach { (label, key) -> OutlinedButton(onClick = {
                    if (onSend(terminalKeyPayload(key, presentation.ctrlNext, presentation.altNext, applicationCursor = state.frame.applicationCursor))) {
                        presentation.ctrlNext = false; presentation.altNext = false
                    }
                }, enabled = state.canInput) { Text(label) } }
        }
    }, input = { compact ->
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.sm), verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(value = input, onValueChange = presentation::edit, modifier = Modifier.weight(1f).heightIn(min = 56.dp).focusRequester(commandFocus).onPreviewKeyEvent { event ->
                if (event.type != KeyEventType.KeyDown) false
                else if (event.isCtrlPressed && event.isShiftPressed && event.key == Key.V) { reviewClipboard(); true }
                else if (event.isCtrlPressed && event.isShiftPressed && event.key == Key.C) { copyOutput(); true }
                else if (event.isCtrlPressed && event.isShiftPressed && event.key == Key.F) {
                    returnToCommand = true
                    presentation.searchOpen = true
                    true
                }
                else if (event.key == Key.Enter && !event.isShiftPressed) { sendLine(); true }
                else if (state.canInput && input.isEmpty()) terminalHardwarePayload(event, state.frame.applicationCursor)?.let { onSend(it); true } ?: false
                else false
            },
                label = { Text(stringResource(R.string.terminal_input)) }, enabled = state.canInput,
                maxLines = if (compact) 1 else 3,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send), keyboardActions = KeyboardActions(onSend = { sendLine() }))
            Button(onClick = { sendLine() }, enabled = state.canInput) { Text(stringResource(R.string.terminal_send)) }
        }
    }, collapsedInput = {
        if (presentation.searchOpen) TerminalSearch(presentation, matchCount)
        else Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
            TextButton(onClick = { onInputCollapsedChange(false) },
                modifier = Modifier.testTag("terminal-input-collapsed")) {
                Text(stringResource(R.string.terminal_input_show))
            }
        }
    })
}

/**
 * One entry of the session strip.
 *
 * The attached session is both tinted and named — colour alone never carries the state — and every
 * entry closes itself, because a PTY is freed only by an explicit Server call and a phone has no room
 * for a separate screen of session management.
 */
@Composable
private fun TerminalSessionChip(
    label: String,
    active: Boolean,
    closeLabel: String,
    enabled: Boolean,
    onSelect: () -> Unit,
    onClose: () -> Unit,
    constrained: Boolean = false,
) {
    val container = if (active) MaterialTheme.colorScheme.secondaryContainer else MaterialTheme.colorScheme.surfaceContainerHighest
    val content = if (active) MaterialTheme.colorScheme.onSecondaryContainer else MaterialTheme.colorScheme.onSurfaceVariant
    Row(
        modifier = Modifier
            .then(if (constrained) Modifier.fillMaxWidth() else Modifier)
            .clip(RoundedCornerShape(Radius.pill))
            .background(container)
            .clickable(enabled = enabled, role = Role.Tab, onClick = onSelect)
            .semantics { selected = active }
            .padding(start = Spacing.md, end = Spacing.xs),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(label, style = MaterialTheme.typography.labelMedium, color = content, maxLines = 1,
            overflow = TextOverflow.Ellipsis, modifier = if (constrained) Modifier.weight(1f) else Modifier)
        IconButton(onClick = onClose, enabled = enabled, modifier = Modifier.size(48.dp)) {
            Icon(Icons.Default.Close, contentDescription = closeLabel, tint = content, modifier = Modifier.size(24.dp))
        }
    }
}
