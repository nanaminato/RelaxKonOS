package app.relaxkonos.mobile.ui.files

import app.relaxkonos.mobile.ui.common.directoryParents
import app.relaxkonos.mobile.ui.common.dismissDirectoryOnEscape
import app.relaxkonos.mobile.ui.common.FileSearchFocus
import app.relaxkonos.mobile.ui.common.FileSearchField
import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.common.CheckboxOption
import androidx.compose.foundation.background
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.toggleable
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import app.relaxkonos.mobile.core.net.RemoteEntry
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.layout.*
import app.relaxkonos.mobile.ui.common.FileDeleteDialog
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.DestinationProblem
import app.relaxkonos.mobile.data.FileBatchAction
import app.relaxkonos.mobile.data.FileBatchFailure
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.ui.common.FileSortButton
import app.relaxkonos.mobile.ui.common.FileMenuToggle
import app.relaxkonos.mobile.ui.common.failureMessage
import app.relaxkonos.mobile.ui.common.text
import app.relaxkonos.mobile.ui.common.UiMessage
import kotlinx.coroutines.launch
import app.relaxkonos.mobile.ui.common.RemotePathKind
import app.relaxkonos.mobile.ui.common.RemotePathPicker
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
internal fun FileBrowserControls(
    vm: FilesViewModel,
    search: FileSearchFocus,
    visible: List<RemoteEntry>,
    inlineHistory: Boolean,
    noMatches: Boolean,
    onCloudAuthorization: () -> Unit,
    onUpload: () -> Unit,
    uploadRunning: Boolean,
) {
    var options by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
        verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
        FileSearchField(vm.query, { vm.query = it }, stringResource(R.string.files_search), Modifier.weight(1f),
            search = search, noMatches = noMatches)
        FileSortButton(vm.sort, vm.sortDescending) { sort, descending ->
            vm.sort = sort
            vm.sortDescending = descending
        }
        Box {
            TextButton(onClick = { options = true }) { Text(stringResource(R.string.files_actions)) }
            DropdownMenu(options, onDismissRequest = { options = false }) {
                DropdownMenuItem(text = { Text(stringResource(R.string.editor_new)) }, enabled = vm.canMutate,
                    onClick = { options = false; vm.editText() })
                DropdownMenuItem(text = { Text(stringResource(R.string.files_action_new_directory)) }, enabled = vm.canMutate && vm.path.isNotBlank(),
                    onClick = { options = false; vm.openNewDirectory() })
                DropdownMenuItem(text = { Text(stringResource(R.string.files_action_upload)) }, enabled = vm.canMutate && vm.path.isNotBlank() && !uploadRunning,
                    onClick = { options = false; onUpload() })
                HorizontalDivider()
                if (!inlineHistory) {
                    DropdownMenuItem(text = { Text(stringResource(R.string.files_back)) }, enabled = vm.canGoBack && !vm.batchRunning && !vm.mutationBusy,
                        onClick = { options = false; vm.goBack() })
                    DropdownMenuItem(text = { Text(stringResource(R.string.files_forward)) }, enabled = vm.canGoForward && !vm.batchRunning && !vm.mutationBusy,
                        onClick = { options = false; vm.goForward() })
                }
                DropdownMenuItem(text = { Text(stringResource(R.string.cloud_authorization)) },
                    onClick = { options = false; onCloudAuthorization() })
                HorizontalDivider()
                FileMenuToggle(stringResource(R.string.files_show_hidden), vm.showHidden) {
                    vm.showHidden = !vm.showHidden
                    options = false
                }
                FileMenuToggle(stringResource(R.string.files_cache_enabled), vm.fileListCacheEnabled) {
                    vm.toggleFileListCache()
                    options = false
                }
                if (!vm.selectionMode) {
                    DropdownMenuItem(text = { Text(stringResource(R.string.files_select)) },
                        onClick = { vm.toggleSelection(); options = false }, enabled = !vm.batchRunning)
                }
            }
        }
    }
    if (vm.selectionMode) {
        FileSelectionActions(vm.checkedPaths, visible, vm.canMutate, vm.batchRunning,
            vm::selectVisible, vm::clearChecks, vm::toggleSelection, vm::copySelection, vm::requestBatchDelete)
    }
    vm.clipboard?.let { clipboard ->
        FileClipboardActions(clipboard, vm.canMutate && vm.path.isNotBlank(), !vm.batchRunning,
            vm::paste, vm::clearClipboard)
    }
}

@Composable
internal fun FileSelectionActions(
    checked: Set<String>, visible: List<RemoteEntry>, canMutate: Boolean, running: Boolean,
    onSelectVisible: () -> Unit, onClearChecks: () -> Unit, onExit: () -> Unit, onCopy: (Boolean) -> Unit, onDelete: () -> Unit,
) {
    val count = checked.size
    val outside = if (count == 0) 0 else count - visible.count { it.path in checked }
    val summary = if (outside > 0) stringResource(R.string.files_selection_filtered, count, outside)
        else stringResource(R.string.files_selection_count, count, FileBrowserPolicy.MAX_BATCH)
    val selectionStatus = if (count >= FileBrowserPolicy.MAX_BATCH)
        stringResource(R.string.files_selection_limit, summary) else summary
    Text(selectionStatus, Modifier.semantics { liveRegion = LiveRegionMode.Polite })
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        TextButton(onClick = onExit, enabled = !running) { Text(stringResource(R.string.files_selection_done)) }
        val eligible = visible.asSequence().filter(FileBrowserPolicy::mutable).take(FileBrowserPolicy.MAX_BATCH + 1).toList()
        val limited = eligible.size > FileBrowserPolicy.MAX_BATCH
        val clear = count > 0 && outside == 0 && count == minOf(eligible.size, FileBrowserPolicy.MAX_BATCH) &&
            eligible.take(count).all { it.path in checked }
        TextButton(onClick = if (clear) onClearChecks else onSelectVisible, enabled = !running && eligible.isNotEmpty()) {
            Text(when {
                clear -> stringResource(R.string.files_clear_checks)
                limited -> stringResource(R.string.files_select_first_visible, FileBrowserPolicy.MAX_BATCH)
                outside > 0 -> stringResource(R.string.files_select_only_visible)
                else -> stringResource(R.string.files_select_visible)
            })
        }
        if (count > 0) {
            TextButton(onClick = { onCopy(false) }, enabled = canMutate) { Text(stringResource(R.string.files_action_copy)) }
            TextButton(onClick = { onCopy(true) }, enabled = canMutate) { Text(stringResource(R.string.files_cut)) }
            TextButton(onClick = onDelete, enabled = canMutate) { ActionLabel(R.string.common_delete) }
        }
    }
}

@Composable
internal fun FileClipboardActions(
    target: FileBatchTarget, canPaste: Boolean, canClear: Boolean, onPaste: () -> Unit, onClear: () -> Unit,
) {
    val label = if (target.action == FileBatchAction.Move) R.string.files_clipboard_move else R.string.files_clipboard_copy
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
        Text(stringResource(label, target.entries.size), Modifier.align(androidx.compose.ui.Alignment.CenterVertically))
        TextButton(onClick = onPaste, enabled = canPaste) { Text(stringResource(R.string.files_paste)) }
        TextButton(onClick = onClear, enabled = canClear) { Text(stringResource(R.string.files_clipboard_clear)) }
    }
}

@Composable
fun FileBatchOverlays(vm: FilesViewModel) {
    FileApprovalDialog(vm.approvals, vm.canMutate, vm::confirmOperation)
    vm.batchReport?.let { report ->
        FileBatchResultDialog(report, vm::dismissBatchReport, vm::refresh)
    }
}

internal fun DestinationProblem.messageId() = when (this) {
    DestinationProblem.InvalidPath -> R.string.files_destination_absolute
    DestinationProblem.SamePath -> R.string.files_destination_same
    DestinationProblem.InsideSource -> R.string.files_invalid_destination
}

@Composable
internal fun FileDestinationField(value: String, label: Int, problem: DestinationProblem?, onChange: (String) -> Unit) {
    val hint = problem?.messageId()
    OutlinedTextField(
        value, onChange, modifier = Modifier.fillMaxWidth(), singleLine = true,
        label = { Text(stringResource(label)) },
        isError = problem != null,
        supportingText = hint?.let { id -> { Text(stringResource(id)) } },
        shape = MaterialTheme.shapes.medium,
    )
}

@Composable
internal fun FileTransferReview(
    target: FileBatchTarget, directory: String, problem: DestinationProblem?,
    onDirectory: (String) -> Unit, onBrowse: () -> Unit,
) {
    BoxWithConstraints {
        val pinDestination = maxHeight >= 220.dp * androidx.compose.ui.platform.LocalDensity.current.fontScale
        val destination: @Composable () -> Unit = {
            Box(Modifier.background(AlertDialogDefaults.containerColor).padding(bottom = Spacing.xs)) {
                FileDestinationField(directory, R.string.files_destination_directory, problem, onDirectory)
            }
        }
        LazyColumn(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            if (pinDestination) stickyHeader(key = "destination") { destination() }
            else item(key = "destination") { destination() }
            item { OutlinedButton(onClick = onBrowse) { Text(stringResource(R.string.remote_path_browse)) } }
            item { Text(stringResource(R.string.files_no_overwrite)) }
            item {
                Text(if (target.filteredPaths.isEmpty()) stringResource(R.string.files_batch_confirmation, target.entries.size)
                    else stringResource(R.string.files_filtered_sources, target.entries.size, target.filteredPaths.size))
            }
            items(target.entries) { entry ->
                Text(if (entry.path in target.filteredPaths)
                    stringResource(R.string.files_filtered_source) + "\n" + entry.path else entry.path)
            }
        }
    }
}

@Composable
internal fun FileBatchConfirmation(
    target: FileBatchTarget, initialDirectory: String, canConfirm: Boolean,
    onDismiss: () -> Unit, onConfirm: (String) -> Unit,
) {
    if (target.action == FileBatchAction.Delete) {
        val warning = stringResource(if (target.entries.any { it.isDirectory })
            R.string.files_delete_directory_message else R.string.files_delete_message)
        val filteredLabel = stringResource(R.string.files_filtered_target)
        FileDeleteDialog(
            title = pluralStringResource(R.plurals.files_delete_title, target.entries.size, target.entries.size),
            warning = if (target.filteredPaths.isEmpty()) warning else
                stringResource(R.string.files_delete_filtered_count, target.filteredPaths.size) + "\n" + warning,
            entries = target.entries,
            path = { if (it.path in target.filteredPaths) "$filteredLabel\n${it.path}" else it.path },
            onConfirm = { onConfirm("") },
            onDismiss = onDismiss,
            canConfirm = canConfirm,
        )
        return
    }
    var directory by remember(target) { mutableStateOf(initialDirectory) }
    var browse by remember(target) { mutableStateOf(false) }
    val problem = remember(target, directory) { FileBrowserPolicy.pasteProblem(target.entries, directory) }
    val action = if (target.action == FileBatchAction.Copy) R.string.files_action_copy else R.string.files_action_move
    AlertDialog(
        modifier = Modifier.imePadding(),
        onDismissRequest = onDismiss,
        title = { Text(stringResource(action)) },
        text = {
            FileTransferReview(target, directory, problem, { directory = it }, { browse = true })
        },
        confirmButton = {
            Button(onClick = { onConfirm(directory) }, enabled = canConfirm && problem == null) {
                Text(stringResource(action))
            }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.common_cancel)) } },
    )
    if (browse) RemotePathPicker(kind = RemotePathKind.Directory, initialPath = directory,
        title = R.string.files_destination_directory, onDismiss = { browse = false },
        onSelect = { directory = it; browse = false })
}

@Composable
internal fun FileBatchResultDialog(report: app.relaxkonos.mobile.data.FileBatchReport,
    onClose: () -> Unit, onRefresh: () -> Unit) {
    val (unknown, failed) = remember(report) { report.failures.partition { it.unknown } }
    AlertDialog(
        onDismissRequest = {},
        title = { Text(stringResource(R.string.files_batch_result)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                if (unknown.isNotEmpty()) {
                    ResultHeading(R.string.files_batch_unknown, unknown.size, error = true)
                    unknown.forEach { FailurePaths(it) }
                    Text(stringResource(R.string.files_mutation_unknown), style = MaterialTheme.typography.bodySmall)
                }
                if (failed.isNotEmpty()) {
                    ResultHeading(R.string.files_batch_failed, failed.size, error = true)
                    failed.forEach { failure ->
                        Column {
                            FailurePaths(failure)
                            failure.result.failureMessage()?.let {
                                Text(it.text(), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
                            }
                        }
                    }
                }
                if (report.failures.isNotEmpty()) {
                    Text(stringResource(R.string.files_batch_partial_hint), style = MaterialTheme.typography.bodySmall)
                }
                if (report.skipped.isNotEmpty()) {
                    ResultHeading(R.string.files_batch_skipped, report.skipped.size)
                    report.skipped.forEach { SelectionContainer { Text(it) } }
                }
                if (report.completed.isNotEmpty()) {
                    ResultHeading(R.string.files_batch_completed, report.completed.size)
                    report.completed.forEach { SelectionContainer { Text(it.resultPath) } }
                }
            }
        },
        confirmButton = { TextButton(onClick = onClose) { Text(stringResource(R.string.common_close)) } },
        dismissButton = { TextButton(onClick = onRefresh) { ActionLabel(R.string.common_refresh) } },
    )
}

@Composable
private fun FailurePaths(failure: FileBatchFailure) {
    val destination = failure.destinationPath
    Column(verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        if (destination != null) Text(stringResource(R.string.files_source_path), style = MaterialTheme.typography.labelMedium)
        SelectionContainer { Text(failure.path) }
        if (destination != null) {
            Text(stringResource(R.string.files_destination_path), style = MaterialTheme.typography.labelMedium)
            SelectionContainer { Text(destination) }
        }
    }
}

@Composable
private fun ResultHeading(label: Int, count: Int, error: Boolean = false) {
    Text(stringResource(label, count), modifier = Modifier.semantics { heading() },
        style = MaterialTheme.typography.titleSmall,
        color = if (error) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurface)
}

@Composable
fun FilePermissionDialog(vm: FilesViewModel) {
    if (!vm.permissionsOpen) return
    FilePermissionEditor(vm.selected?.path.orEmpty(), vm.selected?.isDirectory == true,
        vm.permissionInput, vm.permissionRecursive, vm.mutationBusy, vm.canMutate, vm.permissionMessage,
        { vm.permissionInput = it }, { vm.permissionRecursive = it }, vm::savePermissions, vm::closePermissions)
}

@Composable
internal fun FilePermissionEditor(
    path: String, isDirectory: Boolean, input: String, recursive: Boolean, busy: Boolean,
    canSave: Boolean, message: app.relaxkonos.mobile.ui.common.UiMessage?,
    onInput: (String) -> Unit, onRecursive: (Boolean) -> Unit, onSave: () -> Unit, onClose: () -> Unit,
) {
    val mode = FileBrowserPolicy.parseMode(input)
    AlertDialog(onDismissRequest = { if (!busy) onClose() }, modifier = Modifier.imePadding(), title = { Text(stringResource(R.string.files_permissions_edit)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(path)
                message?.let { Text(it.text(), color = MaterialTheme.colorScheme.error) }
                Text(stringResource(R.string.files_permissions_scope))
                if (isDirectory) CheckboxOption(recursive, stringResource(R.string.files_permissions_recursive), !busy, onRecursive)
                OutlinedTextField(input, onInput, singleLine = true, enabled = !busy,
                    label = { Text(stringResource(R.string.files_permissions_octal)) }, isError = mode == null)
                val labels = listOf(R.string.files_permissions_owner, R.string.files_permissions_group, R.string.files_permissions_others)
                labels.forEachIndexed { index, label ->
                    Text(stringResource(label))
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                        listOf(R.string.files_permissions_read, R.string.files_permissions_write, R.string.files_permissions_execute).forEachIndexed { bit, name ->
                            val mask = 1 shl (8 - index * 3 - bit)
                            Row(Modifier.heightIn(min = 48.dp).toggleable(
                                value = mode != null && mode and mask != 0, enabled = mode != null && !busy,
                                role = Role.Checkbox, onValueChange = { checked -> if (mode != null) onInput(FileBrowserPolicy.formatMode(
                                    if (checked) mode or mask else mode and mask.inv())) }),
                                verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                                Checkbox(checked = mode != null && mode and mask != 0, onCheckedChange = null, enabled = mode != null && !busy)
                                Text(stringResource(name))
                            }
                        }
                    }
                }
                Text(stringResource(R.string.files_permissions_special))
            }
        }, confirmButton = { Button(onClick = onSave, enabled = mode != null && canSave && !busy) {
            ActionLabel(R.string.common_save)
        } }, dismissButton = { TextButton(onClick = onClose, enabled = !busy) { Text(stringResource(R.string.common_cancel)) } })
}

@Composable
internal fun FileLocationDialog(
    initialPath: String,
    enabled: Boolean,
    onOpen: suspend (String) -> UiMessage?,
    onClose: () -> Unit,
) {
    var path by remember(initialPath) {
        mutableStateOf(TextFieldValue(initialPath, TextRange(0, initialPath.length)))
    }
    var browse by remember(initialPath) { mutableStateOf(false) }
    val focus = remember { FocusRequester() }
    val scope = rememberCoroutineScope()
    var pending by remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }
    var error by remember { mutableStateOf<UiMessage?>(null) }
    val busy = pending?.isActive == true
    fun close() {
        pending?.cancel()
        onClose()
    }
    fun go() {
        if (!enabled || browse || pending?.isActive == true) return
        error = null
        pending = scope.launch {
            try {
                error = onOpen(path.text)
                if (error == null) onClose()
            } finally {
                pending = null
            }
        }
    }
    AlertDialog(
        onDismissRequest = ::close,
        modifier = Modifier.imePadding().dismissDirectoryOnEscape { if (!browse) close() },
        title = { Text(stringResource(R.string.files_go_directory)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                OutlinedTextField(
                    trailingIcon = directoryParents(initialPath, enabled && !busy && !browse) { parent ->
                        path = TextFieldValue(parent, TextRange(parent.length))
                        go()
                    },
                    value = path,
                    onValueChange = { path = it; error = null },
                    readOnly = busy,
                    isError = error != null,
                    modifier = Modifier.fillMaxWidth().focusRequester(focus),
                    singleLine = true,
                    enabled = enabled,
                    label = { Text(stringResource(R.string.files_label_path)) },
                    supportingText = { Text(error?.text() ?: stringResource(R.string.files_location_scope)) },
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Go, autoCorrectEnabled = false),
                    keyboardActions = KeyboardActions(onGo = { go() }),
                )
                if (busy) LinearProgressIndicator(Modifier.fillMaxWidth())
                LaunchedEffect(initialPath, enabled, browse, busy) {
                    if (enabled && !browse && !busy) focus.requestFocus()
                }
                OutlinedButton(onClick = { browse = true }, enabled = enabled && !busy) {
                    Text(stringResource(R.string.remote_path_browse))
                }
            }
        },
        confirmButton = {
            Button(onClick = { go() }, enabled = enabled && !browse && !busy) { Text(stringResource(R.string.files_location_go)) }
        },
        dismissButton = { TextButton(onClick = ::close) { Text(stringResource(R.string.common_cancel)) } },
    )
    if (browse) RemotePathPicker(
        kind = RemotePathKind.Directory,
        initialPath = path.text,
        title = R.string.files_go_directory,
        onDismiss = { browse = false },
        onSelect = {
            error = null
            path = TextFieldValue(it, TextRange(it.length))
            browse = false
        },
    )
}
