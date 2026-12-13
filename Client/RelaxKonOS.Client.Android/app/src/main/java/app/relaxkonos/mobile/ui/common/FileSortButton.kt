package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Box
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.state.ToggleableState
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.FileSort
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons

private fun FileSort.label() = when (this) {
    FileSort.Name -> R.string.files_sort_name
    FileSort.Modified -> R.string.files_sort_modified
    FileSort.Size -> R.string.files_sort_size
    FileSort.Type -> R.string.files_sort_type
}

private fun directionLabel(descending: Boolean) =
    if (descending) R.string.files_sort_descending else R.string.files_sort_ascending

@Composable
internal fun FileSortButton(
    sort: FileSort,
    descending: Boolean,
    enabled: Boolean = true,
    onSort: (FileSort, Boolean) -> Unit,
) {
    var expanded by remember(enabled) { mutableStateOf(false) }
    val summary = stringResource(sort.label()) + " · " + stringResource(directionLabel(descending))
    Box {
        IconButton(onClick = { expanded = true }, enabled = enabled,
            modifier = Modifier.semantics { stateDescription = summary }) {
            DesktopIcon(DesktopIcons.sort, contentDescription = stringResource(R.string.files_sort))
        }
        DropdownMenu(expanded, onDismissRequest = { expanded = false }) {
            FileSort.entries.forEach { field ->
                SortChoice(stringResource(field.label()), sort == field) {
                    expanded = false
                    if (sort != field) onSort(field, descending)
                }
            }
            HorizontalDivider()
            listOf(false, true).forEach { reverse ->
                SortChoice(stringResource(directionLabel(reverse)), reverse == descending) {
                    expanded = false
                    if (descending != reverse) onSort(sort, reverse)
                }
            }
        }
    }
}

@Composable
private fun SortChoice(label: String, chosen: Boolean, onSelect: () -> Unit) {
    DropdownMenuItem(
        text = { Text(label) },
        leadingIcon = { RadioButton(chosen, onClick = null) },
        modifier = Modifier.semantics { role = Role.RadioButton; selected = chosen },
        onClick = onSelect,
    )
}

@Composable
internal fun FileMenuToggle(label: String, checked: Boolean, onToggle: () -> Unit) {
    DropdownMenuItem(
        text = { Text(label) },
        trailingIcon = { Checkbox(checked, onCheckedChange = null) },
        modifier = Modifier.semantics {
            role = Role.Checkbox
            toggleableState = ToggleableState(checked)
        },
        onClick = onToggle,
    )
}
