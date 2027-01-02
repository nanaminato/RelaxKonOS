package app.relaxkonos.mobile.data

import java.io.File
import javax.crypto.SecretKey
import java.nio.file.Files
import java.nio.file.LinkOption
import java.nio.file.StandardCopyOption

/**
 * One unfinished upload, remembered so a restart, a crash, a network change or a process kill continues
 * from the server's offset instead of re-sending a file that may already be nearly complete.
 *
 * The encrypted journal protects source URIs, target paths and confirmed offsets.
 */
data class UploadResumeEntry(
    /** Server / user / workspace / device the session belongs to. An entry is never used against another. */
    val serverKey: String,
    val uploadId: String,
    val targetDirectoryPath: String,
    val fileName: String,
    /** The document this upload read from, kept so the bytes can be re-opened after a restart. */
    val sourceUri: String,
    /** The source signature the session was opened against; a changed document is not resumed. */
    val sourceKey: String,
    val confirmedOffset: Long,
    val totalLength: Long,
    val recordedAtMillis: Long,
)

/**
 * Device-local record of unfinished uploads.
 *
 * Only authenticated snapshots may be decoded or authorize cache deletion.
 */
class UploadResumeJournal(
    private val file: File,
    private val key: (Boolean) -> SecretKey = { create -> pendingOperationKey(KEY_ALIAS, create) },
    private val clock: () -> Long = System::currentTimeMillis,
) {
    companion object {
        private const val KEY_ALIAS = "RelaxKonOS.UploadResume.v1"
        internal const val PURPOSE = "RelaxKonOS.UploadResume.Journal.v1"
        private const val HEADER = "relaxkonos-upload-resume 1"
        private const val FIELD_COUNT = 9

        /** Matches the server's absolute session lifetime: an older entry could not be resumed anyway. */
        const val MAXIMUM_AGE_MILLIS: Long = 7L * 24 * 60 * 60 * 1000

        /** Mobile devices hold fewer unfinished transfers than a desktop does. */
        const val MAXIMUM_ENTRIES = 16
    }

    /**
     * Finds a resumable entry for this exact document on this exact server.
     *
     * An entry whose signature no longer matches is removed rather than ignored: it can never be resumed
     * again, and leaving it would keep its cache copy alive forever.
     */
    @Synchronized
    fun find(serverKey: String, sourceKey: String, totalLength: Long): UploadResumeEntry? {
        val entries = read() ?: return null
        val match = entries.lastOrNull {
            it.serverKey == serverKey && it.sourceKey == sourceKey && it.totalLength == totalLength
        }
        val stale = entries.filter {
            it.sourceKey == sourceKey && it.serverKey == serverKey && it.uploadId != match?.uploadId
        }
        if (stale.isNotEmpty()) {
            write(entries - stale.toSet())
        }
        return match
    }

    /** Every unfinished entry for the current server, newest first. */
    @Synchronized
    fun entries(serverKey: String): List<UploadResumeEntry> =
        read(allowPartial = true).orEmpty().filter { it.serverKey == serverKey }.sortedByDescending { it.recordedAtMillis }

    @Synchronized
    fun record(entry: UploadResumeEntry, replacing: UploadResumeEntry? = null): Boolean {
        if (!entry.valid()) return false
        val entries = read() ?: return false
        if (replacing != null) {
            if (replacing.serverKey != entry.serverKey || !entries.remove(replacing)) return false
            if (entries.any { it.serverKey == entry.serverKey && it.uploadId == entry.uploadId }) return false
        }
        return write(entries.filterNot { it.serverKey == entry.serverKey && it.uploadId == entry.uploadId } + entry)
    }

    /** A confirmation applies only to the exact checkpoint that was shown. */
    @Synchronized
    fun removeMatching(entry: UploadResumeEntry): Boolean {
        val entries = read() ?: return false
        if (!entries.remove(entry)) return false
        return write(entries)
    }

    /** Removes one entry and returns it, so its cache copy can be deleted by the same call site. */
    @Synchronized
    fun remove(serverKey: String, uploadId: String): UploadResumeEntry? {
        val entries = read() ?: return null
        val removed = entries.firstOrNull { it.serverKey == serverKey && it.uploadId == uploadId } ?: return null
        return removed.takeIf { write(entries - removed) }
    }

    /** Cache files are shared by source signature, even when checkpoints have different owners. */
    @Synchronized
    fun references(sourceKey: String): Boolean = read()?.any { it.sourceKey == sourceKey } ?: true

    /** Only a complete inventory can establish that a cached source is unclaimed. */
    @Synchronized
    fun retainedSources(): Set<String>? = read()?.mapTo(HashSet()) { it.sourceKey }

    /**
     * Drops every entry that does not belong to [serverKey] and returns them.
     *
     * Called when the signed-in server / user / workspace / device changes: a session id is only
     * meaningful to the identity that opened it, so an entry from another one can never be resumed. The
     * removed entries are returned rather than forgotten because their cache copies have to go with them.
     */
    @Synchronized
    fun keepServer(serverKey: String): List<UploadResumeEntry> {
        val entries = read() ?: return emptyList()
        val kept = entries.filter { it.serverKey == serverKey }
        if (kept.size != entries.size && !write(kept)) return emptyList()
        return entries.filterNot { it.serverKey == serverKey }
    }

    // A partial read can still display intact rows, but must never authorize a rewrite or cache deletion.
    private fun read(allowPartial: Boolean = false): MutableList<UploadResumeEntry>? {
        val path = file.toPath()
        if (Files.notExists(path, LinkOption.NOFOLLOW_LINKS)) return mutableListOf()
        if (!Files.isRegularFile(path, LinkOption.NOFOLLOW_LINKS)) return null
        val text = runCatching {
            PendingOperationCipher.open(key(false), file.readBytes(), PURPOSE).decodeToString(throwOnInvalidSequence = true)
        }.getOrNull() ?: return null
        // A torn last numeric field can still parse as a smaller, plausible length.
        if (!allowPartial && !text.endsWith('\n')) return null
        val lines = text.substringBeforeLast('\n', "").lines()
        if (lines.firstOrNull()?.trim() != HEADER) return null
        val entries = mutableListOf<UploadResumeEntry>()
        for (line in lines.drop(1)) {
            if (line.isBlank()) continue
            val entry = parse(line)
            if (entry != null) entries.add(entry) else if (!allowPartial) return null
        }
        return trim(entries)
    }

    private fun write(entries: List<UploadResumeEntry>): Boolean {
        val trimmed = trim(entries.toMutableList())
        return runCatching {
            val target = file.absoluteFile
            val parent = requireNotNull(target.parentFile)
            parent.mkdirs()
            val bytes = buildString {
                append(HEADER).append('\n')
                for (entry in trimmed) append(encode(entry)).append('\n')
            }.toByteArray(Charsets.UTF_8)
            val encrypted = PendingOperationCipher.seal(
                key(Files.notExists(target.toPath(), LinkOption.NOFOLLOW_LINKS)), bytes, PURPOSE,
            )
            val staged = File.createTempFile("upload-resume-", ".tmp", parent)
            try {
                staged.outputStream().use { output ->
                    output.write(encrypted)
                    output.fd.sync()
                }
                Files.move(staged.toPath(), target.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
            } catch (error: Exception) {
                staged.delete()
                throw error
            }
        }.isSuccess
    }

    /**
     * Drops entries that cannot be resumed because they are older than the server would keep them, and
     * the oldest beyond the count limit, so the file cannot grow without bound.
     */
    private fun trim(entries: MutableList<UploadResumeEntry>): MutableList<UploadResumeEntry> {
        val cutoff = clock() - MAXIMUM_AGE_MILLIS
        entries.removeAll { it.recordedAtMillis < cutoff }
        if (entries.size > MAXIMUM_ENTRIES) {
            entries.sortBy { it.recordedAtMillis }
            while (entries.size > MAXIMUM_ENTRIES) entries.removeAt(0)
        }
        return entries
    }

    private fun encode(entry: UploadResumeEntry): String = listOf(
        entry.recordedAtMillis.toString(),
        entry.serverKey,
        entry.uploadId,
        entry.targetDirectoryPath,
        entry.fileName,
        entry.sourceUri,
        entry.sourceKey,
        entry.confirmedOffset.toString(),
        entry.totalLength.toString(),
    ).joinToString("\t") { escape(it) }

    private fun parse(line: String): UploadResumeEntry? = runCatching {
        val fields = line.split('\t')
        if (fields.size != FIELD_COUNT) return null
        val values = fields.map { unescape(it) }
        UploadResumeEntry(
            serverKey = values[1],
            uploadId = values[2],
            targetDirectoryPath = values[3],
            fileName = values[4],
            sourceUri = values[5],
            sourceKey = values[6],
            confirmedOffset = values[7].toLong(),
            totalLength = values[8].toLong(),
            recordedAtMillis = values[0].toLong(),
        ).takeIf { it.valid() }
    }.getOrNull()

    private fun UploadResumeEntry.valid() = uploadId.isNotBlank() && serverKey.isNotBlank() &&
        sourceKey.isNotBlank() && confirmedOffset in 0L..totalLength

    private fun escape(value: String): String = buildString(value.length) {
        for (char in value) {
            when (char) {
                '\\' -> append("\\\\")
                '\t' -> append("\\t")
                '\n' -> append("\\n")
                '\r' -> append("\\r")
                else -> append(char)
            }
        }
    }

    /** Deliberately lenient: an unknown escape is kept verbatim rather than throwing the record away. */
    private fun unescape(value: String): String {
        if ('\\' !in value) return value
        val result = StringBuilder(value.length)
        var index = 0
        while (index < value.length) {
            val char = value[index]
            if (char != '\\' || index == value.length - 1) {
                result.append(char)
                index++
                continue
            }
            when (val next = value[index + 1]) {
                '\\' -> result.append('\\')
                't' -> result.append('\t')
                'n' -> result.append('\n')
                'r' -> result.append('\r')
                else -> result.append('\\').append(next)
            }
            index += 2
        }
        return result.toString()
    }
}
