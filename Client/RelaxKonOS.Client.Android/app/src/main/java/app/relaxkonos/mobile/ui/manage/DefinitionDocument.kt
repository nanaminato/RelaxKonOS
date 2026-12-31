package app.relaxkonos.mobile.ui.manage

import java.io.Closeable
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

// Only consult the login StateFlow on the IO dispatcher. UI-specific checks
// stay on the main thread. Opening a document can block in another process.
internal suspend fun <S : Closeable, T> useDefinitionDocument(
    currentLogin: () -> Boolean,
    open: () -> S?,
    transfer: (S) -> T,
): T = withContext(Dispatchers.IO) {
    fun checkLogin() {
        ensureActive()
        if (!currentLogin()) throw CancellationException("Definition transfer owner changed")
    }
    checkLogin()
    requireNotNull(open()).use { stream ->
        checkLogin()
        transfer(stream).also { checkLogin() }
    }
}
