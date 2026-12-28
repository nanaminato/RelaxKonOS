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

/** The field a rejected click pointed at. One-shot: the screen focuses it, then clears the request. */
enum class LoginField { Server, TunnelPort, Identifier, Password }

/** The address field's non-secret endpoint discovery feedback. */
enum class EndpointDiscoveryState { Idle, Checking, Found, InvalidAddress, Unavailable }

/**
 * Shared sign-in state for the recent-server summary and expanded form.
 *
 * Four independent facts are held apart, exactly as the design requires
 * (`LoginCredentials.Design.md` §2, §4): who is being signed in as
 * ([selectedLogin]), whether a password is stored and usable ([savedCredentialState]), whether this
 * device may unseal it ([vaultUnlockMode]), and what the user typed *this time* ([passwordText]).
 * Nothing here is derived from the password field, and the field is never filled from the vault.
 *
 * One password is ever in flight. It is converted to a `CharArray` the moment the click is decided, the
 * text field is cleared immediately, and the array is zeroed once the request has finished — whichever
 * way it finished. Nothing derived from it is persisted.
 */
class LoginViewModel(application: Application) : AndroidViewModel(application) {
    internal val certificateConsent = CertificateConsentWaiter()
    val certificatePrompt: CertificateConsentRequest? get() = certificateConsent.current
    fun answerCertificate(request: CertificateConsentRequest, accept: Boolean) { certificateConsent.answer(request, accept) }
    internal val container: AppContainer get() = getApplication<RelaxKonApplication>().container

    internal var revision by mutableStateOf(0)
    private val initialLogin = container.profiles.recent()
    private val initialTunnel = container.loginTunnels.all().firstOrNull { it.serviceId == initialLogin?.serviceId }
    val tunnel = LoginTunnelController(container).also { controller -> initialTunnel?.let(controller::select) }

    var serverUrl by mutableStateOf(initialTunnel?.remoteUrl ?: initialLogin?.directServerUrl.orEmpty())
    var identifier by mutableStateOf(initialLogin?.identifier.orEmpty())

    /** Only ever what was typed this time. A saved password is never written here (§3, §6.2). */
    var passwordText by mutableStateOf("")

    /** Exact base64 JSON payload produced by the already-enrolled Windows controller. */
    var ownerDevicePairingCode by mutableStateOf("")

    var rememberCredential by mutableStateOf(true)
    var isLoggingIn by mutableStateOf(false)
    var message by mutableStateOf<UiMessage?>(null)
    var connectionsOpen by mutableStateOf(false)
    var connectionDetailsOpen by mutableStateOf(initialLogin == null)
    var useManualPassword by mutableStateOf(false)

    val savedLoginName: String get() = managedHostName ?: logins.firstOrNull {
        it.serviceId == (selectedManagedServiceId ?: selectedLogin.serviceId) && it.identifier == identifier
    }?.displayName ?: serverUrl.ifBlank { getApplication<Application>().getString(R.string.desktop_saved_server) }

    val managedLoginSelected: Boolean get() = selectedManagedServiceId != null
    internal var selectedManagedServiceId by mutableStateOf<String?>(null)

    /**
     * The host name of the managed login currently in the form, or `null` for a direct one.
     *
     * A managed login's stable identity is an installation id, so there is no server address to fill in:
     * its local tunnel address exists only once the SSH tunnel is open. The form therefore names the host
     * and says where the tunnel is established, instead of showing an invented address or a blank field.
     */
    var managedHostName by mutableStateOf<String?>(null)
        internal set

    var endpointDiscoveryState by mutableStateOf(EndpointDiscoveryState.Idle)
        internal set

    var focusRequest by mutableStateOf<LoginField?>(null)
        internal set

    /**
     * Identities whose saved password was authorized in this process under the device-unlock window
     * (D3). While the Keystore key is inside its five-minute window, signing in again needs no second
     * confirmation; per-use mode never consults this set, because there every unseal must be authorized
     * on its own (§4.3).
     */
    internal var windowUnlocked: Set<String> = emptySet()
    internal var discoveryJob: Job? = null
    private var hostLookupJob: Job? = null

    /** The identity the form currently describes, i.e. the `(Service, Username)` pair (§2.1). */
    val selectedLogin: SelectedLogin get() = if (tunnel.enabled) {
        val connection = tunnel.identity ?: runCatching {
            val profile = tunnel.profile(serverUrl, identifier)
            app.relaxkonos.mobile.servercenter.ServerConnectionIdentity(
                app.relaxkonos.mobile.servercenter.ServerServiceIdKind.SshTunnelProfile, profile.serviceId, profile.remoteUrl)
        }.getOrNull()
        if (connection == null) SelectedLogin.direct("", identifier) else SelectedLogin.resolved(connection, identifier)
    } else SelectedLogin.direct(serverUrl, identifier)

    /** How this device can unseal a credential right now, or `null` when it cannot unseal anything. */
    val vaultUnlockMode: VaultUnlockMode? get() = container.unlockMode(VaultKind.Connection)

    val logins: List<SavedLogin> get() = revision.let { container.profiles.all() }

    /** Paired Windows controllers are independent of password login records and stay discoverable here. */
    val pairedOwnerDeviceServiceIds: List<String>
        get() = revision.let {
            container.ownerDeviceKeys.registrations().map { it.serviceId }.distinct().sorted()
        }

    /**
     * Whether the debug-only plaintext store may stand in for the vault.
     *
     * Three conditions, all necessary: a debug build (`AppContainer` builds no store otherwise), a
     * device with **no lock screen at all** — the one case where `AndroidKeyStore` cannot create a
     * user-authentication key, so the vault genuinely cannot exist — and the fingerprint master switch
     * left on, because turning it off means "no password is stored at all". It is never a shortcut on a
     * device that could use the vault.
     */
    val debugFallbackAvailable: Boolean
        get() = container.debugCredentials != null &&
            container.appearance.fingerprintEnabled &&
            container.biometricCapability() == BiometricCapability.None

    /** Whether the debug store holds the password for the identity currently in the form. */
    private fun debugCredentialExists(): Boolean {
        val login = selectedLogin
        return login.isComplete &&
            container.hasDebugCredential(login.serviceId, login.normalizedIdentifier)
    }

    /**
     * The saved-credential line for one identity, and the single place the debug fallback is folded in.
     *
     * Both the form and the connection list read this, so the row label and the field's status line can
     * never disagree about whether a password is stored. A usable vault record always wins, and an
     * invalidated one is never papered over: see [app.relaxkonos.mobile.core.auth.credentialState].
     */
    fun savedCredentialStatus(serviceId: String, identifier: String): CredentialStatus {
        val mode = container.unlockMode(VaultKind.Connection)
        val vaultState = credentialState(container.vault.record(VaultKind.Connection, serviceId, identifier), mode)
        val fromDebugStore = debugFallbackAvailable &&
            container.hasDebugCredential(serviceId, identifier) &&
            vaultState != SavedCredentialState.Available &&
            vaultState != SavedCredentialState.Invalidated
        return credentialStatusOf(credentialState(vaultState, fromDebugStore), mode, fromDebugFallback = fromDebugStore)
    }

    /** Whether the credential the sign-in button will use comes out of the debug store. */
    internal val usingDebugFallback: Boolean
        get() = debugFallbackAvailable && debugCredentialExists() &&
            credentialStatus == CredentialStatus.SavedInDebugBuild

    /** Whether the identity in the form has a saved password, and whether it can be used right now. */
    val savedCredentialState: SavedCredentialState
        get() = revision.let {
            credentialState(
                credentialState(storedRecord(), container.unlockMode(VaultKind.Connection)),
                usingDebugFallback,
            )
        }

    /** The line rendered beside the password field. Never the password, only the fact. */
    val credentialStatus: CredentialStatus
        get() = revision.let { savedCredentialStatus(selectedLogin.serviceId, selectedLogin.normalizedIdentifier) }

    /** What the sign-in button will do on this click. */
    val decision: LoginDecision?
        get() = decideLogin(selectedLogin, passwordText, savedCredentialState, isLoggingIn)

    /** A key is bound to the normalized server identity, never to an editable display string. */
    val ownerDeviceSignInAvailable: Boolean
        get() = directConnection()?.let(container.ownerDevices::isPaired) == true

    fun changeServer(value: String) {
        selectedManagedServiceId = null
        discoveryJob?.cancel()
        // Typing an address means the form now describes a direct server, so it stops being a managed
        // selection: the host name and the "establish a tunnel" notice must not outlive that.
        managedHostName = null
        serverUrl = value
        endpointDiscoveryState = EndpointDiscoveryState.Idle
    }

    fun changeIdentifier(value: String) {
        identifier = value
    }

    fun changePassword(value: String) {
        passwordText = value
    }

    fun changeOwnerDevicePairingCode(value: String) {
        if (isLoggingIn || container.activeSession != null) return
        ownerDevicePairingCode = value
        message = null
    }

    fun dismissMessage() {
        message = null
    }

    fun openConnections() {
        if (isLoggingIn || endpointDiscoveryState == EndpointDiscoveryState.Checking) return
        connectionsOpen = true
        refreshHostOperatingSystems()
    }

    /** Clears the previous session's form state before selecting a login or opening the picker. */
    fun switchLogin(activity: FragmentActivity, login: SavedLogin?) {
        clearSessionInput()
        if (login == null) openConnections() else connectSavedLogin(activity, login)
    }

    fun clearSessionInput() {
        discoveryJob?.cancel()
        hostLookupJob?.cancel()
        passwordText = ""
        ownerDevicePairingCode = ""
        windowUnlocked = emptySet()
        message = null
        focusRequest = null
        useManualPassword = false
        endpointDiscoveryState = EndpointDiscoveryState.Idle
        connectionsOpen = false
        revision++
    }

    fun closeConnections() {
        connectionsOpen = false
        // The list is gone, so an answer nobody will see is not worth a socket.
        hostLookupJob?.cancel()
    }

    /**
     * Refreshes every directly reachable host when the picker opens, including previously known marks.
     * The list stays usable while looking up, and failures retain the last observed mark.
     */
    internal fun refreshHostOperatingSystems() {
        hostLookupJob?.cancel()
        hostLookupJob = viewModelScope.launch {
            val stored = container.hostOperatingSystems.resolve(
                container.profiles.all().map { it.serviceId } + pairedOwnerDeviceServiceIds,
            )
            if (stored > 0) revision++
        }
    }

    fun consumeFocusRequest() {
        focusRequest = null
    }

    /**
     * Switches to another saved identity.
     *
     * Clearing the password field and forgetting any window authorization is the whole job: switching is
     * not a credential event, so nothing is read, nothing is deleted, and no prompt is raised. The
     * authorization happens later, when the saved password is actually needed (§7.1).
     */
    fun select(login: SavedLogin) {
        if (login.serviceIdKind == app.relaxkonos.mobile.servercenter.ServerServiceIdKind.SshTunnelProfile) {
            val profile = tunnel.profiles.firstOrNull { it.serviceId == login.serviceId }
            if (profile == null) { connectionDetailsOpen = true; message = UiMessage(R.string.login_tunnel_missing); return }
            applySelection(LoginSelection.Tunnel(profile, login.identifier))
            windowUnlocked = windowUnlocked - loginIdOf(login.serviceId, login.identifier)
            return
        }
        val directUrl = login.directServerUrl
        if (directUrl == null) {
            selectManaged(login)
            return
        }
        applySelection(LoginSelection.Direct(directUrl, login.identifier))
        windowUnlocked = windowUnlocked - loginIdOf(login.serviceId, login.identifier)
    }

    /**
     * Puts a picked identity into the form, transport included.
     *
     * Every field that describes *this* identity is written here, so no selection path can inherit the
     * previous one. That inheritance is how the paired-device key came to demand a login identity it
     * never uses: its row filled the address but left the SSH tunnel switched on, and the tunnel had
     * silently made the form describe a tunnel profile instead of the paired server, so the key sign-in
     * refused with "enter the server address and login identity" (`LoginCredentials.Design.md` §6.3).
     */
    internal fun applySelection(selection: LoginSelection) {
        selectedManagedServiceId = null
        connectionDetailsOpen = false
        useManualPassword = false
        when (selection) {
            is LoginSelection.Tunnel -> tunnel.select(selection.profile)
            is LoginSelection.Direct, is LoginSelection.Managed -> tunnel.enabled = false
        }
        managedHostName = (selection as? LoginSelection.Managed)?.hostDisplayName
        serverUrl = selection.serverUrl
        identifier = selection.identifier
        passwordText = ""
        // The address field now describes another identity, so a verdict reached for the previous one
        // must not outlive it: it would explain a later failure with an address nobody is using.
        endpointDiscoveryState = EndpointDiscoveryState.Idle
        message = null
        focusRequest = null
        connectionsOpen = false
    }

    /**
     * Opens a saved login directly. A password-backed record continues through the normal decision
     * table; an absent or unusable password leaves this selected identity in the form for editing.
     */
    fun connectSavedLogin(activity: FragmentActivity, login: SavedLogin) {
        if (isLoggingIn) return
        select(login)
        if (login.serviceIdKind == app.relaxkonos.mobile.servercenter.ServerServiceIdKind.SshTunnelProfile && selectedLogin.serviceId != login.serviceId) return
        if (login.directServerUrl != null || login.serviceIdKind == app.relaxkonos.mobile.servercenter.ServerServiceIdKind.SshTunnelProfile) {
            submitLogin(activity)
        }
    }

    /** Selects a paired Windows 10/11 owner device and starts its nonce-signature sign-in. */
    fun connectOwnerDevice(activity: FragmentActivity, serviceId: String) {
        if (isLoggingIn) return
        val connection = runCatching {
            app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules.direct(serviceId)
        }.getOrNull()
        if (connection == null || !container.ownerDevices.isPaired(connection)) {
            message = UiMessage(R.string.owner_device_not_paired)
            return
        }
        // The row decides the transport, exactly as a saved password does: a device key is spent over a
        // direct connection to its paired server, and an SSH tunnel is a separate service id that could
        // never hold this key. Only the address is filled in — the key replaces the password identity.
        applySelection(LoginSelection.Direct(connection.effectiveBaseUrl, ""))
        signInWithOwnerDevice(activity)
    }

    /**
     * Selects a managed login: resolves its host through the server centre and explains what comes next.
     *
     * The host lookup is by installation id, never by address text, so two installations that happen to
     * share an IP are never merged. Nothing is filled into the address field on purpose — a managed login
     * has no persistable server address, and its loopback address only exists after
     * [app.relaxkonos.mobile.servercenter.ManagedLoginTunnelRules.bind] has a tunnel to bind.
     *
     * A missing host record is reported as exactly that, rather than as a generic "address unavailable",
     * which would misread "this device has no host record" as a network problem.
     */
    private fun selectManaged(login: SavedLogin) {
        val host = container.managedLogins.hostFor(login.serviceId)
        applySelection(LoginSelection.Managed(host?.displayName, login.identifier))
        selectedManagedServiceId = login.serviceId
        windowUnlocked = windowUnlocked - loginIdOf(login.serviceId, login.identifier)
        message = if (host == null) {
            UiMessage(R.string.login_managed_host_missing)
        } else {
            UiMessage(R.string.login_managed_tunnel_required, listOf(host.displayName))
        }
    }

    init { initialLogin?.let(::select) }

    /** Removes only this phone's pairing, without contacting the server or deleting password logins. */
    fun deleteOwnerDevice(serviceId: String) {
        if (isLoggingIn) throw IllegalStateException("Sign-in is in progress.")
        try {
            container.ownerDeviceKeys.remove(serviceId)
        } finally {
            revision++
        }
    }

    /** "Forget the password": drops the credential, keeps the login (§6.3). */
    fun forgetPassword(login: SavedLogin) {
        container.vault.delete(VaultKind.Connection, login.serviceId, login.identifier)
        container.forgetDebugCredential(login.serviceId, login.identifier)
        container.profiles.setHasSavedCredential(login.serviceId, login.identifier, false)
        windowUnlocked = windowUnlocked - loginIdOf(login.serviceId, login.identifier)
        message = null
        revision++
    }

    /** "Delete login record": drops the credential *and* this login, and no other account on it (§6.3). */
    fun deleteLogin(login: SavedLogin) {
        container.vault.delete(VaultKind.Connection, login.serviceId, login.identifier)
        container.forgetDebugCredential(login.serviceId, login.identifier)
        container.profiles.remove(login.serviceId, login.identifier)
        windowUnlocked = windowUnlocked - loginIdOf(login.serviceId, login.identifier)
        revision++
        if ((selectedLogin.serviceId == login.serviceId || selectedManagedServiceId == login.serviceId) && identifier == login.identifier) {
            selectedManagedServiceId = null
            managedHostName = null
            tunnel.enabled = false
            connectionDetailsOpen = true
            serverUrl = ""
            identifier = ""
            passwordText = ""
        }
    }

    /**
     * The single entry point of the sign-in button.
     *
     * The button has no mode: this is the decision table of §5.1, and the button's label is derived from
     * the same table, so there is no second path that could fail to fall back to the first.
     *
     * The address is resolved first, but resolution is an **optimization and never a gate**. A probe
     * cannot see everything the request can — an endpoint that answers `OPTIONS` oddly, a proxy, a
     * captive portal, a stored address whose scheme or port no longer matches the server — and treating
     * its verdict as a precondition meant the credentials the user had just typed were never sent at
     * all, which reads exactly like "the correct password does not work". The verdict is kept and used
     * to choose the sentence a transport failure shows; the request itself is always attempted.
     */
    fun submit(activity: FragmentActivity) = submitLogin(activity)
    fun pairOwnerDevice(activity: FragmentActivity, payload: String) = pairOwnerDeviceInvitation(activity, payload)
    fun signInWithOwnerDevice(activity: FragmentActivity) = signInWithOwnerDeviceFlow(activity)
    fun testTunnel(activity: FragmentActivity) = testTunnelConnection(activity)

    /**
     * Probes the address after it loses focus, purely to give early feedback.
     *
     * It raises no message of its own: leaving a field is not an action yet, and the click is where an
     * answer belongs. A newer edit always cancels the older probe.
     */
    fun discoverServerEndpoint() {
        if (tunnel.enabled) return
        val entered = serverUrl
        if (entered.isBlank() || isLoggingIn) return

        discoveryJob?.cancel()
        endpointDiscoveryState = EndpointDiscoveryState.Checking
        discoveryJob = viewModelScope.launch { resolve(entered) }
    }

    /**
     * One probe, applied only while the field still holds the text that was probed.
     *
     * A stale verdict overwriting a newer address would send the request somewhere the user did not
     * type, so the guard is not cosmetic.
     */
    internal suspend fun resolve(entered: String) {
        var result = ServerEndpointDiscovery.discover(entered)
        val review = app.relaxkonos.mobile.core.net.ServerCertificateConfirmation.pending(ServerEndpointDiscovery.candidates(entered))
        if (review != null && serverUrl == entered) {
            if (askCertificateConsent(review) && serverUrl == entered) {
                if (app.relaxkonos.mobile.core.net.ServerCertificateConfirmation.consent(review))
                    result = ServerEndpointDiscovery.discover(entered)
                else message = UiMessage(R.string.login_server_unavailable)
            }
        }
        if (serverUrl == entered) {
            when (result) {
                is EndpointDiscoveryResult.Found -> {
                    serverUrl = result.serverUrl
                    endpointDiscoveryState = EndpointDiscoveryState.Found
                }

                EndpointDiscoveryResult.InvalidAddress -> endpointDiscoveryState = EndpointDiscoveryState.InvalidAddress

                EndpointDiscoveryResult.Unavailable -> endpointDiscoveryState = EndpointDiscoveryState.Unavailable
            }
        }
        VaultDiagnostics.trace(
            "login.discovery",
            when (result) {
                is EndpointDiscoveryResult.Found -> "found"
                EndpointDiscoveryResult.InvalidAddress -> "invalid-address"
                EndpointDiscoveryResult.Unavailable -> "unavailable"
            },
        )
    }

    internal fun promptTitle() = getApplication<Application>().getString(R.string.vault_unlock_title)
    internal fun promptSubtitle(target: String) =
        getApplication<Application>().getString(R.string.vault_unlock_subtitle, target)

    internal fun promptCancel() = getApplication<Application>().getString(R.string.common_cancel)

    internal fun saveTitle() = getApplication<Application>().getString(R.string.vault_save_connection_title)

    internal fun saveSubtitle(target: String) =
        getApplication<Application>().getString(R.string.vault_save_connection_subtitle, target)

    override fun onCleared() {
        try { tunnel.close() }
        catch (_: Exception) { container.showNotice(UiMessage(R.string.login_tunnel_cleanup_failed)) }
        finally {
            try { tunnel.clearCredential() }
            finally { super.onCleared() }
        }
    }
}
