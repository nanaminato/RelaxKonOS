package app.relaxkonos.mobile.core.net

import app.relaxkonos.mobile.core.net.RelaxKonHttpTransport.execute
import org.json.JSONArray
import org.json.JSONObject

interface RelaxKonOperationsGateway {
    suspend fun alerts(serverUrl: String, accessToken: String, cursor: String?, query: AlertQuery): ApiResult<OperationalAlertPage> =
        ApiResult.Transport("Operational alerts unavailable.")
    suspend fun operationalEvents(serverUrl: String, accessToken: String, cursor: String?, query: EventQuery): ApiResult<OperationalEventPage> = ApiResult.Transport("Operational events unavailable.")
    suspend fun eventAlertSummary(serverUrl: String, accessToken: String): ApiResult<EventAlertSummary> = ApiResult.Transport("Operational summary unavailable.")
    suspend fun mutateAlert(serverUrl: String, accessToken: String, id: String, action: AlertMutation, reason: String?, expiresAt: String?): ApiResult<OperationalAlert> = ApiResult.Transport("Operational alert action unavailable.")
    suspend fun alertDetail(serverUrl: String, accessToken: String, id: String): ApiResult<OperationalAlertDetail> =
        ApiResult.Transport("Operational alert unavailable.")

    suspend fun scriptTasks(serverUrl: String, accessToken: String): ApiResult<ScriptTasksResult> = ApiResult.Transport("Scripts unavailable.")
    suspend fun scriptTask(serverUrl: String, accessToken: String, id: String): ApiResult<ScriptTaskResult> = ApiResult.Transport("Scripts unavailable.")
    suspend fun scriptSubmit(serverUrl: String, accessToken: String, request: ScriptRequest, key: String): ApiResult<ScriptTaskResult> = ApiResult.Transport("Scripts unavailable.")
    suspend fun scriptCancel(serverUrl: String, accessToken: String, id: String): ApiResult<ScriptTaskResult> = ApiResult.Transport("Scripts unavailable.")
    suspend fun guardianStatus(serverUrl: String, accessToken: String): ApiResult<GuardianStatus>
    suspend fun guardianBackup(serverUrl: String, accessToken: String, id: String): ApiResult<ByteArray>
    suspend fun guardianRestore(serverUrl: String, accessToken: String, data: ByteArray): ApiResult<String>
    suspend fun guardianWorkloads(serverUrl: String, accessToken: String): ApiResult<List<GuardianWorkload>>
    suspend fun guardianDefinition(serverUrl: String, accessToken: String, id: String): ApiResult<GuardianDefinitionResult>
    suspend fun guardianLogs(serverUrl: String, accessToken: String, id: String): ApiResult<List<GuardianLog>>
    suspend fun guardianSave(serverUrl: String, accessToken: String, definition: GuardianDefinition, approval: GuardianApproval?): ApiResult<GuardianDefinitionResult>
    suspend fun guardianAction(serverUrl: String, accessToken: String, id: String, action: String): ApiResult<GuardianOperation>
    suspend fun guardianDelete(serverUrl: String, accessToken: String, id: String): ApiResult<GuardianOperation>
}

internal object RelaxKonOperationsApi : RelaxKonOperationsGateway {
    override suspend fun alerts(serverUrl: String, accessToken: String, cursor: String?, query: AlertQuery): ApiResult<OperationalAlertPage> =
        eventAlertCall("GET", serverUrl, EventAlertRoutes.page(cursor, query), accessToken, null, EventAlertWire::page)

    override suspend fun operationalEvents(serverUrl: String, accessToken: String, cursor: String?, query: EventQuery): ApiResult<OperationalEventPage> =
        eventAlertCall("GET", serverUrl, EventAlertRoutes.events(cursor, query), accessToken, null, EventAlertWire::events)
    override suspend fun eventAlertSummary(serverUrl: String, accessToken: String): ApiResult<EventAlertSummary> =
        eventAlertCall("GET", serverUrl, EventAlertRoutes.SUMMARY, accessToken, null, EventAlertWire::summary)
    override suspend fun mutateAlert(serverUrl: String, accessToken: String, id: String, action: AlertMutation, reason: String?, expiresAt: String?): ApiResult<OperationalAlert> {
        val route = when (action) {
            AlertMutation.Acknowledge -> EventAlertRoutes.acknowledgement(id)
            AlertMutation.Resolve -> EventAlertRoutes.resolve(id)
            AlertMutation.Suppress, AlertMutation.RemoveSuppression -> EventAlertRoutes.suppression(id)
        }
        val body = if (action == AlertMutation.RemoveSuppression) null else JsonBody().apply {
            if (action == AlertMutation.Acknowledge) raw("note", reason?.let(JSONObject::quote) ?: "null")
            else string("reason", reason)
            if (action == AlertMutation.Suppress) string("expiresAt", expiresAt)
        }
        return eventAlertCall(if (action == AlertMutation.RemoveSuppression) "DELETE" else "POST", serverUrl, route, accessToken, body, EventAlertWire::alert)
    }

    override suspend fun alertDetail(serverUrl: String, accessToken: String, id: String): ApiResult<OperationalAlertDetail> =
        eventAlertCall("GET", serverUrl, EventAlertRoutes.alert(id), accessToken, null, EventAlertWire::detail)

    private suspend fun <T> eventAlertCall(method: String, serverUrl: String, route: String, accessToken: String,
        body: JsonBody?, parse: (String) -> T): ApiResult<T> = when (val result = execute(method, serverUrl, route, accessToken, body)) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed operational alert response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }

    override suspend fun scriptTasks(serverUrl: String, accessToken: String): ApiResult<ScriptTasksResult> =
        guardianCall("GET", serverUrl, ScriptRoutes.TASKS, accessToken, null, ScriptWire::tasks)
    override suspend fun scriptTask(serverUrl: String, accessToken: String, id: String): ApiResult<ScriptTaskResult> =
        guardianCall("GET", serverUrl, ScriptRoutes.task(id), accessToken, null, ScriptWire::taskResult)
    override suspend fun scriptSubmit(serverUrl: String, accessToken: String, request: ScriptRequest, key: String): ApiResult<ScriptTaskResult> {
        val body = JsonBody().string("executablePath", request.executablePath)
            .raw("arguments", JSONArray(request.arguments).toString())
            .string("workingDirectory", request.workingDirectory)
            .raw("environment", JSONObject(request.environment).toString())
            .int("timeoutSeconds", request.timeoutSeconds).string("runAs", request.runAs)
        request.approval?.let { body.objectField("runAsApproval", JsonBody().string("username", it.username).secret("password", it.password)) }
        return when (val result = execute("POST", serverUrl, ScriptRoutes.TASKS, accessToken, body, mapOf("Idempotency-Key" to key))) {
            is ApiResult.Success -> runCatching { ScriptWire.taskResult(result.value) }
                .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed script response.") })
            is ApiResult.Problem -> result
            is ApiResult.Transport -> result
        }
    }
    override suspend fun scriptCancel(serverUrl: String, accessToken: String, id: String): ApiResult<ScriptTaskResult> =
        guardianCall("POST", serverUrl, ScriptRoutes.cancel(id), accessToken, JsonBody(), ScriptWire::taskResult)

    override suspend fun guardianStatus(serverUrl: String, accessToken: String): ApiResult<GuardianStatus> =
        guardianCall("GET", serverUrl, GuardianRoutes.STATUS, accessToken, null, GuardianWire::status)
    override suspend fun guardianBackup(serverUrl: String, accessToken: String, id: String) =
        guardianCall("POST", serverUrl, GuardianRoutes.backup(id), accessToken, JsonBody(), GuardianWire::backup)
    override suspend fun guardianRestore(serverUrl: String, accessToken: String, data: ByteArray) =
        guardianCall("POST", serverUrl, GuardianRoutes.RESTORE, accessToken,
            JsonBody().string("data", GuardianWire.encodeBackup(data)), GuardianWire::restored)
    override suspend fun guardianWorkloads(serverUrl: String, accessToken: String): ApiResult<List<GuardianWorkload>> =
        guardianCall("GET", serverUrl, GuardianRoutes.WORKLOADS, accessToken, null, GuardianWire::workloads)
    override suspend fun guardianDefinition(serverUrl: String, accessToken: String, id: String): ApiResult<GuardianDefinitionResult> =
        guardianCall("GET", serverUrl, GuardianRoutes.workload(id), accessToken, null, GuardianWire::definition)
    override suspend fun guardianLogs(serverUrl: String, accessToken: String, id: String): ApiResult<List<GuardianLog>> =
        guardianCall("GET", serverUrl, GuardianRoutes.logs(id), accessToken, null, GuardianWire::logs)
    override suspend fun guardianSave(serverUrl: String, accessToken: String, definition: GuardianDefinition, approval: GuardianApproval?): ApiResult<GuardianDefinitionResult> {
        val body = JsonBody().raw("definition", GuardianWire.definitionJson(definition))
        if (approval != null) body.objectField("runAsApproval", JsonBody().string("username", approval.username).secret("password", approval.password))
        return guardianCall("POST", serverUrl, GuardianRoutes.WORKLOADS, accessToken, body, GuardianWire::definition)
    }
    override suspend fun guardianAction(serverUrl: String, accessToken: String, id: String, action: String): ApiResult<GuardianOperation> =
        guardianCall("POST", serverUrl, GuardianRoutes.action(id, action), accessToken, JsonBody(), GuardianWire::operation)
    override suspend fun guardianDelete(serverUrl: String, accessToken: String, id: String): ApiResult<GuardianOperation> =
        guardianCall("DELETE", serverUrl, GuardianRoutes.workload(id), accessToken, null, GuardianWire::operation)

    private suspend fun <T> guardianCall(method: String, serverUrl: String, route: String, accessToken: String,
        body: JsonBody?, parse: (String) -> T): ApiResult<T> = when (val result = execute(method, serverUrl, route, accessToken, body)) {
        is ApiResult.Success -> runCatching { parse(result.value) }
            .fold({ ApiResult.Success(it) }, { ApiResult.Transport("Malformed Guardian response.") })
        is ApiResult.Problem -> result
        is ApiResult.Transport -> result
    }
}
