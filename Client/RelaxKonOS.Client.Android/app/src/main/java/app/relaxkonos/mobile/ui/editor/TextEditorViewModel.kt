package app.relaxkonos.mobile.ui.editor

import androidx.compose.runtime.*
import androidx.compose.ui.text.input.*
import androidx.compose.ui.text.TextRange
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.data.TextEditorRepository
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.Job
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
class TextEditorViewModel(private val session: AuthSession, private val client: TextEditorRepository) : ViewModel() {
    private var owner: SessionState.Active? = null
    private var initialPath: String? = null
    private var job: Job? = null
    private var operationVersion = 0L
    private var pendingPath: String? = null
    private var preferredNewline: String? = null
    var baseline by mutableStateOf<RemoteTextFile?>(null); private set
    var latest by mutableStateOf<RemoteTextFile?>(null); private set
    var value by mutableStateOf(TextFieldValue("")); private set
    var encoding by mutableStateOf("utf-8"); private set
    var bom by mutableStateOf(false); private set
    var destination by mutableStateOf("")
    var busy by mutableStateOf(false); private set
    var failed by mutableStateOf(false); private set
    var unknown by mutableStateOf(false); private set
    var saved by mutableStateOf(false); private set
    init {
        viewModelScope.launch {
            session.state.collect { current ->
                if (owner != null && current !== owner) clear()
            }
        }
    }
    val dirty get() = baseline?.let { value.text != it.content || encoding != it.encoding || bom != it.bom }
        ?: (value.text.isNotEmpty() || encoding != "utf-8" || bom || destination.isNotEmpty())
    val valid get() = TextEditorPolicy.valid(value.text, encoding, bom)
    val verificationPath get() = pendingPath.takeIf { unknown }

    fun start(session: SessionState.Active, path: String?) {
        if (owner === session && initialPath == path) return
        clear(); owner = session; initialPath = path
        if (path != null) reload()
    }
    fun edit(next: TextFieldValue) { value = preserveInsertedNewlines(value, next, preferredNewline); saved = false }
    fun format(name: String) { encoding = name; if (name != "utf-8") bom = true; saved = false }
    fun setBomEnabled(enabled: Boolean) { bom = enabled; saved = false }
    fun find(query: String, backwards: Boolean = false) {
        if (busy || query.isEmpty()) return
        val text = value.text
        val index = if (backwards) {
            val before = value.selection.min - query.length
            val previous = if (before >= 0) text.lastIndexOf(query, before) else -1
            if (previous >= 0) previous else text.lastIndexOf(query)
        } else {
            text.indexOf(query, value.selection.max).takeIf { it >= 0 } ?: text.indexOf(query)
        }
        if (index >= 0) value = value.copy(selection = TextRange(index, index + query.length), composition = null)
    }

    fun selectionMatches(query: String): Boolean = query.isNotEmpty() && value.selection.length == query.length &&
        value.text.startsWith(query, value.selection.min)

    private fun replacementText(replacement: String): String {
        val separator = when (preferredNewline) { "crlf" -> "\r\n"; "cr" -> "\r"; else -> "\n" }
        return replacement.replace("\r\n", "\n").replace('\r', '\n').replace("\n", separator)
    }

    fun replaceSelection(query: String, replacement: String) {
        if (busy || !selectionMatches(query) || query == replacement) return
        val start = value.selection.min
        val insert = replacementText(replacement)
        value = TextFieldValue(value.text.replaceRange(start, value.selection.max, insert), TextRange(start + insert.length))
        saved = false
    }

    fun replace(query: String, replacement: String) {
        if (busy || query.isEmpty()) return
        value = TextFieldValue(value.text.replace(query, replacementText(replacement))); saved = false
    }
    fun newline(kind: String) {
        preferredNewline = kind
        val separator = when (kind) { "crlf" -> "\r\n"; "cr" -> "\r"; else -> "\n" }
        value = TextFieldValue(value.text.replace("\r\n", "\n").replace('\r', '\n').replace("\n", separator)); saved = false
    }
    private fun accept(file: RemoteTextFile) {
        baseline = file; latest = null; value = TextFieldValue(file.content); encoding = file.encoding; bom = file.bom
        preferredNewline = file.newline
        unknown = false; failed = false; pendingPath = null; destination = ""
    }
    fun reload() {
        val session = owner ?: return
        val path = verificationPath ?: baseline?.path ?: initialPath ?: destination.trim().takeIf { it.isNotBlank() } ?: return
        launch { version ->
            val result = client.read(session, path)
            verifyOperation(session, version)
            when (result) {
                is ApiResult.Success -> {
                    if (dirty || unknown) {
                        if (result.value.content == value.text && result.value.encoding == encoding && result.value.bom == bom) {
                            accept(result.value); saved = true
                        } else latest = result.value
                    } else accept(result.value)
                }
                else -> failed = true
            }
        }
    }
    fun discardLatest() { latest?.let(::accept) }
    fun compareLatest() { latest?.let { baseline = it; latest = null; unknown = false; failed = false; pendingPath = null } }
    fun save(asNew: Boolean = false) {
        val session = owner ?: return
        if (busy || !valid || unknown || latest != null) return
        val opened = baseline
        val content = value.text
        val format = opened?.copy(encoding = encoding, bom = bom)
        val target = destination.trim()
        val formatEncoding = encoding
        val formatBom = bom
        if ((opened == null || asNew) && target.isBlank()) return
        pendingPath = if (opened == null || asNew) target else opened.path
        launch(write = true) { version ->
            val result = if (opened == null || asNew) client.create(session, target, content, formatEncoding, formatBom)
                else client.save(session, requireNotNull(format), content)
            verifyOperation(session, version)
            when (result) {
                is ApiResult.Success -> { accept(result.value); saved = true }
                is ApiResult.Problem -> {
                    failed = true
                    if (result.status >= 500) unknown = true
                    if (result.status == 409 && opened != null && !asNew) {
                        val current = client.read(session, opened.path)
                        verifyOperation(session, version)
                        when (current) {
                            is ApiResult.Success -> { latest = current.value; failed = false }
                            else -> unknown = true
                        }
                    }
                }
                is ApiResult.Transport -> { failed = true; unknown = true }
            }
        }
    }
    private fun isCurrent(active: SessionState.Active, version: Long) =
        operationVersion == version && owner === active && session.state.value === active

    private suspend fun verifyOperation(active: SessionState.Active, version: Long) {
        currentCoroutineContext().ensureActive()
        if (!isCurrent(active, version)) throw CancellationException("Editor operation changed")
    }

    private fun launch(write: Boolean = false, action: suspend (Long) -> Unit) {
        if (busy) return
        val active = owner ?: return
        val version = ++operationVersion
        busy = true; failed = false; saved = false
        job = viewModelScope.launch {
            try { verifyOperation(active, version); action(version) }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { if (isCurrent(active, version)) { failed = true; if (write) unknown = true } }
            finally { if (isCurrent(active, version)) busy = false }
        }
    }
    fun clear() {
        operationVersion++
        job?.cancel(); job = null; owner = null; initialPath = null
        baseline = null; latest = null; value = TextFieldValue(""); encoding = "utf-8"; bom = false
        destination = ""; busy = false; failed = false; unknown = false; saved = false; pendingPath = null; preferredNewline = null
    }
}
