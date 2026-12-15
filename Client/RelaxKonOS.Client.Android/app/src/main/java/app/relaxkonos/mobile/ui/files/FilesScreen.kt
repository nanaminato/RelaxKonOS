package app.relaxkonos.mobile.ui.files

import app.relaxkonos.mobile.data.bytePercent
import app.relaxkonos.mobile.ui.common.directoryShortcut
import androidx.compose.runtime.key
import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import app.relaxkonos.mobile.ui.common.rememberUsageOpenDocument

import app.relaxkonos.mobile.ui.common.ActionLabel
import android.Manifest
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.StringRes
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import app.relaxkonos.mobile.ui.common.FileSearchFocus
import app.relaxkonos.mobile.ui.common.NoFileMatches
import app.relaxkonos.mobile.ui.common.FileBrowserLayout
import app.relaxkonos.mobile.ui.common.rememberFileListState
import app.relaxkonos.mobile.ui.common.rememberFolderReturn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Checkbox
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import app.relaxkonos.mobile.ui.common.DirectoryButton
import app.relaxkonos.mobile.ui.common.DirectoryHistoryButtons
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.runtime.Composable
import app.relaxkonos.mobile.ui.common.FileNameActionLabel
import app.relaxkonos.mobile.ui.common.FileNameField
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.data.FileBatchAction
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.data.TransferKind
import app.relaxkonos.mobile.data.UploadFailure
import app.relaxkonos.mobile.data.UploadResumeEntry
import app.relaxkonos.mobile.data.UploadStage
import app.relaxkonos.mobile.data.UploadState
import app.relaxkonos.mobile.ui.common.ConfirmDangerousDialog
import app.relaxkonos.mobile.ui.common.EmptyState
import app.relaxkonos.mobile.ui.common.ActionFeedback
import app.relaxkonos.mobile.ui.common.IconBadge
import app.relaxkonos.mobile.ui.common.KeyValueRow
import app.relaxkonos.mobile.ui.common.ListRow
import app.relaxkonos.mobile.ui.common.ProgressSheet
import app.relaxkonos.mobile.ui.common.RemotePathKind
import app.relaxkonos.mobile.ui.common.RemotePathPicker
import app.relaxkonos.mobile.ui.common.ScreenHeader
import app.relaxkonos.mobile.ui.common.SectionCard
import app.relaxkonos.mobile.ui.common.appContainer
import app.relaxkonos.mobile.ui.common.collectAsStateValue
import app.relaxkonos.mobile.ui.common.formatSize
import app.relaxkonos.mobile.ui.common.formatTimestamp
import app.relaxkonos.mobile.ui.common.text
import app.relaxkonos.mobile.ui.common.UiMessage
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.launch

@Composable
internal fun RevealFileNameResult(
    result: FileNameResult?, login: String?, directory: String, visible: List<RemoteEntry>,
    list: LazyListState, consume: (FileNameResult) -> Unit,
) {
    if (result == null || result.login != login || result.directory != directory) return
    val index = visible.indexOfFirst(result::matches)
    if (index < 0) return
    LaunchedEffect(result, list, index) {
        list.scrollToItem(index)
        consume(result)
    }
}

@Composable
internal fun FilesDirectoryBackHandler(
    canGoUp: Boolean,
    busy: Boolean,
    selecting: Boolean,
    query: String,
    onExitSelection: () -> Unit,
    onClearSearch: () -> Unit,
    onGoUp: () -> Unit,
) {
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    androidx.activity.compose.BackHandler(enabled = canGoUp || busy || selecting || query.isNotEmpty()) {
        when {
            busy -> Unit
            selecting -> onExitSelection()
            query.isNotEmpty() -> {
                keyboard?.hide()
                focus.clearFocus()
                onClearSearch()
            }
            else -> onGoUp()
        }
    }
}

/**
 * The file list.
 *
 * The location bar is always visible, including while a directory is loading, because "where am I" is
 * a permanent part of this destination rather than something shown only on success. It is a single row
 * of three controls — up, path, refresh — with the two write actions on their own line, so "navigate"
 * and "change something" never sit under the same thumb.
 *
 * [onOpenDetail] is invoked when the user picks something the detail view must show. In the Expanded
 * layout the caller passes a no-op, because the detail is already on screen as a pane.
 */
@Composable
fun FilesScreen(
    viewModel: FilesViewModel,
    onOpenDetail: () -> Unit,
    modifier: Modifier = Modifier,
) {
    var cloudOpen by remember { mutableStateOf(false) }
    if (cloudOpen) CloudAuthorizationDialog(appContainer(), onDismiss = { cloudOpen = false })
    val pickUpload = rememberLauncherForActivityResult(rememberUsageOpenDocument("FilesScreen.upload")) { uri ->
        uri?.let(viewModel::upload)
    }

    // Asked for only once an upload is actually running, and never before it starts: the permission is
    // what makes the transfer's cancel action visible, so the moment the user has a transfer to cancel is
    // the only moment the question has a reason. A refusal costs the notification, not the upload.
    val requestUploadNotifications = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { viewModel.uploadNotificationPromptHandled() }

    LaunchedEffect(viewModel.uploadNotificationPrompt) {
        if (viewModel.uploadNotificationPrompt) {
            requestUploadNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }

    LaunchedEffect(Unit) { viewModel.start() }

    // Only one upload runs at a time, so the picker stays closed while either route is busy. The
    // resumable route is not awaited by this page, which is why its running state comes from the
    // coordinator's flow rather than from `transfer`.
    val uploadRunning = viewModel.uploadState.collectAsStateValue()?.isRunning == true

    FilesDirectoryBackHandler(viewModel.canGoUp, viewModel.batchRunning || viewModel.mutationBusy,
        viewModel.selectionMode, viewModel.query, viewModel::toggleSelection,
        onClearSearch = { viewModel.query = "" }, onGoUp = viewModel::goUp)

    var menuForPath by remember { mutableStateOf<String?>(null) }
    val canNavigate = !viewModel.batchRunning && !viewModel.mutationBusy
    var locationOpen by remember { mutableStateOf(false) }
    if (locationOpen) FileLocationDialog(
        initialPath = viewModel.path,
        enabled = canNavigate,
        onOpen = viewModel::openAddress,
        onClose = { locationOpen = false },
    )

    val listing = viewModel.listing
    val visible = viewModel.visibleEntries
    val sessionId = appContainer().activeSession?.sessionInstanceId
    val fileListState = rememberFileListState(viewModel.path, viewModel.query, sessionId)
    RevealFileNameResult(viewModel.nameResult, sessionId, viewModel.path, visible, fileListState, viewModel::consumeNameResult)
    rememberFolderReturn(
        viewModel.path, listing != null && !viewModel.loading && !viewModel.directoryReadFailed &&
            !viewModel.showingCachedFiles && viewModel.query.isBlank(), fileListState, sessionId, viewModel.folderReturns,
    ) { child -> visible.indexOfFirst { it.isDirectory && it.path == child } }
    val search = remember(viewModel) { FileSearchFocus() }
    FileBrowserLayout(viewModel.path, browsing = true,
        modifier = search.shortcuts(modifier, viewModel.query) { viewModel.query = it }
            .directoryShortcut(
                enabled = canNavigate && !locationOpen,
                up = if (viewModel.canGoUp) viewModel::goUp else null,
                back = if (viewModel.canGoBack) viewModel::goBack else null,
                forward = if (viewModel.canGoForward) viewModel::goForward else null,
                open = { locationOpen = true },
            ),
        controls = { inlineHistory ->
        ScreenHeader(title = stringResource(R.string.nav_files))

        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
        ) {
            if (inlineHistory) DirectoryHistoryButtons(
                canBack = canNavigate && viewModel.canGoBack,
                canForward = canNavigate && viewModel.canGoForward,
                onBack = viewModel::goBack, onForward = viewModel::goForward,
            )
            FilledTonalIconButton(onClick = { viewModel.goUp() }, enabled = viewModel.canGoUp && !viewModel.batchRunning && !viewModel.mutationBusy) {
                DesktopIcon(
                    icon = DesktopIcons.parentDirectory,
                    size = 24.dp,
                    contentDescription = stringResource(R.string.files_action_up),
                )
            }
            DirectoryButton(
                path = viewModel.path.ifBlank { stringResource(R.string.files_root) },
                enabled = canNavigate,
                modifier = Modifier.weight(1f),
                onClick = { locationOpen = true },
            )
            IconButton(onClick = { viewModel.refresh() }, enabled = !viewModel.loading && !viewModel.mutationBusy && !viewModel.batchRunning) {
                DesktopIcon(
                    icon = DesktopIcons.refresh,
                    size = 24.dp,
                    contentDescription = stringResource(R.string.common_refresh),
                )
            }
        }

        FileBrowserControls(viewModel, search, visible, inlineHistory, onCloudAuthorization = { cloudOpen = true },
            onUpload = { pickUpload.launch(arrayOf("*/*")) }, uploadRunning = uploadRunning)

        // Above the list, not below it: an unfinished upload is a thing the user came here to act on,
        // and a card that only appears once every entry has been scrolled past is a card nobody sees.
        if (viewModel.showingCachedFiles) Text(stringResource(R.string.files_cache_refreshing))
        FileResumableUploadsCard(viewModel)

        if (viewModel.directoryReadFailed && visible.isNotEmpty()) {
            Text(stringResource(R.string.files_listing_stale), color = MaterialTheme.colorScheme.error)
        }
    }) { listModifier ->
        if (visible.isEmpty() && !viewModel.loading && !viewModel.directoryReadFailed &&
            !viewModel.showingCachedFiles && viewModel.query.isNotBlank() &&
            listing?.entries?.any { viewModel.showHidden || !it.isHidden } == true
        ) {
            NoFileMatches(
                onClear = { refocus -> search.clear(refocus) { viewModel.query = it } },
                modifier = listModifier.verticalScroll(rememberScrollState()),
            )
        } else if (listing == null || visible.isEmpty()) {
            EmptyState(
                text = stringResource(when {
                    viewModel.loading || viewModel.showingCachedFiles -> R.string.common_loading
                    viewModel.directoryReadFailed || listing == null -> R.string.files_read_failed
                    else -> R.string.files_empty
                }),
                icon = DesktopIcons.notice,
                modifier = listModifier.verticalScroll(rememberScrollState()),
            )
        } else {
            LazyColumn(
                state = fileListState,
                modifier = listModifier,
                verticalArrangement = Arrangement.spacedBy(Spacing.xs),
            ) {
                items(visible, key = { it.path }) { entry ->
                    val showDetails = { viewModel.select(entry); onOpenDetail() }
                    FileEntryRow(
                        entry = entry,
                        selectionMode = viewModel.selectionMode,
                        checked = entry.path in viewModel.checkedPaths,
                        showingDetails = entry.path == viewModel.selected?.path,
                        batchRunning = viewModel.batchRunning,
                        mutationBusy = viewModel.mutationBusy,
                        onOpen = {
                            if (viewModel.selectionMode) {
                                viewModel.check(entry)
                            } else if (entry.isDirectory) {
                                viewModel.open(entry.path)
                            } else {
                                showDetails()
                            }
                        },
                        onDetails = showDetails,
                    ) {
                        FileEntryMenu(
                            entry = entry,
                            menuOpen = menuForPath == entry.path,
                            onOpenMenu = { menuForPath = entry.path },
                            onCloseMenu = { menuForPath = null },
                            viewModel = viewModel,
                            onDetails = showDetails,
                        )
                    }
                }
            }
        }
    }
}

/** Reserve room for either the directory or the detail pane, even with two active transfers. */
@Composable
internal fun FilesDestinationLayout(
    feedback: @Composable () -> Unit,
    transfers: @Composable () -> Unit,
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit,
) {
    BoxWithConstraints(modifier.fillMaxSize()) {
        val feedbackLimit = maxHeight * 0.25f
        val transferLimit = maxHeight * 0.35f
        Column(Modifier.fillMaxSize()) {
            Column(Modifier.fillMaxWidth().heightIn(max = feedbackLimit).verticalScroll(rememberScrollState())) {
                feedback()
            }
            Box(Modifier.weight(1f)) { content() }
            Column(Modifier.fillMaxWidth().heightIn(max = transferLimit).verticalScroll(rememberScrollState())) {
                transfers()
            }
        }
    }
}

/**
 * The message banner for everything the files destination reports.
 *
 * It is rendered by the destination rather than by a screen because a transfer and a failed
 * navigation both outlive the page that started them: the Compact and Medium layouts pop the list out
 * of the composition while the file detail is shown, so a banner owned by the list would surface a
 * result only on the way back — long after the moment it describes.
 */
@Composable
fun FileActionFeedback(viewModel: FilesViewModel, modifier: Modifier = Modifier) {
    viewModel.message?.let { banner ->
        val hidden = viewModel.nameResult?.takeIf { result -> viewModel.visibleEntries.none(result::matches) }
        ActionFeedback(
            message = hidden?.hiddenFeedback ?: banner,
            onRetry = { viewModel.refresh() },
            onDismiss = { viewModel.dismissMessage(banner) },
            modifier = modifier.padding(horizontal = Spacing.lg, vertical = Spacing.sm),
        )
    }
}

@Composable
internal fun FileBatchProgress(
    path: String, index: Int, total: Int, stopping: Boolean, onStop: () -> Unit, modifier: Modifier = Modifier,
) {
    var collapsed by remember { mutableStateOf(false) }
    ProgressSheet(
        title = stringResource(if (stopping) R.string.files_batch_stopping_title else R.string.files_batch_running),
        detail = path,
        progress = index.toFloat() / total.coerceAtLeast(1),
        collapsed = collapsed,
        onCollapsedChange = { collapsed = it },
        onCancel = if (stopping) null else onStop,
        cancelLabel = R.string.files_batch_stop,
        footnote = stringResource(if (stopping) R.string.files_batch_stopping else R.string.files_batch_stop_hint),
        modifier = modifier.padding(horizontal = Spacing.lg, vertical = Spacing.sm),
    )
}

/**
 * The progress card for the transfer in flight, pinned below the files content.
 *
 * Like the banner, it belongs to the destination: a download started from the detail page is still
 * running when that page is popped, and a card that left with it would be the only sign the user ever
 * gets that anything happened. The card is collapsible and never blocks navigation
 * (`Shell.Design.md` §3.4).
 */
@Composable
fun FileTransferCard(viewModel: FilesViewModel, modifier: Modifier = Modifier) {
    if (viewModel.batchRunning) {
        FileBatchProgress(viewModel.batchPath, viewModel.batchProgress, viewModel.batchTotal,
            viewModel.batchStopRequested, viewModel::stopBatch, modifier)
        return
    }
    val transfer = viewModel.transfer ?: return
    ProgressSheet(
        title = stringResource(
            when (transfer.kind) {
                TransferKind.Download -> R.string.files_downloading
                TransferKind.Upload -> R.string.files_uploading
                TransferKind.Move -> R.string.files_moving
                TransferKind.Copy -> R.string.files_copying
            },
        ),
        detail = transfer.label,
        progress = transfer.progress,
        footnote = if (transfer.totalBytes != null || transfer.transferredBytes > 0)
            transferSummary(transfer.transferredBytes, transfer.totalBytes) else null,
        collapsed = transfer.collapsed,
        onCollapsedChange = { viewModel.setTransferCollapsed(it) },
        onCancel = viewModel::cancelActiveTransfer,
        modifier = modifier.padding(horizontal = Spacing.lg, vertical = Spacing.sm),
    )
}

/**
 * The card for the resumable upload in flight, or the last one that stopped.
 *
 * It sits beside [FileTransferCard] for the same reason that one does — a multi-gigabyte transfer
 * outlives the page that started it — but it is a card of its own because it answers a different
 * question. A transfer card reports bytes; this one also reports that the transfer is stoppable *and
 * continuable*, which is the entire point of the resumable protocol. A stopped upload has deliberately
 * kept its session, its resume entry and its cache copy, so the card offers "continue" and "discard"
 * instead of pretending the transfer is still running or offering a "retry" that would quietly start
 * again from zero.
 *
 * [UploadStage.Preparing] is drawn as a stage of its own and never as the first few percent: while a
 * document is being copied into the cache nothing has left the device, and a bar that advanced would
 * claim otherwise. For the same reason a stopped transfer's bar is frozen where it stopped rather than
 * left indeterminate, which would read as "still working".
 */
@Composable
fun FileUploadCard(viewModel: FilesViewModel, modifier: Modifier = Modifier) {
    val owner = appContainer().session.state.collectAsStateValue() as? SessionState.Active ?: return
    val state = viewModel.uploadState.collectAsStateValue() ?: return
    FileUploadProgress(
        owner.sessionInstanceId, state, viewModel.resumableUploads.collectAsStateValue().filter(viewModel::ownsUpload),
        collapsed = viewModel.uploadCollapsed,
        onCollapsedChange = viewModel::setUploadCollapsedState,
        onResume = { viewModel.resumeUpload(owner, it) },
        onDiscard = { viewModel.discardUpload(owner, it) },
        onDismiss = { viewModel.dismissUpload(owner) },
        onCancel = { viewModel.cancelUpload(owner) },
        modifier = modifier,
    )
}

@Composable
internal fun FileUploadProgress(
    loginId: String,
    state: UploadState,
    resumable: List<UploadResumeEntry>,
    collapsed: Boolean,
    onCollapsedChange: (Boolean) -> Unit,
    onResume: (UploadResumeEntry) -> Unit,
    onDiscard: (UploadResumeEntry) -> Unit,
    onDismiss: () -> Unit,
    onCancel: () -> Unit,
    modifier: Modifier = Modifier,
) {
    if (state.loginId != loginId || state.isFinished) return
    val stopped = state.failure != null
    // The entry is looked up by session id rather than by file name: two uploads of the same name are
    // two different sessions, and "continue" has to resume the one the failure belongs to.
    val entry = state.uploadId?.let { id -> resumable.firstOrNull { it.uploadId == id } }
    val actions: (@Composable () -> Unit)? =
        if (!stopped) {
            null
        } else {
            {
                if (entry != null) {
                    Button(
                        onClick = { onResume(entry) },
                    ) {
                        Text(stringResource(R.string.files_upload_resume))
                    }
                    UploadDiscardButton(loginId, entry, onDiscard)
                } else {
                    // Nothing is left to continue — a session the server refused outright, or a document
                    // that could not even be staged. Dismissing is the only honest action.
                    OutlinedButton(
                        onClick = onDismiss,
                    ) {
                        Text(stringResource(R.string.common_dismiss))
                    }
                }
            }
        }
    ProgressSheet(
        title = stringResource(uploadTitle(state)),
        detail = state.fileName,
        progress = state.progress,
        collapsed = collapsed,
        onCollapsedChange = onCollapsedChange,
        onCancel = if (stopped) null else onCancel,
        modifier = modifier.padding(horizontal = Spacing.lg, vertical = Spacing.sm),
        footnote = when {
            state.failure == UploadFailure.Network && entry == null -> stringResource(R.string.files_upload_interrupted)
            stopped -> stringResource(uploadFailureText(state.failure!!))
            state.resynchronising -> stringResource(R.string.files_upload_reconciling)
            state.stage == UploadStage.Uploading -> transferSummary(state.displayedBytes, state.totalBytes)
            else -> null
        },
        actions = actions,
    )
}

@Composable
private fun transferSummary(bytes: Long, total: Long?): String {
    val size = formatSize(bytes).orEmpty()
    if (total == null || total <= 0) return size
    return stringResource(R.string.files_upload_progress, size, formatSize(total).orEmpty()) +
        " · ${bytePercent(bytes, total)}%"
}

/**
 * The unfinished uploads this device can still continue.
 *
 * Belongs with the file list rather than beside the transfer card, because it is content and not a
 * receipt: a resume entry outlives the process, so it has to be reachable by opening the files
 * destination rather than by being on screen at the right moment. The transfer currently on the card is
 * filtered out so the same session is never offered twice.
 */
@Composable
fun FileResumableUploadsCard(viewModel: FilesViewModel, modifier: Modifier = Modifier) {
    val owner = appContainer().session.state.collectAsStateValue() as? SessionState.Active ?: return
    val entries = viewModel.resumableUploads.collectAsStateValue().filter(viewModel::ownsUpload)
    val active = viewModel.uploadState.collectAsStateValue()?.uploadId
    val pending = entries.filterNot { it.uploadId == active }
    FileResumableUploads(owner.sessionInstanceId, pending,
        { viewModel.resumeUpload(owner, it) }, { viewModel.discardUpload(owner, it) }, modifier)
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun FileResumableUploads(
    loginId: String,
    pending: List<UploadResumeEntry>,
    onResume: (UploadResumeEntry) -> Unit,
    onDiscard: (UploadResumeEntry) -> Unit,
    modifier: Modifier = Modifier,
) {
    if (pending.isEmpty()) return
    SectionCard(
        title = stringResource(R.string.files_upload_resumable),
        leading = DesktopIcons.upload,
        modifier = modifier,
    ) {
        for (entry in pending) key(entry.uploadId) {
            Column(verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(entry.fileName, style = MaterialTheme.typography.titleSmall)
                Text(entry.targetDirectoryPath, style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                Text(stringResource(R.string.files_upload_progress,
                    formatSize(entry.confirmedOffset).orEmpty(), formatSize(entry.totalLength).orEmpty()),
                    style = MaterialTheme.typography.bodySmall)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    Button(onClick = { onResume(entry) }) {
                        Text(stringResource(R.string.files_upload_resume))
                    }
                    UploadDiscardButton(loginId, entry, onDiscard)
                }
            }
        }
    }
}

@Composable
private fun UploadDiscardButton(loginId: String, entry: UploadResumeEntry, onDiscard: (UploadResumeEntry) -> Unit) {
    var confirming by remember(loginId, entry) { mutableStateOf(false) }
    val label = stringResource(R.string.files_upload_discard)
    OutlinedButton(onClick = { confirming = true }) { Text(label) }
    if (confirming) {
        ConfirmDangerousDialog(
            title = stringResource(R.string.files_upload_discard_title),
            message = stringResource(R.string.files_upload_discard_body, entry.fileName, entry.targetDirectoryPath),
            confirmLabel = label,
            onConfirm = {
                if (confirming) {
                    confirming = false
                    onDiscard(entry)
                }
            },
            onDismiss = { confirming = false },
        )
    }
}

@StringRes
private fun uploadTitle(state: UploadState): Int = when {
    state.failure != null -> R.string.files_upload_resumable
    state.stage == UploadStage.Preparing -> R.string.files_upload_preparing
    state.stage == UploadStage.Committing -> R.string.files_upload_committing
    else -> R.string.files_uploading
}

/** One sentence per failure, in terms of what the user has to do about it. */
@StringRes
private fun uploadFailureText(failure: UploadFailure): Int = when (failure) {
    UploadFailure.Network -> R.string.files_upload_failed_network
    UploadFailure.ServerStorage -> R.string.files_upload_failed_server_storage
    UploadFailure.LocalCache -> R.string.files_upload_failed_local_cache
    UploadFailure.SourceChanged -> R.string.files_upload_failed_source_changed
    UploadFailure.SourceUnreadable -> R.string.files_upload_failed_source_unreadable
    UploadFailure.ElevationRequired -> R.string.files_upload_failed_elevation
    UploadFailure.SessionLost -> R.string.files_upload_failed_session
    UploadFailure.NameUnusable -> R.string.files_upload_failed_name
    UploadFailure.Server -> R.string.files_upload_failed_server
}

@Composable
internal fun FileEntryRow(
    entry: RemoteEntry,
    selectionMode: Boolean,
    checked: Boolean,
    showingDetails: Boolean,
    batchRunning: Boolean,
    mutationBusy: Boolean,
    onOpen: () -> Unit,
    onDetails: () -> Unit,
    menu: @Composable () -> Unit,
) {
    val mutable = FileBrowserPolicy.mutable(entry)
    val selectable = mutable && !batchRunning
    val selected = if (selectionMode) checked else showingDetails
    ListRow(
        title = entry.name,
        titleMaxLines = if (selected) Int.MAX_VALUE else 2,
        supporting = listOfNotNull(
            stringResource(if (entry.isDrive) R.string.files_kind_drive else if (entry.isDirectory) R.string.files_kind_directory else R.string.files_kind_file),
            formatSize(entry.sizeBytes),
            formatTimestamp(entry.modifiedAtMillis),
        ).joinToString(" · "),
        leading = { IconBadge(icon = if (entry.isDrive) DesktopIcons.storage else DesktopIcons.fileFor(entry.name, entry.isDirectory)) },
        selected = selected,
        trailing = {
            when {
                selectionMode -> Checkbox(checked = checked, onCheckedChange = null, enabled = selectable)
                !mutable -> IconButton(onClick = onDetails, enabled = !batchRunning && !mutationBusy) {
                    DesktopIcon(icon = DesktopIcons.notice, size = 24.dp,
                        contentDescription = stringResource(R.string.files_detail_title))
                }
                else -> menu()
            }
        },
        onClick = if (selectionMode && !selectable) null else onOpen,
    )
}

@Composable
private fun FileEntryMenu(
    entry: RemoteEntry,
    menuOpen: Boolean,
    onOpenMenu: () -> Unit,
    onCloseMenu: () -> Unit,
    viewModel: FilesViewModel,
    onDetails: () -> Unit,
) {
    Box {
        IconButton(onClick = onOpenMenu, enabled = !viewModel.batchRunning && !viewModel.mutationBusy) {
            DesktopIcon(
                icon = DesktopIcons.overflow,
                size = 24.dp,
                contentDescription = stringResource(R.string.files_action_more),
            )
        }
        DropdownMenu(expanded = menuOpen, onDismissRequest = onCloseMenu) {
            DropdownMenuItem(text = { Text(stringResource(R.string.files_detail_title)) },
                onClick = { onCloseMenu(); onDetails() })
            DropdownMenuItem(
                text = { Text(stringResource(R.string.files_action_rename)) },
                enabled = viewModel.canMutate,
                leadingIcon = { DesktopIcon(icon = DesktopIcons.rename, size = 20.dp) },
                onClick = {
                    onCloseMenu()
                    viewModel.requestRename(entry)
                },
            )
            DropdownMenuItem(
                text = { Text(stringResource(R.string.files_action_copy)) },
                enabled = viewModel.canMutate,
                leadingIcon = { DesktopIcon(icon = DesktopIcons.copy, size = 20.dp) },
                onClick = {
                    onCloseMenu()
                    viewModel.requestTransfer(entry, move = false)
                },
            )
            DropdownMenuItem(
                text = { Text(stringResource(R.string.files_action_move)) },
                enabled = viewModel.canMutate,
                leadingIcon = { DesktopIcon(icon = DesktopIcons.move, size = 20.dp) },
                onClick = {
                    onCloseMenu()
                    viewModel.requestTransfer(entry, move = true)
                },
            )
            DropdownMenuItem(
                text = { Text(stringResource(R.string.common_delete)) },
                enabled = viewModel.canMutate,
                leadingIcon = { DesktopIcon(icon = DesktopIcons.delete, size = 20.dp) },
                onClick = {
                    onCloseMenu()
                    viewModel.requestDelete(entry)
                },
            )
        }
    }
}

/**
 * Properties of the selected entry, and its picture when it holds one.
 *
 * [onBack] is `null` when the caller is rendering this as a pane; a pane has nothing to go back from,
 * and a visible-but-inert back button would misdescribe the layout.
 *
 * The content scrolls, and that is not a detail: a preview was added above the facts, and on a phone
 * held sideways the two together are taller than the window. The header stays outside the scrolling
 * area so the way back never leaves the screen.
 */
@Composable
fun FileDetailScreen(
    viewModel: FilesViewModel,
    onBack: (() -> Unit)?,
    modifier: Modifier = Modifier,
) {
    val container = appContainer()
    val entry = viewModel.selected
    val properties = viewModel.properties

    Column(
        modifier = modifier.fillMaxSize().padding(Spacing.lg),
        verticalArrangement = Arrangement.spacedBy(Spacing.lg),
    ) {
        if (entry == null) {
            ScreenHeader(title = stringResource(R.string.files_detail_title), onBack = onBack)
            EmptyState(
                text = stringResource(R.string.files_detail_none),
                icon = DesktopIcons.notice,
            )
            return@Column
        }

        ScreenHeader(
            title = stringResource(R.string.files_detail_title),
            onBack = onBack,
        )

        Column(
            modifier = Modifier.weight(1f).verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(Spacing.lg),
        ) {
            FileImagePreview(viewModel)
            if (entry.isDirectory) OutlinedButton(onClick = { viewModel.open(entry.path) },
                enabled = !viewModel.batchRunning && !viewModel.mutationBusy) {
                Text(stringResource(R.string.files_open_directory))
            }
            if (!entry.isDirectory) OutlinedButton(onClick = { viewModel.editText(entry.path) }, enabled = !viewModel.batchRunning && !viewModel.mutationBusy) {
                Text(stringResource(R.string.editor_open))
            }

            SectionCard(
                title = entry.name,
                leading = if (entry.isDrive) DesktopIcons.storage else DesktopIcons.fileFor(entry.name, entry.isDirectory),
            ) {
                KeyValueRow(stringResource(R.string.files_label_path), entry.path)
                KeyValueRow(
                    stringResource(R.string.files_label_kind),
                    stringResource(if (entry.isDrive) R.string.files_kind_drive else if (entry.isDirectory) R.string.files_kind_directory else R.string.files_kind_file),
                )
                formatSize(properties?.sizeBytes ?: entry.sizeBytes)?.let {
                    KeyValueRow(stringResource(R.string.files_label_size), it)
                }
                formatTimestamp(properties?.modifiedMillis ?: entry.modifiedAtMillis)?.let {
                    KeyValueRow(stringResource(R.string.files_label_modified), it)
                }
                formatTimestamp(properties?.createdMillis)?.let {
                    KeyValueRow(stringResource(R.string.files_label_created), it)
                }
                formatTimestamp(properties?.accessedMillis)?.let {
                    KeyValueRow(stringResource(R.string.files_label_accessed), it)
                }
                properties?.attributes?.takeIf { it.isNotBlank() }?.let {
                    KeyValueRow(stringResource(R.string.files_label_attributes), it)
                    if (it.split(',').any { attribute -> attribute.trim() == "ReparsePoint" }) {
                        Text(stringResource(R.string.files_link_note), style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
                properties?.permissions?.takeIf { it.isNotBlank() }?.let {
                    KeyValueRow(stringResource(R.string.files_label_permissions), it)
                }
                if (container.capabilities.contains(ServerCapabilities.POSIX_PERMISSIONS) && properties?.unixMode != null) {
                    KeyValueRow(stringResource(R.string.files_permissions_octal), FileBrowserPolicy.formatMode(properties.unixMode))
                    OutlinedButton(onClick = viewModel::openPermissions, enabled = viewModel.canMutate) {
                        Text(stringResource(R.string.files_permissions_edit))
                    }
                }
                if (properties == null) {
                    FilePropertiesFeedback(
                        loading = viewModel.propertiesLoading,
                        needsElevation = viewModel.propertiesNeedsElevation,
                        message = viewModel.propertyMessage,
                        onReload = viewModel::reloadProperties,
                    )
                }
            }

            FileDetailActions(
                entry = entry,
                canDownload = viewModel.canDownload,
                canMutate = viewModel.canMutate,
                onDownload = { viewModel.download(entry) },
                onRename = { viewModel.requestRename(entry) },
                onTransfer = { move -> viewModel.requestTransfer(entry, move) },
                onDelete = { viewModel.requestDelete(entry) },
            )
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun FileDetailActions(
    entry: RemoteEntry,
    canDownload: Boolean,
    canMutate: Boolean,
    onDownload: () -> Unit,
    onRename: () -> Unit,
    onTransfer: (Boolean) -> Unit,
    onDelete: () -> Unit,
) {
    if (!FileBrowserPolicy.mutable(entry)) return
    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
        verticalArrangement = Arrangement.spacedBy(Spacing.xs),
    ) {
        if (!entry.isDirectory) {
            Button(onClick = onDownload, enabled = canDownload) {
                DesktopIcon(icon = DesktopIcons.download, size = 18.dp)
                Spacer(Modifier.width(Spacing.sm))
                Text(stringResource(R.string.files_action_download))
            }
        }
        OutlinedButton(onClick = onRename, enabled = canMutate) {
            Text(stringResource(R.string.files_action_rename))
        }
        TextButton(onClick = { onTransfer(false) }, enabled = canMutate) {
            Text(stringResource(R.string.files_action_copy))
        }
        TextButton(onClick = { onTransfer(true) }, enabled = canMutate) {
            Text(stringResource(R.string.files_action_move))
        }
        TextButton(
            onClick = onDelete,
            enabled = canMutate,
            colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
        ) { ActionLabel(R.string.common_delete) }
    }
}

/** Shared overlay for both list and detail routes, so compact detail actions never become inert. */
@Composable
fun FileOperationOverlays(viewModel: FilesViewModel) {
    val owner = appContainer().session.state.collectAsStateValue() as? SessionState.Active
    FileBatchOverlays(viewModel)
    FilePermissionDialog(viewModel)
    if (viewModel.editorOpen && owner != null) app.relaxkonos.mobile.ui.editor.TextEditorDialog(
        owner, viewModel.editorPath, onSaved = { viewModel.refresh() }, onClose = { viewModel.editorOpen = false })
    viewModel.nameRequest?.let { request ->
        FileNameRequestDialog(request, viewModel.canMutate, viewModel.mutationBusy, viewModel.nameOperationMessage,
            viewModel::cancelName, viewModel::confirmName)
    }
    // The viewer covers the whole window, so it belongs to the destination rather than to the detail
    // pane that opened it: a re-layout that unmounts that pane must not take the picture with it.
    ImagePreviewViewer(viewModel)
}

@Composable
internal fun FileNameRequestDialog(request: FileNameRequest, canConfirm: Boolean, busy: Boolean, error: UiMessage?,
    dismiss: (FileNameRequest) -> Unit, confirm: (FileNameRequest, String) -> Unit) {
    key(request) {
        val cancel = { dismiss(request) }
        val submit = { name: String -> confirm(request, name) }
        if (request.entry == null) NewDirectoryDialog(request.directory, canConfirm, cancel, submit, busy, error)
        else RenameDialog(request.entry, canConfirm, cancel, submit, busy, error)
    }
}

@Composable
internal fun NewDirectoryDialog(parentPath: String, canConfirm: Boolean, onDismiss: () -> Unit, onConfirm: (String) -> Unit,
    busy: Boolean = false, error: UiMessage? = null) {
    FileNameDialog(parentPath, null, canConfirm, onDismiss, onConfirm, busy, error)
}

@Composable
internal fun RenameDialog(entry: RemoteEntry, canConfirm: Boolean, onDismiss: () -> Unit, onConfirm: (String) -> Unit,
    busy: Boolean = false, error: UiMessage? = null) {
    FileNameDialog(entry.path, entry, canConfirm, onDismiss, onConfirm, busy, error)
}

@Composable
private fun FileNameDialog(path: String, entry: RemoteEntry?, canConfirm: Boolean, onDismiss: () -> Unit,
    onConfirm: (String) -> Unit, busy: Boolean, error: UiMessage?) {
    val initial = entry?.name.orEmpty()
    var name by remember(path, entry) { mutableStateOf(initial) }
    val valid = FileBrowserPolicy.validName(name)
    val enabled = !busy && canConfirm && valid && name != initial
    fun submit() { if (enabled) onConfirm(name) }
    AlertDialog(
        modifier = Modifier.imePadding(),
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text(stringResource(if (entry == null) R.string.files_new_directory_title else R.string.files_rename_title)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(if (entry == null) stringResource(R.string.files_new_directory_body, path.ifBlank { "/" }) else path)
                error?.let { Text(it.text(), color = MaterialTheme.colorScheme.error) }
                androidx.compose.runtime.key(path, entry) {
                    FileNameField(name, { name = it }, initial, entry?.isDirectory == false, !busy,
                        R.string.files_invalid_name.takeUnless { valid }, ::submit)
                }
            }
        },
        confirmButton = {
            Button(onClick = ::submit, enabled = enabled) {
                FileNameActionLabel(busy, entry?.let { R.string.files_action_rename })
            }
        },
        dismissButton = { TextButton(onClick = onDismiss, enabled = !busy) { Text(stringResource(R.string.common_cancel)) } },
    )
}

@Composable
internal fun FileApprovalDialog(approvals: FileApprovals, canConfirm: Boolean, submit: (FileApproval, String) -> Unit) {
    val expected = approvals.current ?: return
    key(expected) {
        val target = expected.target
        val dismiss = { approvals.dismiss(expected) }
        val confirm = { path: String -> submit(expected, path) }
        when {
            !expected.single || target.action == FileBatchAction.Delete ->
                FileBatchConfirmation(target, expected.path, canConfirm, dismiss, confirm)
            else -> TransferDialog(target.entries.single(), target.action == FileBatchAction.Move, canConfirm, dismiss, confirm)
        }
    }
}

@Composable
internal fun TransferDialog(entry: RemoteEntry, move: Boolean, canConfirm: Boolean, onDismiss: () -> Unit, onConfirm: (String) -> Unit) {
    var destination by remember(entry, move) { mutableStateOf(entry.path) }
    val problem = FileBrowserPolicy.transferProblem(entry, destination)
    var browsing by remember(entry, move) { mutableStateOf(false) }
    val title = stringResource(if (move) R.string.files_move_title else R.string.files_copy_title)
    AlertDialog(
        modifier = Modifier.imePadding(),
        onDismissRequest = onDismiss,
        title = { Text(title) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(stringResource(R.string.files_transfer_body, entry.path))
                FileDestinationField(destination, R.string.files_destination_path, problem) { destination = it }
                OutlinedButton(onClick = { browsing = true }) {
                    Text(stringResource(R.string.remote_path_browse))
                }
            }
        },
        confirmButton = {
            Button(
                onClick = { onConfirm(destination) },
                enabled = canConfirm && problem == null,
            ) {
                Text(stringResource(if (move) R.string.files_action_move else R.string.files_action_copy))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.common_cancel)) } },
    )
    if (browsing) {
        val files = appContainer().files
        RemotePathPicker(
            kind = RemotePathKind.Directory,
            initialPath = files.navigationParentOf(destination),
            title = R.string.files_destination_path,
            onDismiss = { browsing = false },
            onSelect = { directory ->
                destination = files.childOf(directory, entry.name)
                browsing = false
            },
        )
    }
}

@Composable
internal fun FilePropertiesFeedback(
    loading: Boolean,
    needsElevation: Boolean,
    message: UiMessage?,
    onReload: (Boolean) -> Unit,
) {
    if (loading) {
        Text(stringResource(R.string.common_loading), color = MaterialTheme.colorScheme.onSurfaceVariant)
        return
    }
    if (needsElevation) {
        Text(stringResource(R.string.files_properties_elevation))
    } else {
        Text(
            message?.text() ?: stringResource(R.string.files_detail_unavailable),
            color = MaterialTheme.colorScheme.error,
        )
    }
    TextButton(onClick = { onReload(needsElevation) }) {
        Text(stringResource(if (needsElevation) R.string.files_properties_authorize else R.string.common_retry))
    }
}
