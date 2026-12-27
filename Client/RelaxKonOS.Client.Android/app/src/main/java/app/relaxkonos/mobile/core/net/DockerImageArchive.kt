package app.relaxkonos.mobile.core.net

import com.google.gson.stream.JsonReader
import com.google.gson.stream.JsonToken
import java.io.InputStream
import java.io.OutputStream
import java.security.MessageDigest

/** The untagged Ustar projection produced by the RelaxKonOS export endpoint. Never extracts files. */
class DockerImageArchive private constructor(private val payload: ByteArray, val imageId: String,
    val digest: String, val layerCount: Int) {
    val size get() = payload.size
    fun save(output: OutputStream) {
        // A provider must never get a mutable reference to the reviewed content.
        var start = 0
        while (start < size) {
            val end = minOf(start + 65536, size)
            output.write(payload.copyOfRange(start, end))
            start = end
        }
    }
    internal fun body() = JsonBody().string("imageId", imageId).base64("contentBase64", payload)
    override fun toString() = "DockerImageArchive(redacted)"

    companion object {
        const val MAX_BYTES = 16 * 1024 * 1024
        private const val BLOCK = 512
        fun read(stream: InputStream): DockerImageArchive = parse(readBytesBounded(stream))
        internal fun readBytesBounded(stream: InputStream): ByteArray {
            val bytes = java.io.ByteArrayOutputStream()
            val buffer = ByteArray(65536)
            while (true) {
                val read = stream.read(buffer, 0, minOf(buffer.size, MAX_BYTES - bytes.size() + 1))
                if (read < 0) break
                require(read > 0 && bytes.size() + read <= MAX_BYTES)
                bytes.write(buffer, 0, read)
            }
            return bytes.toByteArray()
        }
        internal fun decode(text: String, expected: String): DockerImageArchive {
            require(text.length <= (MAX_BYTES + 2) / 3 * 4)
            return parse(java.util.Base64.getDecoder().decode(text)).also { require(it.imageId == expected) }
        }
        private fun parse(bytes: ByteArray): DockerImageArchive {
            require(bytes.size in 1536..MAX_BYTES && bytes.size % BLOCK == 0)
            fun zeros(from: Int, until: Int) = (from until until).all { bytes[it] == 0.toByte() }
            fun hash(start: Int, size: Int): String {
                val sha = MessageDigest.getInstance("SHA-256")
                sha.update(bytes, start, size)
                return "sha256:" + sha.digest().toHexString()
            }
            val layers = mutableListOf<String>()
            var image: String? = null
            var done = false
            var pos = 0
            while (pos < bytes.size && bytes[pos].toInt() != 0) {
                require(!done)
                fun field(offset: Int, count: Int) = String(bytes, pos + offset, count, Charsets.US_ASCII).trimEnd('\u0000', ' ')
                require(field(257, 6) == "ustar" && field(156, 1) == "0" && zeros(pos + 157, pos + 257) &&
                    zeros(pos + 345, pos + BLOCK))
                val checksum = (0 until BLOCK).sumOf { if (it in 148..155) 32 else bytes[pos + it].toInt() and 255 }
                require(field(148, 8).toInt(8) == checksum)
                val name = field(0, 100)
                require(zeros(pos + name.length, pos + 100))
                val length = field(124, 12).toInt(8)
                pos += BLOCK
                require(length in 1..bytes.size - pos)
                fun json() = JsonReader(bytes.decodeToString(pos, pos + length, throwOnInvalidSequence = true).reader())
                when (name) {
                    "layer-${layers.size}.tar" -> {
                        require(image == null && layers.size < 128 && length >= 1024 && length % BLOCK == 0)
                        require(zeros(pos, pos + length) || (bytes[pos].toInt() in 32..126 &&
                            String(bytes, pos + 257, 5, Charsets.US_ASCII) == "ustar"))
                        layers.add(hash(pos, length))
                    }
                    "config.json" -> {
                        require(image == null && length <= 1024 * 1024 && layers.isNotEmpty())
                        json().use { config -> config.checkConfig(layers) }
                        image = hash(pos, length)
                    }
                    "manifest.json" -> {
                        require(image != null && length <= 65536)
                        json().use { manifest -> manifest.checkManifest(layers.size) }
                        done = true
                    }
                    else -> error("Unexpected archive entry")
                }
                val end = pos + length
                pos = (end + BLOCK - 1) / BLOCK * BLOCK
                require(zeros(end, pos))
            }
            require(done && bytes.size - pos >= 2 * BLOCK && zeros(pos, bytes.size))
            return DockerImageArchive(bytes, requireNotNull(image), hash(0, bytes.size), layers.size)
        }
        private fun JsonReader.fields(required: Set<String>, consume: (String) -> Unit) {
            val seen = mutableSetOf<String>()
            beginObject()
            while (hasNext()) {
                val key = nextName()
                require(seen.add(key) && required.none { it != key && it.equals(key, ignoreCase = true) })
                consume(key)
            }
            endObject()
            require(seen.containsAll(required))
        }
        private fun JsonReader.checkConfig(layers: List<String>) {
            fields(setOf("os", "architecture", "config", "rootfs")) { key ->
                when (key) {
                    "os" -> require(nextString() == "linux")
                    "architecture" -> require(nextString() in setOf("amd64", "arm64"))
                    "config" -> { require(peek() == JsonToken.BEGIN_OBJECT); skipValue() }
                    "rootfs" -> fields(setOf("type", "diff_ids")) {
                        when (it) {
                            "type" -> require(nextString() == "layers")
                            "diff_ids" -> {
                                beginArray()
                                layers.forEach { digest -> require(nextString() == digest) }
                                endArray()
                            }
                            else -> skipValue()
                        }
                    }
                    else -> skipValue()
                }
            }
            require(peek() == JsonToken.END_DOCUMENT)
        }
        private fun JsonReader.checkManifest(count: Int) {
            beginArray()
            fields(setOf("Config", "RepoTags", "Layers")) {
                when (it) {
                    "Config" -> require(nextString() == "config.json")
                    "RepoTags" -> { beginArray(); endArray() }
                    "Layers" -> {
                        beginArray()
                        repeat(count) { i -> require(nextString() == "layer-$i.tar") }
                        endArray()
                    }
                    else -> error("Unexpected manifest field")
                }
            }
            endArray()
            require(peek() == JsonToken.END_DOCUMENT)
        }
    }
}

data class DockerImportReview(override val operationId: String, val imageId: String,
    val archiveDigest: String, val layerCount: Int, override val revision: String, override val expiresAt: Long,
    override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = change.action == DockerResourceAction.ImportImage &&
        change.target == null && !change.force && change.value == null && change.labels.isEmpty() &&
        change.driver == null && change.container == null && change.archive?.imageId == imageId &&
        change.archive.digest == archiveDigest && change.archive.layerCount == layerCount
    override fun proposal(change: DockerResourceChange) = requireNotNull(change.archive).body()
    override fun toString() = "DockerImportReview($operationId)"
}

class DockerBuildContext private constructor(private val payload: ByteArray, val digest: String,
    val stageBases: List<String>, val fileCount: Int, val runsCommands: Boolean) {
    val size get() = payload.size
    val reference get() = "rk-build:$digest"
    internal fun body() = JsonBody().string("contextDigest", digest).base64("contentBase64", payload)
    override fun toString() = "DockerBuildContext(redacted)"
    companion object {
        fun read(stream: InputStream): DockerBuildContext {
            val bytes = DockerImageArchive.readBytesBounded(stream)
            require(bytes.size >= 1536 && bytes.size % 512 == 0)
            // The server validates and repacks every entry. Reject unrelated documents
            // before offering to disclose a context to this workspace.
            var offset = 0
            var recipe: String? = null
            var files = 0
            var entries = 0
            while (offset < bytes.size && bytes[offset] != 0.toByte()) {
                fun field(start: Int, length: Int) =
                    String(bytes, offset + start, length, Charsets.US_ASCII).trimEnd('\u0000', ' ')
                require(++entries <= 1025 && field(156, 1) in setOf("", "0", "5"))
                val size = field(124, 12).trimStart().toInt(8)
                require(size in 0..bytes.size - offset - 512)
                if (field(156, 1) != "5") files++
                if (field(345, 155).isEmpty() && field(0, 100).removePrefix("./") == "Dockerfile") {
                    require(recipe == null && size in 1..65536 && field(156, 1) != "5")
                    recipe = bytes.decodeToString(offset + 512, offset + 512 + size, throwOnInvalidSequence = true)
                }
                offset += 512 + ((size + 511) / 512) * 512
            }
            require(bytes.size - offset >= 1024 && (offset until bytes.size).all { bytes[it] == 0.toByte() })
            // Independently bind every reviewed base and the command warning to local input.
            // The server additionally validates all copy sources and rebuilds the tar.
            val stages = mutableListOf<String>()
            val aliases = mutableMapOf<String, String>()
            val separator = Regex("[ \t]+")
            var runs = false
            for (line in requireNotNull(recipe).lineSequence()) {
                val parts = line.trim().split(separator)
                when (parts.first().uppercase()) {
                    "RUN" -> runs = true
                    "FROM" -> {
                        require(stages.size < 32 && parts.size in setOf(2, 4))
                        val basis = aliases[parts[1]] ?: parts[1]
                        require(basis == "scratch" || basis.matches(Regex("sha256:[0-9a-f]{64}")))
                        if (parts.size == 4) {
                            require(parts[2].equals("as", ignoreCase = true) && parts[3] != "scratch" &&
                                parts[3].matches(Regex("[a-z][a-z0-9_-]{0,62}")) && aliases.put(parts[3], basis) == null)
                        }
                        stages.add(basis)
                    }
                }
            }
            require(stages.isNotEmpty() && files in 1..1024)
            return DockerBuildContext(bytes, MessageDigest.getInstance("SHA-256").digest(bytes).toHexString(),
                stages.toList(), files, runs)
        }
    }
}

data class DockerBuildReview(override val operationId: String, val digest: String, val reference: String,
    val stageBases: List<String>, val fileCount: Int, val runsCommands: Boolean, override val revision: String,
    override val expiresAt: Long, override val reviewId: String) : DockerChangeReview {
    override fun matches(change: DockerResourceChange) = change.action == DockerResourceAction.BuildImage &&
        change.target == null && change.value == null && !change.force && change.driver == null && change.labels.isEmpty() &&
        change.container == null && change.build?.digest == digest && change.build.reference == reference &&
        stageBases == change.build.stageBases && fileCount == change.build.fileCount && runsCommands == change.build.runsCommands
    override fun proposal(change: DockerResourceChange) = requireNotNull(change.build).body()
    override fun toString() = "DockerBuildReview($operationId)"
}
