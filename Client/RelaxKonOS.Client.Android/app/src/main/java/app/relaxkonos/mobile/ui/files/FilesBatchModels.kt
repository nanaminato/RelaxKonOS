package app.relaxkonos.mobile.ui.files

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.data.FileBatchAction
import app.relaxkonos.mobile.data.FileBrowserPolicy
import app.relaxkonos.mobile.ui.common.StatusTone
import app.relaxkonos.mobile.ui.common.UiMessage

// Identity distinguishes consecutive approvals even for the same clipboard and directory.
internal class FileNameResult(
    val login: String, val directory: String, val path: String, val name: String,
    val isDirectory: Boolean, val success: UiMessage,
) {
    val hiddenFeedback = UiMessage(R.string.files_result_hidden, listOf(name), tone = StatusTone.Success)
    fun matches(entry: RemoteEntry) = entry.path == path && entry.isDirectory == isDirectory
}

internal class FileNameRequest(val login: String, val directory: String, val entry: RemoteEntry?) {
    fun accepts(current: FileNameRequest?, session: String, path: String, name: String) =
        current === this && login == session && directory == path && name != entry?.name && FileBrowserPolicy.validName(name)
}

internal class FileApproval(val target: FileBatchTarget, val single: Boolean, val login: String, val path: String)

internal class FileApprovals {
    var current by mutableStateOf<FileApproval?>(null)
        private set

    fun open(target: FileBatchTarget, single: Boolean, login: String, path: String) {
        current = FileApproval(target, single, login, path)
    }

    fun clear() { current = null }

    fun dismiss(expected: FileApproval) {
        if (current === expected) clear()
    }

    fun consume(expected: FileApproval, login: String, path: String, destination: String): Boolean {
        if (current !== expected || expected.login != login || expected.path != path) return false
        val target = expected.target
        if (target.action != FileBatchAction.Delete) {
            val problem = if (expected.single) FileBrowserPolicy.transferProblem(target.entries.single(), destination)
                else FileBrowserPolicy.pasteProblem(target.entries, destination)
            if (problem != null) return false
        }
        clear()
        return true
    }
}

internal class FileSelection {
    var active by mutableStateOf(false)
        private set
    var paths by mutableStateOf<Set<String>>(emptySet())

    fun toggle() {
        active = !active
        paths = emptySet()
    }

    fun clear() {
        active = false
        paths = emptySet()
    }

    fun check(entry: RemoteEntry) {
        if (!active || !FileBrowserPolicy.mutable(entry)) return
        if (entry.path in paths) paths -= entry.path
        else if (paths.size < FileBrowserPolicy.MAX_BATCH) paths += entry.path
    }

    fun clearChecks() { paths = emptySet() }

    fun selectVisible(entries: List<RemoteEntry>) {
        if (active) paths = entries.asSequence().filter(FileBrowserPolicy::mutable)
            .take(FileBrowserPolicy.MAX_BATCH).map { it.path }.toSet()
    }

    fun capture(entries: List<RemoteEntry>, visible: List<RemoteEntry>, move: Boolean): FileBatchTarget? {
        if (!active) return null
        val checked = entries.filter { it.path in paths }
        if (checked.isEmpty() || checked.size != paths.size || checked.any { !FileBrowserPolicy.mutable(it) }) return null
        val target = FileBatchTarget.fromSelection(checked, visible, if (move) FileBatchAction.Move else FileBatchAction.Copy)
        clear()
        return target
    }
}

data class FileBatchTarget(
    val entries: List<RemoteEntry>,
    val action: FileBatchAction,
    val filteredPaths: Set<String> = emptySet(),
) {
    companion object {
        fun fromSelection(checked: List<RemoteEntry>, visible: List<RemoteEntry>, action: FileBatchAction): FileBatchTarget {
            val entries = FileBrowserPolicy.snapshot(checked)
            val filtered = entries.mapTo(mutableSetOf()) { it.path }
            for (entry in visible) {
                filtered.remove(entry.path)
                if (filtered.isEmpty()) break
            }
            return FileBatchTarget(entries, action, filtered)
        }
    }
}
