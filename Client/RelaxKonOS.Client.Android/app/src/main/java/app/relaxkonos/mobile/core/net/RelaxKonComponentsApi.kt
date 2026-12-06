package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.BUFFER_SIZE
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.CHUNK_READ_TIMEOUT_MILLIS
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.buildMultipartHeader
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.openConnection
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.readProblem
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingCall
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.webPublishingRead
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URLEncoder
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

interface RelaxKonComponentsGateway {
    suspend fun uploadModulePackage(serverUrl: String, accessToken: String, source: java.io.File): ApiResult<ModulePackageUpload> = ApiResult.Transport(null)
    suspend fun modulePackagePlan(serverUrl: String, accessToken: String, uploadId: String): ApiResult<ModulePackagePlan> = ApiResult.Transport(null)
    suspend fun modulePackageOperations(serverUrl: String, accessToken: String): ApiResult<List<ModulePackageOperation>> = ApiResult.Transport(null)
    suspend fun modulePackagePlanStatus(serverUrl: String, accessToken: String, id: String): ApiResult<ModulePackagePlan> = ApiResult.Transport(null)
    suspend fun applyModulePackage(serverUrl: String, accessToken: String, id: String): ApiResult<ModulePackageReceipt> = ApiResult.Transport(null)
    suspend fun moduleStore(serverUrl: String, accessToken: String, query: String, offset: Int): ApiResult<ModuleStorePage> = ApiResult.Transport(null)
    suspend fun downloadModulePackage(serverUrl: String, accessToken: String, item: ModuleStoreItem): ApiResult<ModulePackageUpload> = ApiResult.Transport(null)
    suspend fun serverModules(serverUrl: String, accessToken: String): ApiResult<List<ServerModuleFact>> =
        ApiResult.Transport("Server modules unavailable.")
    suspend fun serverModulePlan(serverUrl: String, accessToken: String, body: JsonBody): ApiResult<ServerModulePlan> = ApiResult.Transport(null)
    suspend fun applyServerModulePlan(serverUrl: String, accessToken: String, planId: String): ApiResult<ServerModuleOperation> = ApiResult.Transport(null)
    suspend fun serverModulePlanStatus(serverUrl: String, accessToken: String, planId: String): ApiResult<ServerModulePlanStatus> = ApiResult.Transport(null)
    suspend fun runtimeResources(serverUrl: String, accessToken: String): ApiResult<ManagedRuntimeResources> = ApiResult.Transport("Runtime resources unavailable.")

    suspend fun managedRuntime(serverUrl: String, accessToken: String, method: String, route: String,
        body: JsonBody? = null, key: String? = null): ApiResult<String> = ApiResult.Transport("Managed runtime unavailable.")

    suspend fun componentReleases(serverUrl: String, accessToken: String, componentId: String, rid: String): ApiResult<List<ComponentRelease>> =
        ApiResult.Transport("Component releases unavailable.")

    /** Normalized component state from the host's component lifecycle registry. */
    suspend fun componentState(serverUrl: String, accessToken: String, componentId: String): ApiResult<ComponentStateView> =
        ApiResult.Transport("Component state unavailable.")

    /** Freezes one component change; submitting the frozen target stays a separate domain call. */
    suspend fun componentPlan(serverUrl: String, accessToken: String, componentId: String,
        change: ComponentChange, body: JsonBody): ApiResult<ComponentPlanResult> =
        ApiResult.Transport("Component planning unavailable.")

    /** The host-global Nginx selection; null means no single instance is selected. */
    suspend fun currentNginx(serverUrl: String, accessToken: String): ApiResult<String?> =
        ApiResult.Transport("Nginx selection unavailable.")

    suspend fun selectCurrentNginx(serverUrl: String, accessToken: String, serverId: String): ApiResult<String?> =
        ApiResult.Transport("Nginx selection unavailable.")

    suspend fun startInstallation(serverUrl: String, accessToken: String, kind: InstallationKind,
        request: InstallationRequest, idempotencyKey: String): ApiResult<InstallationOperation>
    suspend fun installation(serverUrl: String, accessToken: String, operationId: String): ApiResult<InstallationOperation>
    suspend fun activeInstallation(serverUrl: String, accessToken: String, service: InstallationService): ApiResult<InstallationOperation?>
    suspend fun cancelInstallation(serverUrl: String, accessToken: String, operationId: String,
        idempotencyKey: String): ApiResult<InstallationOperation>
    suspend fun installationFileReference(serverUrl: String, accessToken: String, service: InstallationService,
        path: String): ApiResult<InstallationFileReference>
    suspend fun uploadInstallationPackage(serverUrl: String, accessToken: String, service: InstallationService,
        fileName: String, length: Long?, open: () -> InputStream,
        onProgress: ((Long) -> Unit)? = null): ApiResult<InstallationFileReference>
}

internal object RelaxKonComponentsApi : RelaxKonComponentsGateway {
    override suspend fun modulePackagePlan(serverUrl: String, accessToken: String, uploadId: String) =
        webPublishingCall("POST", serverUrl, ModulePackagesWire.ROOT + "/plans/auto", accessToken, JsonBody().string("uploadId", uploadId), ModulePackagesWire::plan)
    override suspend fun modulePackageOperations(serverUrl: String, accessToken: String) =
        webPublishingRead(serverUrl, accessToken, "/api/v1.0/server/module-package-operations", ModulePackagesWire::operations)
    override suspend fun modulePackagePlanStatus(serverUrl: String, accessToken: String, id: String) =
        webPublishingRead(serverUrl, accessToken, ModulePackagesWire.planRoute(id), ModulePackagesWire::plan)
    override suspend fun applyModulePackage(serverUrl: String, accessToken: String, id: String) =
        webPublishingCall("POST", serverUrl, ModulePackagesWire.planRoute(id) + "/apply", accessToken, JsonBody(), ModulePackagesWire::receipt)
    override suspend fun moduleStore(serverUrl: String, accessToken: String, query: String, offset: Int) =
        webPublishingRead(serverUrl, accessToken, ModulePackagesWire.STORE + "/search?q=" + URLEncoder.encode(query, "UTF-8") + "&offset=$offset&limit=25", ModulePackagesWire::store)
    override suspend fun downloadModulePackage(serverUrl: String, accessToken: String, item: ModuleStoreItem) =
        webPublishingCall("POST", serverUrl, ModulePackagesWire.STORE + "/download", accessToken,
            JsonBody().string("sourceId", item.sourceId).string("releaseId", item.releaseId), ModulePackagesWire::upload)
    override suspend fun uploadModulePackage(serverUrl: String, accessToken: String, source: java.io.File): ApiResult<ModulePackageUpload> = withContext(Dispatchers.IO) {
        require(source.length() in 1..(1L shl 30))
        val connection = openConnection(serverUrl, ModulePackagesWire.ROOT + "/upload", "POST", accessToken, CHUNK_READ_TIMEOUT_MILLIS)
        try {
            connection.instanceFollowRedirects = false
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "application/octet-stream")
            connection.setFixedLengthStreamingMode(source.length())
            connection.outputStream.use { output -> source.inputStream().use { input ->
                val buffer = ByteArray(65536)
                while (true) {
                    kotlinx.coroutines.currentCoroutineContext().ensureActive()
                    val count = input.read(buffer); if (count < 0) break
                    output.write(buffer, 0, count)
                }
            } }
            val code = connection.responseCode
            if (code !in 200..299) readProblem(connection, code)
            else ApiResult.Success(ModulePackagesWire.upload(connection.inputStream.bufferedReader().use { it.readText() }))
        } catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) { ApiResult.Transport(null) }
        finally { connection.disconnect() }
    }

    override suspend fun serverModules(serverUrl: String, accessToken: String): ApiResult<List<ServerModuleFact>> =
        webPublishingRead(serverUrl, accessToken, ServerModulesWire.ROOT, ServerModulesWire::facts)
    override suspend fun serverModulePlan(serverUrl: String, accessToken: String, body: JsonBody): ApiResult<ServerModulePlan> =
        webPublishingCall("POST", serverUrl, ServerModulesWire.PLANS, accessToken, body, ServerModulesWire::plan)
    override suspend fun applyServerModulePlan(serverUrl: String, accessToken: String, planId: String): ApiResult<ServerModuleOperation> =
        webPublishingCall("POST", serverUrl, ServerModulesWire.planRoute(planId) + "/apply", accessToken, JsonBody(), ServerModulesWire::operation)
    override suspend fun serverModulePlanStatus(serverUrl: String, accessToken: String, planId: String): ApiResult<ServerModulePlanStatus> =
        webPublishingRead(serverUrl, accessToken, ServerModulesWire.planRoute(planId), ServerModulesWire::status)

    override suspend fun runtimeResources(serverUrl: String, accessToken: String): ApiResult<ManagedRuntimeResources> =
        installationCall("GET", serverUrl, ManagedRuntimeRoutes.RESOURCES, accessToken, null, null, ManagedRuntimeResourceWire::snapshot)

    override suspend fun managedRuntime(serverUrl: String, accessToken: String, method: String, route: String,
        body: JsonBody?, key: String?): ApiResult<String> {
        require(route in listOf("installation", "plan", "recovery", "recovery/retry", "recovery/stop", "recovery/close").map { "${ManagedRuntimeRoutes.ROOT}/sing-box/$it" } || route == ManagedRuntimeRoutes.SOURCES || route == ManagedRuntimeRoutes.INSTALLATION ||
            route == ManagedRuntimeRoutes.PLAN || route == ManagedRuntimeRoutes.RECOVERY || route == ManagedRuntimeRoutes.RESOURCES ||
            route in listOf("retry", "stop", "close", "compensate").map { "${ManagedRuntimeRoutes.RECOVERY}/$it" } ||
            route.matches(Regex("/api/v1.0/managed-runtimes/sources/[A-Za-z0-9_.-]{1,128}/(catalog|refresh)\\?includePrerelease=(true|false)")))
        return installationCall(method, serverUrl, route, accessToken, body, key) { it }
    }

    override suspend fun componentReleases(serverUrl: String, accessToken: String, componentId: String, rid: String): ApiResult<List<ComponentRelease>> =
        webPublishingRead(serverUrl, accessToken, ComponentRoutes.state(componentId).removeSuffix("/state") + "/releases?refresh=true") {
            ComponentReleases.server(it, componentId, rid)
        }

    override suspend fun componentState(serverUrl: String, accessToken: String, componentId: String): ApiResult<ComponentStateView> =
        webPublishingRead(serverUrl, accessToken, ComponentRoutes.state(componentId)) { payload ->
            ComponentWire.stateView(payload, componentId)
        }

    override suspend fun componentPlan(serverUrl: String, accessToken: String, componentId: String,
        change: ComponentChange, body: JsonBody): ApiResult<ComponentPlanResult> =
        webPublishingCall("POST", serverUrl, ComponentRoutes.plan(componentId), accessToken, body) { payload ->
            ComponentWire.plan(payload, componentId, change)
        }

    override suspend fun currentNginx(serverUrl: String, accessToken: String): ApiResult<String?> =
        webPublishingRead(serverUrl, accessToken, WebPublishingRoutes.currentNginx(), WebPublishingWire::currentNginx)

    override suspend fun selectCurrentNginx(serverUrl: String, accessToken: String, serverId: String): ApiResult<String?> =
        webPublishingCall("PUT", serverUrl, WebPublishingRoutes.currentNginx(), accessToken,
            JsonBody().string("serverId", serverId), WebPublishingWire::currentNginx)

    override suspend fun startInstallation(serverUrl: String, accessToken: String, kind: InstallationKind,
        request: InstallationRequest, idempotencyKey: String): ApiResult<InstallationOperation> =
        installationCall("POST", serverUrl, InstallationRoutes.start(request.service, kind), accessToken,
            InstallationWire.request(request, kind), idempotencyKey, InstallationWire::operation)

    override suspend fun installation(serverUrl: String, accessToken: String, operationId: String): ApiResult<InstallationOperation> =
        installationCall("GET", serverUrl, InstallationRoutes.operation(operationId), accessToken, null, null, InstallationWire::operation)

    override suspend fun activeInstallation(serverUrl: String, accessToken: String, service: InstallationService): ApiResult<InstallationOperation?> =
        when (val result = installationCall("GET", serverUrl, InstallationRoutes.active(service), accessToken, null, null, InstallationWire::operation)) {
            is ApiResult.Problem -> if (result.status == 404 && result.code.isBlank()) ApiResult.Success(null) else result
            else -> result
        }

    override suspend fun cancelInstallation(serverUrl: String, accessToken: String, operationId: String,
        idempotencyKey: String): ApiResult<InstallationOperation> =
        installationCall("POST", serverUrl, InstallationRoutes.cancel(operationId), accessToken, null, idempotencyKey, InstallationWire::operation)

    override suspend fun installationFileReference(serverUrl: String, accessToken: String, service: InstallationService,
        path: String): ApiResult<InstallationFileReference> = installationCall("POST", serverUrl,
        InstallationRoutes.fileReference(service), accessToken, JsonBody().string("path", path), null, InstallationWire::fileReference)

    private suspend fun <T> installationCall(method: String, serverUrl: String, route: String, accessToken: String,
        body: JsonBody?, key: String?, parse: (String) -> T): ApiResult<T> = when (val result = execute(method,
        serverUrl, route, accessToken, body, key?.let { mapOf("Idempotency-Key" to it) }.orEmpty())) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed installation response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    override suspend fun uploadInstallationPackage(serverUrl: String, accessToken: String, service: InstallationService,
        fileName: String, length: Long?, open: () -> InputStream,
        onProgress: ((Long) -> Unit)?): ApiResult<InstallationFileReference> = withContext(Dispatchers.IO) {
        val maximum = 128L * 1024 * 1024
        if (length != null && (length <= 0 || length > maximum))
            return@withContext ApiResult.Problem(400, InstallationProblemCodes.FILE_REFERENCE_UNAVAILABLE, null)
        var connection: HttpURLConnection? = null
        try {
            val boundary = "RelaxKonOS-installation-${java.util.UUID.randomUUID()}"
            val header = buildMultipartHeader(boundary, fileName.substringAfterLast('/').substringAfterLast('\\'), "package")
            val footer = "\r\n--$boundary--\r\n".toByteArray(Charsets.UTF_8)
            connection = openConnection(serverUrl, InstallationRoutes.packageUpload(service), "POST", accessToken, CHUNK_READ_TIMEOUT_MILLIS)
            connection.instanceFollowRedirects = false
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "multipart/form-data; boundary=$boundary")
            if (length != null) connection.setFixedLengthStreamingMode(header.size.toLong() + length + footer.size)
            else connection.setChunkedStreamingMode(BUFFER_SIZE)
            connection.outputStream.use { output ->
                output.write(header)
                open().use { input ->
                    val buffer = ByteArray(BUFFER_SIZE)
                    var written = 0L
                    while (true) {
                        kotlinx.coroutines.currentCoroutineContext().ensureActive()
                        val count = input.read(buffer)
                        if (count < 0) break
                        written += count
                        if (written > maximum || (length != null && written > length))
                            return@withContext ApiResult.Problem(400, InstallationProblemCodes.FILE_REFERENCE_UNAVAILABLE, null)
                        output.write(buffer, 0, count)
                        onProgress?.invoke(written)
                    }
                    if (written == 0L || (length != null && written != length))
                        return@withContext ApiResult.Problem(400, InstallationProblemCodes.FILE_REFERENCE_UNAVAILABLE, null)
                }
                output.write(footer)
            }
            val code = connection.responseCode
            if (code !in 200..299) return@withContext readProblem(connection, code)
            runCatching { InstallationWire.fileReference(connection.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed installation package response.") })
        } catch (error: CancellationException) {
            throw error
        } catch (_: Exception) {
            ApiResult.Transport("Installation package transfer unavailable.")
        } finally {
            connection?.disconnect()
        }
    }
}
