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
import kotlinx.coroutines.withContext

internal fun FilesViewModel.downloadEntry(entry: RemoteEntry) {
    if (!canDownload || entry.isDirectory || !FileBrowserPolicy.mutable(entry)) return
    val owner = container.activeSession ?: return
    if (needsNotificationPermission()) uploadNotificationPrompt = true
    container.fileTransfers.start(Transfer(label = entry.name, kind = TransferKind.Download)) { generation ->
        var target: DownloadTarget? = null
        try {
            // Creating the destination is a write into someone else's storage (a `MediaStore`
            // insert, or a directory that has to be made). It happens off the main thread, and
            // after the card is already on screen, so the tap is acknowledged before the first
            // byte and without a stalled frame.
            val created = withContext(Dispatchers.IO) {
                runCatching { container.downloads.create(entry.name) }.also { target = it.getOrNull() }
            }
            if (created.isFailure) {
                container.showNotice(UiMessage(R.string.files_download_failed).withDebugDetail(created.exceptionOrNull()?.message))
                return@start
            }
            val destination = created.getOrThrow()
            target = destination
            if (!container.fileTransfers.isCurrent(generation)) return@start
            val result = container.files.download(entry.path, destination, container.elevationAnswers) { written, total ->
                container.fileTransfers.update(generation) { it.copy(
                        transferredBytes = written,
                        totalBytes = total,
                ) }
            }
            if (!container.fileTransfers.isCurrent(generation)) return@start
            when (result) {
                is ApiResult.Success -> {
                    // Pending until this call: the file becomes visible to the rest of the device
                    // only once it is complete. A commit the platform refuses means the bytes are
                    // not actually in Downloads, so it is reported as a failure rather than
                    // followed by a success message that would not be true.
                    val committed = withContext(NonCancellable + Dispatchers.IO) {
                        runCatching { destination.commit() }.also { if (it.isSuccess) target = null }
                    }
                    if (committed.isSuccess) {
                        if (!container.fileTransfers.isCurrent(generation)) return@start
                        container.recentOperations.record(owner.sessionInstanceId, RecentOperationKind.Download, entry.path)
                        container.showNotice(UiMessage(R.string.files_downloaded, listOf(destination.location), tone = StatusTone.Success))
                    } else {
                        container.showNotice(UiMessage(R.string.files_download_failed).withDebugDetail(committed.exceptionOrNull()?.message))
                    }
                }
                else -> result.failureMessage()?.let(container::showNotice)
            }
        } catch (_: CancellationException) {
            // Expected when the user cancels the transfer.
        } finally {
            // A refused, failed or cancelled transfer leaves no file: on the shared Downloads
            // collection an abandoned row would be a corrupt entry for the whole device to see.
            withContext(NonCancellable + Dispatchers.IO) { target?.let { runCatching { it.discard() } } }
        }
    }
}

/**
 * Starts an upload of one picked document.
 *
 * Which route it takes is decided by its declared length. A photo or a PDF stays on the single
 * request route, because paying for a session would only be slower. Anything past the threshold goes
 * through the app-scoped [UploadCoordinator], under a foreground service: a multi-gigabyte transfer
 * must not be tied to this page, and it has to be continuable after the process is killed.
 *
 * The destination directory is captured before anything is opened, so navigating while a large upload
 * runs cannot move the file to wherever the user ended up.
 */
internal fun FilesViewModel.uploadDocument(uri: Uri) {
    if (isUploadBusy()) return
    val owner = container.activeSession ?: return
    val directory = path
    if (directory.isBlank()) { message = UiMessage(R.string.files_upload_needs_folder); return }
    if (needsNotificationPermission()) uploadNotificationPrompt = true
    container.fileTransfers.start(Transfer(label = getApplication<Application>().getString(R.string.files_upload_preparing), kind = TransferKind.Upload)) { generation ->
        try {
            val document = withContext(Dispatchers.IO) { runCatching { container.uploadDocuments.open(uri.toString()) }.getOrNull() }
            if (!container.fileTransfers.isCurrent(generation)) return@start
            if (document == null) { container.showNotice(UiMessage(R.string.files_upload_unreadable)); return@start }
            if (document.length != null && isSingleShotLength(document.length!!)) uploadSingleShot(document, directory, generation, owner)
            else startResumable(document, directory)
        } catch (_: CancellationException) {
            // The request is not replayed when the user cancels or switches owner.
        }
    }
}

/** True while either route is busy; only one transfer runs at a time. */
internal fun FilesViewModel.isUploadBusy(): Boolean = transfer != null || container.fileTransfers.isRunning || batchRunning || mutationBusy || container.uploads.isRunning

/**
 * Hands the document to the resumable coordinator.
 *
 * Nothing here is awaited: the transfer is the coordinator's, so the card keeps rendering after this
 * ViewModel is gone and the transfer survives the page. The foreground service is what keeps Android
 * from freezing the process the moment the user leaves the app.
 */
internal fun FilesViewModel.startResumable(document: PickedDocument, directory: String) {
    transfer = null
    uploadCollapsed = false
    container.uploads.start(directory, document)
    // Started before the prompt, not after: a foreground service has to be up within seconds, and the
    // permission request must never be a precondition for the transfer the user asked for.
    try { UploadForegroundService.start(getApplication()) }
    catch (error: Exception) { container.uploads.interrupt(); throw error }
    if (needsNotificationPermission()) uploadNotificationPrompt = true
}

/**
 * Whether the transfer's notification would be invisible without asking.
 *
 * Android 13 suppresses foreground-service notifications when `POST_NOTIFICATIONS` has not been
 * granted, which takes the cancel action with it and leaves a running upload the user can only stop
 * from inside the app. The flag is raised here and the request is made by the composition, because
 * only an activity can ask.
 */
internal fun FilesViewModel.needsNotificationPermission(): Boolean =
    Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
        getApplication<Application>().checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) !=
        PackageManager.PERMISSION_GRANTED

/**
 * Copies a small document to the server in one request.
 *
 * A declared length is a scheduling hint, not a contract: a provider that under-reports its size — or
 * refuses to report one — is answered by the server with `upload-too-large-for-single-shot`, and that
 * specific refusal falls through to the resumable route rather than failing the upload.
 */
internal suspend fun FilesViewModel.uploadSingleShot(document: PickedDocument, directory: String, generation: Long, owner: SessionState.Active) {
    val app = getApplication<RelaxKonApplication>()
    val name = document.displayName.ifBlank { app.getString(R.string.files_upload_default_name) }
    container.fileTransfers.update(generation) { it.copy(label = name, totalBytes = document.length) }
    val result = runCatching {
        withContext(Dispatchers.IO) { document.open() }.use { input ->
            container.files.upload(directory, name, input, document.length, container.elevationAnswers) { written ->
                container.fileTransfers.update(generation) { it.copy(transferredBytes = written) }
            }
        }
    }.getOrElse {
        if (it is CancellationException) throw it
        ApiResult.Transport(it.message)
    }
    if (!container.fileTransfers.isCurrent(generation)) return
    when (result) {
        is ApiResult.Success -> {
            container.showNotice(UiMessage(R.string.files_uploaded, listOf(name), tone = StatusTone.Success))
            container.recentOperations.record(owner.sessionInstanceId, RecentOperationKind.Upload, name)
            reload()
        }

        is ApiResult.Problem if result.code == UploadProblemCodes.TOO_LARGE_FOR_SINGLE_SHOT ->
            startResumable(document, directory)

        else -> mutationFailure(result)?.let(container::showNotice)
    }
}

internal fun FilesViewModel.mutationFailure(result: ApiResult<*>): UiMessage? =
    if (result is ApiResult.Transport || (result is ApiResult.Problem && result.status >= 500))
        UiMessage(R.string.files_mutation_unknown) else result.failureMessage()

/** Continues an unfinished upload the coordinator remembers. */
internal fun FilesViewModel.resumeUploadEntry(owner: SessionState.Active, entry: UploadResumeEntry) {
    if (container.activeSession !== owner || !ownsUpload(entry) || entry !in resumableUploads.value || isUploadBusy()) return
    uploadCollapsed = false
    container.uploads.resume(entry)
    try { UploadForegroundService.start(getApplication()) }
    catch (_: Exception) {
        container.uploads.interrupt()
        container.showNotice(UiMessage(R.string.files_mutation_unknown))
    }
    if (needsNotificationPermission()) uploadNotificationPrompt = true
}

/** Abandons an unfinished upload: session, resume entry and cache copy all go. */
internal fun FilesViewModel.discardUploadEntry(owner: SessionState.Active, entry: UploadResumeEntry) {
    if (container.activeSession === owner && entry in resumableUploads.value) container.uploads.discard(entry)
}

internal fun FilesViewModel.ownsUploadEntry(entry: UploadResumeEntry) = container.uploads.owns(entry)

/** Stops the resumable upload in flight and abandons it. */
internal fun FilesViewModel.cancelUploadSession(owner: SessionState.Active) {
    if (container.activeSession === owner) container.uploads.cancel()
}

/** Clears a stopped upload card that has no session left to continue. */
internal fun FilesViewModel.dismissUploadSession(owner: SessionState.Active) {
    if (container.activeSession === owner) container.uploads.dismiss()
}

internal fun FilesViewModel.cancelActiveTransferJob() {
    container.fileTransfers.cancel()
    transfer = null
}

internal fun FilesViewModel.setTransferCollapsedState(collapsed: Boolean) {
    if (container.fileTransfers.isRunning) container.fileTransfers.update(container.fileTransfers.lease) { it.copy(collapsed = collapsed) }
    else transfer = transfer?.copy(collapsed = collapsed)
}

