package app.relaxkonos.mobile.ui.more

import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.AppContainer
import app.relaxkonos.mobile.core.auth.credentialState
import app.relaxkonos.mobile.core.auth.credentialStatus
import app.relaxkonos.mobile.core.auth.CredentialStatus
import app.relaxkonos.mobile.security.VaultKind
import app.relaxkonos.mobile.security.model.SavedLogin

/** Keeps login records and their stored credentials consistent after a confirmed action. */
internal interface ConnectionsActions {
    val logins: List<SavedLogin>
    fun isCurrentSession(expected: SessionState.Active?): Boolean
    suspend fun resolvePlatforms(): Int
    fun status(login: SavedLogin): CredentialStatus
    fun forgetPassword(login: SavedLogin)
    fun delete(login: SavedLogin)
}

internal class ConnectionsController(private val container: AppContainer) : ConnectionsActions {
    override fun isCurrentSession(expected: SessionState.Active?) = container.activeSession === expected

    override val logins get() = container.profiles.all()

    override suspend fun resolvePlatforms() = container.hostOperatingSystems.resolve(
        logins.map { it.serviceId }, container.activeSession,
    )

    override fun status(login: SavedLogin) = container.unlockMode(VaultKind.Connection).let { mode ->
        val record = container.vault.record(VaultKind.Connection, login.serviceId, login.identifier)
        val status = credentialStatus(credentialState(record, mode), mode)
        // A debug credential may still need removal even when sign-in fallback is unavailable.
        if (status == CredentialStatus.None && container.hasDebugCredential(login.serviceId, login.identifier))
            CredentialStatus.SavedInDebugBuild else status
    }

    override fun forgetPassword(login: SavedLogin) {
        removeCredential(login)
        container.profiles.setHasSavedCredential(login.serviceId, login.identifier, false)
    }

    override fun delete(login: SavedLogin) {
        removeCredential(login)
        container.profiles.remove(login.serviceId, login.identifier)
    }

    private fun removeCredential(login: SavedLogin) {
        container.vault.delete(VaultKind.Connection, login.serviceId, login.identifier)
        container.forgetDebugCredential(login.serviceId, login.identifier)
    }
}
