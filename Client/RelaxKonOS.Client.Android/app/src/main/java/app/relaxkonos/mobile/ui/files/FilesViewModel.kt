package app.relaxkonos.mobile.ui.files


import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import android.Manifest
import android.app.Application
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.net.Uri
import android.os.Build
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.referentialEqualityPolicy
import androidx.compose.runtime.derivedStateOf
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.AppContainer
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DirectoryListing
import app.relaxkonos.mobile.core.net.ProblemCodes
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.core.net.RemoteFileProperties
import app.relaxkonos.mobile.core.net.UploadProblemCodes
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.data.FileSort
import app.relaxkonos.mobile.data.FileBatchAction
import app.relaxkonos.mobile.data.FileBatchReport
import app.relaxkonos.mobile.data.FileBatchRunner
import app.relaxkonos.mobile.data.DownloadTarget
import app.relaxkonos.mobile.data.Transfer
import app.relaxkonos.mobile.data.TransferKind
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import app.relaxkonos.mobile.data.PickedDocument
import app.relaxkonos.mobile.data.RecentOperationKind
import app.relaxkonos.mobile.data.UploadResumeEntry
import app.relaxkonos.mobile.data.UploadState
import app.relaxkonos.mobile.data.isDecodableImage
import app.relaxkonos.mobile.data.isSingleShotLength
import app.relaxkonos.mobile.service.UploadForegroundService
import app.relaxkonos.mobile.ui.common.StatusTone
import app.relaxkonos.mobile.ui.common.FolderReturnHistory
import app.relaxkonos.mobile.ui.common.UiMessage
import app.relaxkonos.mobile.ui.common.failureMessage
import app.relaxkonos.mobile.ui.common.fileReadFailureMessage
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import app.relaxkonos.mobile.ui.common.withDebugDetail
import java.io.File
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.Job
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

/**
 * Files destination state.
 *
 * One holder serves both the list and the detail pane, so switching between them — including the
 * Expanded layout, where the detail is a pane rather than a pushed page — never re-fetches the
 * directory and never loses the selection.
 */
class FilesViewModel(application: Application) : AndroidViewModel(application) {
    internal val container: AppContainer get() = getApplication<RelaxKonApplication>().container

    private val fileCacheSettings = application.getSharedPreferences("file-list-cache", android.content.Context.MODE_PRIVATE)
    private val directoryCache = app.relaxkonos.mobile.data.FileListSnapshots<DirectoryListing>()
    var fileListCacheEnabled by mutableStateOf(fileCacheSettings.getBoolean("server-enabled", false))
        private set
    var showingCachedFiles by mutableStateOf(false)
        private set
    fun toggleFileListCache() {
        fileListCacheEnabled = !fileListCacheEnabled
        fileCacheSettings.edit().putBoolean("server-enabled", fileListCacheEnabled).apply()
        val refresh = showingCachedFiles
        directoryCache.clear(); showingCachedFiles = false
        if (refresh) reload()
    }

    var query by mutableStateOf("")
    var showHidden by mutableStateOf(false)
    var sort by mutableStateOf(FileSort.Name)
    var sortDescending by mutableStateOf(false)
    private val selection = FileSelection()
    val selectionMode get() = selection.active
    val checkedPaths get() = selection.paths
    val visibleEntries by derivedStateOf {
        FileBrowserPolicy.visible(listing?.entries.orEmpty(), query, showHidden, sort, sortDescending)
    }
    internal val folderReturns = FolderReturnHistory()
    private val backPaths = mutableListOf<String>()
    private val forwardPaths = mutableListOf<String>()
    var canGoBack by mutableStateOf(false)
        private set
    var canGoForward by mutableStateOf(false)
        private set
    var mutationBusy by mutableStateOf(false)
        private set
    internal val approvals = FileApprovals()
    var batchRunning by mutableStateOf(false)
        private set
    var batchStopRequested by mutableStateOf(false)
        private set
    var batchProgress by mutableStateOf(0)
        private set
    var batchTotal by mutableStateOf(0)
        private set
    var batchPath by mutableStateOf("")
        private set
    var batchReport by mutableStateOf<FileBatchReport?>(null)
        private set
    var clipboard by mutableStateOf<FileBatchTarget?>(null)
        private set
    var permissionsOpen by mutableStateOf(false)
        private set
    var permissionRecursive by mutableStateOf(false)
    var permissionInput by mutableStateOf("")
    var permissionMessage by mutableStateOf<UiMessage?>(null)
        private set
    var propertyMessage by mutableStateOf<UiMessage?>(null)
        private set
    var propertiesNeedsElevation by mutableStateOf(false)
        private set
    // The detail pane also reports decode bounds. Only the full-screen canvas owns pan coordinates.
    internal val viewerViewport = ViewerViewport()
    var viewerTransform by mutableStateOf(ViewerTransform())
        internal set
    private var mutationJob: Job? = null
    private var propertiesJob: Job? = null
    private var propertyRequest = 0L
    val canMutate get() = !loading && !directoryReadFailed && listing != null && !mutationBusy && !batchRunning && transfer == null && batchReport == null &&
        container.activeSession?.executionEligibility?.available == true && !container.uploads.isRunning && !container.fileTransfers.isRunning
    val checkedEntries get() = listing?.entries.orEmpty().filter { it.path in checkedPaths }

    fun toggleSelection() { if (!batchRunning) selection.toggle() }
    fun check(entry: RemoteEntry) { if (!batchRunning) selection.check(entry) }
    fun selectVisible() { if (!batchRunning) selection.selectVisible(visibleEntries) }
    fun clearChecks() { if (!batchRunning) selection.clearChecks() }

    fun copySelection(move: Boolean) {
        if (!canMutate) return
        clipboard = selection.capture(listing?.entries.orEmpty(), visibleEntries, move) ?: return
    }

    private fun requestApproval(target: FileBatchTarget, single: Boolean) {
        val owner = container.activeSession ?: return
        if (owner !== activeSession || !canMutate) return
        approvals.open(target, single, owner.sessionInstanceId, path)
    }

    fun requestBatchDelete() {
        val entries = checkedEntries
        if (entries.isNotEmpty()) requestApproval(FileBatchTarget.fromSelection(entries, visibleEntries, FileBatchAction.Delete), false)
    }

    fun paste() {
        if (path.isNotBlank()) clipboard?.let { requestApproval(it, false) }
    }

    fun stopBatch() { batchStopRequested = true }
    fun dismissBatchReport() { batchReport = null }
    fun clearClipboard() {
        if (batchRunning) return
        approvals.current?.takeIf { it.target === clipboard }?.let(approvals::dismiss)
        clipboard = null
    }

    internal fun confirmOperation(expected: FileApproval, destinationPath: String) {
        val owner = container.activeSession ?: return
        if (owner !== activeSession || !canMutate) return
        val target = expected.target
        if (!expected.single && target.action != FileBatchAction.Delete && target !== clipboard) return
        if (!approvals.consume(expected, owner.sessionInstanceId, path, destinationPath)) return
        val destination: (RemoteEntry) -> String = when {
            target.action == FileBatchAction.Delete -> { _ -> "" }
            expected.single -> { _ -> destinationPath }
            else -> { entry -> container.files.childOf(destinationPath, entry.name) }
        }
        batchRunning = true
        batchStopRequested = false
        batchProgress = 0
        batchTotal = target.entries.size
        mutationJob = viewModelScope.launch {
            try {
                val result = FileBatchRunner(container.files, container.session).run(owner, target.entries, target.action,
                    destination, container.elevationAnswers, { batchStopRequested }) { index, entry ->
                    batchProgress = index; batchPath = entry.path
                }
                if (container.activeSession !== owner) return@launch
                batchReport = result
                val kind = when (target.action) {
                    FileBatchAction.Copy -> RecentOperationKind.Copy
                    FileBatchAction.Move -> RecentOperationKind.Move
                    FileBatchAction.Delete -> RecentOperationKind.Delete
                }
                result.completed.forEach { container.recentOperations.record(owner.sessionInstanceId, kind, it.resultPath) }
                val completedSources = result.completed.mapTo(mutableSetOf()) { it.sourcePath }
                selection.paths = checkedPaths - completedSources
                if (target.action != FileBatchAction.Copy && selected?.path in completedSources) select(null)
                if (target === clipboard && target.action == FileBatchAction.Move) {
                    val remaining = target.entries.filterNot { it.path in completedSources }
                    clipboard = if (remaining.isEmpty()) null else target.copy(entries = remaining)
                }
                reload()
            } finally {
                if (container.activeSession === owner) { batchRunning = false; mutationJob = null }
            }
        }
    }
    fun openPermissions() {
        val mode = properties?.unixMode ?: return
        if (!canMutate) return
        permissionRecursive = false
        permissionInput = FileBrowserPolicy.formatMode(mode)
        permissionMessage = null
        permissionsOpen = true
    }
    fun closePermissions() { if (!mutationBusy) permissionsOpen = false }
    fun savePermissions() {
        val target = selected ?: return
        val mode = FileBrowserPolicy.parseMode(permissionInput) ?: return
        val owner = container.activeSession ?: return
        if (!canMutate) return
        mutationBusy = true
        permissionMessage = null
        mutationJob = viewModelScope.launch {
            try {
                val result = container.files.setPermissions(target.path, mode, permissionRecursive && target.isDirectory, container.elevationAnswers)
                if (container.activeSession !== owner) return@launch
                if (result is ApiResult.Success && result.value.path == target.path && result.value.unixMode == mode) {
                    if (selected?.path == target.path) properties = result.value
                    permissionsOpen = false
                    message = UiMessage(R.string.files_permissions_saved, tone = StatusTone.Success)
                } else {
                    val unknown = result is ApiResult.Transport || result is ApiResult.Success ||
                        (result is ApiResult.Problem && result.status >= 500)
                    if (unknown) {
                        message = UiMessage(R.string.files_mutation_unknown)
                        permissionsOpen = false
                        if (selected?.path == target.path) loadProperties(target.path)
                    } else {
                        permissionMessage = result.failureMessage()
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                if (container.activeSession === owner) {
                    permissionsOpen = false
                    message = UiMessage(R.string.files_mutation_unknown)
                    if (selected?.path == target.path) loadProperties(target.path)
                }
            } finally { if (container.activeSession === owner) { mutationBusy = false; mutationJob = null } }
        }
    }
    fun reloadProperties(authorize: Boolean = false) { selected?.let { loadProperties(it.path, authorize) } }
    fun changeViewerTransform(transform: ViewerTransform) { viewerTransform = transform }
    val viewerEntries get() = visibleEntries.filter { it.isDecodableImage() }
    fun switchViewer(delta: Int) = moveViewer { index, _ -> index + delta }

    fun jumpViewer(toEnd: Boolean) = moveViewer { _, last -> if (toEnd) last else 0 }

    private fun moveViewer(target: (Int, Int) -> Int) {
        if (!viewerOpen) return
        val entries = viewerEntries
        val index = entries.indexOfFirst { it.path == selected?.path }
        if (index < 0) return
        val destination = target(index, entries.lastIndex)
        if (destination == index) return
        val next = entries.getOrNull(destination) ?: return
        select(next)
        viewerOpen = true
    }

    var editorOpen by mutableStateOf(false)
    var editorPath by mutableStateOf<String?>(null)

    fun editText(path: String? = null) { editorPath = path; editorOpen = true }

    var path by mutableStateOf("")
        private set

    var listing by mutableStateOf<DirectoryListing?>(null)
        private set

    var loading by mutableStateOf(false)
        private set
    var directoryReadFailed by mutableStateOf(false)
        private set

    var message by mutableStateOf<UiMessage?>(null, referentialEqualityPolicy())
        internal set
    var nameOperationMessage by mutableStateOf<UiMessage?>(null)
        private set

    var selected by mutableStateOf<RemoteEntry?>(null)
        internal set

    var properties by mutableStateOf<RemoteFileProperties?>(null)
        private set

    var propertiesLoading by mutableStateOf(false)
        private set

    private var pendingNameResult by mutableStateOf<FileNameResult?>(null)
    internal val nameResult get() = pendingNameResult?.takeIf { it.success === message }

    internal fun consumeNameResult(result: FileNameResult) {
        if (pendingNameResult === result) pendingNameResult = null
    }

    internal var nameRequest by mutableStateOf<FileNameRequest?>(null)
        private set

    private var localTransfer by mutableStateOf<Transfer?>(null)
    private var streamedTransfer by mutableStateOf<Transfer?>(null)
    var transfer: Transfer?
        get() = streamedTransfer ?: localTransfer
        internal set(value) { localTransfer = value }
    private var directoryJob: Job? = null
    private var directoryRequest = 0L

    /** Uploads this device can still continue, as the coordinator sees them. */
    val resumableUploads: StateFlow<List<UploadResumeEntry>> get() = container.uploads.resumable

    /** The resumable transfer in flight or the last one that stopped. */
    val uploadState: StateFlow<UploadState?> get() = container.uploads.state

    /** Whether the resumable upload card is showing its detail, kept on the page like [transfer]'s. */
    var uploadCollapsed by mutableStateOf(false)
        internal set

    /**
     * Named `…State` rather than `setUploadCollapsed` because the property above already generates a
     * private setter with that exact JVM signature, and the two would be a platform declaration clash.
     */
    fun setUploadCollapsedState(collapsed: Boolean) {
        uploadCollapsed = collapsed
    }

    /** Set when an upload needs the notification permission asked for; cleared once the prompt has run. */
    var uploadNotificationPrompt by mutableStateOf(false)
        internal set

    fun uploadNotificationPromptHandled() {
        uploadNotificationPrompt = false
    }

    /**
     * The finished-upload report.
     *
     * A resumable upload is not awaited by any screen, so its outcome has to be *observed*. It is
     * announced through the process-wide notice rather than this page's banner, because the transfer
     * routinely finishes while the files route is somewhere behind the user: a banner owned by the page
     * would surface the result only on the way back, or never.
     */
    private var reportedUpload: UploadState? = null

    init {
        viewModelScope.launch { container.fileTransfers.state.collect { streamedTransfer = it } }
        viewModelScope.launch {
            container.uploads.state.collect { state ->
                if (state == null || state === reportedUpload) return@collect
                if (!state.isFinished) return@collect
                reportedUpload = state
                val owner = container.activeSession
                if (owner == null || state.loginId != owner.sessionInstanceId) {
                    container.uploads.dismiss()
                    return@collect
                }
                container.showNotice(
                    UiMessage(R.string.files_uploaded, listOf(state.fileName), tone = StatusTone.Success),
                )
                container.recentOperations.record(owner.sessionInstanceId, RecentOperationKind.Upload, state.fileName)
                container.uploads.dismiss()
                reload()
            }
        }
    }

    /** What the detail pane shows above the properties; see `ImagePreview`. */
    var preview by mutableStateOf<ImagePreview>(ImagePreview.Hidden)
        internal set

    /** Whether the full-screen viewer is open. It draws the same cached bytes at the screen's size. */
    var viewerOpen by mutableStateOf(false)
        internal set

    internal var previewJob: Job? = null

    /**
     * The decode of a larger box, kept apart from [previewJob] because it never touches the network:
     * cancelling it costs nothing, and it must not be able to cancel the transfer.
     */
    internal var previewUpgradeJob: Job? = null

    /**
     * Bumped whenever a newer preview takes over the pane.
     *
     * A cancelled job is not a stopped job: cancelling a transfer does not interrupt a blocking read,
     * so the old download keeps writing and reaches its epilogue afterwards. Every write a job makes —
     * to [preview], to the cache, to the screen — is therefore guarded by "is my generation still the
     * current one", which is what keeps the previous selection's image from landing on top of the new
     * one's a moment after the user taps something else.
     */
    internal var previewGeneration = 0

    /** The cached file the current preview came from, once something has been decoded from it. */
    internal var previewFile: File? = null

    /** The box the bitmap on screen was decoded for, so a larger box can be recognised as an upgrade. */
    internal var previewDecodedFor = IntSize.Zero

    /** The box the next decode should use; reported by whatever is drawing the preview. */
    internal var previewBounds = DEFAULT_PREVIEW_BOX

    /**
     * The fetch of the server's small copy of the current picture, while one is running.
     *
     * It is kept apart from [previewJob] because nothing depends on it: it is never awaited, so
     * cancelling it can never cancel a transfer, and a fetch that is still running when the picture
     * itself arrives has simply outlived its usefulness.
     */
    internal var thumbnailJob: Job? = null

    /**
     * The server's small copy of the current picture, once it has arrived.
     *
     * Held rather than used and dropped, because it is drawn twice: under the progress bar while the
     * transfer runs, and afterwards as the placeholder the full decode sits behind. It also has to
     * survive a race — a thumbnail that lands before the transfer has published its first byte must
     * still be there when that byte is announced.
     */
    internal var thumbnail: Bitmap? = null

    private var started = false
    internal var activeSession: SessionState.Active? = null

    init {
        // ViewModels outlive the authenticated shell because they are stored by the Activity. A
        // new login must therefore be a hard boundary for server-owned UI state: retaining a Linux
        // path such as /home/nanami/下载 after signing in to a Windows host would otherwise send
        // that path to the new server on refresh or on the next operation.
        viewModelScope.launch {
            container.session.state.collect { state ->
                if (state is SessionState.Active) {
                    if (activeSession !== state) {
                        activeSession = state
                        val wasStarted = started
                        resetForSessionBoundary()
                        if (wasStarted) start()
                    }
                } else if (activeSession != null) {
                    activeSession = null
                    resetForSessionBoundary()
                }
            }
        }
    }

    /** Loads the roots once per process; later loads are explicit refreshes. */
    fun start() {
        if (started) {
            return
        }
        started = true
        reload()
    }

    fun refresh() = reload()

    fun open(nextPath: String) {
        if (batchRunning || mutationBusy || nextPath == path) return
        if (listing?.entries?.any { it.isDirectory && it.path == nextPath } == true)
            folderReturns.enter(path, nextPath)
        recordVisit()
        navigate(nextPath)
    }

    private fun recordVisit() {
        backPaths.add(path); if (backPaths.size > 100) backPaths.removeAt(0)
        forwardPaths.clear(); updateHistory()
    }

    suspend fun openAddress(target: String): UiMessage? {
        if (target == path && listing != null && !directoryReadFailed) return null
        val owner = container.activeSession
        val request = directoryRequest
        val failed = UiMessage(R.string.files_read_failed)
        if (owner == null || batchRunning || mutationBusy) return failed
        val result = try {
            container.files.list(target, container.elevationAnswers)
        } catch (cancelled: kotlinx.coroutines.CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            return failed
        }
        currentCoroutineContext().ensureActive()
        if (owner !== container.activeSession || request != directoryRequest || batchRunning || mutationBusy) return failed
        if (result !is ApiResult.Success) return result.fileReadFailureMessage()
        directoryRequest++
        directoryJob?.cancel()
        directoryJob = null
        val directory = result.value
        if (directory.path != path) {
            recordVisit()
            changeDirectory(directory.path)
        }
        loading = false
        directoryReadFailed = false
        message = null
        applyListing(directory)
        return null
    }
    fun goBack() {
        if (!canGoBack || batchRunning || mutationBusy) return
        forwardPaths.add(path); navigate(backPaths.removeAt(backPaths.lastIndex)); updateHistory()
    }
    fun goForward() {
        if (!canGoForward || batchRunning || mutationBusy) return
        backPaths.add(path); navigate(forwardPaths.removeAt(forwardPaths.lastIndex)); updateHistory()
    }
    private fun updateHistory() { canGoBack = backPaths.isNotEmpty(); canGoForward = forwardPaths.isNotEmpty() }
    private fun navigate(nextPath: String) {
        changeDirectory(nextPath)
        reload(force = false)
    }

    private fun changeDirectory(nextPath: String) {
        approvals.clear()
        nameRequest = null
        pendingNameResult = null
        path = nextPath
        listing = null
        query = ""
        selection.paths = emptySet()
        select(null)
    }

    fun goUp() {
        val parent = container.files.navigationParentOf(path)
        if (path.isBlank() || parent == path) {
            return
        }
        open(parent)
    }

    val canGoUp: Boolean
        get() = path.isNotBlank() && container.files.navigationParentOf(path) != path

    /**
     * Shows the properties of [entry] — and, when it is an image, the image itself.
     *
     * The preview starts by itself: a user who taps a picture in a file list is asking to see it, and
     * making them ask twice would be a worse answer than fetching it. What it will not do is ask for
     * anything on its own — an image behind a path the account cannot read reports that it needs
     * authorization instead of raising a password prompt nobody requested.
     */
    fun select(entry: RemoteEntry?) {
        // Whatever was loading belonged to the previous selection and is worthless now.
        cancelImagePreview()
        propertyRequest++
        propertiesJob?.cancel()
        propertiesLoading = false
        propertiesNeedsElevation = false
        permissionsOpen = false
        permissionMessage = null
        viewerViewport.reset()
        viewerTransform = ViewerTransform()
        selected = entry
        properties = null
        preview = ImagePreview.Hidden
        propertyMessage = null
        previewFile = null
        previewDecodedFor = IntSize.Zero
        thumbnail = null
        viewerOpen = false
        if (entry == null) {
            return
        }
        loadProperties(entry.path)
        if (entry.isDecodableImage()) {
            loadImagePreview(entry, authorize = false)
        }
    }

    fun dismissMessage(expected: UiMessage) {
        if (message !== expected) return
        pendingNameResult = null
        message = null
    }

    fun openNewDirectory() = openNameRequest(null)

    fun requestRename(entry: RemoteEntry) {
        if (FileBrowserPolicy.mutable(entry)) openNameRequest(entry)
    }

    private fun openNameRequest(entry: RemoteEntry?) {
        val owner = container.activeSession ?: return
        if (owner !== activeSession || !canMutate || path.isBlank()) return
        nameOperationMessage = null
        nameRequest = FileNameRequest(owner.sessionInstanceId, path, entry)
    }

    internal fun cancelName(expected: FileNameRequest) {
        if (!mutationBusy && nameRequest === expected) nameRequest = null
    }

    internal fun confirmName(expected: FileNameRequest, name: String) {
        val owner = container.activeSession ?: return
        if (owner !== activeSession || !canMutate || !expected.accepts(nameRequest, owner.sessionInstanceId, path, name)) return
        val entry = expected.entry
        val target = entry?.path ?: container.files.childOf(expected.directory, name)
        mutationBusy = true
        nameOperationMessage = null
        mutationJob = viewModelScope.launch {
            try {
                val result = fileMutationRequest {
                    if (entry == null) container.files.createDirectory(target, container.elevationAnswers)
                    else container.files.rename(target, name, container.elevationAnswers)
                }
                if (container.activeSession !== owner || nameRequest !== expected) return@launch
                when (result) {
                    is ApiResult.Success -> {
                        nameRequest = null
                        val kind = if (entry == null) RecentOperationKind.CreateDirectory else RecentOperationKind.Rename
                        container.recentOperations.record(owner.sessionInstanceId, kind, result.value)
                        if (entry != null) applyRename(entry, name, result.value)
                        val success = UiMessage(if (entry == null) R.string.files_created else R.string.files_renamed,
                            listOf(name), tone = StatusTone.Success)
                        message = success
                        reload(changed = FileNameResult(expected.login, expected.directory, result.value,
                            name, entry?.isDirectory ?: true, success))
                    }
                    else -> if (result is ApiResult.Transport || (result is ApiResult.Problem && result.status >= 500)) {
                        nameRequest = null
                        message = mutationFailure(result)
                    } else nameOperationMessage = mutationFailure(result)
                }
            } finally {
                if (container.activeSession === owner) { mutationBusy = false; mutationJob = null }
            }
        }
    }

    private fun applyRename(target: RemoteEntry, newName: String, newPath: String) {
        selection.paths = checkedPaths.map { if (it == target.path) newPath else it }.toSet()
        clipboard = clipboard?.let { copy -> copy.copy(entries = copy.entries.map {
            if (it.path == target.path) it.copy(path = newPath, name = newName) else it
        }) }
        if (selected?.path == target.path) select(target.copy(path = newPath, name = newName))
    }

    fun requestDelete(entry: RemoteEntry) {
        if (FileBrowserPolicy.mutable(entry)) requestApproval(FileBatchTarget(listOf(entry), FileBatchAction.Delete), true)
    }

    fun requestTransfer(entry: RemoteEntry, move: Boolean) {
        if (!FileBrowserPolicy.mutable(entry)) return
        val action = if (move) FileBatchAction.Move else FileBatchAction.Copy
        requestApproval(FileBatchTarget(listOf(entry), action), true)
    }

    /**
     * Streams a remote file into this device's Downloads.
     *
     * The transfer is owned by the application coordinator. It must not need a screen to be
     * mounted to finish or to be reported: in the Compact and Medium layouts the file detail is a
     * pushed page, so the list is out of the composition while the download runs, and anything the
     * download needs — the progress card, the result message, the confirmation — has to come from
     * somewhere that outlives both routes (`FileTransferCard`, `FileActionFeedback`).
     */
    val canDownload get() = transfer == null && !container.fileTransfers.isRunning && !batchRunning && !mutationBusy

    fun download(entry: RemoteEntry) = downloadEntry(entry)
    fun upload(uri: Uri) = uploadDocument(uri)
    fun resumeUpload(owner: SessionState.Active, entry: UploadResumeEntry) = resumeUploadEntry(owner, entry)
    fun discardUpload(owner: SessionState.Active, entry: UploadResumeEntry) = discardUploadEntry(owner, entry)
    fun ownsUpload(entry: UploadResumeEntry): Boolean = ownsUploadEntry(entry)
    fun cancelUpload(owner: SessionState.Active) = cancelUploadSession(owner)
    fun dismissUpload(owner: SessionState.Active) = dismissUploadSession(owner)
    fun cancelActiveTransfer() = cancelActiveTransferJob()
    fun setTransferCollapsed(collapsed: Boolean) = setTransferCollapsedState(collapsed)
    fun openViewer() = openImageViewer()
    fun closeViewer() = closeImageViewer()
    fun reloadPreview(authorize: Boolean) = reloadImagePreview(authorize)
    fun setPreviewBounds(widthPx: Int, heightPx: Int) = updatePreviewBounds(widthPx, heightPx)

    private fun loadProperties(targetPath: String, authorize: Boolean = false) {
        val owner = container.activeSession ?: return
        val request = ++propertyRequest
        propertiesJob?.cancel()
        propertiesLoading = true
        properties = null
        propertyMessage = null
        propertiesNeedsElevation = false
        propertiesJob = viewModelScope.launch {
            try {
                val result = container.files.properties(targetPath, if (authorize) container.elevationAnswers else ElevationAnswerProvider.Declines)
                if (request != propertyRequest || container.activeSession !== owner || selected?.path != targetPath) return@launch
                when (result) {
                    is ApiResult.Success -> if (result.value.path == targetPath) properties = result.value
                        else propertyMessage = UiMessage(R.string.files_detail_unavailable)
                    else -> {
                        propertiesNeedsElevation = result is ApiResult.Problem && result.code == ProblemCodes.ELEVATION_REQUIRED
                        if (!propertiesNeedsElevation) propertyMessage = result.fileReadFailureMessage()
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                if (request == propertyRequest && container.activeSession === owner && selected?.path == targetPath) {
                    propertyMessage = UiMessage(R.string.files_detail_unavailable)
                }
            } finally { if (request == propertyRequest && container.activeSession === owner) propertiesLoading = false }
        }
    }

    private fun applyListing(directory: DirectoryListing) {
        if (fileListCacheEnabled) directoryCache.put(directory.path, directory, directory.entries.size)
        showingCachedFiles = false
        listing = directory
        path = directory.path
        selection.paths = checkedPaths.intersect(directory.entries.map { it.path }.toSet())
        selected?.let { old ->
            val current = directory.entries.firstOrNull { it.path == old.path }
            if (current != old) select(current)
        }
    }

    internal fun reload(force: Boolean = true, changed: FileNameResult? = null) {
        pendingNameResult = null
        if (force) directoryCache.clear()
        val request = ++directoryRequest
        val requestedPath = path
        directoryJob?.cancel()
        val cached = if (fileListCacheEnabled && !force) directoryCache.get(requestedPath) else null
        if (cached != null) listing = cached
        showingCachedFiles = cached != null
        loading = cached == null
        directoryReadFailed = false
        directoryJob = viewModelScope.launch {
            try {
                when (val result = container.files.list(requestedPath, container.elevationAnswers)) {
                    is ApiResult.Success -> if (request == directoryRequest) {
                        if ((mutationBusy && changed == null) || batchRunning) return@launch
                        applyListing(result.value)
                        if (changed != null && changed.directory == path && message === changed.success &&
                            changed.login == container.activeSession?.sessionInstanceId &&
                            result.value.entries.any(changed::matches)) pendingNameResult = changed
                    }

                    else -> if (request == directoryRequest) {
                        if (result is ApiResult.Problem && result.status in listOf(401, 403)) {
                            directoryCache.clear(); listing = null; showingCachedFiles = false
                        }
                        directoryReadFailed = true
                        message = result.fileReadFailureMessage()
                    }
                }
            } catch (cancelled: kotlinx.coroutines.CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                if (request == directoryRequest) {
                    directoryReadFailed = true
                    message = UiMessage(R.string.files_read_failed)
                }
            } finally {
                if (request == directoryRequest) {
                    loading = false
                    directoryJob = null
                }
            }
        }
    }

    /** Clears every screen-owned value that is meaningful only to one authenticated server session. */
    private fun resetForSessionBoundary() {
        directoryCache.clear(); showingCachedFiles = false
        mutationJob?.cancel(); mutationJob = null
        propertyRequest++; propertiesJob?.cancel(); propertiesJob = null
        selection.clear(); clipboard = null
        approvals.clear(); batchReport = null; batchRunning = false; batchStopRequested = false
        batchPath = ""; batchProgress = 0; batchTotal = 0; mutationBusy = false
        pendingNameResult = null
        folderReturns.clear()
        backPaths.clear(); forwardPaths.clear(); updateHistory()
        query = ""; showHidden = false; sort = FileSort.Name; sortDescending = false
        permissionsOpen = false; permissionInput = ""; propertiesNeedsElevation = false
        permissionMessage = null
        propertyMessage = null
        viewerViewport.reset()
        viewerTransform = ViewerTransform()
        editorOpen = false
        editorPath = null
        directoryRequest++
        directoryJob?.cancel()
        directoryJob = null
        cancelImagePreview()

        started = false
        path = ""
        listing = null
        loading = false
        directoryReadFailed = false
        message = null
        selected = null
        properties = null
        propertiesLoading = false
        nameRequest = null
        nameOperationMessage = null
        transfer = null
        uploadCollapsed = false
        uploadNotificationPrompt = false
        preview = ImagePreview.Hidden
        previewFile = null
        previewDecodedFor = IntSize.Zero
        thumbnail = null
        viewerOpen = false
    }

}

