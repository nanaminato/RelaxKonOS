package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.BUFFER_SIZE
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.buildMultipartHeader
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.deploymentMutation
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.encodeUrlValue
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.openConnection
import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.readProblem
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URLEncoder
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject

interface RelaxKonDeploymentsGateway {
    suspend fun reviewCatalogUninstall(serverUrl: String, accessToken: String, id: String): ApiResult<CatalogRemovalReview>
    suspend fun authorizeCatalogUninstall(serverUrl: String, accessToken: String, review: CatalogRemovalReview): ApiResult<CatalogUninstallGrant>
    suspend fun revokeCatalogUninstall(serverUrl: String, accessToken: String, authorizationId: String): ApiResult<Unit>
    suspend fun retainedVolumes(serverUrl: String, accessToken: String): ApiResult<List<RetainedVolume>>
    suspend fun reviewVolume(serverUrl: String, accessToken: String, row: RetainedVolume): ApiResult<VolumeReview>
    suspend fun applyVolume(serverUrl: String, accessToken: String, review: VolumeReview): ApiResult<VolumeReceipt>
    suspend fun volumeReceipt(serverUrl: String, accessToken: String, review: VolumeReview): ApiResult<VolumeReceipt>
    suspend fun reviewCatalogRemoval(serverUrl: String, accessToken: String, id: String): ApiResult<CatalogRemovalReview>
    suspend fun applyCatalogRemoval(serverUrl: String, accessToken: String, review: CatalogRemovalReview): ApiResult<CatalogRemovalReceipt>
    suspend fun catalogRemovalReceipt(serverUrl: String, accessToken: String, id: String, planId: String): ApiResult<CatalogRemovalReceipt>
    suspend fun reviewBackupUninstall(serverUrl: String, accessToken: String, application: String, id: String): ApiResult<BackupRemovalReview>
    suspend fun authorizeBackupUninstall(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupUninstallGrant>
    suspend fun revokeBackupUninstall(serverUrl: String, accessToken: String, authorizationId: String): ApiResult<Unit>
    suspend fun reviewBackupRemoval(serverUrl: String, accessToken: String, application: String, id: String): ApiResult<BackupRemovalReview>
    suspend fun applyBackupRemoval(serverUrl: String, accessToken: String, review: BackupRemovalReview): ApiResult<BackupRemovalReceipt>
    suspend fun backupRemovalReceipt(serverUrl: String, accessToken: String, application: String, id: String, planId: String): ApiResult<BackupRemovalReceipt>
    suspend fun exportDeploymentDescriptor(serverUrl: String, accessToken: String, id: String): ApiResult<DeploymentDescriptor>
    suspend fun restoreDeploymentDescriptor(serverUrl: String, accessToken: String, file: DeploymentDescriptor): ApiResult<DeploymentApplication>
    suspend fun createDefinitionBackup(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest> = ApiResult.Transport("Backup recovery unavailable.")
    suspend fun definitionBackupRequest(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest?> = ApiResult.Transport("Backup recovery unavailable.")
    suspend fun backupManifests(serverUrl: String, accessToken: String, applicationId: String): ApiResult<List<BackupManifest>> = ApiResult.Transport("Backup recovery unavailable.")
    suspend fun backupManifest(serverUrl: String, accessToken: String, backupId: String): ApiResult<BackupManifest> = ApiResult.Transport("Backup recovery unavailable.")
    suspend fun backupPreflight(serverUrl: String, accessToken: String, backupId: String): ApiResult<BackupPreflight> = ApiResult.Transport("Backup recovery unavailable.")

    suspend fun deploymentApplications(serverUrl: String, accessToken: String): ApiResult<List<DeploymentApplication>>
    suspend fun deploymentSnapshot(serverUrl: String, accessToken: String, applicationId: String): ApiResult<DeploymentSnapshot>
    suspend fun updateDeploymentDefinition(serverUrl: String, accessToken: String, applicationId: String, definition: DeploymentDefinitionUpdate, idempotencyKey: String): ApiResult<DeploymentApplication>
    suspend fun deploymentRuntime(serverUrl: String, accessToken: String): ApiResult<DeploymentRuntime>

    suspend fun deploymentTemplates(serverUrl: String, accessToken: String): ApiResult<List<DeploymentTemplate>> =
        ApiResult.Transport("Application deployment templates are unavailable.")

    suspend fun applicationCatalog(serverUrl: String, accessToken: String): ApiResult<List<CatalogTemplate>> =
        ApiResult.Transport("Application catalogue is unavailable.")

    suspend fun previewCatalogUpdate(serverUrl: String, accessToken: String, applicationId: String, templateVersion: String): ApiResult<CatalogApplicationUpdatePreview> =
        ApiResult.Transport("Template update preview is unavailable.")
    suspend fun updateCatalogApplication(serverUrl: String, accessToken: String, preview: CatalogApplicationUpdatePreview,
        idempotencyKey: String): ApiResult<DeploymentOperation> = ApiResult.Transport("Template update submission is unavailable.")

    suspend fun previewCatalogTopology(serverUrl: String, accessToken: String, template: CatalogTemplate, hostPort: Int): ApiResult<CatalogTopology> =
        ApiResult.Transport(null)
    suspend fun reinstallCatalogApplication(serverUrl: String, accessToken: String, applicationId: String, revisionId: String,
        expectedUpdatedAt: String, idempotencyKey: String): ApiResult<DeploymentOperation> = ApiResult.Transport(null)

    suspend fun installCatalogApplication(serverUrl: String, accessToken: String, template: CatalogTemplate, name: String, hostPort: Int,
        fields: List<CatalogFieldValue>, idempotencyKey: String): ApiResult<DeploymentOperation> =
        ApiResult.Transport("Application catalogue install is unavailable.")

    /** Streams one selected archive directly into deployment-owned staging; callers must not buffer it. */
    suspend fun uploadDeploymentArchive(
        serverUrl: String,
        accessToken: String,
        fileName: String,
        contentLength: Long?,
        open: () -> InputStream,
    ): ApiResult<DeploymentArchive> = ApiResult.Transport("Application deployment archive upload is unavailable.")

    /** Stages an archive already readable by the authenticated server user. */
    suspend fun stageServerDeploymentArchive(
        serverUrl: String,
        accessToken: String,
        path: String,
    ): ApiResult<DeploymentArchive> = ApiResult.Transport("Server deployment archive selection is unavailable.")

    /** Creates an image deployment definition; publishing it is the separate call below. */
    suspend fun createImageDeployment(
        serverUrl: String,
        accessToken: String,
        definition: ImageDeploymentDefinition,
        idempotencyKey: String,
    ): ApiResult<DeploymentApplication> = ApiResult.Transport("Image deployment creation is unavailable.")

    suspend fun deploymentImageTags(serverUrl: String, accessToken: String, repository: String): ApiResult<DeploymentImageTags> =
        ApiResult.Transport("Image tag lookup is unavailable.")

    suspend fun deploymentOperationDiagnostics(serverUrl: String, accessToken: String, operationId: String): ApiResult<DeploymentOperationDiagnostics> =
        ApiResult.Transport("Deployment operation diagnostics are unavailable.")
    suspend fun deploymentOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<DeploymentOperation> =
        ApiResult.Transport("Deployment operation is unavailable.")

    suspend fun createArchiveDeployment(
        serverUrl: String,
        accessToken: String,
        definition: ArchiveDeploymentDefinition,
        idempotencyKey: String,
    ): ApiResult<DeploymentApplication> = ApiResult.Transport("Archive deployment creation is unavailable.")

    suspend fun deployArchive(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        archiveReferenceId: String,
        definition: ArchiveDeploymentDefinition,
        expectedUpdatedAt: String,
        idempotencyKey: String,
    ): ApiResult<DeploymentOperation> = ApiResult.Transport("Archive deployment is unavailable.")

    suspend fun deployRevision(serverUrl: String, accessToken: String, applicationId: String,
        source: DeploymentRevisionSource, expectedUpdatedAt: String, idempotencyKey: String): ApiResult<DeploymentOperation> =
        ApiResult.Transport("Deployment revision submission is unavailable.")

    /** Queues a confirmed switch back to an immutable, server-known revision. */
    suspend fun rollbackDeployment(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        revisionId: String,
        expectedUpdatedAt: String, idempotencyKey: String,
    ): ApiResult<DeploymentOperation> = ApiResult.Transport("Application rollback is unavailable.")

    /** Removes the application while explicitly retaining managed volumes. */
    suspend fun deleteDeployment(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        expectedUpdatedAt: String,
        idempotencyKey: String,
    ): ApiResult<DeploymentOperation> = ApiResult.Transport("Application removal is unavailable.")

    suspend fun deploymentLifecycle(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        action: DeploymentLifecycleAction,
        expectedUpdatedAt: String,
        idempotencyKey: String,
    ): ApiResult<DeploymentOperation> = ApiResult.Transport("Application lifecycle actions are unavailable.")

    suspend fun deploymentLogs(serverUrl: String, accessToken: String, applicationId: String, tail: Int = 200): ApiResult<DeploymentLog> =
        ApiResult.Transport("Application logs are unavailable.")

    suspend fun cancelDeploymentOperation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<DeploymentOperation> =
        ApiResult.Transport("Deployment cancellation is unavailable.")
}

internal object RelaxKonDeploymentsApi : RelaxKonDeploymentsGateway {
    override suspend fun exportDeploymentDescriptor(serverUrl: String, accessToken: String, id: String) =
        backupCall("POST", serverUrl, BackupRecoveryRoutes.exportDescriptor(id), accessToken, { DeploymentDescriptor.response(it, id) })
    override suspend fun restoreDeploymentDescriptor(serverUrl: String, accessToken: String, file: DeploymentDescriptor) =
        deploymentMutation("POST", serverUrl, BackupRecoveryRoutes.restoreDescriptor(file.applicationId),
            accessToken, file.body(), file.key) { response ->
            ApplicationDeploymentWire.createdApplication(response).also { require(it.id == file.applicationId) }
        }
    override suspend fun createDefinitionBackup(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest> =
        backupMutation(serverUrl, BackupRecoveryRoutes.definitionBackup(applicationId), accessToken, idempotencyKey, BackupRecoveryWire::manifest)
    override suspend fun definitionBackupRequest(serverUrl: String, accessToken: String, applicationId: String, idempotencyKey: String): ApiResult<BackupManifest?> =
        when (val result = execute("GET", serverUrl, BackupRecoveryRoutes.definitionBackupRequest(applicationId), accessToken, null,
            mapOf("Idempotency-Key" to idempotencyKey))) {
            is ApiResult.Success -> runCatching { BackupRecoveryWire.manifest(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed backup recovery response.") })
            is ApiResult.Problem -> if (result.status == 404) ApiResult.Success(null) else result
            is ApiResult.Transport -> result
        }
    override suspend fun backupManifests(serverUrl: String, accessToken: String, applicationId: String): ApiResult<List<BackupManifest>> = backupCall("GET", serverUrl, BackupRecoveryRoutes.backups(applicationId), accessToken, BackupRecoveryWire::manifests)
    override suspend fun backupManifest(serverUrl: String, accessToken: String, backupId: String): ApiResult<BackupManifest> = backupCall("GET", serverUrl, BackupRecoveryRoutes.backup(backupId), accessToken, BackupRecoveryWire::manifest)
    override suspend fun backupPreflight(serverUrl: String, accessToken: String, backupId: String): ApiResult<BackupPreflight> = backupCall("GET", serverUrl, BackupRecoveryRoutes.preflight(backupId), accessToken, BackupRecoveryWire::preflight)
    override suspend fun reviewBackupUninstall(serverUrl: String, accessToken: String, application: String, id: String) =
        backupCall("POST", serverUrl, BackupRecoveryRoutes.uninstall(id) + "/review", accessToken,
            { BackupRecoveryWire.removalReview(it, id, application) }, protectedStatus = 200)
    override suspend fun authorizeBackupUninstall(serverUrl: String, accessToken: String, review: BackupRemovalReview) =
        backupCall("POST", serverUrl, BackupRecoveryRoutes.uninstall(review.backupId) + "/authorize", accessToken,
            { BackupRecoveryWire.uninstallGrant(it, review) }, review.request(), protectedStatus = 200)
    override suspend fun revokeBackupUninstall(serverUrl: String, accessToken: String, authorizationId: String) =
        backupCall("POST", serverUrl, BackupRecoveryRoutes.REVOKE, accessToken,
            { require(it.isEmpty()) }, BackupRecoveryRoutes.revokeBody(authorizationId), protectedStatus = 204)

    override suspend fun reviewCatalogUninstall(serverUrl: String, accessToken: String, id: String) =
        backupCall("POST", serverUrl, ApplicationDeploymentRoutes.catalogUninstall(id) + "/review", accessToken,
            { CatalogRemovalWire.review(it, id) }, protectedStatus = 200)

    override suspend fun authorizeCatalogUninstall(serverUrl: String, accessToken: String, review: CatalogRemovalReview) =
        backupCall("POST", serverUrl, ApplicationDeploymentRoutes.catalogUninstall(review.applicationId) + "/authorize", accessToken,
            { CatalogRemovalWire.grant(it, review) }, review.request(), protectedStatus = 200)

    override suspend fun revokeCatalogUninstall(serverUrl: String, accessToken: String, authorizationId: String) =
        backupCall("POST", serverUrl, ApplicationDeploymentRoutes.REVOKE_CATALOG_UNINSTALL, accessToken,
            { require(it.isEmpty()) }, CatalogRemovalWire.revokeBody(authorizationId), protectedStatus = 204)

    override suspend fun retainedVolumes(serverUrl: String, accessToken: String) =
        backupCall("GET", serverUrl, RetainedVolumes.path, accessToken, RetainedVolumes::inventory, protectedStatus = 200)

    override suspend fun reviewVolume(serverUrl: String, accessToken: String, row: RetainedVolume) =
        backupCall("POST", serverUrl, RetainedVolumes.route(row) + "/review", accessToken,
            { RetainedVolumes.review(it, row) }, protectedStatus = 200)

    override suspend fun applyVolume(serverUrl: String, accessToken: String, review: VolumeReview) =
        backupCall("POST", serverUrl, RetainedVolumes.route(review.volume) + "/apply", accessToken,
            { RetainedVolumes.receipt(it, review) }, review.request(), protectedStatus = 200)

    override suspend fun volumeReceipt(serverUrl: String, accessToken: String, review: VolumeReview) =
        backupCall("GET", serverUrl, RetainedVolumes.receiptRoute(review), accessToken,
            { RetainedVolumes.receipt(it, review) }, protectedStatus = 200)

    override suspend fun reviewCatalogRemoval(serverUrl: String, accessToken: String, id: String) =
        backupCall("POST", serverUrl, ApplicationDeploymentRoutes.catalogRemoval(id) + "/review", accessToken,
            { CatalogRemovalWire.review(it, id) }, protectedStatus = 200)

    override suspend fun applyCatalogRemoval(serverUrl: String, accessToken: String, review: CatalogRemovalReview) =
        backupCall("POST", serverUrl, ApplicationDeploymentRoutes.catalogRemoval(review.applicationId) + "/apply", accessToken,
            { CatalogRemovalWire.receipt(it, review.applicationId, review.planId) }, review.request(), protectedStatus = 200)

    override suspend fun catalogRemovalReceipt(serverUrl: String, accessToken: String, id: String, planId: String) =
        backupCall("GET", serverUrl, ApplicationDeploymentRoutes.catalogRemoval(id) + "/receipts/" + encodeUrlValue(planId),
            accessToken, { CatalogRemovalWire.receipt(it, id, planId) }, protectedStatus = 200)

    override suspend fun reviewBackupRemoval(serverUrl: String, accessToken: String, application: String, id: String) =
        backupCall("POST", serverUrl, BackupRecoveryRoutes.removal(id) + "/review", accessToken,
            { BackupRecoveryWire.removalReview(it, id, application) })
    override suspend fun applyBackupRemoval(serverUrl: String, accessToken: String, review: BackupRemovalReview) =
        backupCall("POST", serverUrl, BackupRecoveryRoutes.removal(review.backupId) + "/apply", accessToken,
            { BackupRecoveryWire.removalReceipt(it, review.planId, review.backupId, review.applicationId) }, review.request())
    override suspend fun backupRemovalReceipt(serverUrl: String, accessToken: String, application: String, id: String, planId: String) =
        backupCall("GET", serverUrl, BackupRecoveryRoutes.removal(id) + "/receipts/" + encodeUrlValue(planId), accessToken,
            { BackupRecoveryWire.removalReceipt(it, planId, id, application) })

    private suspend fun <T> backupCall(method: String, serverUrl: String, route: String, accessToken: String,
        parse: (String) -> T, body: JsonBody? = null, protectedStatus: Int? = null,
    ): ApiResult<T> = when (val result = execute(method, serverUrl, route, accessToken, body,
        sensitive = protectedStatus != null, expectedStatus = protectedStatus)) {
        is ApiResult.Success -> runCatching { parse(result.value) }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed backup recovery response.") })
        is ApiResult.Problem -> if (protectedStatus != null) ApiResult.Problem(result.status, "", null) else result
        is ApiResult.Transport -> if (protectedStatus != null) ApiResult.Transport(null) else result
    }
    private suspend fun <T> backupMutation(serverUrl: String, route: String, accessToken: String, idempotencyKey: String,
        parse: (String) -> T): ApiResult<T> = when (val result = execute("POST", serverUrl, route, accessToken, JsonBody(),
            mapOf("Idempotency-Key" to idempotencyKey))) {
        is ApiResult.Success -> runCatching { parse(result.value) }.fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed backup recovery response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    override suspend fun deploymentApplications(serverUrl: String, accessToken: String): ApiResult<List<DeploymentApplication>> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.APPLICATIONS, ApplicationDeploymentWire::applications)

    override suspend fun deploymentSnapshot(serverUrl: String, accessToken: String, applicationId: String): ApiResult<DeploymentSnapshot> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.application(applicationId), ApplicationDeploymentWire::snapshot)

    override suspend fun deploymentRuntime(serverUrl: String, accessToken: String): ApiResult<DeploymentRuntime> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.RUNTIME, ApplicationDeploymentWire::runtime)

    override suspend fun deploymentTemplates(serverUrl: String, accessToken: String): ApiResult<List<DeploymentTemplate>> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.TEMPLATES, ApplicationDeploymentWire::templates)

    override suspend fun applicationCatalog(serverUrl: String, accessToken: String): ApiResult<List<CatalogTemplate>> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.CATALOG, ApplicationDeploymentWire::catalog)

    override suspend fun previewCatalogUpdate(serverUrl: String, accessToken: String, applicationId: String, templateVersion: String): ApiResult<CatalogApplicationUpdatePreview> =
        deploymentRead(serverUrl, accessToken, "${ApplicationDeploymentRoutes.catalogUpdate(applicationId)}?templateVersion=${encodeUrlValue(templateVersion)}", CatalogApplicationUpdateWire::preview)

    override suspend fun updateCatalogApplication(serverUrl: String, accessToken: String, preview: CatalogApplicationUpdatePreview,
        idempotencyKey: String): ApiResult<DeploymentOperation> = deploymentMutation("POST", serverUrl,
            ApplicationDeploymentRoutes.catalogUpdate(preview.applicationId), accessToken,
            JsonBody().string("templateId", preview.target.id).string("templateVersion", preview.target.version)
                .string("expectedUpdatedAt", preview.expectedUpdatedAt).raw("expectedRevisionId", preview.expectedRevisionId?.let(JSONObject::quote) ?: "null")
                .string("currentTemplateVersion", preview.currentTemplateVersion)
                .string("expectedTargetImageReference", preview.targetImageReference).bool("confirmed", true),
            idempotencyKey, ApplicationDeploymentWire::acceptedOperation)

    override suspend fun previewCatalogTopology(serverUrl: String, accessToken: String, template: CatalogTemplate,
        hostPort: Int): ApiResult<CatalogTopology> = deploymentRead(serverUrl, accessToken,
        "${ApplicationDeploymentRoutes.CATALOG}/${encodeUrlValue(template.id)}/${encodeUrlValue(template.version)}/topology?hostPort=$hostPort",
        ApplicationDeploymentWire::topology)

    override suspend fun reinstallCatalogApplication(serverUrl: String, accessToken: String, applicationId: String, revisionId: String,
        expectedUpdatedAt: String, idempotencyKey: String): ApiResult<DeploymentOperation> = deploymentMutation("POST", serverUrl,
        ApplicationDeploymentRoutes.catalogReinstall(applicationId), accessToken,
        JsonBody().string("revisionId", revisionId).string("expectedUpdatedAt", expectedUpdatedAt).bool("confirmed", true), idempotencyKey,
        ApplicationDeploymentWire::acceptedOperation)

    override suspend fun installCatalogApplication(serverUrl: String, accessToken: String, template: CatalogTemplate, name: String, hostPort: Int,
        fields: List<CatalogFieldValue>, idempotencyKey: String): ApiResult<DeploymentOperation> {
        val fieldJson = JSONArray().apply { fields.forEach { put(JSONObject().put("id", it.id).put("value", it.value)) } }
        val body = JsonBody().string("templateId", template.id).string("templateVersion", template.version).string("name", name.trim()).int("hostPort", hostPort)
            .raw("fields", fieldJson.toString()).bool("confirmed", true)
        return deploymentMutation("POST", serverUrl, ApplicationDeploymentRoutes.CATALOG_INSTALL, accessToken, body, idempotencyKey,
            ApplicationDeploymentWire::catalogInstall)
    }

    override suspend fun uploadDeploymentArchive(
        serverUrl: String,
        accessToken: String,
        fileName: String,
        contentLength: Long?,
        open: () -> InputStream,
    ): ApiResult<DeploymentArchive> = withContext(Dispatchers.IO) {
        var connection: HttpURLConnection? = null
        try {
            val boundary = "RelaxKonOS-deployment-${System.currentTimeMillis()}"
            val header = buildMultipartHeader(boundary, fileName)
            val footer = "\r\n--$boundary--\r\n".toByteArray(Charsets.UTF_8)
            connection = openConnection(serverUrl, ApplicationDeploymentRoutes.UPLOADS, "POST", accessToken)
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "multipart/form-data; boundary=$boundary")
            if (contentLength != null && contentLength >= 0) {
                val total = header.size.toLong() + contentLength + footer.size
                if (total <= Int.MAX_VALUE) connection.setFixedLengthStreamingMode(total.toInt()) else connection.setFixedLengthStreamingMode(total)
            } else connection.setChunkedStreamingMode(BUFFER_SIZE)
            connection.outputStream.use { output ->
                output.write(header)
                open().use { input ->
                    val buffer = ByteArray(BUFFER_SIZE)
                    while (true) {
                        val count = input.read(buffer)
                        if (count < 0) break
                        output.write(buffer, 0, count)
                    }
                }
                output.write(footer)
            }
            val code = connection.responseCode
            if (code !in 200..299) return@withContext readProblem(connection, code)
            runCatching { ApplicationDeploymentWire.archive(connection.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed deployment archive response.") })
        } catch (error: CancellationException) {
            throw error
        } catch (error: Exception) {
            ApiResult.Transport(error.message)
        } finally {
            connection?.disconnect()
        }
    }

    override suspend fun stageServerDeploymentArchive(
        serverUrl: String,
        accessToken: String,
        path: String,
    ): ApiResult<DeploymentArchive> = when (val result = execute(
        "POST",
        serverUrl,
        ApplicationDeploymentRoutes.FILE_REFERENCES,
        accessToken,
        JsonBody().string("path", path),
    )) {
        is ApiResult.Success -> runCatching { ApplicationDeploymentWire.archive(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed deployment archive response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    override suspend fun deploymentLogs(serverUrl: String, accessToken: String, applicationId: String, tail: Int): ApiResult<DeploymentLog> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.logs(applicationId, tail)) { payload ->
            ApplicationDeploymentWire.logs(payload).also {
                require(it.applicationId == applicationId && it.lines.size <= tail.coerceIn(1, 1000))
            }
        }

    override suspend fun createImageDeployment(
        serverUrl: String,
        accessToken: String,
        definition: ImageDeploymentDefinition,
        idempotencyKey: String,
    ): ApiResult<DeploymentApplication> {
        val body = JsonBody()
            .string("name", definition.name.trim())
            .string("sourceKind", "image")
            .string("workloadKind", definition.workloadKind)
            .string("readinessLevel", definition.readinessLevel)
            .string("healthCheckPath", definition.healthCheckPath.takeIf { definition.readinessLevel == "http" })
            .int("containerPort", definition.containerPort)
            .string("bindAddress", definition.bindAddress)
            .raw("hostPort", definition.hostPort?.toString() ?: "null")
            .raw("limits", deploymentLimits(definition.limits))
            .raw("volumes", deploymentVolumes(definition.volumes))
            .raw("configuration", deploymentConfiguration(definition.configuration))
            .string("siteId", definition.siteId)
        return deploymentMutation("POST", serverUrl, ApplicationDeploymentRoutes.APPLICATIONS, accessToken, body, idempotencyKey,
            ApplicationDeploymentWire::createdApplication)
    }

    override suspend fun updateDeploymentDefinition(
        serverUrl: String, accessToken: String, applicationId: String, definition: DeploymentDefinitionUpdate, idempotencyKey: String,
    ): ApiResult<DeploymentApplication> = deploymentMutation("PUT", serverUrl, ApplicationDeploymentRoutes.application(applicationId),
        accessToken, DeploymentDefinitionWire.body(definition), idempotencyKey, ApplicationDeploymentWire::createdApplication)

    override suspend fun deploymentImageTags(serverUrl: String, accessToken: String, repository: String): ApiResult<DeploymentImageTags> =
        deploymentRead(serverUrl, accessToken,
            "${ApplicationDeploymentRoutes.IMAGE_TAGS}?repository=${URLEncoder.encode(repository.trim(), "UTF-8")}",
            ApplicationDeploymentWire::imageTags)

    override suspend fun deploymentOperationDiagnostics(serverUrl: String, accessToken: String, operationId: String): ApiResult<DeploymentOperationDiagnostics> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.operationLogs(operationId),
            ApplicationDeploymentWire::operationDiagnostics)
    override suspend fun deploymentOperation(serverUrl: String, accessToken: String, operationId: String): ApiResult<DeploymentOperation> =
        deploymentRead(serverUrl, accessToken, ApplicationDeploymentRoutes.operation(operationId),
            ApplicationDeploymentWire::acceptedOperation)

    override suspend fun createArchiveDeployment(
        serverUrl: String,
        accessToken: String,
        definition: ArchiveDeploymentDefinition,
        idempotencyKey: String,
    ): ApiResult<DeploymentApplication> {
        val body = JsonBody()
            .string("name", definition.name.trim())
            .string("sourceKind", definition.sourceKind)
            .string("workloadKind", definition.workloadKind)
            .string("readinessLevel", definition.readinessLevel)
            .string("healthCheckPath", definition.healthCheckPath)
            .int("containerPort", definition.containerPort)
            .raw("hostPort", definition.hostPort?.toString() ?: "null")
            .string("bindAddress", definition.bindAddress)
            .raw("limits", deploymentLimits(definition.limits))
            .raw("volumes", deploymentVolumes(definition.volumes))
            .raw("configuration", deploymentConfiguration(definition.configuration))
            .string("siteId", definition.siteId)
        return deploymentMutation("POST", serverUrl, ApplicationDeploymentRoutes.APPLICATIONS, accessToken, body, idempotencyKey,
            ApplicationDeploymentWire::createdApplication)
    }

    override suspend fun deployArchive(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        archiveReferenceId: String,
        definition: ArchiveDeploymentDefinition,
        expectedUpdatedAt: String,
        idempotencyKey: String,
    ): ApiResult<DeploymentOperation> {
        val source = JSONObject().apply {
            put("archiveReferenceId", archiveReferenceId)
            definition.baseImage?.trim()?.takeIf(String::isNotEmpty)?.let { put("baseImage", it) }
            definition.runtimeVersion?.trim()?.takeIf(String::isNotEmpty)?.let { put("runtimeVersion", it) }
            definition.programEntry?.trim()?.takeIf(String::isNotEmpty)?.let { put("programEntry", it) }
            if (definition.arguments.isNotEmpty()) put("arguments", JSONArray(definition.arguments))
            if (definition.selfContained) put("selfContained", true)
        }.toString()
        return deploymentMutation("POST", serverUrl, ApplicationDeploymentRoutes.deploy(applicationId), accessToken,
            JsonBody().raw("source", source).string("expectedUpdatedAt", expectedUpdatedAt).bool("confirmed", true), idempotencyKey, ApplicationDeploymentWire::acceptedOperation)
    }

    override suspend fun deployRevision(serverUrl: String, accessToken: String, applicationId: String,
        source: DeploymentRevisionSource, expectedUpdatedAt: String, idempotencyKey: String): ApiResult<DeploymentOperation> =
        deploymentMutation("POST", serverUrl, ApplicationDeploymentRoutes.deploy(applicationId), accessToken,
            JsonBody().raw("source", source.json()).string("expectedUpdatedAt", expectedUpdatedAt).bool("confirmed", true), idempotencyKey, ApplicationDeploymentWire::acceptedOperation)

    override suspend fun rollbackDeployment(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        revisionId: String,
        expectedUpdatedAt: String, idempotencyKey: String,
    ): ApiResult<DeploymentOperation> {
        val body = JsonBody().string("revisionId", UUID.fromString(revisionId).toString()).string("expectedUpdatedAt", expectedUpdatedAt).bool("confirmed", true)
        return deploymentMutation("POST", serverUrl, ApplicationDeploymentRoutes.rollback(applicationId), accessToken, body, idempotencyKey,
            ApplicationDeploymentWire::acceptedOperation)
    }

    override suspend fun deleteDeployment(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        expectedUpdatedAt: String,
        idempotencyKey: String,
    ): ApiResult<DeploymentOperation> = deploymentMutation(
        "DELETE", serverUrl, ApplicationDeploymentRoutes.delete(applicationId), accessToken,
        JsonBody().string("expectedUpdatedAt", expectedUpdatedAt).bool("deleteVolumes", false).bool("confirmed", true), idempotencyKey,
        ApplicationDeploymentWire::acceptedOperation,
    )

    override suspend fun deploymentLifecycle(
        serverUrl: String,
        accessToken: String,
        applicationId: String,
        action: DeploymentLifecycleAction,
        expectedUpdatedAt: String,
        idempotencyKey: String,
    ): ApiResult<DeploymentOperation> = deploymentMutation(
        "POST", serverUrl, ApplicationDeploymentRoutes.lifecycle(applicationId, action), accessToken,
        JsonBody().string("expectedUpdatedAt", expectedUpdatedAt).bool("force", false).bool("confirmed", true), idempotencyKey,
        ApplicationDeploymentWire::acceptedOperation,
    )

    override suspend fun cancelDeploymentOperation(serverUrl: String, accessToken: String, operationId: String, idempotencyKey: String): ApiResult<DeploymentOperation> =
        deploymentMutation("POST", serverUrl, ApplicationDeploymentRoutes.cancelOperation(operationId), accessToken,
            JsonBody(), idempotencyKey, ApplicationDeploymentWire::acceptedOperation)

    private suspend fun <T> deploymentRead(serverUrl: String, accessToken: String, route: String, parse: (String) -> T): ApiResult<T> =
        when (val result = execute("GET", serverUrl, route, accessToken, null)) {
            is ApiResult.Success -> runCatching { parse(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed deployment response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }

    private fun deploymentConfiguration(entries: List<DeploymentConfigEntry>): String = JSONArray().apply {
        entries.forEach { entry -> put(JSONObject().put("name", entry.name.trim()).put("value", entry.value).put("isSecret", entry.isSecret)) }
    }.toString()

    private fun deploymentVolumes(volumes: List<DeploymentVolume>): String = JSONArray().apply {
        volumes.forEach { put(JSONObject().put("name", it.name).put("containerPath", it.containerPath).put("readOnly", it.readOnly)) }
    }.toString()

    private fun deploymentLimits(limits: DeploymentLimits?): String = limits?.let {
        JSONObject().put("cpuCores", it.cpuCores).put("memoryBytes", it.memoryBytes).put("pidsLimit", it.pidsLimit).toString()
    } ?: "null"
}
