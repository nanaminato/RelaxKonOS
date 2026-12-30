package app.relaxkonos.mobile.ui.manage.websites

import androidx.compose.runtime.*
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.WebServerRepository
import java.time.Instant
import kotlinx.coroutines.*

internal class RetentionSession(private val owner: SessionState.Active, private val repository: WebServerRepository,
    private val scope: CoroutineScope) {
    val allowed get() = repository.canUseRetention(owner)
    val uninstallOption get() = when {
        owner.serverPlatform.equals("linux", true) -> "--nginx-retention-authorization"
        owner.serverPlatform.equals("windows", true) -> "-NginxRetentionAuthorization"
        else -> ""
    }
    var busy by mutableStateOf(false); private set
    var rows by mutableStateOf<List<RetainedNginx>>(emptyList()); private set
    var review by mutableStateOf<NginxRetentionReview?>(null); private set
    var grant by mutableStateOf<NginxRetentionGrant?>(null); private set
    var notice by mutableIntStateOf(0); private set
    var receipt by mutableStateOf<NginxRemovalReceipt?>(null); private set
    var plan by mutableStateOf("")
        private set
    private var epoch = 0L

    fun changePlan(value: String) {
        if (busy || value.length > 38) return
        plan = value
        receipt = null
        notice = 0
    }

    fun dismiss() {
        epoch++
        busy = false
        review = null
        val issued = grant ?: return
        grant = null
        revoke(issued, epoch)
    }

    private fun revoke(issued: NginxRetentionGrant, version: Long) {
        if (!allowed) return
        scope.launch {
            val revoked = withTimeoutOrNull(8000) {
                try { repository.revokeRetained(owner, issued) is ApiResult.Success }
                catch (cancelled: CancellationException) { throw cancelled }
                catch (_: Exception) { false }
            }
            if (version == epoch && allowed) notice = if (revoked == true) R.string.ngx_ret_revoked else R.string.ngx_ret_uncertain
        }
    }

    private fun runRequest(block: suspend (Long) -> Unit) {
        if (!allowed || busy || grant != null) return
        val version = ++epoch
        busy = true
        notice = 0
        receipt = null
        scope.launch {
            try { block(version) }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { if (epoch == version && notice == 0) notice = R.string.ngx_ret_error }
            finally { if (epoch == version) busy = false }
        }
    }

    fun load() = runRequest { version ->
        rows = emptyList()
        val result = repository.retained(owner)
        if (allowed && epoch == version) {
            rows = (result as ApiResult.Success).value
            if (rows.isEmpty()) notice = R.string.ngx_ret_empty
        }
    }

    fun select(target: RetainedNginx) = runRequest { version ->
        require(rows.any { it === target })
        val result = repository.reviewRetained(owner, target)
        if (allowed && epoch == version) review = (result as ApiResult.Success).value
    }

    fun authorize(expected: NginxRetentionReview) {
        if (expected !== review || expected.expiry <= Instant.now()) return
        runRequest { version ->
            review = null
            plan = expected.receiptPlan
            notice = R.string.ngx_ret_uncertain
            val result = repository.authorizeRetained(owner, expected) { epoch == version && allowed }
            val issued = (result as ApiResult.Success).value
            if (allowed && epoch == version && issued.expiry > Instant.now()) grant = issued
            else revoke(issued, version)
        }
    }

    fun checkReceipt() = runRequest { version ->
        require(NginxRetentionWire.validPlan(plan))
        val result = repository.retentionReceipt(owner, plan)
        if (allowed && epoch == version) when {
            result is ApiResult.Success -> receipt = result.value
            result is ApiResult.Problem && result.status == 404 -> notice = R.string.ngx_ret_missing
            else -> notice = R.string.ngx_ret_error
        }
    }
}
