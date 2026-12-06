package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.BUFFER_SIZE
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.CHUNK_READ_TIMEOUT_MILLIS
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.asUnit
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.buildMultipartHeader
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.encodeUrlValue
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.openConnection
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.readProblem
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.readProblemBody
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.streamInto
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.HttpURLConnection
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject

interface RelaxKonFilesGateway {
    suspend fun textFile(serverUrl: String, accessToken: String, path: String): ApiResult<RemoteTextFile> = ApiResult.Transport("Text editing unavailable.")
    suspend fun saveTextFile(serverUrl: String, accessToken: String, file: RemoteTextFile, content: String): ApiResult<RemoteTextFile> = ApiResult.Transport("Text editing unavailable.")
    suspend fun createTextFile(serverUrl: String, accessToken: String, path: String, content: String, encoding: String, bom: Boolean): ApiResult<RemoteTextFile> = ApiResult.Transport("Text editing unavailable.")

    /** One-shot file elevation request through the file-specific entry point. */
    suspend fun requestFileElevation(
        serverUrl: String,
        accessToken: String,
        path: String,
        capability: String?,
        password: CharArray?,
        relatedPaths: List<String>,
        includeDescendants: Boolean,
        administratorUsername: String?,
    ): ApiResult<FileElevationGrant>

    suspend fun listDirectory(serverUrl: String, accessToken: String, path: String): ApiResult<DirectoryListing>

    suspend fun fileProperties(serverUrl: String, accessToken: String, path: String): ApiResult<RemoteFileProperties>

    suspend fun setFilePermissions(serverUrl: String, accessToken: String, path: String, unixMode: Int, recursive: Boolean): ApiResult<RemoteFileProperties>

    suspend fun createDirectory(serverUrl: String, accessToken: String, path: String): ApiResult<Unit>

    suspend fun delete(serverUrl: String, accessToken: String, path: String): ApiResult<Unit>

    suspend fun rename(serverUrl: String, accessToken: String, sourcePath: String, newName: String): ApiResult<Unit>

    suspend fun move(serverUrl: String, accessToken: String, sourcePath: String, destinationPath: String): ApiResult<Unit>

    suspend fun copy(serverUrl: String, accessToken: String, sourcePath: String, destinationPath: String): ApiResult<Unit>

    /** Uploads one SAF-owned stream. [onProgress] receives bytes accepted by the request body. */
    suspend fun upload(
        serverUrl: String,
        accessToken: String,
        targetDirectoryPath: String,
        fileName: String,
        source: InputStream,
        contentLength: Long?,
        onProgress: ((Long) -> Unit)? = null,
    ): ApiResult<Unit>

    /**
     * Opens a resumable session for one file of [length] bytes.
     *
     * [idempotencyKey] is not optional: creating a session is the one step that allocates a staging
     * file on the server, so a retry after a lost response must return the same session rather than
     * leak a second one. The server rejects a request that arrives without one.
     *
     * A protected destination answers `elevation-required` here and only here, which is what keeps the
     * authorization dialog from appearing in the middle of a transfer.
     */
    suspend fun createUploadSession(
        serverUrl: String,
        accessToken: String,
        targetDirectoryPath: String,
        fileName: String,
        length: Long,
        lastModifiedMillis: Long?,
        idempotencyKey: String,
    ): ApiResult<UploadSession>

    /** Reads the authoritative offset of [uploadId]. The only way to resolve any doubt about what arrived. */
    suspend fun uploadSession(serverUrl: String, accessToken: String, uploadId: String): ApiResult<UploadSession>

    /**
     * Sends exactly [chunkLength] bytes read from [source] as the chunk at [offset].
     *
     * [onInFlight] reports bytes handed to the socket, which the caller turns into a progress estimate.
     * The chunk is streamed: nothing here holds a whole chunk in memory on the transport's behalf.
     */
    suspend fun sendUploadChunk(
        serverUrl: String,
        accessToken: String,
        uploadId: String,
        offset: Long,
        chunkLength: Long,
        source: InputStream,
        onInFlight: ((Long) -> Unit)? = null,
    ): UploadChunkResult

    /**
     * Publishes a fully received session as the destination file. The only step that creates or
     * replaces anything the user can see: a session that was never committed leaves no trace.
     */
    suspend fun commitUpload(
        serverUrl: String,
        accessToken: String,
        uploadId: String,
        contentHash: String? = null,
    ): ApiResult<Unit>

    /** Abandons a session. Always reported as success when the session is already gone. */
    suspend fun abortUpload(serverUrl: String, accessToken: String, uploadId: String): ApiResult<Unit>

    /** Streams a remote file into [sink]. [onProgress] receives written bytes and total bytes when known. */
    suspend fun download(
        serverUrl: String,
        accessToken: String,
        path: String,
        sink: DownloadSink,
        onProgress: ((writtenBytes: Long, totalBytes: Long?) -> Unit)? = null,
    ): ApiResult<Long>

    /**
     * Fetches the server's small rendering of [path]: an image whose longest edge is at most
     * [maxEdge] pixels, returned as the encoded bytes.
     *
     * Bytes rather than a download destination, because there is only ever one destination for a
     * thumbnail — memory, for as long as it takes to decode it. It exists so that a picture can be
     * shown before a whole photograph has been transferred.
     *
     * A file the server cannot draw answers with the `thumbnail-unsupported` problem, which is a
     * normal answer rather than a failure: there is no thumbnail, and the caller fetches the file.
     */
    suspend fun thumbnail(
        serverUrl: String,
        accessToken: String,
        path: String,
        maxEdge: Int,
    ): ApiResult<ByteArray>
}

internal object RelaxKonFilesApi : RelaxKonFilesGateway {
    override suspend fun textFile(serverUrl: String, accessToken: String, path: String): ApiResult<RemoteTextFile> =
        textFileCall("GET", serverUrl, TextEditorRoutes.file(path), accessToken, null, TextEditorWire::file)

    override suspend fun saveTextFile(serverUrl: String, accessToken: String, file: RemoteTextFile, content: String): ApiResult<RemoteTextFile> =
        textFileCall("PUT", serverUrl, TextEditorRoutes.file(file.path), accessToken,
            JsonBody().string("content", content).string("expectedVersion", file.version)
                .string("encoding", file.encoding).bool("bom", file.bom), TextEditorWire::file)

    override suspend fun createTextFile(serverUrl: String, accessToken: String, path: String, content: String, encoding: String, bom: Boolean): ApiResult<RemoteTextFile> =
        textFileCall("POST", serverUrl, TextEditorRoutes.file(path), accessToken,
            JsonBody().string("content", content).string("encoding", encoding).bool("bom", bom), TextEditorWire::file)

    private suspend fun <T> textFileCall(method: String, serverUrl: String, route: String, accessToken: String,
        body: JsonBody?, parse: (String) -> T): ApiResult<T> = when (val result = execute(method, serverUrl, route, accessToken, body)) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed text file response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    /**
     * One-shot file elevation request. Mutating operations grant their directory scope through
     * `includeDescendants` because the target itself may not be readable yet.
     */
    override suspend fun requestFileElevation(
        serverUrl: String,
        accessToken: String,
        path: String,
        capability: String?,
        password: CharArray?,
        relatedPaths: List<String>,
        includeDescendants: Boolean,
        administratorUsername: String?,
    ): ApiResult<FileElevationGrant> {
        val body = JsonBody()
            .string("path", path)
            .string("capability", capability)
            .nullableSecret("password", password)
            .string("administratorUsername", administratorUsername)
            .bool("includeDescendants", includeDescendants)
        if (relatedPaths.isNotEmpty()) {
            body.raw("relatedPaths", jsonStringArray(relatedPaths))
        }
        return when (val parsed = execute("POST", serverUrl, FileRoutes.ELEVATION, accessToken, body)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> runCatching {
                val json = JSONObject(parsed.value)
                FileElevationGrant(
                    requiresElevation = json.optBoolean("requiresElevation"),
                    elevated = json.optBoolean("elevated"),
                    expiresAtMillis = IsoInstant.toEpochMillis(json.optString("expiresAt")),
                )
            }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed file elevation response.") })
        }
    }

    override suspend fun listDirectory(serverUrl: String, accessToken: String, path: String): ApiResult<DirectoryListing> {
        val query = "?path=" + encodeUrlValue(path)
        return when (val parsed = execute("GET", serverUrl, FileRoutes.LIST + query, accessToken, null)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> runCatching {
                val json = JSONObject(parsed.value)
                val entries = mutableListOf<RemoteEntry>()
                val directories = json.optJSONArray("directories")
                for (index in 0 until (directories?.length() ?: 0)) {
                    val item = directories!!.getJSONObject(index)
                    entries += RemoteEntry(
                        path = item.getString("path"),
                        name = item.getString("name"),
                        isDirectory = true,
                        sizeBytes = item.optNullableLong("size"),
                        modifiedAtMillis = IsoInstant.toEpochMillis(item.optString("modified")),
                        mimeType = null,
                        isHidden = item.getBoolean("isHidden"),
                        isSystem = item.getBoolean("isSystem"),
                        isDrive = item.getString("type") == "drive",
                    )
                }
                val files = json.optJSONArray("files")
                for (index in 0 until (files?.length() ?: 0)) {
                    val item = files!!.getJSONObject(index)
                    entries += RemoteEntry(
                        path = item.getString("path"),
                        name = item.getString("name"),
                        isDirectory = false,
                        sizeBytes = item.optNullableLong("size"),
                        modifiedAtMillis = IsoInstant.toEpochMillis(item.optString("modified")),
                        mimeType = item.optNullableString("mimeType"),
                        isHidden = item.getBoolean("isHidden"),
                        isSystem = item.getBoolean("isSystem"),
                    )
                }
                DirectoryListing(
                    path = json.optString("path", path),
                    name = json.optString("name"),
                    entries = entries.sortedWith(
                        compareByDescending<RemoteEntry> { it.isDirectory }.thenBy { it.name.lowercase() },
                    ),
                )
            }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed directory listing.") })
        }
    }

    override suspend fun fileProperties(serverUrl: String, accessToken: String, path: String): ApiResult<RemoteFileProperties> {
        val query = "?path=" + encodeUrlValue(path)
        return when (val parsed = execute("GET", serverUrl, FileRoutes.PROPERTIES + query, accessToken, null)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> parseFileProperties(parsed.value)
        }
    }

    override suspend fun setFilePermissions(serverUrl: String, accessToken: String, path: String, unixMode: Int, recursive: Boolean): ApiResult<RemoteFileProperties> =
        when (val result = execute("PUT", serverUrl, FileRoutes.PERMISSIONS, accessToken,
            JsonBody().string("path", path).int("unixMode", unixMode).bool("recursive", recursive))) {
            is ApiResult.Success -> parseFileProperties(result.value)
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    private fun parseFileProperties(raw: String): ApiResult<RemoteFileProperties> = runCatching {
        val json = JSONObject(raw)
        require(json.has("unixMode"))
        require(json.getString("type") in setOf("file", "directory", "drive"))
        RemoteFileProperties(
            path = json.getString("path"), name = json.getString("name"),
            isDirectory = json.getString("type") != "file",
            sizeBytes = json.optNullableLong("size"),
            createdMillis = IsoInstant.toEpochMillis(json.optString("created")),
            modifiedMillis = IsoInstant.toEpochMillis(json.optString("modified")),
            permissions = json.getString("permissions"),
            unixMode = if (json.isNull("unixMode")) null else json.getInt("unixMode").also { require(it in 0..0xfff) },
            accessedMillis = IsoInstant.toEpochMillis(json.optString("accessed")),
            attributes = json.getString("attributes"),
        )
    }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed file properties.") })

    override suspend fun createDirectory(serverUrl: String, accessToken: String, path: String): ApiResult<Unit> =
        execute("POST", serverUrl, FileRoutes.DIRECTORY + "?path=" + encodeUrlValue(path), accessToken, null).asUnit()

    override suspend fun delete(serverUrl: String, accessToken: String, path: String): ApiResult<Unit> =
        execute("DELETE", serverUrl, FileRoutes.DELETE + "?path=" + encodeUrlValue(path), accessToken, null).asUnit()

    override suspend fun rename(serverUrl: String, accessToken: String, sourcePath: String, newName: String): ApiResult<Unit> {
        val body = JsonBody().string("sourcePath", sourcePath).string("newName", newName)
        return execute("POST", serverUrl, FileRoutes.RENAME, accessToken, body).asUnit()
    }

    override suspend fun move(serverUrl: String, accessToken: String, sourcePath: String, destinationPath: String): ApiResult<Unit> {
        val body = JsonBody().string("sourcePath", sourcePath).string("destinationPath", destinationPath).bool("overwrite", false)
        return execute("POST", serverUrl, FileRoutes.MOVE, accessToken, body).asUnit()
    }

    override suspend fun copy(serverUrl: String, accessToken: String, sourcePath: String, destinationPath: String): ApiResult<Unit> {
        val body = JsonBody().string("sourcePath", sourcePath).string("destinationPath", destinationPath).bool("overwrite", false)
        return execute("POST", serverUrl, FileRoutes.COPY, accessToken, body).asUnit()
    }

    override suspend fun upload(
        serverUrl: String,
        accessToken: String,
        targetDirectoryPath: String,
        fileName: String,
        source: InputStream,
        contentLength: Long?,
        onProgress: ((Long) -> Unit)?,
    ): ApiResult<Unit> = withContext(Dispatchers.IO) {
        var connection: HttpURLConnection? = null
        try {
            val boundary = "RelaxKonOS-${System.currentTimeMillis()}"
            val header = buildMultipartHeader(boundary, fileName)
            val footer = "\r\n--$boundary--\r\n".toByteArray(Charsets.UTF_8)
            connection = openConnection(serverUrl, FileRoutes.UPLOAD + "?path=" + encodeUrlValue(targetDirectoryPath), "POST", accessToken)
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "multipart/form-data; boundary=$boundary")
            if (contentLength != null && contentLength >= 0) {
                val total = header.size.toLong() + contentLength + footer.size
                if (total <= Int.MAX_VALUE) connection.setFixedLengthStreamingMode(total.toInt()) else connection.setFixedLengthStreamingMode(total)
            } else {
                connection.setChunkedStreamingMode(BUFFER_SIZE)
            }
            connection.outputStream.use { output ->
                output.write(header)
                source.use { input ->
                    val buffer = ByteArray(BUFFER_SIZE)
                    var written = 0L
                    while (true) {
                        val count = input.read(buffer)
                        if (count < 0) break
                        output.write(buffer, 0, count)
                        written += count
                        onProgress?.invoke(written)
                    }
                }
                output.write(footer)
            }
            val code = connection.responseCode
            if (code !in 200..299) return@withContext readProblem(connection, code)
            ApiResult.Success(Unit)
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            ApiResult.Transport(error.message)
        } finally {
            connection?.disconnect()
        }
    }

    override suspend fun createUploadSession(
        serverUrl: String,
        accessToken: String,
        targetDirectoryPath: String,
        fileName: String,
        length: Long,
        lastModifiedMillis: Long?,
        idempotencyKey: String,
    ): ApiResult<UploadSession> {
        val body = JsonBody()
            .string("targetDirectoryPath", targetDirectoryPath)
            .string("fileName", fileName)
            .raw("length", length.toString())
            .raw("lastModifiedUtc", lastModifiedMillis?.let { "\"${IsoInstant.fromEpochMillis(it)}\"" } ?: "null")
        return when (val parsed = execute(
            "POST",
            serverUrl,
            FileRoutes.UPLOADS,
            accessToken,
            body,
            headers = mapOf(UploadProtocol.IDEMPOTENCY_KEY_HEADER to idempotencyKey),
        )) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> parseUploadSession(parsed.value)
        }
    }

    override suspend fun uploadSession(
        serverUrl: String,
        accessToken: String,
        uploadId: String,
    ): ApiResult<UploadSession> =
        when (val parsed = execute("GET", serverUrl, FileRoutes.upload(uploadId), accessToken, null)) {
            is ApiResult.Problem -> parsed
            is ApiResult.Transport -> parsed
            is ApiResult.Success -> parseUploadSession(parsed.value)
        }

    override suspend fun sendUploadChunk(
        serverUrl: String,
        accessToken: String,
        uploadId: String,
        offset: Long,
        chunkLength: Long,
        source: InputStream,
        onInFlight: ((Long) -> Unit)?,
    ): UploadChunkResult = withContext(Dispatchers.IO) {
        var connection: HttpURLConnection? = null
        try {
            // One chunk, one connection. A pooled keep-alive socket that survived a network change is
            // exactly the thing that must not be reused here, so the request never depends on one.
            connection = openConnection(
                serverUrl,
                FileRoutes.upload(uploadId),
                "PATCH",
                accessToken,
                readTimeoutMillis = CHUNK_READ_TIMEOUT_MILLIS,
            )
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "application/octet-stream")
            connection.setRequestProperty(UploadProtocol.OFFSET_HEADER, offset.toString())
            // Declaring the length is what gives the server a Content-Length to hold the chunk to; a
            // chunk is far below 2 GiB, so the long overload's ceiling is never reached.
            connection.setFixedLengthStreamingMode(chunkLength)
            connection.outputStream.use { output ->
                val buffer = ByteArray(BUFFER_SIZE)
                var written = 0L
                while (written < chunkLength) {
                    val count = source.read(buffer, 0, minOf(buffer.size.toLong(), chunkLength - written).toInt())
                    if (count < 0) break
                    output.write(buffer, 0, count)
                    written += count
                    onInFlight?.invoke(written)
                }
                if (written < chunkLength) {
                    // The source stopped early: the document changed under us. Sending the remainder of
                    // a file that no longer exists would publish a mixture of two versions.
                    throw TruncatedSourceException(written)
                }
            }
            val code = connection.responseCode
            val authoritative = connection.getHeaderField(UploadProtocol.OFFSET_HEADER)?.trim()?.toLongOrNull()
            if (code in 200..299) {
                // The server always names the offset on 204. The declared end is the same number and is
                // only used when something between us dropped the header, never in preference to it.
                return@withContext UploadChunkResult.Confirmed(authoritative ?: (offset + chunkLength))
            }
            val problem = readProblemBody(connection, code)
                ?: return@withContext UploadChunkResult.Unreachable("Server returned HTTP $code.")
            UploadChunkResult.Refused(code, problem.code, authoritative)
        } catch (error: CancellationException) {
            throw error
        } catch (error: TruncatedSourceException) {
            UploadChunkResult.SourceShort(error.deliveredBytes)
        } catch (error: Exception) {
            UploadChunkResult.Unreachable(error.message)
        } finally {
            connection?.disconnect()
        }
    }

    override suspend fun commitUpload(
        serverUrl: String,
        accessToken: String,
        uploadId: String,
        contentHash: String?,
    ): ApiResult<Unit> {
        val body = JsonBody().string("contentHash", contentHash)
        return execute("POST", serverUrl, FileRoutes.uploadCommit(uploadId), accessToken, body).asUnit()
    }

    override suspend fun abortUpload(serverUrl: String, accessToken: String, uploadId: String): ApiResult<Unit> =
        execute("DELETE", serverUrl, FileRoutes.upload(uploadId), accessToken, null).asUnit()

    /** Streams a remote file into [sink]. Used by the download action. */
    override suspend fun download(
        serverUrl: String,
        accessToken: String,
        path: String,
        sink: DownloadSink,
        onProgress: ((writtenBytes: Long, totalBytes: Long?) -> Unit)?,
    ): ApiResult<Long> = streamInto(
        serverUrl = serverUrl,
        accessToken = accessToken,
        route = FileRoutes.DOWNLOAD,
        query = "?path=" + encodeUrlValue(path),
        sink = sink,
        onProgress = onProgress,
    )

    override suspend fun thumbnail(
        serverUrl: String,
        accessToken: String,
        path: String,
        maxEdge: Int,
    ): ApiResult<ByteArray> {
        val buffer = ByteArrayOutputStream()
        val result = streamInto(
            serverUrl = serverUrl,
            accessToken = accessToken,
            route = FileRoutes.THUMBNAIL,
            // `maxEdge` is a plain count, so it needs no encoding; the path does.
            query = "?path=" + encodeUrlValue(path) + "&maxEdge=" + maxEdge,
            sink = { buffer },
            onProgress = null,
        )
        // The buffer is the answer, so the byte count the transfer reported is discarded and the
        // bytes themselves are returned. A thumbnail is small by construction; that is what makes
        // holding one in memory reasonable at all.
        return when (result) {
            is ApiResult.Success -> ApiResult.Success(buffer.toByteArray())
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
}
