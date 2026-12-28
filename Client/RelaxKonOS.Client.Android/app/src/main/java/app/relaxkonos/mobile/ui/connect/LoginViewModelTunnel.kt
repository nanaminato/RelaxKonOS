package app.relaxkonos.mobile.ui.connect

import android.app.Application
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import app.relaxkonos.mobile.AppContainer
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.CredentialGap
import app.relaxkonos.mobile.core.auth.CredentialStatus
import app.relaxkonos.mobile.core.auth.LoginDecision
import app.relaxkonos.mobile.core.auth.OwnerDevicePairingInvitation
import app.relaxkonos.mobile.core.auth.SavedCredentialState
import app.relaxkonos.mobile.core.auth.SelectedLogin
import app.relaxkonos.mobile.core.auth.credentialState
import app.relaxkonos.mobile.core.auth.credentialStatus as credentialStatusOf
import app.relaxkonos.mobile.core.auth.decideLogin
import app.relaxkonos.mobile.core.auth.loginId
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.EndpointDiscoveryResult
import app.relaxkonos.mobile.core.net.ServerEndpointDiscovery
import app.relaxkonos.mobile.data.ReminderKind
import app.relaxkonos.mobile.security.BiometricCapability
import app.relaxkonos.mobile.security.UnlockFailure
import app.relaxkonos.mobile.security.VaultDiagnostics
import app.relaxkonos.mobile.security.VaultKeyInvalidatedException
import app.relaxkonos.mobile.security.VaultKind
import app.relaxkonos.mobile.security.VaultOperation
import app.relaxkonos.mobile.security.VaultRecord
import app.relaxkonos.mobile.security.VaultUnlockMode
import app.relaxkonos.mobile.security.model.SavedLogin
import app.relaxkonos.mobile.ui.common.StatusTone
import app.relaxkonos.mobile.ui.common.UiMessage
import app.relaxkonos.mobile.ui.common.problemMessage
import app.relaxkonos.mobile.ui.common.unlockFailureLabel
import app.relaxkonos.mobile.ui.common.unlockFailureMessage
import app.relaxkonos.mobile.ui.common.withDebugDetail
import app.relaxkonos.mobile.ui.common.withReminder
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch


internal fun LoginViewModel.finishTunnelLogin() {
    if (container.session.state.value is app.relaxkonos.mobile.core.auth.SessionState.Active) tunnel.adopt()
    else tunnel.close()
}
/**
 * Shows a certificate review and waits for the answer.
 *
 * One prompt serves every TLS flow: the address probe, the SSH tunnel, owner-device pairing and
 * owner-device sign-in share one request-scoped prompt slot, so a second copy could only drift.
 */
internal suspend fun LoginViewModel.askCertificateConsent(review: app.relaxkonos.mobile.core.net.CertificateReview): Boolean {
    return kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Main.immediate) { certificateConsent.ask(review) }
}

/**
 * The whole "probe, ask, pin" step, for a flow that has not probed its address yet.
 *
 * The probe is what makes a handshake happen outside the request itself, and the review it leaves
 * behind is what the user answers. Its verdict is ignored on purpose: a probe is an optimization
 * everywhere in this screen and must not become a gate here, so an address that cannot answer a
 * probe still gets to send its request.
 *
 * Named apart from [LoginTunnelController.open]'s own `confirmCertificate` callback, which waits
 * on the same prompt for the SSH host of a managed login.
 */
internal suspend fun LoginViewModel.ensureCertificateTrusted(endpoint: String): Boolean {
    val review = app.relaxkonos.mobile.core.net.ServerCertificateConfirmation.reviewFor(
        ServerEndpointDiscovery.candidates(endpoint),
    ) { ServerEndpointDiscovery.discover(endpoint) } ?: return true
    return askCertificateConsent(review) &&
        app.relaxkonos.mobile.core.net.ServerCertificateConfirmation.consent(review)
}

internal suspend fun LoginViewModel.openLoginTunnel(activity: FragmentActivity, testOnly: Boolean = false) {
    val password = if (tunnel.useServerCredentials) sharedTunnelPassword(activity) ?: throw TunnelCancelledException()
        else passwordText.toCharArray()
    try {
        tunnel.open(activity, serverUrl, identifier, password, testOnly, ::askCertificateConsent)
    } finally { password.fill('\u0000') }
}

/** One connection-vault authorization supplies both SSH and Server authentication. */
internal suspend fun LoginViewModel.sharedTunnelPassword(activity: FragmentActivity): CharArray? {
    if (passwordText.isNotEmpty()) return passwordText.toCharArray()
    val record = storedRecord()
    val mode = vaultUnlockMode
    if (record != null && mode != null) {
        return when (val result = unseal(record, activity, mode)) {
            is VaultOperation.Success -> result.value
            VaultOperation.Cancelled -> null
            is VaultOperation.Failed -> {
                if (result.failure == UnlockFailure.KeyInvalidated) {
                    container.vault.markAllInvalidated(VaultKind.Connection)
                    revision++
                }
                message = unlockFailureMessage(result.failure)
                null
            }
        }
    }
    container.debugCredential(selectedLogin.serviceId, selectedLogin.normalizedIdentifier)?.let { return it }
    message = UiMessage(R.string.login_tunnel_server_password_required)
    focusRequest = LoginField.Password
    return null
}

internal fun LoginViewModel.submitSharedTunnel(activity: FragmentActivity) {
    isLoggingIn = true
    discoveryJob?.cancel()
    discoveryJob = viewModelScope.launch {
        var credential: CharArray? = null
        var handedToLogin = false
        val typed = passwordText.isNotEmpty()
        val record = storedRecord()
        try {
            val password = sharedTunnelPassword(activity) ?: return@launch
            credential = password
            tunnel.open(activity, serverUrl, identifier, password, confirmCertificate = ::askCertificateConsent)
            if (typed) {
                handedToLogin = true
                signInWithTypedPassword(activity, password)
            } else {
                submitUnsealed(selectedLogin, record, password)
            }
        } catch (_: TunnelCancelledException) {
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            tunnel.configurationOpen = true
            message = UiMessage((error as? LoginTunnelFailure)?.messageResource ?: R.string.login_tunnel_failed)
        } finally {
            if (!handedToLogin) {
                credential?.fill('\u0000')
                finishTunnelLogin()
                isLoggingIn = false
            }
        }
    }
}

internal fun LoginViewModel.validateTunnel(): Boolean {
    if (tunnel.invalidPort) {
        connectionDetailsOpen = true
        tunnel.configurationOpen = true
        message = null
        focusRequest = LoginField.TunnelPort
        return false
    }
    if (runCatching { tunnel.profile(serverUrl, identifier) }.isSuccess) return true
    message = UiMessage(R.string.login_tunnel_invalid)
    return false
}

internal fun LoginViewModel.testTunnelConnection(activity: FragmentActivity) {
    if (isLoggingIn || !tunnel.enabled) return
    if (!validateTunnel()) return
    isLoggingIn = true
    viewModelScope.launch {
        try { openLoginTunnel(activity, testOnly = true); message = UiMessage(R.string.login_tunnel_ready) }
        catch (_: TunnelCancelledException) { }
        catch (cancelled: CancellationException) { throw cancelled }
        catch (error: Exception) { tunnel.configurationOpen = true; message = UiMessage((error as? LoginTunnelFailure)?.messageResource ?: R.string.login_tunnel_failed) }
        finally {
            try { tunnel.close() }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { message = UiMessage(R.string.login_tunnel_cleanup_failed) }
            finally { isLoggingIn = false }
        }
    }
}

