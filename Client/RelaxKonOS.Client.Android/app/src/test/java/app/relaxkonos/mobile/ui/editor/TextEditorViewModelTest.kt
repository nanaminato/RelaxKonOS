package app.relaxkonos.mobile.ui.editor

import androidx.compose.ui.text.input.TextFieldValue
import androidx.lifecycle.ViewModelStore
import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.TextEditorRepository
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import kotlinx.coroutines.test.*
import org.junit.Assert.*
import org.junit.Before
import org.junit.After
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class TextEditorViewModelTest {
    private val base = FakeGateway()
    private val reads = mutableListOf<String>()
    private var creates = 0
    private val file = RemoteTextFile("/old", "remote", "a".repeat(64), "utf-8", false, "none")
    private var onRead: suspend (String) -> ApiResult<RemoteTextFile> = { ApiResult.Success(file.copy(path = it)) }
    private var onCreate: suspend () -> ApiResult<RemoteTextFile> = { ApiResult.Transport(null) }
    private var onSave: suspend () -> ApiResult<RemoteTextFile> = { ApiResult.Transport(null) }
    private val gateway = object : RelaxKonGateway by base {
        override suspend fun textFile(serverUrl: String, accessToken: String, path: String): ApiResult<RemoteTextFile> {
            reads += path
            return onRead(path)
        }
        override suspend fun createTextFile(serverUrl: String, accessToken: String, path: String,
            content: String, encoding: String, bom: Boolean): ApiResult<RemoteTextFile> {
            creates++
            return onCreate()
        }
        override suspend fun saveTextFile(serverUrl: String, accessToken: String, file: RemoteTextFile,
            content: String): ApiResult<RemoteTextFile> = onSave()
    }
    private val session = AuthSession(gateway)
    private val store = ViewModelStore()
    private lateinit var editor: TextEditorViewModel
    @Before fun setup() {
        Dispatchers.setMain(StandardTestDispatcher())
        editor = TextEditorViewModel(session, TextEditorRepository(gateway, session))
        store.put("editor", editor)
    }
    @After fun cleanup() { store.clear(); Dispatchers.resetMain() }
    private suspend fun login(): SessionState.Active {
        base.onLogin = { _, _, _ -> ApiResult.Success(loginSession()) }
        session.login(ServerConnectionIdentityRules.direct("https://host.test"), "alice", "pw".toCharArray()) {}
        return session.state.value as SessionState.Active
    }
    @Test fun `both directions follow replace all ranges even for overlapping text`() {
        editor.edit(TextFieldValue("aaaaa"))
        assertEquals(2, editor.matches("aa").count)
        editor.find("aa", backwards = true)
        assertEquals(2, editor.value.selection.min)
        assertEquals(2, editor.matches("aa").current)
        editor.find("aa")
        assertEquals(0, editor.value.selection.min)
        assertTrue(editor.replace("aa", "x"))
        assertEquals("xxa", editor.value.text)
        assertEquals(0, editor.matches("").count)
    }

    @Test fun `oversized replacement preserves the draft and checks byte size before applying`() {
        editor.edit(TextFieldValue("x".repeat(100000)))
        val original = editor.value
        assertFalse(editor.replace("x", "y".repeat(30000)))
        assertFalse(editor.replace("x", "界"))
        assertEquals(original, editor.value)
        assertTrue(editor.replace("x", "a"))
    }

    @Test fun `single replacement respects reversed selection case and preferred line endings`() = runTest {
        editor.start(login(), null)
        editor.newline("crlf")
        editor.edit(TextFieldValue("one ONE one", androidx.compose.ui.text.TextRange(3, 0)))
        editor.find("one")
        assertEquals(8, editor.value.selection.min)
        editor.find("one", backwards = true)
        assertEquals(0, editor.value.selection.min)
        editor.find("one", backwards = true)
        assertEquals(8, editor.value.selection.min)
        editor.replaceSelection("ONE", "wrong")
        assertEquals("one ONE one", editor.value.text)
        editor.edit(editor.value.copy(selection = androidx.compose.ui.text.TextRange(11, 8)))
        editor.replaceSelection("one", "a\nb")
        assertEquals("one ONE a\r\nb", editor.value.text)
        assertEquals(12, editor.value.selection.end)
        assertTrue(editor.value.selection.collapsed)
        assertEquals(0, creates)
    }
    @Test fun `unchanged refresh preserves selection and local format without a conflict`() = runTest {
        editor.start(login(), file.path); advanceUntilIdle()
        val selection = androidx.compose.ui.text.TextRange(5, 1)
        editor.edit(TextFieldValue(file.content, selection))
        editor.reload(); advanceUntilIdle()
        assertEquals(selection, editor.value.selection)
        editor.setBomEnabled(true)
        editor.reload(); advanceUntilIdle()
        assertTrue(editor.bom); assertTrue(editor.dirty); assertNull(editor.latest)
        onRead = { ApiResult.Success(file.copy(version = "b".repeat(64))) }
        editor.reload(); advanceUntilIdle()
        assertEquals("b".repeat(64), editor.latest?.version)
        onRead = { ApiResult.Success(file) }
        editor.reload(); advanceUntilIdle()
        assertNull(editor.latest); assertEquals(selection, editor.value.selection)
        assertTrue(editor.dirty); assertFalse(editor.saved)
    }

    @Test fun `refresh of a new draft preserves content and format until explicit adoption`() = runTest {
        editor.start(login(), null)
        editor.destination = "/new"
        editor.edit(TextFieldValue("local draft")); editor.format("utf-16le")
        editor.reload(); advanceUntilIdle()
        assertEquals("local draft", editor.value.text); assertEquals("utf-16le", editor.encoding); assertTrue(editor.bom)
        assertNull(editor.baseline); assertEquals("remote", editor.latest?.content); assertTrue(editor.dirty)
        assertFalse(editor.busy); assertEquals(0, creates)
        editor.compareLatest()
        assertEquals("local draft", editor.value.text); assertEquals("remote", editor.baseline?.content)
        assertNull(editor.latest); assertTrue(editor.dirty)
    }
    @Test fun `resolved conflict shows comparison but a subsequent read failure remains visible`() = runTest {
        editor.start(login(), "/old"); advanceUntilIdle()
        editor.edit(TextFieldValue("local draft"))
        onSave = { ApiResult.Problem(409, "text-file-changed", null) }
        onRead = { ApiResult.Success(file.copy(path = it, content = "server revision", version = "b".repeat(64))) }
        editor.save(); advanceUntilIdle()
        assertFalse(editor.failed); assertFalse(editor.unknown); assertFalse(editor.busy)
        assertEquals("server revision", editor.latest?.content); assertEquals("local draft", editor.value.text)
        onRead = { ApiResult.Transport(null) }
        editor.reload(); advanceUntilIdle()
        assertTrue(editor.failed); assertFalse(editor.unknown); assertFalse(editor.busy)
        assertEquals("server revision", editor.latest?.content); assertEquals("local draft", editor.value.text)
    }
    @Test fun `known create rejection refreshes a corrected destination rather than the rejected path`() = runTest {
        editor.start(login(), null)
        editor.destination = "/rejected"; editor.edit(TextFieldValue("local"))
        onCreate = { ApiResult.Problem(403, "access-denied", null) }
        editor.save(); advanceUntilIdle()
        assertTrue(editor.failed); assertFalse(editor.unknown); assertNull(editor.verificationPath)
        editor.destination = " /corrected "
        editor.reload(); advanceUntilIdle()
        assertEquals(listOf("/corrected"), reads); assertEquals("local", editor.value.text)
        assertEquals(1, creates)
    }
    @Test fun `unknown save as fixes the verification target and prevents write replay`() = runTest {
        editor.start(login(), "/old"); advanceUntilIdle()
        editor.edit(TextFieldValue("local")); editor.destination = "/new"
        editor.save(true); advanceUntilIdle()
        assertTrue(editor.unknown); assertEquals("/new", editor.verificationPath)
        editor.destination = "/other"; editor.save(true); advanceUntilIdle()
        assertEquals(1, creates)
        editor.reload(); advanceUntilIdle()
        assertEquals(listOf("/old", "/new"), reads); assertEquals("local", editor.value.text)
        assertTrue(editor.unknown); assertEquals("/new", editor.latest?.path)
    }
    @Test fun `matching readback resolves unknown create without another write`() = runTest {
        editor.start(login(), null)
        editor.destination = "/new"; editor.edit(TextFieldValue("local")); editor.format("utf-16le")
        editor.save(); advanceUntilIdle()
        assertTrue(editor.unknown); assertEquals(1, creates)
        onRead = { ApiResult.Success(file.copy(path = it, content = "local", encoding = "utf-16le", bom = true)) }
        editor.reload(); advanceUntilIdle()
        assertFalse(editor.unknown); assertFalse(editor.failed); assertFalse(editor.dirty); assertTrue(editor.saved)
        assertEquals("/new", editor.baseline?.path); assertEquals("", editor.destination)
        assertNull(editor.verificationPath); assertEquals(1, creates)
    }
    @Test fun `late read from a cleared identity cannot replace the new session draft`() = runTest {
        editor.start(login(), null)
        editor.destination = "/old-target"; editor.edit(TextFieldValue("old draft"))
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>()
        onRead = { path ->
            entered.complete(Unit)
            withContext(NonCancellable) { release.await() }
            ApiResult.Success(file.copy(path = path))
        }
        editor.reload(); runCurrent(); entered.await()
        session.clearSession(); runCurrent()
        assertEquals("", editor.value.text); assertEquals("", editor.destination); assertFalse(editor.busy)
        editor.start(login(), null)
        editor.destination = "/new-target"; editor.edit(TextFieldValue("new draft"))
        release.complete(Unit); advanceUntilIdle()
        assertEquals("new draft", editor.value.text); assertEquals("/new-target", editor.destination)
        assertNull(editor.baseline); assertNull(editor.latest); assertFalse(editor.failed); assertFalse(editor.unknown)
        assertEquals(0, creates)
    }
    @Test fun `read exception retains draft while create exception requires verification`() = runTest {
        editor.start(login(), null)
        editor.destination = "/new"; editor.edit(TextFieldValue("local"))
        onRead = { throw IllegalStateException("private detail") }
        editor.reload(); advanceUntilIdle()
        assertTrue(editor.failed); assertFalse(editor.unknown); assertFalse(editor.busy)
        assertEquals("local", editor.value.text); assertEquals("/new", editor.destination)
        onCreate = { throw IllegalStateException("private detail") }
        editor.save(); advanceUntilIdle()
        assertTrue(editor.failed); assertTrue(editor.unknown); assertFalse(editor.busy)
        assertEquals("/new", editor.verificationPath); assertEquals("local", editor.value.text)
        editor.save(); advanceUntilIdle(); assertEquals(1, creates)
    }

    @Test fun `late read cannot populate another file in the same login`() = runTest {
        val active = login()
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>()
        onRead = { path ->
            entered.complete(Unit)
            withContext(NonCancellable) { release.await() }
            ApiResult.Success(file.copy(path = path))
        }
        editor.start(active, "/old"); runCurrent(); entered.await()
        editor.start(active, null)
        editor.destination = "/new"; editor.edit(TextFieldValue("new draft"))
        release.complete(Unit); advanceUntilIdle()
        assertEquals("new draft", editor.value.text); assertEquals("/new", editor.destination)
        assertNull(editor.baseline); assertNull(editor.latest)
        assertFalse(editor.busy); assertFalse(editor.failed); assertFalse(editor.saved)
        assertEquals(listOf("/old"), reads); assertEquals(0, creates)
    }

    @Test fun `late failure cannot unlock a newer read in the same login`() = runTest {
        val active = login()
        val oldEntered = CompletableDeferred<Unit>(); val oldRelease = CompletableDeferred<Unit>()
        val newEntered = CompletableDeferred<Unit>(); val newRelease = CompletableDeferred<Unit>()
        onRead = { path ->
            if (path == "/old") {
                oldEntered.complete(Unit)
                withContext(NonCancellable) { oldRelease.await() }
                throw IllegalStateException("old request detail")
            } else {
                newEntered.complete(Unit); newRelease.await()
                ApiResult.Success(file.copy(path = path))
            }
        }
        editor.start(active, "/old"); runCurrent(); oldEntered.await()
        editor.start(active, "/new"); runCurrent()
        oldRelease.complete(Unit); runCurrent(); newEntered.await()
        assertTrue(editor.busy); assertFalse(editor.failed); assertNull(editor.baseline)
        newRelease.complete(Unit); advanceUntilIdle()
        assertEquals("/new", editor.baseline?.path); assertFalse(editor.busy); assertFalse(editor.failed)
    }

    @Test fun `busy gate blocks duplicate reads before the coroutine is dispatched`() = runTest {
        editor.start(login(), "/old")
        assertTrue(editor.busy)
        editor.reload(); editor.reload()
        advanceUntilIdle()
        assertEquals(listOf("/old"), reads); assertFalse(editor.busy)
        assertEquals("/old", editor.baseline?.path)
    }

    @Test fun `late create receipt cannot mark a reopened editor as saved`() = runTest {
        val active = login()
        editor.start(active, null)
        editor.destination = "/created"; editor.edit(TextFieldValue("old draft"))
        val entered = CompletableDeferred<Unit>(); val release = CompletableDeferred<Unit>()
        onCreate = {
            entered.complete(Unit)
            withContext(NonCancellable) { release.await() }
            ApiResult.Success(file.copy(path = "/created", content = "old draft"))
        }
        editor.save(); runCurrent(); entered.await()
        editor.clear(); editor.start(active, null)
        editor.destination = "/new"; editor.edit(TextFieldValue("new draft"))
        release.complete(Unit); advanceUntilIdle()
        assertEquals("new draft", editor.value.text); assertEquals("/new", editor.destination)
        assertNull(editor.baseline); assertNull(editor.latest)
        assertFalse(editor.saved); assertFalse(editor.unknown); assertFalse(editor.failed)
        assertEquals(1, creates)
    }
}
