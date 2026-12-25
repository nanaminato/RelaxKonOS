package app.relaxkonos.mobile.ui.more

import androidx.compose.runtime.*
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.DockerRepository
import app.relaxkonos.mobile.ui.common.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
internal sealed interface ProxyReview {
    class Write(val proof: OutboundProxyReview) : ProxyReview
    data object Refresh : ProxyReview
    data object Leave : ProxyReview
}

/** In-memory form lifetime follows the page and exact authenticated owner, including its jobs. */
internal class OutboundProxyEditor(
    private val repository: DockerRepository,
    private val owner: SessionState.Active,
    private val isCurrentOwner: () -> Boolean,
    private val scope: CoroutineScope,
) {
    var status by mutableStateOf<OutboundProxyStatus?>(null)
        private set
    var draft by mutableStateOf<OutboundProxySettings?>(null)
        private set
    var busy by mutableStateOf(false)
        private set
    var message by mutableStateOf<UiMessage?>(null)
        private set
    var feedbackVersion by mutableStateOf(0L)
        private set
    var review by mutableStateOf<ProxyReview?>(null)
        private set
    private var activeJob: Job? = null
    private var approvalGeneration = 0L
    private var outstanding: String? = null
    private var closed = false
    private var navigation: (() -> Unit)? = null
    fun close() {
        closed = true
        activeJob?.cancel()
        status = null
        draft = null
        review = null
        message = null
        navigation = null
    }
    val dirty: Boolean get() = draft != null && draft != status?.settings
    val canSubmit: Boolean get() = owner.privilegedOperations && outstanding == null && status != null && draft != null && !busy && review == null

    fun change(transform: (OutboundProxySettings) -> OutboundProxySettings) {
        if (canSubmit) draft = draft?.let(transform)
    }
    fun selectManaged() {
        if (ServerCapabilities.PROXY in owner.capabilities) change { it.copy(source = OutboundProxySource.ManagedProxy, httpProxy = "", httpsProxy = "") }
    }
    fun refresh() {
        if (busy) return
        if (dirty) review = ProxyReview.Refresh else load()
    }
    fun load() = call(false, { readBack(null) }) { accept(it, false) }
    fun save() = propose(draft)
    fun clear() = propose(null)

    private fun propose(settings: OutboundProxySettings?) {
        if (!canSubmit) return
        val generation = ++approvalGeneration
        val change = OutboundProxyChange(requireNotNull(status).revision, settings)
        call(false, { repository.reviewProxy(owner, change) }) {
            if (generation == approvalGeneration && it.change === change && it.current()) review = ProxyReview.Write(it)
        }
    }

    private fun accept(result: OutboundProxyStatus, write: Boolean) {
        status = result
        draft = result.settings
        if (write) message = UiMessage(R.string.proxy_saved, tone = StatusTone.Success)
    }

    private suspend fun readBack(proof: OutboundProxyReview?): ApiResult<OutboundProxyStatus> {
        if (proof != null) outstanding = proof.operationId
        val id = outstanding
        if (id != null) {
            val result = if (proof == null) repository.proxyReceipt(owner, id) else repository.applyProxy(owner, proof)
            when (result) {
                is ApiResult.Success -> {
                    val receipt = result.value
                    if (receipt.operationId != id || receipt.phase !in setOf("verified", "refused")) return ApiResult.Transport(null)
                    outstanding = null
                    if (proof != null && receipt.phase == "refused") return ApiResult.Problem(409, receipt.operation.problemCode, null)
                }
                is ApiResult.Problem -> {
                    if (proof != null && result.status in setOf(400, 409, 428)) outstanding = null
                    return result
                }
                is ApiResult.Transport -> return result
            }
        }
        return repository.proxyStatus(owner)
    }
    fun leave(onBack: () -> Unit) { if (!busy) { if (dirty) { navigation = onBack; review = ProxyReview.Leave } else onBack() } }
    fun dismissMessage() { message = null }
    fun dismiss() { approvalGeneration++; review = null; navigation = null }
    fun confirm(onBack: (() -> Unit)?) {
        if (closed || busy || !isCurrentOwner()) return
        val pending = review ?: return
        val target = navigation; navigation = null
        review = null
        when (pending) {
            is ProxyReview.Write -> {
                if (!pending.proof.current() || pending.proof.change.expectedRevision != status?.revision) {
                    status = null
                    message = UiMessage(R.string.proxy_result_unknown)
                    return
                }
                call(true, { readBack(pending.proof) }) { accept(it, true) }
            }
            ProxyReview.Refresh -> load()
            ProxyReview.Leave -> {
                draft = status?.settings
                (target ?: onBack)?.invoke()
            }
        }
    }
    private fun <T> call(write: Boolean, action: suspend () -> ApiResult<T>, success: (T) -> Unit) {
        if (closed || busy || !isCurrentOwner()) return
        busy = true
        feedbackVersion++
        message = null
        activeJob = scope.launch {
            try {
                val result = action()
                if (closed || !isCurrentOwner()) return@launch
                when (result) {
                    is ApiResult.Success -> success(result.value)
                    is ApiResult.Problem -> {
                        message = proxyProblem(result.code)
                        // A failed read or write requires a fresh host snapshot before another change.
                        status = null
                    }
                    is ApiResult.Transport -> {
                        status = null
                        message = UiMessage(if (write || outstanding != null) R.string.proxy_result_unknown else R.string.error_connectivity)
                    }
                }
            } catch (cancelled: CancellationException) {
                if (!closed && isCurrentOwner()) {
                    // Cancellation does not prove that a write never reached the host, and a
                    // cancelled read cannot renew the authority of the previous snapshot.
                    status = null
                    message = UiMessage(if (write || outstanding != null) R.string.proxy_result_unknown else R.string.error_connectivity)
                }
                throw cancelled
            } catch (_: Exception) {
                if (!closed && isCurrentOwner()) {
                    status = null
                    message = UiMessage(if (write || outstanding != null) R.string.proxy_result_unknown else R.string.error_generic)
                }
            } finally {
                if (!closed && isCurrentOwner()) busy = false
            }
        }
    }
}
