package app.relaxkonos.mobile.core.net

import com.google.gson.stream.JsonReader
import com.google.gson.stream.JsonToken

// Structural checks only. Only the receiving Server can authenticate this file.
internal object DefinitionEnvelope {
    const val Guardian = "guardian.workload"
    const val Subscription = "mihomo.subscription"

    private fun JsonReader.fields(vararg names: String, consume: (String) -> Unit) {
        val remaining = names.toMutableSet()
        beginObject()
        while (hasNext()) {
            val field = nextName()
            require(remaining.remove(field))
            consume(field)
        }
        endObject()
        require(remaining.isEmpty())
    }

    private fun JsonReader.text(): String {
        require(peek() == JsonToken.STRING)
        return nextString()
    }

    private fun JsonReader.binary(): ByteArray {
        val encoded = text()
        require(encoded.isNotEmpty())
        return java.util.Base64.getDecoder().decode(encoded).also {
            require(java.util.Base64.getEncoder().encodeToString(it) == encoded)
        }
    }

    fun inspect(snapshot: ByteArray): Pair<String, String> {
        var domain = ""
        var bundle = ""
        JsonReader(snapshot.decodeToString(throwOnInvalidSequence = true).reader()).use { reader ->
            reader.fields("Manifest", "Nonce", "Tag", "Ciphertext") { field ->
                when (field) {
                    "Nonce" -> require(reader.binary().size == 12)
                    "Tag" -> require(reader.binary().size == 16)
                    "Ciphertext" -> require(reader.binary().isNotEmpty())
                    "Manifest" -> reader.fields("Domain", "BundleId", "HostId", "SubjectId", "CreatedAtUtc",
                        "KeyFingerprint", "PayloadDigest", "RevocationWatermark", "SchemaVersion") { name ->
                        when (name) {
                            "Domain" -> domain = reader.text()
                            "BundleId" -> bundle = InstallationRoutes.operationId(reader.text())
                            "HostId", "SubjectId" -> InstallationRoutes.operationId(reader.text())
                            "CreatedAtUtc" -> {
                                val time = java.time.OffsetDateTime.parse(reader.text())
                                require(time.offset == java.time.ZoneOffset.UTC && time.year in 1..9999 &&
                                    time.toInstant() != java.time.Instant.parse("0001-01-01T00:00:00Z"))
                            }
                            "KeyFingerprint", "PayloadDigest" -> require(reader.text().matches(Regex("[0-9A-F]{64}")))
                            "RevocationWatermark" -> require(reader.peek() == JsonToken.NUMBER && reader.nextString() == "0")
                            "SchemaVersion" -> require(reader.peek() == JsonToken.NUMBER && reader.nextString() == "1")
                        }
                    }
                }
            }
            require(reader.peek() == JsonToken.END_DOCUMENT)
        }
        return domain to bundle
    }

    fun checked(bytes: ByteArray, limit: Int, domain: String): ByteArray {
        require(bytes.size in 1..limit)
        return bytes.copyOf().also { require(inspect(it).first == domain) }
    }

    fun response(body: String, limit: Int): ByteArray {
        JsonReader(body.reader()).use { reader ->
            reader.beginObject()
            require(reader.nextName() == "data")
            val text = reader.text()
            require(text.length in 1..((limit + 2) / 3 * 4))
            reader.endObject()
            require(reader.peek() == JsonToken.END_DOCUMENT)
            val bytes = java.util.Base64.getDecoder().decode(text)
            require(java.util.Base64.getEncoder().encodeToString(bytes) == text)
            require(bytes.size in 1..limit)
            return bytes
        }
    }
}
