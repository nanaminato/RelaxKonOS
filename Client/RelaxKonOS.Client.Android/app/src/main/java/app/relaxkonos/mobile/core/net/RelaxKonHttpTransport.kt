package app.relaxkonos.mobile.core.net

import java.io.OutputStream
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal object RelaxKonHttpTransport {
    private const val CONNECT_TIMEOUT_MILLIS = 15_000
    private const val READ_TIMEOUT_MILLIS = 20_000

    /**
     * Read timeout of one chunk request.
     *
     * Deliberately not the 20 s the rest of the API uses: an 8 MiB chunk on a slow mobile link
     * legitimately takes minutes, and a timeout there would abort a transfer that is making
     * progress. A stalled chunk is instead answered by the loop's backoff, which retries after
     * asking the server where it actually is.
     */
    const val CHUNK_READ_TIMEOUT_MILLIS = 300_000
    const val BUFFER_SIZE = 81_920

    /**
     * Streams one GET body into [sink].
     *
     * A download and a thumbnail differ in the route they ask and what comes back; everything that
     * makes the transfer itself correct is the same, and it is the part that has to stay correct —
     * the destination is opened only after the server has accepted the request, so a refused or
     * unauthorized transfer writes nothing anywhere.
     */
    suspend fun streamInto(
        serverUrl: String,
        accessToken: String,
        route: String,
        query: String,
        sink: DownloadSink,
        onProgress: ((writtenBytes: Long, totalBytes: Long?) -> Unit)?,
    ): ApiResult<Long> = withContext(Dispatchers.IO) {
        var connection: HttpURLConnection? = null
        try {
            connection = openConnection(serverUrl, route + query, "GET", accessToken)
            connection.connect()
            val code = connection.responseCode
            if (code !in 200..299) {
                return@withContext readProblem(connection, code)
            }
            val total = connection.contentLengthLong.takeIf { it >= 0 }
            val written = connection.inputStream.use { input ->
                sink.open().use { output ->
                    val buffer = ByteArray(BUFFER_SIZE)
                    var copied = 0L
                    while (true) {
                        kotlinx.coroutines.currentCoroutineContext().ensureActive()
                        val count = input.read(buffer)
                        if (count < 0) break
                        kotlinx.coroutines.currentCoroutineContext().ensureActive()
                        output.write(buffer, 0, count)
                        copied += count
                        onProgress?.invoke(copied, total)
                    }
                    copied
                }
            }
            if (total != null && written != total) ApiResult.Transport("Incomplete download.")
            else ApiResult.Success(written)
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            ApiResult.Transport(error.message)
        } finally {
            connection?.disconnect()
        }
    }

    suspend fun execute(
        method: String,
        serverUrl: String,
        path: String,
        accessToken: String?,
        body: JsonBody?,
        headers: Map<String, String> = emptyMap(),
        sensitive: Boolean = false,
        readTimeoutMillis: Int = READ_TIMEOUT_MILLIS,
        expectedStatus: Int? = null,
    ): ApiResult<String> = withContext(Dispatchers.IO) {
        var connection: HttpURLConnection? = null
        try {
            connection = openConnection(serverUrl, path, method, accessToken, readTimeoutMillis)
            connection.instanceFollowRedirects = false
            if (sensitive) connection.useCaches = false
            for ((name, value) in headers) {
                connection.setRequestProperty(name, value)
            }
            if (body != null) {
                connection.doOutput = true
                connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                connection.connect()
                connection.outputStream.use { output: OutputStream -> body.writeTo(output) }
            } else {
                connection.connect()
            }
            val code = connection.responseCode
            if (code !in 200..299) {
                return@withContext readProblem(connection, code)
            }
            if (expectedStatus != null && code != expectedStatus) return@withContext ApiResult.Transport(null)
            if (sensitive && (connection.getHeaderField("Cache-Control").orEmpty().split(',').none {
                    it.trim().equals("no-store",ignoreCase = true)
                } || !connection.getHeaderField("Referrer-Policy").equals("no-referrer",ignoreCase = true)))
                return@withContext ApiResult.Transport("Missing private response headers")
            ApiResult.Success(connection.inputStream?.bufferedReader(Charsets.UTF_8)?.use { it.readText() }.orEmpty())
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            ApiResult.Transport(error.message)
        } finally {
            connection?.disconnect()
        }
    }

    fun openConnection(
        serverUrl: String,
        path: String,
        method: String,
        accessToken: String?,
        readTimeoutMillis: Int = READ_TIMEOUT_MILLIS,
    ): HttpURLConnection {
        require(path.startsWith("/") && !path.startsWith("//")) { "Expected a server-relative API path" }
        val url = URL(serverUrl.trim().trimEnd('/') + path)
        return (url.openConnection() as HttpURLConnection).apply {
            ServerCertificateTrust.configure(this)
            instanceFollowRedirects = false
            requestMethod = method
            connectTimeout = CONNECT_TIMEOUT_MILLIS
            readTimeout = readTimeoutMillis
            setRequestProperty("Accept", "application/json")
            if (accessToken != null) {
                setRequestProperty("Authorization", "Bearer $accessToken")
            }
        }
    }

    /**
     * Turns a non-2xx response into a verdict.
     *
     * The 4xx/5xx split is decided by [readsAsProblem]: a 4xx body is always a Problem, a 5xx body only
     * when the server named a RelaxKonOS problem code. Bodyless or non-JSON 4xx responses still carry
     * their HTTP verdict, including authorization middleware responses.
     */
    fun readProblem(connection: HttpURLConnection, code: Int): ApiResult<Nothing> {
        val problem = readProblemBody(connection, code)
            // Authorization middleware may answer without a ProblemDetails body. Preserve the
            // HTTP verdict so a 401 refreshes the session and a 403 is shown as a permission error.
            ?: return if (code in 400..499) ApiResult.Problem(code, "", null)
                else ApiResult.Transport("Server returned HTTP $code.")
        return ApiResult.Problem(status = code, code = problem.code, traceId = problem.traceId)
    }

    /**
     * Reads a ProblemDetails body, or `null` when the response is not a contract answer.
     *
     * Split out of [readProblem] because the chunk route needs the code *and* keeps the connection open
     * to read the authoritative `Upload-Offset` header, which a sealed [ApiResult] cannot carry.
     */
    fun readProblemBody(connection: HttpURLConnection, status: Int): ProblemBody? {
        val text = connection.errorStream?.bufferedReader(Charsets.UTF_8)?.use { it.readText() }.orEmpty()
        val json = runCatching { JSONObject(text) }.getOrNull() ?: return null
        val type = json.optNullableString("type")
        val problemCode = json.optNullableString("problemCode")
        if (!readsAsProblem(status, type, problemCode)) {
            return null
        }
        return ProblemBody(code = ProblemCodes.from(type, problemCode), traceId = json.optNullableString("traceId"))
    }

    suspend fun requestEmptyResponse(method: String, serverUrl: String, accessToken: String, route: String, body: JsonBody? = null): ApiResult<Unit> =
        when (val result = execute(method, serverUrl, route, accessToken, body)) {
            is ApiResult.Success -> if (result.value.isBlank()) ApiResult.Success(Unit) else ApiResult.Transport(null)
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    suspend fun <T> webPublishingRead(serverUrl: String, accessToken: String, route: String, parse: (String) -> T): ApiResult<T> =
        webPublishingCall("GET", serverUrl, route, accessToken, null, parse)

    suspend fun <T> webPublishingCall(
        method: String, serverUrl: String, route: String, accessToken: String, body: JsonBody?, parse: (String) -> T,
    ): ApiResult<T> = when (val result = execute(method, serverUrl, route, accessToken, body)) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed web publishing response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    suspend fun <T> deploymentMutation(
        method: String, serverUrl: String, route: String, accessToken: String, body: JsonBody, idempotencyKey: String,
        parse: (String) -> T,
    ): ApiResult<T> = when (val result = execute(method, serverUrl, route, accessToken, body, mapOf("Idempotency-Key" to idempotencyKey))) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed deployment response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    fun ApiResult<String>.asUnit(): ApiResult<Unit> = when (this) {
        is ApiResult.Success -> ApiResult.Success(Unit)
        is ApiResult.Problem -> this
        is ApiResult.Transport -> this
    }

    fun encodeUrlValue(value: String): String = URLEncoder.encode(value, "UTF-8")

    fun buildMultipartHeader(boundary: String, fileName: String, field: String = "file"): ByteArray {
        // A Content-Disposition filename is a header value, not a display string. Remove control
        // characters and delimiters so a malicious provider cannot inject a second MIME header.
        val safeName = fileName.replace(Regex("[\\r\\n\\\"\\\\]"), "_")
        return (
            "--$boundary\r\nContent-Disposition: form-data; name=\"$field\"; filename=\"$safeName\"\r\n" +
                "Content-Type: application/octet-stream\r\n\r\n"
            ).toByteArray(Charsets.UTF_8)
    }
}

/** The code and trace id of one ProblemDetails response, read while the connection is still open. */
internal class ProblemBody(val code: String, val traceId: String?)
