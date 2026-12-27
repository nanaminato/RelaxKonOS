package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

class DatabaseRepository(private val gateway: RelaxKonGateway, private val session: AuthSession) {
    internal fun current(owner: SessionState.Active) =
        session.state.value === owner && ServerCapabilities.DATABASE in owner.capabilities

    private suspend fun <T> request(owner: SessionState.Active, action: suspend (String, String) -> ApiResult<T>): ApiResult<T> {
        fun verify() {
            if (!current(owner)) throw CancellationException("Database session changed")
        }
        verify()
        val result = session.authenticated { url, token -> verify(); action(url, token) }
        currentCoroutineContext().ensureActive()
        verify()
        return result
    }

    suspend fun instances(owner: SessionState.Active, engine: DatabaseEngine) =
        request(owner) { url, token -> gateway.databaseInstances(url, token, engine) }

    suspend fun test(owner: SessionState.Active, instance: DatabaseInstance): ApiResult<DatabaseProbe> {
        require(instance.canTest)
        return request(owner) { url, token -> gateway.testDatabase(url, token, instance) }
    }

    suspend fun objects(owner: SessionState.Active, connection: DatabaseConnection): ApiResult<DatabaseList<DatabaseObject>> {
        require(connection.instance.canObserve)
        return request(owner) { url, token -> gateway.databaseObjects(url, token, connection) }
    }
}
