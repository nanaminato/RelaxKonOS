package app.relaxkonos.mobile.data

import kotlinx.coroutines.*
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update

// Large byte counts may round to 1f before the last byte arrives.
internal fun byteFraction(bytes: Long, total: Long?): Float? = total?.takeIf { it > 0 }?.let {
    if (bytes >= it) 1f else (bytes.toDouble() / it).toFloat().coerceIn(0f, Math.nextDown(1f))
}

internal fun bytePercent(bytes: Long, total: Long): Int {
    require(total > 0)
    return if (bytes >= total) 100 else (bytes.toDouble() * 100 / total).toInt().coerceIn(0, 99)
}

data class Transfer(
    val label: String,
    val kind: TransferKind,
    val transferredBytes: Long = 0,
    val totalBytes: Long? = null,
    val collapsed: Boolean = false,
) {
    val progress: Float? get() = byteFraction(transferredBytes, totalBytes)
}

enum class TransferKind { Download, Upload, Move, Copy }

/** Owns single-request transfers beyond any screen or Activity; no replay after cancellation. */
class FileTransferCoordinator(
    private val scope: CoroutineScope,
    private val activeOwner: () -> Any?,
    private val startKeeper: (Long) -> Unit,
    private val onFailure: (TransferKind, Exception) -> Unit,
) {
    private val mutable = MutableStateFlow<Transfer?>(null)
    val state = mutable.asStateFlow()
    private var job: Job? = null
    private var owner: Any? = null
    @Volatile var lease = 0L
        private set
    val isRunning: Boolean get() = mutable.value != null

    fun isCurrent(expectedLease: Long): Boolean = expectedLease == lease && owner != null && activeOwner() === owner && isRunning

    fun start(initial: Transfer, action: suspend (Long) -> Unit): Boolean {
        if (isRunning) return false
        owner = activeOwner() ?: return false
        val epoch = ++lease
        mutable.value = initial
        job = scope.launch(start = CoroutineStart.LAZY) {
            try {
                startKeeper(epoch)
                if (!isCurrent(epoch)) throw CancellationException("File transfer session changed")
                action(epoch)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                if (isCurrent(epoch)) onFailure(initial.kind, error)
            } finally {
                if (lease == epoch) { mutable.value = null; job = null; owner = null }
            }
        }.also { it.start() }
        return true
    }

    fun update(expectedLease: Long, change: (Transfer) -> Transfer) {
        mutable.update { current -> if (current != null && isCurrent(expectedLease)) change(current) else current }
    }

    fun cancel(expectedLease: Long = lease) {
        if (expectedLease != lease) return
        lease++
        job?.cancel()
        job = null
        mutable.value = null
        owner = null
    }

    fun sessionChanged() { if (owner != null && activeOwner() !== owner) cancel() }
}
