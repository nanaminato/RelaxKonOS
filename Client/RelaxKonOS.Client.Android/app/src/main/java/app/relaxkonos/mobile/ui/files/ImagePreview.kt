package app.relaxkonos.mobile.ui.files

import app.relaxkonos.mobile.data.byteFraction
import app.relaxkonos.mobile.ui.common.WaitingBar
import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.common.ActivityIndicator
import android.view.KeyEvent as AndroidKey
import android.graphics.Bitmap
import androidx.compose.foundation.focusable
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.input.key.*
import androidx.compose.foundation.Image
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.size
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowLeft
import androidx.compose.material.icons.automirrored.filled.KeyboardArrowRight
import androidx.compose.material.icons.filled.Close
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.foundation.layout.widthIn
import kotlin.math.roundToInt
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.ui.draw.clipToBounds
import kotlin.math.min
import kotlin.math.abs
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.PointerType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.Layout as ComposeLayout
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.data.isDecodableImage
import app.relaxkonos.mobile.ui.common.SectionCard
import app.relaxkonos.mobile.ui.common.UiMessage
import app.relaxkonos.mobile.ui.common.formatSize
import app.relaxkonos.mobile.ui.common.text
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.theme.Layout
import app.relaxkonos.mobile.ui.theme.Radius
import app.relaxkonos.mobile.ui.theme.Spacing

/**
 * What the file detail pane shows above the properties of the selected entry.
 *
 * Four states rather than "loading or loaded", because the two failures it can hit call for opposite
 * answers: a file the user is not allowed to read needs an administrator password, and one the platform
 * cannot decode needs to be told apart from an empty card.
 */
sealed interface ImagePreview {
    /** Nothing selected, or the selection is not an image: there is no preview to show. */
    data object Hidden : ImagePreview

    /**
     * The bytes are on their way: [receivedBytes] of [totalBytes], the latter being what the server
     * announced when it announced one.
     *
     * [thumbnail] is the small copy the server rendered first, drawn *under* the progress bar rather
     * than replaced by it: a picture that is already recognisable answers the question a progress bar
     * can only describe. It is `null` for a file the server has no thumbnail for, which is every
     * non-image and every server without the route.
     */
    data class Downloading(val receivedBytes: Long, val totalBytes: Long?, val thumbnail: Bitmap? = null) : ImagePreview

    /**
     * [placeholder] is the first, small rendering of the picture — the server's thumbnail when there
     * was one, otherwise a 96-pixel decode of the file that has just landed. [image] is the same
     * picture decoded for the box it is drawn in and arrives a moment later. Exactly one of them is
     * set while a decode is in progress, and a caller draws `image ?: placeholder`.
     */
    data class Ready(val placeholder: Bitmap?, val image: Bitmap?) : ImagePreview

    /** [needsElevation] separates "the user can unlock this" from "this file cannot be shown at all". */
    data class Unavailable(val message: UiMessage, val needsElevation: Boolean) : ImagePreview
}

/**
 * The picture in the selected file.
 *
 * Nothing is drawn for an entry that is not an image, so a text file's detail pane looks exactly as it
 * did before this existed.
 */
@Composable
fun FileImagePreview(viewModel: FilesViewModel, modifier: Modifier = Modifier) {
    val entry = viewModel.selected ?: return
    if (!entry.isDecodableImage()) {
        return
    }

    SectionCard(
        title = stringResource(R.string.files_preview_title),
        modifier = modifier,
        leading = DesktopIcons.fileFor(entry.name, isDirectory = false),
    ) {
        val preview = viewModel.preview
        PreviewFrame(viewModel, entry, preview)
        PreviewActions(preview, viewModel::openViewer, viewModel::reloadPreview)
    }
}

/**
 * The preview box itself.
 *
 * The box keeps its height whatever state it is in, so the properties below it do not jump up and down
 * as the image loads, fails or arrives. It measures itself and tells the ViewModel, because that
 * measurement — not a constant — is what decides how much of the image is decoded: a phone's one-column
 * pane and a tablet's full-screen viewer want very different amounts of the same file.
 */
@Composable
private fun PreviewFrame(viewModel: FilesViewModel, entry: RemoteEntry, preview: ImagePreview) {
    val density = LocalDensity.current
    BoxWithConstraints(
        modifier = Modifier
            .fillMaxWidth()
            .height(Layout.previewHeight)
            .clip(RoundedCornerShape(Radius.md))
            .background(MaterialTheme.colorScheme.surfaceContainerHigh),
        contentAlignment = Alignment.Center,
    ) {
        LaunchedEffect(maxWidth, maxHeight) {
            with(density) { viewModel.setPreviewBounds(maxWidth.roundToPx(), maxHeight.roundToPx()) }
        }
        when (preview) {
            is ImagePreview.Ready -> {
                (preview.image ?: preview.placeholder)?.let { bitmap ->
                    Image(
                        bitmap = bitmap.asImageBitmap(),
                        contentDescription = entry.name,
                        contentScale = ContentScale.Fit,
                        modifier = Modifier.fillMaxSize().clickable { viewModel.openViewer() },
                    )
                }
            }

            is ImagePreview.Downloading -> DownloadingImage(entry.name, preview)

            is ImagePreview.Unavailable -> Text(
                text = preview.message.text(),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center,
                modifier = Modifier.padding(Spacing.lg),
            )

            ImagePreview.Hidden -> Unit
        }
    }
}

/**
 * Preview actions offer explicit retry or authorization after failure, or open cached bytes full-screen,
 * decoded at the screen's size instead of fetching them again.
 */
@Composable
internal fun PreviewActions(preview: ImagePreview, onOpen: () -> Unit, onReload: (Boolean) -> Unit) {
    when (preview) {
        is ImagePreview.Ready -> TextButton(
            onClick = onOpen,
            modifier = Modifier.fillMaxWidth(),
        ) {
            Text(stringResource(R.string.files_preview_open))
        }

        is ImagePreview.Unavailable -> RecoveryAction(preview, onReload)

        else -> Unit
    }
}

@Composable
private fun RecoveryAction(preview: ImagePreview.Unavailable, onReload: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (preview.needsElevation) {
            Button(onClick = { onReload(true) }) {
                Text(stringResource(R.string.files_preview_authorize))
            }
        } else {
            TextButton(onClick = { onReload(false) }) {
                ActionLabel(R.string.common_retry)
            }
        }
    }
}

/**
 * How far along the transfer is: a determinate bar whenever the server announced a length, and an
 * honest spinner when it did not.
 *
 * It is drawn in two places — as the whole content of the frame while there is nothing to look at,
 * and along the bottom edge of a thumbnail that is already on screen — and the ratio must read the
 * same in both, which is why it lives in one composable.
 */
@Composable
private fun DownloadProgressBar(preview: ImagePreview.Downloading, modifier: Modifier = Modifier) {
    val fraction = byteFraction(preview.receivedBytes, preview.totalBytes)
    if (fraction != null) {
        LinearProgressIndicator(
            progress = { fraction },
            modifier = modifier.fillMaxWidth(),
        )
    } else {
        WaitingBar(modifier = modifier.fillMaxWidth())
    }
}

/** A thumbnail is a loading preview, not an interactive full-size image. */
@Composable
internal fun DownloadingImage(name: String, preview: ImagePreview.Downloading) {
    val thumbnail = preview.thumbnail
    if (thumbnail == null) {
        DownloadProgress(preview)
        return
    }
    Box(Modifier.fillMaxSize()) {
        Image(
            bitmap = thumbnail.asImageBitmap(),
            contentDescription = name,
            contentScale = ContentScale.Fit,
            modifier = Modifier.fillMaxSize(),
        )
        DownloadProgressBar(preview, Modifier.align(Alignment.BottomCenter))
    }
}

/** What a transfer shows when there is nothing to look at yet. */
@Composable
private fun DownloadProgress(preview: ImagePreview.Downloading) {
    Column(
        modifier = Modifier.verticalScroll(rememberScrollState()).padding(Spacing.md),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        DownloadProgressBar(preview)
        val total = preview.totalBytes
        if (total != null && total > 0) {
            Text(
                text = stringResource(
                    R.string.files_preview_progress,
                    formatSize(preview.receivedBytes).orEmpty(),
                    formatSize(total).orEmpty(),
                ),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        Text(
            text = stringResource(R.string.files_preview_loading),
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

/** Keep the same controls and focus when the action row moves beside the filename. */
@Composable
internal fun ViewerCommands(
    name: String, index: Int, count: Int, transform: ViewerTransform, ready: Boolean,
    onSwitch: (Int) -> Unit, onTransform: (ViewerTransform) -> Unit, onClose: () -> Unit,
) {
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val labelWidth = 56.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
        val scrollTools = maxWidth < 240.dp
        val compact = !scrollTools && maxWidth < 240.dp + labelWidth
        val multiple = count > 1 && index in 0 until count
        val navigationWidth = if (multiple) 144.dp else 48.dp
        val titleWidth = 144.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
        val inline = ready && maxWidth >= titleWidth + navigationWidth + 240.dp + labelWidth + Spacing.md
        ComposeLayout(content = {
            Row(Modifier.padding(start = Spacing.md), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(name, maxLines = 1, overflow = TextOverflow.Ellipsis, style = MaterialTheme.typography.titleMedium)
                    if (multiple) Text(stringResource(R.string.files_image_position, index + 1, count),
                        style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                if (ready && compact) ViewerZoomPercent(transform, Modifier.widthIn(max = labelWidth))
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (multiple) {
                    IconButton({ onSwitch(-1) }, Modifier.size(48.dp), enabled = index > 0) {
                        Icon(Icons.AutoMirrored.Filled.KeyboardArrowLeft, stringResource(R.string.files_image_previous))
                    }
                    IconButton({ onSwitch(1) }, Modifier.size(48.dp), enabled = index < count - 1) {
                        Icon(Icons.AutoMirrored.Filled.KeyboardArrowRight, stringResource(R.string.files_image_next))
                    }
                }
                IconButton(onClose, Modifier.size(48.dp)) {
                    Icon(Icons.Filled.Close, stringResource(R.string.common_close))
                }
            }
            if (!ready) return@ComposeLayout
            val tools = if (scrollTools) Modifier.horizontalScroll(rememberScrollState()) else Modifier
            Row(tools, verticalAlignment = Alignment.CenterVertically) {
                IconButton({ onTransform(transform.zoomAt(transform.zoom / 1.25f)) },
                    Modifier.size(48.dp), enabled = transform.zoom > .25f) {
                    Icon(painterResource(R.drawable.ic_viewer_zoom_out), stringResource(R.string.files_image_zoom_out))
                }
                if (!compact) ViewerZoomPercent(transform, Modifier.widthIn(min = labelWidth))
                IconButton({ onTransform(transform.zoomAt(transform.zoom * 1.25f)) },
                    Modifier.size(48.dp), enabled = transform.zoom < 8f) {
                    Icon(painterResource(R.drawable.ic_viewer_zoom_in), stringResource(R.string.files_image_zoom_in))
                }
                IconButton({ onTransform(transform.fit()) }, Modifier.size(48.dp), enabled = transform != transform.fit()) {
                    Icon(painterResource(R.drawable.ic_viewer_fit), stringResource(R.string.files_image_fit))
                }
                IconButton({ onTransform(transform.rotateLeft()) }, Modifier.size(48.dp)) {
                    Icon(painterResource(R.drawable.ic_viewer_rotate), stringResource(R.string.files_image_rotate_left),
                        modifier = Modifier.graphicsLayer(scaleX = -1f))
                }
                IconButton({ onTransform(transform.rotate()) }, Modifier.size(48.dp)) {
                    Icon(painterResource(R.drawable.ic_viewer_rotate), stringResource(R.string.files_image_rotate))
                }
            }
        }) { children, constraints ->
            val loose = constraints.copy(minWidth = 0, minHeight = 0)
            val navigation = children[1].measure(loose)
            val tools = children.getOrNull(2)?.measure(loose)
            val width = constraints.maxWidth
            val titleEnd = width - navigation.width - if (inline) tools!!.width else 0
            val title = children[0].measure(loose.copy(maxWidth = titleEnd.coerceAtLeast(0)))
            val top = maxOf(title.height, navigation.height, if (inline) tools!!.height else 0)
            val height = top + if (inline) 0 else (tools?.height ?: 0)
            layout(width, height.coerceAtMost(constraints.maxHeight)) {
                title.placeRelative(0, (top - title.height) / 2)
                navigation.placeRelative(width - navigation.width, (top - navigation.height) / 2)
                if (tools != null) {
                    if (inline) tools.placeRelative(titleEnd, (top - tools.height) / 2)
                    else tools.placeRelative((width - tools.width) / 2, top)
                }
            }
        }
    }
}

@Composable
private fun ViewerZoomPercent(transform: ViewerTransform, modifier: Modifier) {
    val percent = (transform.zoom * 100).roundToInt()
    val description = stringResource(R.string.files_image_zoom, percent)
    Text("$percent%", modifier
        .clearAndSetSemantics { contentDescription = description },
        style = MaterialTheme.typography.labelLarge, textAlign = TextAlign.Center, maxLines = 1,
        autoSize = TextAutoSize.StepBased(minFontSize = 10.sp, maxFontSize = 14.sp))
}

@Composable
internal fun ViewerFailure(preview: ImagePreview.Unavailable, onReload: (Boolean) -> Unit) {
    Column(
        Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(Spacing.md),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(Spacing.sm),
    ) {
        Text(preview.message.text(), textAlign = TextAlign.Center)
        RecoveryAction(preview, onReload)
    }
}

internal class ViewerViewport {
    var width = 0f
        private set
    var height = 0f
        private set

    private var imageWidth = 0
    private var imageHeight = 0

    fun reset() {
        width = 0f
        height = 0f
        imageWidth = 0
        imageHeight = 0
    }

    fun pan(current: ViewerTransform, direction: Key, toEdge: Boolean): ViewerTransform {
        if (width <= 0 || height <= 0 || imageWidth <= 0 || imageHeight <= 0) return current
        // Moving the viewport right translates the image left, including after rotation.
        fun move(offset: Float, extent: Float, sign: Int) =
            if (toEdge) sign * Float.MAX_VALUE else offset + sign * extent / 8f
        val moved = when (direction) {
            Key.DirectionLeft -> current.copy(x = move(current.x, width, 1))
            Key.DirectionRight -> current.copy(x = move(current.x, width, -1))
            Key.DirectionUp -> current.copy(y = move(current.y, height, 1))
            Key.DirectionDown -> current.copy(y = move(current.y, height, -1))
            else -> return current
        }
        return moved.bounded(width, height, imageWidth, imageHeight)
    }

    @Composable
    fun layout(
        widthPx: Float, heightPx: Float, bitmap: Bitmap,
        current: ViewerTransform, update: (ViewerTransform) -> Unit,
    ): ViewerTransform {
        val adjusted = current.resized(width, height, widthPx, heightPx, bitmap.width, bitmap.height)
        if (widthPx > 0 && heightPx > 0) SideEffect {
            width = widthPx
            height = heightPx
            imageWidth = bitmap.width
            imageHeight = bitmap.height
            if (adjusted != current) update(adjusted)
        }
        return adjusted
    }
}

@Composable
internal fun Modifier.viewerGestures(
    bitmap: Bitmap,
    current: () -> ViewerTransform,
    update: (ViewerTransform) -> Unit,
    onSwitch: (Int) -> Unit,
): Modifier {
    val switch = rememberUpdatedState(onSwitch)
    val latest = rememberUpdatedState(current)
    val applyTransform = rememberUpdatedState(update)
    val turns = current().turns
    return pointerInput(bitmap, turns) {
        // Observe before the transform recognizer consumes movement. Never take over a pinch or a pan.
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
            if (down.type != PointerType.Touch || latest.value().zoom > 1f) return@awaitEachGesture
            val threshold = (size.width * .2f).coerceIn(48.dp.toPx(), 112.dp.toPx())
            while (true) {
                val change = awaitPointerEvent(PointerEventPass.Initial).changes.singleOrNull() ?: break
                if (change.id != down.id || change.isConsumed || latest.value().zoom > 1f) break
                val delta = change.position - down.position
                if (abs(delta.y) > maxOf(viewConfiguration.touchSlop, abs(delta.x) * .6f)) break
                if (!change.pressed) {
                    if (abs(delta.x) >= threshold) switch.value(if (delta.x < 0) 1 else -1)
                    break
                }
            }
        }
    }.pointerInput(bitmap, turns) {
        detectTransformGestures { centroid, pan, zoom, _ ->
            val before = latest.value()
            val scaled = before.zoomAt(before.zoom * zoom, centroid.x - size.width / 2f, centroid.y - size.height / 2f)
            applyTransform.value(scaled.copy(x = scaled.x + pan.x, y = scaled.y + pan.y)
                .bounded(size.width.toFloat(), size.height.toFloat(), bitmap.width, bitmap.height))
        }
    }.pointerInput(bitmap, turns) {
        detectTapGestures(onDoubleTap = { tap ->
            applyTransform.value(latest.value().doubleTap(tap.x, tap.y, size.width.toFloat(), size.height.toFloat(),
                bitmap.width, bitmap.height))
        })
    }
}

@Composable
fun ImagePreviewViewer(viewModel: FilesViewModel) {
    if (!viewModel.viewerOpen) return
    val entry = viewModel.selected ?: return
    val preview = viewModel.preview
    val entries = viewModel.viewerEntries
    val index = entries.indexOfFirst { it.path == entry.path }
    ImageViewerDialog(viewModel, entry.name, preview, index, entries.size)
}

@Composable
internal fun Modifier.viewerShortcuts(
    ready: Boolean,
    viewport: ViewerViewport,
    transform: () -> ViewerTransform,
    onTransform: (ViewerTransform) -> Unit,
    onSwitch: (Int) -> Unit,
    onJump: (Boolean) -> Unit,
    onClose: () -> Unit,
): Modifier {
    val focus = remember { FocusRequester() }
    LaunchedEffect(focus) { focus.requestFocus() }
    return onPreviewKeyEvent { event ->
        if (event.type != KeyEventType.KeyDown || event.isAltPressed ||
            (event.isCtrlPressed && event.isMetaPressed)) return@onPreviewKeyEvent false
        val command = event.isCtrlPressed || event.isMetaPressed
        val first = event.nativeKeyEvent.repeatCount == 0
        val plain = !command && !event.isShiftPressed
        when {
            plain && event.key == Key.Escape -> if (first) onClose()
            plain && event.key == Key.MoveHome -> if (first) onJump(false)
            plain && event.key == Key.MoveEnd -> if (first) onJump(true)
            plain && event.key == Key.PageUp -> if (first) onSwitch(-1)
            plain && event.key == Key.PageDown -> if (first) onSwitch(1)
            !ready -> return@onPreviewKeyEvent false
            command && event.key == Key.R -> if (first)
                onTransform(if (event.isShiftPressed) transform().rotateLeft() else transform().rotate())
            plain && event.key == Key.F -> onTransform(transform().fit())
            command && !event.isShiftPressed && (event.nativeKeyEvent.keyCode == AndroidKey.KEYCODE_0 ||
                event.nativeKeyEvent.keyCode == AndroidKey.KEYCODE_NUMPAD_0) -> onTransform(transform().fit())
            command && (event.key == Key.DirectionLeft || event.key == Key.DirectionRight ||
                event.key == Key.DirectionUp || event.key == Key.DirectionDown) ->
                onTransform(viewport.pan(transform(), event.key, event.isShiftPressed))
            else -> {
                val current = transform()
                val factor = when (event.nativeKeyEvent.keyCode) {
                    AndroidKey.KEYCODE_PLUS, AndroidKey.KEYCODE_EQUALS, AndroidKey.KEYCODE_NUMPAD_ADD -> 1.25f
                    AndroidKey.KEYCODE_MINUS, AndroidKey.KEYCODE_NUMPAD_SUBTRACT -> {
                        if (event.isShiftPressed) return@onPreviewKeyEvent false
                        0.8f
                    }
                    else -> return@onPreviewKeyEvent false
                }
                onTransform(current.zoomAt(current.zoom * factor))
            }
        }
        true
    }.focusRequester(focus).focusable()
}

@Composable
internal fun ImageViewerDialog(
    viewModel: FilesViewModel, name: String, preview: ImagePreview, index: Int, count: Int,
) {
    val density = LocalDensity.current
    Dialog(onDismissRequest = viewModel::closeViewer,
        properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.surface) {
            val ready = preview is ImagePreview.Ready && (preview.image != null || preview.placeholder != null)
            Column(Modifier.fillMaxSize().viewerShortcuts(
                ready, viewModel.viewerViewport, { viewModel.viewerTransform }, viewModel::changeViewerTransform,
                viewModel::switchViewer, viewModel::jumpViewer, viewModel::closeViewer,
            )) {
                ViewerCommands(
                    name, index, count, viewModel.viewerTransform, ready,
                    viewModel::switchViewer, viewModel::changeViewerTransform, viewModel::closeViewer,
                )
                BoxWithConstraints(Modifier.fillMaxWidth().weight(1f).clipToBounds()
                    .background(MaterialTheme.colorScheme.surfaceContainerHigh), contentAlignment = Alignment.Center) {
                    LaunchedEffect(maxWidth, maxHeight) {
                        with(density) { viewModel.setPreviewBounds(maxWidth.roundToPx(), maxHeight.roundToPx()) }
                    }
                    when (preview) {
                        is ImagePreview.Ready -> (preview.image ?: preview.placeholder)?.let { bitmap ->
                            val widthPx = constraints.maxWidth.toFloat()
                            val heightPx = constraints.maxHeight.toFloat()
                            val transform = viewModel.viewerViewport.layout(
                                widthPx, heightPx, bitmap, viewModel.viewerTransform, viewModel::changeViewerTransform,
                            )
                            val rotated = transform.turns % 2 != 0
                            val base = min(widthPx / (if (rotated) bitmap.height else bitmap.width),
                                heightPx / (if (rotated) bitmap.width else bitmap.height))
                            Box(Modifier.fillMaxSize().viewerGestures(bitmap,
                                { viewModel.viewerTransform }, viewModel::changeViewerTransform, viewModel::switchViewer),
                                contentAlignment = Alignment.Center) {
                                Image(bitmap.asImageBitmap(), name, contentScale = ContentScale.Fit,
                                    modifier = Modifier.requiredSize(with(density) { (bitmap.width * base).toDp() },
                                        with(density) { (bitmap.height * base).toDp() }).graphicsLayer(
                                        scaleX = transform.zoom, scaleY = transform.zoom,
                                        translationX = transform.x, translationY = transform.y,
                                        rotationZ = transform.turns * 90f))
                            }
                        }
                        is ImagePreview.Downloading -> DownloadingImage(name, preview)
                        is ImagePreview.Unavailable -> ViewerFailure(preview, viewModel::reloadPreview)
                        ImagePreview.Hidden -> ActivityIndicator(stringResource(R.string.common_loading))
                    }
                }
            }
        }
    }
}
