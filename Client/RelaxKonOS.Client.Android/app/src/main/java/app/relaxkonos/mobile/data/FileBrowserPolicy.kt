package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.foldSearchWidth
import app.relaxkonos.mobile.core.net.RemoteEntry
import java.util.Locale

enum class FileSort { Name, Modified, Size, Type }
enum class FileBatchAction { Copy, Move, Delete }
enum class DestinationProblem { InvalidPath, SamePath, InsideSource }

object FileBrowserPolicy {
    const val MAX_BATCH = 500
    private val spaces = Regex("""[\s\p{Z}]+""")

    // Match the desktop browser without parsing digit runs into fixed-width integers.
    internal fun compareNames(left: String, right: String): Int {
        var i = 0
        var j = 0
        while (i < left.length && j < right.length) {
            if (left[i] in '0'..'9' && right[j] in '0'..'9') {
                while (i < left.length && left[i] == '0') i++
                while (j < right.length && right[j] == '0') j++
                val a = i
                val b = j
                while (i < left.length && left[i] in '0'..'9') i++
                while (j < right.length && right[j] in '0'..'9') j++
                val length = (i - a).compareTo(j - b)
                if (length != 0) return length
                for (offset in 0 until (i - a)) {
                    val digit = left[a + offset].compareTo(right[b + offset])
                    if (digit != 0) return digit
                }
            } else {
                val order = left[i].uppercaseChar().compareTo(right[j].uppercaseChar())
                if (order != 0) return order
                i++
                j++
            }
        }
        val remaining = (left.length - i).compareTo(right.length - j)
        return if (remaining != 0) remaining else left.compareTo(right)
    }

    internal fun <T> pickerOrder(directory: (T) -> Boolean, name: (T) -> String): Comparator<T> =
        compareByDescending(directory).thenComparator { a, b -> compareNames(name(a), name(b)) }

    internal fun nameFilter(query: String): (String) -> Boolean {
        if (query.isBlank()) return { true }
        val terms = query.foldSearchWidth().split(spaces).filter(String::isNotEmpty)
        return { name ->
            val searchable = name.foldSearchWidth()
            terms.all { searchable.contains(it, ignoreCase = true) }
        }
    }

    fun validName(name: String): Boolean = name.isNotBlank() && name !in setOf(".", "..") &&
        name.none { it == '/' || it == '\\' || it == '\u0000' }
    fun isRoot(path: String): Boolean = path == "/" || path == "\\" ||
        (path.length == 3 && path[1] == ':' && path[2] in charArrayOf('/', '\\'))
    fun mutable(entry: RemoteEntry): Boolean = !entry.isDrive && !isRoot(entry.path)
    fun visible(entries: List<RemoteEntry>, query: String, hidden: Boolean, sort: FileSort, descending: Boolean): List<RemoteEntry> {
        val order = Comparator<RemoteEntry> { a, b ->
            when {
                a.isDirectory != b.isDirectory -> if (a.isDirectory) -1 else 1
                else -> {
                    val primary = when (sort) {
                        FileSort.Name -> compareNames(a.name, b.name)
                        FileSort.Modified -> compareValues(a.modifiedAtMillis, b.modifiedAtMillis)
                        FileSort.Size -> compareValues(a.sizeBytes, b.sizeBytes)
                        FileSort.Type -> a.name.substringAfterLast('.', "").lowercase(Locale.ROOT)
                            .compareTo(b.name.substringAfterLast('.', "").lowercase(Locale.ROOT))
                    }.let { if (descending) -it else it }
                    if (primary != 0) primary else a.path.compareTo(b.path)
                }
            }
        }
        val matches = nameFilter(query)
        return entries.filter { (hidden || !it.isHidden) && matches(it.name) }.sortedWith(order)
    }
    fun snapshot(entries: List<RemoteEntry>): List<RemoteEntry> {
        require(entries.isNotEmpty() && entries.size <= MAX_BATCH && entries.all(::mutable))
        val unique = entries.distinctBy { canonical(it.path) }
        // A selected directory already contains its descendants; do not issue the same work twice.
        return unique.filter { entry -> unique.none { parent -> parent.isDirectory && canonical(parent.path) != canonical(entry.path) &&
            canonical(entry.path).startsWith(canonical(parent.path).trimEnd('/') + "/") } }
    }
    fun validRemotePath(path: String): Boolean = path.isNotBlank() && '\u0000' !in path &&
        (path.startsWith('/') || path.startsWith("\\\\") || (path.length >= 3 && path[0].isLetter() && path[1] == ':' && path[2] in charArrayOf('/', '\\'))) &&
        path.split('/', '\\').none { it == "." || it == ".." }
    fun transferProblem(entry: RemoteEntry, path: String): DestinationProblem? {
        if (!validRemotePath(path)) return DestinationProblem.InvalidPath
        val source = canonical(entry.path).trimEnd('/')
        val target = canonical(path).trimEnd('/')
        return when {
            target == source -> DestinationProblem.SamePath
            entry.isDirectory && target.startsWith("$source/") -> DestinationProblem.InsideSource
            else -> null
        }
    }

    fun pasteProblem(entries: List<RemoteEntry>, directory: String): DestinationProblem? {
        if (!validRemotePath(directory)) return DestinationProblem.InvalidPath
        val parent = canonical(directory).trimEnd('/')
        val windows = usesWindowsPaths(directory)
        for (entry in entries) {
            val source = canonical(entry.path).trimEnd('/')
            if (entry.isDirectory && (parent == source || parent.startsWith("$source/")))
                return DestinationProblem.InsideSource
            val name = if (windows) entry.name.lowercase(Locale.ROOT) else entry.name
            if (parent == source || "$parent/$name" == source) return DestinationProblem.SamePath
        }
        return null
    }

    private val repeatedSeparators = Regex("/+")
    private fun usesWindowsPaths(path: String) = path.contains('\\') || (path.length > 1 && path[1] == ':')
    private fun canonical(path: String): String {
        val windows = usesWindowsPaths(path)
        val separators = path.replace('\\', '/').replace(repeatedSeparators, "/")
        return if (windows) separators.lowercase(Locale.ROOT) else separators
    }
    fun parseMode(value: String): Int? = value.takeIf { it.length in 3..4 && it.all { c -> c in '0'..'7' } }?.toInt(8)
    fun formatMode(mode: Int): String = mode.toString(8).padStart(4, '0')
}
