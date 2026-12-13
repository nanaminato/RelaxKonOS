package app.relaxkonos.mobile.ui.files

import app.relaxkonos.mobile.ui.common.FileSearchField
import app.relaxkonos.mobile.ui.common.ActionLabel
import app.relaxkonos.mobile.ui.common.CheckboxOption
import androidx.compose.foundation.selection.toggleable
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.layout.*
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
import app.relaxkonos.mobile.data.FileBatchAction
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.data.FileSort
import app.relaxkonos.mobile.ui.common.failureMessage
import app.relaxkonos.mobile.ui.common.text
import app.relaxkonos.mobile.ui.common.RemotePathKind
import app.relaxkonos.mobile.ui.common.RemotePathPicker
import app.relaxkonos.mobile.ui.theme.Spacing

@Composable
fun FileBrowserControls(
    vm: FilesViewModel,
    onCloudAuthorization: () -> Unit,
    onUpload: () -> Unit,
    uploadRunning: Boolean,
) {
    var options by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.sm),
        verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
        FileSearchField(vm.query, { vm.query = it }, stringResource(R.string.files_search), Modifier.weight(1f))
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
                DropdownMenuItem(text = { Text(stringResource(R.string.files_back)) }, enabled = vm.canGoBack && !vm.batchRunning && !vm.mutationBusy,
                    onClick = { options = false; vm.goBack() })
                DropdownMenuItem(text = { Text(stringResource(R.string.files_forward)) }, enabled = vm.canGoForward && !vm.batchRunning && !vm.mutationBusy,
                    onClick = { options = false; vm.goForward() })
                DropdownMenuItem(text = { Text(stringResource(R.string.cloud_authorization)) },
                    onClick = { options = false; onCloudAuthorization() })
                HorizontalDivider()
                DropdownMenuItem(text = { Text(stringResource(if (vm.showHidden) R.string.files_hide_hidden else R.string.files_show_hidden)) },
                    onClick = { vm.showHidden = !vm.showHidden; options = false })
                DropdownMenuItem(text = { Text(stringResource(R.string.files_cache_enabled) + if (vm.fileListCacheEnabled) " ✓" else "") },
                    onClick = { vm.toggleFileListCache(); options = false })
                FileSort.entries.forEach { sort ->
                    DropdownMenuItem(text = { Text(stringResource(when (sort) {
                        FileSort.Name -> R.string.files_sort_name
                        FileSort.Modified -> R.string.files_sort_modified
                        FileSort.Size -> R.string.files_sort_size
                        FileSort.Type -> R.string.files_sort_type
                    }) + if (vm.sort == sort) " ✓" else "") }, onClick = { vm.sort = sort; options = false })
                }
                DropdownMenuItem(text = { Text(stringResource(if (vm.sortDescending) R.string.files_sort_ascending else R.string.files_sort_descending)) },
                    onClick = { vm.sortDescending = !vm.sortDescending; options = false })
                DropdownMenuItem(text = { Text(stringResource(R.string.files_select)) },
                    onClick = { vm.toggleSelection(); options = false }, enabled = !vm.batchRunning)
            }
        }
    }
    if (vm.selectionMode) {
        FileSelectionActions(vm.checkedPaths.size, vm.canMutate, vm.batchRunning,
            vm::selectVisible, vm::toggleSelection, vm::copySelection, vm::requestBatchDelete)
    }
    vm.clipboard?.let { clipboard ->
        FileClipboardActions(clipboard, vm.canMutate && vm.path.isNotBlank(), !vm.batchRunning,
            vm::paste, vm::clearClipboard)
    }
}

@Composable
internal fun FileSelectionActions(
    count: Int, canMutate: Boolean, running: Boolean,
    onSelectVisible: () -> Unit, onExit: () -> Unit, onCopy: (Boolean) -> Unit, onDelete: () -> Unit,
) {
    Text(stringResource(R.string.files_selection_count, count, FileBrowserPolicy.MAX_BATCH))
    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(Spacing.xs)) {
        TextButton(onClick = onSelectVisible, enabled = !running) { Text(stringResource(R.string.files_select_visible)) }
        TextButton(onClick = onExit, enabled = !running) { Text(stringResource(R.string.common_cancel)) }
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
    vm.batchTarget?.let { target ->
        var directory by remember(target) { mutableStateOf(vm.path) }
        var browse by remember { mutableStateOf(false) }
        AlertDialog(onDismissRequest = vm::cancelBatchTarget,
            title = { Text(stringResource(when (target.action) {
                FileBatchAction.Copy -> R.string.files_copy_title
                FileBatchAction.Move -> R.string.files_move_title
                FileBatchAction.Delete -> R.string.files_delete_title
            })) }, text = {
                Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    Text(stringResource(R.string.files_batch_confirmation, target.entries.size))
                    target.entries.forEach { Text(it.path) }
                    if (target.action != FileBatchAction.Delete) {
                        OutlinedTextField(directory, { directory = it }, label = { Text(stringResource(R.string.files_destination_directory)) }, singleLine = true)
                        OutlinedButton(onClick = { browse = true }) { Text(stringResource(R.string.remote_path_browse)) }
                        Text(stringResource(R.string.files_no_overwrite))
                    }
                }
            }, confirmButton = {
                Button(onClick = { vm.confirmBatch(directory) }, enabled = vm.canMutate &&
                    (target.action == FileBatchAction.Delete || FileBrowserPolicy.validDestination(target.entries, directory))) {
                    Text(stringResource(R.string.files_batch_confirm))
                }
            }, dismissButton = { TextButton(onClick = vm::cancelBatchTarget) { Text(stringResource(R.string.common_cancel)) } })
        if (browse) RemotePathPicker(kind = RemotePathKind.Directory, initialPath = directory,
            title = R.string.files_destination_directory, onDismiss = { browse = false },
            onSelect = { directory = it; browse = false })
    }
    vm.batchReport?.let { report ->
        FileBatchResultDialog(report, vm::dismissBatchReport, vm::refresh)
    }
}

@Composable
internal fun FileBatchResultDialog(report: app.relaxkonos.mobile.data.FileBatchReport,
    onClose: () -> Unit, onRefresh: () -> Unit) {
        AlertDialog(onDismissRequest = {}, title = { Text(stringResource(R.string.files_batch_result)) }, text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                Text(stringResource(R.string.files_batch_summary, report.completed.size, report.failures.size, report.skipped.size))
                report.completed.forEach { Text(stringResource(R.string.files_batch_completed, it)) }
                report.failures.forEach { failure ->
                    Text(stringResource(if (failure.unknown) R.string.files_batch_unknown else R.string.files_batch_failed, failure.path))
                    if (!failure.unknown) failure.result.failureMessage()?.let { Text(it.text()) }
                }
                if (report.failures.isNotEmpty()) Text(stringResource(R.string.files_batch_partial_hint))
                report.skipped.forEach { Text(stringResource(R.string.files_batch_skipped, it)) }
                if (report.failures.any { it.unknown }) Text(stringResource(R.string.files_mutation_unknown))
            }
        }, confirmButton = { TextButton(onClick = onClose) { Text(stringResource(R.string.common_close)) } },
            dismissButton = { TextButton(onClick = onRefresh) { ActionLabel(R.string.common_refresh) } })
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
    onOpen: (String) -> Unit,
    onClose: () -> Unit,
) {
    var path by remember(initialPath) {
        mutableStateOf(TextFieldValue(initialPath, TextRange(0, initialPath.length)))
    }
    var browse by remember(initialPath) { mutableStateOf(false) }
    val focus = remember { FocusRequester() }
    fun go() {
        if (!enabled || browse) return
        onOpen(path.text)
        onClose()
    }
    AlertDialog(
        onDismissRequest = onClose,
        modifier = Modifier.imePadding(),
        title = { Text(stringResource(R.string.files_go_directory)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                OutlinedTextField(
                    value = path,
                    onValueChange = { path = it },
                    modifier = Modifier.fillMaxWidth().focusRequester(focus),
                    singleLine = true,
                    enabled = enabled,
                    label = { Text(stringResource(R.string.files_label_path)) },
                    supportingText = { Text(stringResource(R.string.files_location_scope)) },
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Go, autoCorrectEnabled = false),
                    keyboardActions = KeyboardActions(onGo = { go() }),
                )
                LaunchedEffect(initialPath, enabled, browse) {
                    if (enabled && !browse) focus.requestFocus()
                }
                OutlinedButton(onClick = { browse = true }, enabled = enabled) {
                    Text(stringResource(R.string.remote_path_browse))
                }
            }
        },
        confirmButton = {
            Button(onClick = { go() }, enabled = enabled && !browse) { Text(stringResource(R.string.files_location_go)) }
        },
        dismissButton = { TextButton(onClick = onClose) { Text(stringResource(R.string.common_cancel)) } },
    )
    if (browse) RemotePathPicker(
        kind = RemotePathKind.Directory,
        initialPath = path.text,
        title = R.string.files_go_directory,
        onDismiss = { browse = false },
        onSelect = {
            path = TextFieldValue(it, TextRange(it.length))
            browse = false
        },
    )
}
