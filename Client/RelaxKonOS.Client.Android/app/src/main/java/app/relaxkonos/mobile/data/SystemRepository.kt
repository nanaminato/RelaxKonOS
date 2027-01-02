package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ProcessKillResult
import kotlinx.coroutines.CancellationException
import app.relaxkonos.mobile.core.net.ProblemCodes
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.PerformanceInfo
import app.relaxkonos.mobile.core.net.NetworkAddress
import app.relaxkonos.mobile.core.net.PerformanceSnapshot
import app.relaxkonos.mobile.core.net.ProcessSort
import app.relaxkonos.mobile.core.net.ProcessPage
import app.relaxkonos.mobile.core.net.RelaxKonGateway

/** Host metrics and the process list, both served by the serialized SystemMonitor endpoints. */
class SystemRepository(
    private val gateway: RelaxKonGateway,
    private val session: AuthSession,
) {
    suspend fun performance(): ApiResult<PerformanceSnapshot> =
        owned { serverUrl, accessToken -> gateway.performanceSnapshot(serverUrl, accessToken) }

    suspend fun performance(owner: SessionState.Active): ApiResult<PerformanceSnapshot> =
        owned(owner) { url, token -> gateway.performanceSnapshot(url, token) }
    suspend fun performanceInfo(owner: SessionState.Active): ApiResult<PerformanceInfo> =
        owned(owner) { url, token -> gateway.performanceInfo(url, token) }
    suspend fun performanceHistory(owner: SessionState.Active): ApiResult<List<PerformanceSnapshot>> =
        owned(owner) { url, token -> gateway.performanceHistory(url, token) }
    suspend fun networkAddresses(owner: SessionState.Active): ApiResult<List<NetworkAddress>> =
        owned(owner) { url, token -> gateway.networkAddresses(url, token) }

    suspend fun processes(owner: SessionState.Active, page: Int, pageSize: Int, filter: String?, sort: ProcessSort, descending: Boolean, elevated: Boolean = false): ApiResult<ProcessPage> =
        owned(owner, control = elevated) { serverUrl, accessToken ->
            gateway.queryProcesses(serverUrl, accessToken, page, pageSize, filter, sort, descending, elevated)
        }

    /** Administrator mode uses the exact ProcessManage host grant. */
    suspend fun killProcess(owner: SessionState.Active, pid: Int, expectedStartTime: String, elevated: Boolean = false): ApiResult<ProcessKillResult> {
        return owned(owner, control = true, singleAttempt = true) { url, token -> gateway.killProcess(url, token, pid, expectedStartTime, elevated) }
    }
    private suspend fun <T> owned(call: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        val owner = session.state.value as? SessionState.Active ?: return ApiResult.Problem(401, ProblemCodes.UNAUTHORIZED, null)
        return owned(owner, call = call)
    }
    private suspend fun <T> owned(owner: SessionState.Active, control: Boolean = false, singleAttempt: Boolean = false, call: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        fun guard() { if (session.state.value !== owner) throw CancellationException("System observer owner changed") }
        guard()
        if (control && !owner.controller) return ApiResult.Problem(403, "forbidden", null)
        return try {
            if (singleAttempt) {
                val token = session.connectionToken()
                guard()
                when (token) {
                    is ApiResult.Problem -> token
                    is ApiResult.Transport -> token
                    is ApiResult.Success -> call(owner.effectiveBaseUrl, token.value).also { guard() }
                }
            } else session.authenticated { url, token -> guard(); call(url, token).also { guard() } }.also { guard() }
        } catch (cancelled: CancellationException) { throw cancelled }
        catch (_: Exception) {
            guard()
            ApiResult.Transport(null)
        }
    }
}
