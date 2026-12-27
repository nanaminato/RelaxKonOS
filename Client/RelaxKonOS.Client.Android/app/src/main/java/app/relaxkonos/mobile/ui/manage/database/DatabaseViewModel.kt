package app.relaxkonos.mobile.ui.manage.database

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.DatabaseRepository
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

internal enum class DatabaseError { Changed, Denied, Unavailable, Authentication, Failed }

internal data class DatabaseState(
    val owner: SessionState.Active? = null,
    val engine: DatabaseEngine = DatabaseEngine.PostgreSql,
    val inventory: DatabaseList<DatabaseInstance>? = null,
    val selected: DatabaseInstance? = null,
    val connection: DatabaseConnection? = null,
    val objects: DatabaseList<DatabaseObject>? = null,
    val busy: Boolean = false,
    val error: DatabaseError? = null,
)

internal class DatabaseViewModel(session: AuthSession, private val repository: DatabaseRepository) : ViewModel() {
    var state by mutableStateOf(DatabaseState())
        private set
    private var operation: Job? = null
    private var generation = 0L

    init {
        viewModelScope.launch {
            session.state.collect { if (state.owner !== it) clear() }
        }
    }

    fun clear() {
        generation++
        operation?.cancel()
        operation = null
        state = DatabaseState()
    }

    fun refresh(owner: SessionState.Active, engine: DatabaseEngine) {
        if (!repository.current(owner)) return
        request(DatabaseState(owner, engine), { repository.instances(owner, engine) }) { rows ->
            copy(inventory = rows)
        }
    }

    fun select(instance: DatabaseInstance?) {
        val current = state
        val owner = current.owner ?: return
        if (!repository.current(owner) || instance != null && current.inventory?.rows?.contains(instance) != true) return
        generation++
        operation?.cancel()
        state = current.copy(selected = instance, connection = null, objects = null, busy = false, error = null)
    }

    fun test(instance: DatabaseInstance) {
        val current = state
        val owner = current.owner ?: return
        if (current.busy || current.selected !== instance || !instance.canTest) return
        request(current.copy(connection = null, objects = null), { repository.test(owner, instance) }) { result ->
            when {
                result.connection?.instance === instance -> copy(connection = result.connection)
                result.state == "authRequired" -> copy(error = DatabaseError.Authentication)
                else -> copy(error = DatabaseError.Failed)
            }
        }
    }

    fun read(connection: DatabaseConnection) {
        val current = state
        val owner = current.owner ?: return
        if (current.busy || current.connection !== connection || !connection.instance.canObserve) return
        request(current.copy(objects = null), { repository.objects(owner, connection) }) { rows -> copy(objects = rows) }
    }

    private fun <T> request(
        initial: DatabaseState, load: suspend () -> ApiResult<T>, accept: DatabaseState.(T) -> DatabaseState,
    ) {
        val owner = requireNotNull(initial.owner)
        if (!repository.current(owner)) return
        val ticket = ++generation
        operation?.cancel()
        val clean = initial.copy(error = null)
        state = clean.copy(busy = true)
        operation = viewModelScope.launch {
            val result = try { load() }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { ApiResult.Transport(null) }
            if (generation != ticket || !repository.current(owner)) return@launch
            state = when (result) {
                is ApiResult.Success -> clean.accept(result.value)
                is ApiResult.Problem -> DatabaseState(owner, initial.engine, error = when (result.status) {
                    401, 403 -> DatabaseError.Denied
                    409 -> DatabaseError.Changed
                    else -> DatabaseError.Unavailable
                })
                is ApiResult.Transport -> DatabaseState(owner, initial.engine, error = DatabaseError.Unavailable)
            }
        }
    }
}
