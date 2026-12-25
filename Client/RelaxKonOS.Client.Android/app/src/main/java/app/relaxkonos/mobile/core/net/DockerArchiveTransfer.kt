package app.relaxkonos.mobile.core.net

import com.google.gson.stream.JsonReader
import com.google.gson.stream.JsonToken
import java.io.FilterInputStream
import java.io.InputStream
import java.net.HttpURLConnection
import kotlinx.coroutines.*

// Limit the actual decoded response, including when the server sends no Content-Length.
internal object DockerArchiveTransfer {
    private const val METADATA = 65536
    private const val EXPORT = 32 * 1024 * 1024
    private class Limited(source: InputStream, var remaining: Int) : FilterInputStream(source) {
        override fun read(): Int = super.read().also { if (it >= 0) require(--remaining >= 0) }
        override fun read(b: ByteArray, off: Int, len: Int): Int =
            super.read(b, off, minOf(len, remaining + 1)).also {
                if (it > 0) { remaining -= it; require(remaining >= 0) }
            }
    }

    suspend fun <T> upload(url: String, token: String, path: String, body: JsonBody, decode: (String) -> T) =
        transfer(url, token, path, body) { decode(it.bufferedReader().readText()) }

    suspend fun export(url: String, token: String, id: String): ApiResult<DockerImageArchive> {
        require(id.matches(Regex("sha256:[a-f0-9]{64}")))
        return transfer(url, token, DockerResourceRoutes.EXPORT + id, null) { source ->
            JsonReader(source.bufferedReader()).use { reader ->
                var matched = false
                var archive: DockerImageArchive? = null
                reader.beginObject()
                while (reader.hasNext()) {
                    when (reader.nextName()) {
                        "imageId" -> { require(!matched && reader.nextString() == id); matched = true }
                        "contentBase64" -> {
                            require(archive == null && reader.peek() == JsonToken.STRING)
                            archive = DockerImageArchive.decode(reader.nextString(), id)
                        }
                        else -> error("Unexpected export field")
                    }
                }
                reader.endObject()
                require(matched && reader.peek() == JsonToken.END_DOCUMENT)
                requireNotNull(archive)
            }
        }
    }

    private suspend fun <T> transfer(url: String, token: String, path: String, body: JsonBody?,
        decode: (InputStream) -> T): ApiResult<T> = withContext(Dispatchers.IO) {
        var connection: HttpURLConnection? = null
        try {
            val http = RelaxKonHttpTransport.openConnection(url, path, if (body == null) "GET" else "POST",
                token, RelaxKonHttpTransport.CHUNK_READ_TIMEOUT_MILLIS)
            connection = http
            http.useCaches = false
            if (body != null) {
                http.doOutput = true
                http.setChunkedStreamingMode(65536)
                http.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                ensureActive()
                http.outputStream.buffered(65536).use(body::writeTo)
            }
            val code = http.responseCode
            if (code !in 200..299) {
                if (code in 400..499 || code == 503) return@withContext ApiResult.Problem(code,
                    when (code) {
                        401 -> ProblemCodes.UNAUTHORIZED
                        403 -> "docker.access_denied"
                        409 -> "docker.resources.facts_changed"
                        else -> "docker.operation_unavailable"
                    }, null)
                return@withContext ApiResult.Transport(null)
            }
            ensureActive()
            ApiResult.Success(http.inputStream.use { decode(Limited(it, if (body == null) EXPORT else METADATA)) })
        } catch (error: CancellationException) {
            throw error
        } catch (_: Exception) {
            ApiResult.Transport(null)
        } finally {
            connection?.disconnect()
        }
    }
}
