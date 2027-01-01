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

import kotlinx.coroutines.withContext
/**
 * The edge, in pixels, of the first decode of an image, done here on the file that has just landed.
 *
 * Small enough that the decode is free no matter how large the picture is, and large enough that the
 * blur it shows is recognisably the picture rather than a smear of colours.
 */
internal const val LOCAL_THUMBNAIL_EDGE_PX = 96

/**
 * The longest edge, in pixels, asked of the server for its own small copy of the picture.
 *
 * Larger than [LOCAL_THUMBNAIL_EDGE_PX] because this one arrives *instead of* the file rather than
 * after it: it is the only thing on screen while a whole photograph is still transferring, and it is
 * drawn in a box 220 dp tall — 320 px is that box on the densities phones actually have, near enough
 * that the picture reads as itself, while the answer stays tens of kilobytes rather than megabytes.
 * A local decode on top of it would add nothing.
 */
internal const val SERVER_THUMBNAIL_EDGE_PX = 320

/**
 * The box a decode assumes before a screen has measured itself.
 *
 * Only ever used for the moment between selecting a file and the pane reporting its size, and rounded
 * up on purpose: a decode for a box that turns out to be smaller is wasted memory, but one for a box
 * that turns out to be larger is a visibly soft picture.
 */
internal val DEFAULT_PREVIEW_BOX = IntSize(1080, 1080)

/** Opens the full-screen viewer for the image already on screen; there is nothing to load first. */
internal fun FilesViewModel.openImageViewer() {
    if (preview is ImagePreview.Ready) {
        viewerOpen = true
    }
}

internal fun FilesViewModel.closeImageViewer() {
    viewerOpen = false
}

/**
 * Runs the preview again: after a failure, or after the user has authorized a protected file.
 *
 * [authorize] is what separates the two: only a tap on the card's own authorization button may
 * raise the elevation prompt, which is the same answer-the-dialog-or-decline contract every other
 * file operation follows (`Shell.Design.md` §5.3.8).
 */
internal fun FilesViewModel.reloadImagePreview(authorize: Boolean) {
    val entry = selected ?: return
    cancelImagePreview()
    preview = ImagePreview.Hidden
    previewFile = null
    previewDecodedFor = IntSize.Zero
    thumbnail = null
    loadImagePreview(entry, authorize)
}

/**
 * Records the pixel size of the box the preview is drawn in.
 *
 * Called by whatever is on screen — the card, and the viewer once it opens — because that
 * measurement, not a constant, is what decides how much of the picture is worth decoding. Quality
 * only ever goes up within one selection: a box that wants more pixels triggers a re-decode from the
 * cache, and one that wants fewer is ignored, so closing the viewer does not throw away the decode
 * that was just made.
 */
internal fun FilesViewModel.updatePreviewBounds(widthPx: Int, heightPx: Int) {
    val box = if (widthPx > 0 && heightPx > 0) IntSize(widthPx, heightPx) else DEFAULT_PREVIEW_BOX
    previewBounds = box
    val file = previewFile ?: return
    // Below a quarter more on both axes the difference would not be visible; re-decoding for it
    // would only make the pane flicker.
    if (box.width * 4 < previewDecodedFor.width * 5 && box.height * 4 < previewDecodedFor.height * 5) {
        return
    }
    upgradePreview(file, box)
}

/** Invalidates whatever is loading and stops it from publishing anything further. */
internal fun FilesViewModel.cancelImagePreview() {
    // Revoke publication before cancellation can resume a suspended request.
    previewGeneration++
    previewJob?.cancel()
    previewJob = null
    previewUpgradeJob?.cancel()
    previewUpgradeJob = null
    // Cancelling this one costs nothing and can break nothing: nothing awaits it, and a thumbnail
    // of the previous selection has no meaning for the new one.
    thumbnailJob?.cancel()
    thumbnailJob = null
}

/**
 * Fetches the selected image unless a copy is already cached, then decodes it.
 *
 * The caller must have bumped [previewGeneration] first: the generation captured here is what its
 * every write is checked against.
 */
internal fun FilesViewModel.loadImagePreview(entry: RemoteEntry, authorize: Boolean) {
    val generation = previewGeneration
    val owner = container.activeSession ?: return
    val scope = "preview-v2\u0000${owner.serviceId}\u0000${owner.userId}\u0000${owner.workspaceId}"
    val request = ImagePreviewRequest(
        isCurrent = { generation == previewGeneration && container.activeSession === owner },
        onFailure = { preview = ImagePreview.Unavailable(UiMessage(R.string.files_preview_failed), false) },
    )
    previewJob = viewModelScope.launch {
        request.run {
            val cached = withContext(Dispatchers.IO) {
                container.imagePreviews.cached(scope, entry.path, entry.sizeBytes, entry.modifiedAtMillis)
            }
            if (generation != previewGeneration || container.activeSession !== owner) return@run
            if (cached == null) prefetchThumbnail(entry, generation)
            val file = cached ?: downloadImagePreview(entry, scope, generation, authorize, owner, request) ?: return@run
            decodePreview(file, generation)
        }
    }
}

/**
 * Asks the server for its own small copy of the picture, and does not wait for the answer.
 *
 * It runs *beside* the transfer rather than before it. Awaiting it would delay the progress bar by
 * a whole round trip, and the progress bar is the first thing the pane owes the user; started
 * alongside, this answers with a few kilobytes while the photograph itself is still arriving. That
 * is the whole trick: the *transport* becomes gradual, rather than only the decode.
 *
 * It never raises the elevation prompt, whatever [reloadPreview] was last asked to do. A prefetch
 * is the app's own idea rather than the user's, and asking for a password on nobody's behalf is
 * exactly what `Shell.Design.md` §5.3.8 forbids. The consequence is deliberately
 * dull: a protected file answers `elevation-required` here and is simply left without a thumbnail,
 * and the download that follows is where authorization is asked for — from a card the user can
 * see, behind a button they pressed.
 *
 * Every other answer is equally uninteresting. `thumbnail-unsupported` is the ordinary case for a
 * file the host cannot draw, and a server without the route answers 404; both mean "no thumbnail",
 * which is what every image did before this existed, and neither is a state the user is told about.
 */
internal fun FilesViewModel.prefetchThumbnail(entry: RemoteEntry, generation: Int) {
    thumbnailJob?.cancel()
    val owner = container.activeSession ?: return
    thumbnailJob = viewModelScope.launch {
        if (generation != previewGeneration || container.activeSession !== owner) return@launch
        val result = try {
            container.files.thumbnail(entry.path, SERVER_THUMBNAIL_EDGE_PX, ElevationAnswerProvider.Declines)
        } catch (cancelled: CancellationException) {
            // Never swallowed: this is the one exception that has to reach the coroutine machinery.
            throw cancelled
        } catch (_: Exception) {
            null
        }
        val bytes = when (result) {
            is ApiResult.Success -> result.value
            else -> return@launch
        }
        val bitmap = withContext(Dispatchers.IO) { container.imageDecoder.decode(bytes) } ?: return@launch
        if (generation != previewGeneration) {
            return@launch
        }
        thumbnail = bitmap
        // Only ever published into a transfer that is still running. A thumbnail that arrives once
        // the picture itself is on screen has nothing left to describe, and swapping a decoded
        // photograph for its own thumbnail would be a visible step backwards.
        preview = (preview as? ImagePreview.Downloading)?.copy(thumbnail = bitmap) ?: preview
    }
}

/**
 * Streams one image into the preview cache.
 *
 * The bytes are kept in `cacheDir` rather than offered as a download, because a preview is not
 * something the user asked to keep: it is what makes tapping the same picture twice cost one
 * transfer instead of two, and it is thrown away by the platform whenever storage runs short
 * (`ImagePreviewCache`).
 */
internal suspend fun FilesViewModel.downloadImagePreview(
    entry: RemoteEntry,
    scope: String,
    generation: Int,
    authorize: Boolean,
    owner: SessionState.Active,
    request: ImagePreviewRequest,
): File? {
    if (entry.sizeBytes != null && entry.sizeBytes > app.relaxkonos.mobile.data.ImagePreviewCache.CACHE_BUDGET_BYTES) {
        if (generation == previewGeneration) preview = ImagePreview.Unavailable(UiMessage(R.string.files_preview_too_large), false)
        return null
    }
    val target = withContext(Dispatchers.IO) {
        container.imagePreviews.create(scope, entry.path, entry.sizeBytes, entry.modifiedAtMillis)
    }

    try {
        if (generation != previewGeneration || container.activeSession !== owner) return null
        if (generation == previewGeneration) preview = ImagePreview.Downloading(0, entry.sizeBytes, thumbnail)
        val result = request.transfer {
            container.files.download(entry.path, target,
                if (authorize) container.elevationAnswers else ElevationAnswerProvider.Declines) { written, total ->
                viewModelScope.launch(Dispatchers.Main.immediate) {
                    request.progress {
                        preview = ImagePreview.Downloading(written, total ?: entry.sizeBytes, thumbnail)
                    }
                }
            }
        }
        if (generation != previewGeneration) return null
        if (result is ApiResult.Success) {
            val committed = withContext(Dispatchers.IO) { runCatching { target.commit(result.value) } }
            if (committed.isSuccess) return committed.getOrThrow()
        }
        val elevation = result is ApiResult.Problem && result.code == ProblemCodes.ELEVATION_REQUIRED
        if (generation == previewGeneration) preview = ImagePreview.Unavailable(
            if (elevation) UiMessage(R.string.files_preview_elevation) else UiMessage(R.string.files_preview_failed), elevation)
        return null
    } finally {
        withContext(NonCancellable + Dispatchers.IO) { target.discard() }
    }
}

/**
 * Decodes the cached file twice, small then large.
 *
 * This is the "thumbnail first" the preview is built around. The first pass is a 96-pixel square,
 * which costs almost nothing even for a forty-megapixel photograph, and publishing it is what puts
 * something recognisable on screen while the second pass — the one that can take a moment on a
 * large picture — is still running. Both passes read the same cached file, so the ladder is made of
 * decode time, not of a second transfer.
 *
 * [thumbnail] takes the place of that first pass whenever the server has already sent one. It is
 * the same rung of the ladder, arrived from the other side of the network, and re-decoding the file
 * down to 96 pixels would only produce a worse copy of a picture that is already in memory.
 */
internal suspend fun FilesViewModel.decodePreview(file: File, generation: Int) {
    val codec = container.imageDecoder
    val box = previewBounds
    val arrived = thumbnail
    val placeholder = withContext(Dispatchers.IO) {
        arrived ?: codec.decode(file, LOCAL_THUMBNAIL_EDGE_PX, LOCAL_THUMBNAIL_EDGE_PX)
    }
    if (generation != previewGeneration) {
        return
    }
    if (placeholder == null) {
        preview = ImagePreview.Unavailable(UiMessage(R.string.files_preview_failed), needsElevation = false)
        return
    }
    preview = ImagePreview.Ready(placeholder, null)
    val image = withContext(Dispatchers.IO) { codec.decode(file, box.width, box.height) }
    if (generation != previewGeneration) {
        return
    }
    previewFile = file
    previewDecodedFor = box
    withContext(Dispatchers.IO) { container.imagePreviews.touch(file) }
    preview = if (image == null) {
        ImagePreview.Unavailable(UiMessage(R.string.files_preview_failed), needsElevation = false)
    } else {
        ImagePreview.Ready(placeholder, image)
    }
}

/**
 * Re-reads the cached file for a box that grew — the viewer opening, or a rotation.
 *
 * Nothing is transferred: this is the same ladder [decodePreview] climbs, taken one rung higher
 * because something on screen now asks for more.
 */
internal fun FilesViewModel.upgradePreview(file: File, box: IntSize) {
    val generation = previewGeneration
    previewUpgradeJob?.cancel()
    previewUpgradeJob = viewModelScope.launch {
        val image = withContext(Dispatchers.IO) { container.imageDecoder.decode(file, box.width, box.height) }
        if (image == null || generation != previewGeneration) {
            return@launch
        }
        previewDecodedFor = box
        (preview as? ImagePreview.Ready)?.let { preview = it.copy(image = image) }
    }
}

