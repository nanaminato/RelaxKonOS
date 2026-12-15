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
    init { app.relaxkonos.mobile.core.net.ServerCertificateTrust.initialize(application) }
    private val certificateConsent = CertificateConsentWaiter()
    val certificatePrompt: CertificateConsentRequest? get() = certificateConsent.current
    fun answerCertificate(request: CertificateConsentRequest, accept: Boolean) { certificateConsent.answer(request, accept) }
    private val container: AppContainer get() = getApplication<RelaxKonApplication>().container

    private var revision by mutableStateOf(0)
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
    private var selectedManagedServiceId by mutableStateOf<String?>(null)

    /**
     * The host name of the managed login currently in the form, or `null` for a direct one.
     *
     * A managed login's stable identity is an installation id, so there is no server address to fill in:
     * its local tunnel address exists only once the SSH tunnel is open. The form therefore names the host
     * and says where the tunnel is established, instead of showing an invented address or a blank field.
     */
    var managedHostName by mutableStateOf<String?>(null)
        private set

    var endpointDiscoveryState by mutableStateOf(EndpointDiscoveryState.Idle)
        private set

    var focusRequest by mutableStateOf<LoginField?>(null)
        private set

    /**
     * Identities whose saved password was authorized in this process under the device-unlock window
     * (D3). While the Keystore key is inside its five-minute window, signing in again needs no second
     * confirmation; per-use mode never consults this set, because there every unseal must be authorized
     * on its own (§4.3).
     */
    private var windowUnlocked: Set<String> = emptySet()
    private var discoveryJob: Job? = null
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
    private val usingDebugFallback: Boolean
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
    private fun refreshHostOperatingSystems() {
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
    private fun applySelection(selection: LoginSelection) {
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
            submit(activity)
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
    fun submit(activity: FragmentActivity) {
        if (isLoggingIn) return
        if (tunnel.enabled) {
            if (!validateTunnel()) return
            when (decision) {
                is LoginDecision.ManualPassword, LoginDecision.UnlockSavedCredential -> Unit
                else -> { submitResolved(activity); return }
            }
            if (tunnel.useServerCredentials) {
                submitSharedTunnel(activity)
                return
            }
            isLoggingIn = true
            discoveryJob?.cancel()
            discoveryJob = viewModelScope.launch {
                try {
                    openLoginTunnel(activity)
                    isLoggingIn = false
                    submitResolved(activity)
                } catch (_: TunnelCancelledException) {
                    isLoggingIn = false
                } catch (cancelled: CancellationException) {
                    isLoggingIn = false; throw cancelled
                } catch (error: Exception) {
                    isLoggingIn = false
                    connectionDetailsOpen = true
                    tunnel.configurationOpen = true
                    message = UiMessage((error as? LoginTunnelFailure)?.messageResource ?: R.string.login_tunnel_failed)
                }
            }
            return
        }
        val entered = serverUrl
        // Discovery can change which saved credential applies, but cannot supply an account.
        if (entered.isBlank() || identifier.isBlank() ||
            (endpointDiscoveryState == EndpointDiscoveryState.Found && passwordText.isBlank() &&
                decision is LoginDecision.RequirePassword)
        ) {
            submitResolved(activity)
            return
        }

        discoveryJob?.cancel()
        endpointDiscoveryState = EndpointDiscoveryState.Checking
        discoveryJob = viewModelScope.launch {
            resolve(entered)
            if (ServerEndpointDiscovery.candidates(entered).any { app.relaxkonos.mobile.core.net.ServerCertificateTrust.review(it) != null }) return@launch
            submitResolved(activity)
        }
    }

    /**
     * Enrols this Android Keystore key with the one-time invitation created on the Windows host.
     *
     * The invitation names its server, so that origin's certificate is confirmed first: the gateway
     * cannot answer a request its own handshake already rejected, and this screen has no other way to
     * offer the trust decision. Nothing is sent — neither the invitation token nor the new public key
     * — until the user has answered.
     */
    fun pairOwnerDevice(activity: FragmentActivity, payload: String) {
        if (isLoggingIn || container.activeSession != null) return
        if (payload.isBlank()) {
            message = UiMessage(R.string.owner_device_pairing_code_required)
            return
        }
        // Parsed here only to learn which origin must be trusted before anything is sent; enrolment
        // parses the very same payload again through the same parser, so no second code format exists.
        val invitation = runCatching { OwnerDevicePairingInvitation.parse(payload) }.getOrElse {
            message = UiMessage(R.string.owner_device_pairing_invalid)
            return
        }
        isLoggingIn = true
        message = null
        viewModelScope.launch {
            try {
                if (!ensureCertificateTrusted(invitation.serverUrl)) {
                    message = UiMessage(R.string.login_certificate_declined, tone = StatusTone.Info)
                    return@launch
                }
                when (val paired = container.ownerDevices.pair(payload)) {
                    is ApiResult.Success -> {
                        applySelection(LoginSelection.Direct(paired.value.effectiveBaseUrl, ""))
                        // The enrolment request itself answered over this exact address, so the endpoint
                        // is known to be reachable — stronger evidence than a probe would be.
                        endpointDiscoveryState = EndpointDiscoveryState.Found
                        ownerDevicePairingCode = ""
                        signInWithOwnerDevice(activity, paired.value)
                    }
                    is ApiResult.Problem -> message = loginProblemMessage(paired)
                    is ApiResult.Transport -> message = loginTransportMessage(paired)
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: IllegalArgumentException) {
                message = UiMessage(R.string.owner_device_pairing_invalid)
            } catch (error: Exception) {
                message = UiMessage(R.string.error_generic)
                    .withDebugDetail(error.message ?: error::class.java.simpleName)
            } finally {
                isLoggingIn = false
            }
        }
    }

    /** Signs the server nonce with the private key that Android Keystore keeps on this device. */
    fun signInWithOwnerDevice(activity: FragmentActivity) {
        val connection = directConnection()
        if (connection == null) {
            message = UiMessage(R.string.login_missing_fields)
            focusRequest = LoginField.Server
            return
        }
        if (!container.ownerDevices.isPaired(connection)) {
            message = UiMessage(R.string.owner_device_not_paired)
            return
        }
        isLoggingIn = true
        message = null
        viewModelScope.launch {
            try {
                signInWithOwnerDevice(activity, connection)
            } catch (cancellation: CancellationException) {
                throw cancellation
            } catch (error: Exception) {
                message = UiMessage(R.string.error_generic)
                    .withDebugDetail(error.message ?: error::class.java.simpleName)
            } finally {
                isLoggingIn = false
            }
        }
    }

    /**
     * Confirms the origin's certificate, then spends the nonce.
     *
     * The challenge is the first HTTPS request this flow makes, so this is the only place the trust
     * decision can be offered before it; without it a self-signed server answered with a generic
     * network failure and the user had no way to accept the certificate.
     */
    private suspend fun signInWithOwnerDevice(activity: FragmentActivity, connection: app.relaxkonos.mobile.servercenter.ServerConnectionIdentity) {
        if (!ensureCertificateTrusted(connection.effectiveBaseUrl)) {
            message = UiMessage(R.string.login_certificate_declined, tone = StatusTone.Info)
            return
        }
        when (val result = container.session.loginWithOwnerDevice(connection, activity)) {
            is ApiResult.Success -> {
                // Keep the normalized server address in the ordinary connection list. It records no
                // secret and lets the paired-device button remain discoverable after process death.
                rememberLogin(SelectedLogin.resolved(connection, result.value.userName))
            }
            is ApiResult.Problem -> message = loginProblemMessage(result)
            is ApiResult.Transport -> message = loginTransportMessage(result)
        }
    }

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
    private suspend fun resolve(entered: String) {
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

    private fun submitResolved(activity: FragmentActivity) {
        val plan = decision
        // The decision is the first thing worth having in a log: "the click did nothing" and "the click
        // signed in with something else" are different bugs, and only this line tells them apart.
        VaultDiagnostics.trace(
            "login.decision",
            when (plan) {
                null -> "ignored, a sign-in is already in flight"
                is LoginDecision.ManualPassword -> "manual password"
                LoginDecision.UnlockSavedCredential -> "stored credential"
                is LoginDecision.RequirePassword -> "password required (${plan.gap})"
                is LoginDecision.MissingFields -> "missing fields"
            },
        )
        when (plan) {
            // A sign-in is already in flight: the click is ignored rather than queued.
            null -> Unit

            is LoginDecision.MissingFields -> {
                message = UiMessage(R.string.login_missing_fields)
                connectionDetailsOpen = true
                focusRequest = if (plan.server) LoginField.Server else LoginField.Identifier
            }

            is LoginDecision.RequirePassword -> {
                message = when (plan.gap) {
                    CredentialGap.Absent -> UiMessage(R.string.login_password_required)
                    CredentialGap.Unavailable -> UiMessage(R.string.login_saved_password_unavailable)
                    CredentialGap.Invalidated -> UiMessage(R.string.login_saved_password_invalidated)
                }
                useManualPassword = true
                focusRequest = LoginField.Password
            }

            is LoginDecision.ManualPassword -> signInWithTypedPassword(activity, plan.password)

            LoginDecision.UnlockSavedCredential -> signInWithSavedPassword(activity)
        }
    }

    /** Path one: the password typed into the form is used, and offered for saving on success (§5.2). */
    private fun signInWithTypedPassword(activity: FragmentActivity, credential: CharArray) {
        val login = selectedLogin
        passwordText = ""
        message = null
        isLoggingIn = true
        viewModelScope.launch {
            try {
                val result = container.session.login(
                    connection = login.connectionIdentity,
                    identifier = login.normalizedIdentifier,
                    password = credential,
                ) {
                    tunnel.adopt()
                    rememberLogin(login)
                    if (rememberCredential) {
                        storeCredential(activity, login, credential)
                    }
                }
                report(result)
            } catch (cancellation: CancellationException) {
                throw cancellation
            } catch (error: Exception) {
                // AuthSession has already published the successful server session in its finally
                // block. Keep a local persistence failure from being swallowed with the sign-in
                // screen, without ever exposing its raw detail in a release build.
                val failure = UiMessage(R.string.error_generic)
                    .withDebugDetail(error.message ?: error::class.java.simpleName)
                if (container.session.state.value is app.relaxkonos.mobile.core.auth.SessionState.Active) {
                    container.showNotice(failure)
                } else {
                    message = failure
                }
            } finally {
                credential.fill('\u0000')
                finishTunnelLogin()
                isLoggingIn = false
            }
        }
    }

    /**
     * Path two: a stored password is used, after authorization when it comes out of the vault (§5.2).
     *
     * Three things have to hold here, and each of them used to be a way to lose the sign-in button
     * altogether:
     *
     * - the credential may come from the debug plaintext store instead of the vault, which needs no
     *   authorization because nothing protects it;
     * - a click that finds no credential at all must say so rather than returning silently;
     * - the busy flag is cleared in a `finally`, so a failure anywhere in this path cannot leave every
     *   field and the button disabled for the rest of the process.
     */
    private fun signInWithSavedPassword(activity: FragmentActivity) {
        val login = selectedLogin
        val record = storedRecord()
        val mode = container.unlockMode(VaultKind.Connection)
        message = null
        isLoggingIn = true
        viewModelScope.launch {
            try {
                val credential = if (record != null && mode != null) {
                    when (val outcome = unseal(record, activity, mode)) {
                        is VaultOperation.Success -> {
                            if (mode == VaultUnlockMode.DeviceUnlockWindow) {
                                windowUnlocked = windowUnlocked + login.id
                            }
                            outcome.value
                        }

                        // A dismissed prompt is silent: no error, no change to the record (§7.2).
                        VaultOperation.Cancelled -> return@launch

                        is VaultOperation.Failed -> {
                            if (outcome.failure == UnlockFailure.KeyInvalidated) {
                                // One Keystore alias protects the entire connection vault. A dead alias
                                // means every one of its records is unreadable, so mark all of them —
                                // never delete.
                                container.vault.markAllInvalidated(VaultKind.Connection)
                                revision++
                            }
                            VaultDiagnostics.trace("login.unseal", "failed=${outcome.failure}")
                            message = unlockFailureMessage(outcome.failure)
                            return@launch
                        }
                    }
                } else {
                    // No usable vault record, so the debug store is what the button was pointing at.
                    // It has no authorization step — anyone holding the phone can read it — which is
                    // exactly why it exists only in a debug build on a device with no lock screen.
                    val revealed = container.debugCredential(login.serviceId, login.normalizedIdentifier)
                    if (revealed == null) {
                        VaultDiagnostics.trace("login.unseal", "no stored credential to unseal")
                        message = UiMessage(R.string.login_saved_password_unavailable)
                        useManualPassword = true
                        focusRequest = LoginField.Password
                        return@launch
                    }
                    revealed
                }
                submitUnsealed(login, record, credential)
            } catch (cancellation: CancellationException) {
                throw cancellation
            } catch (error: Exception) {
                // Nothing in this path is supposed to throw, but a prompt the platform refuses to show
                // or a profile file that cannot commit must not leave the form disabled forever.
                VaultDiagnostics.failure("login.stored-path.failed", error)
                message = UiMessage(R.string.error_generic)
                    .withDebugDetail(error.message ?: error::class.java.simpleName)
            } finally {
                finishTunnelLogin()
                isLoggingIn = false
            }
        }
    }

    /**
     * Signs in with a stored password.
     *
     * A rejected password leaves the stored one exactly as it was, whether the server rejected it or the
     * request never got an answer (§7.3): deletion is an explicit user action, never a side effect of a
     * failed sign-in.
     */
    private suspend fun submitUnsealed(login: SelectedLogin, record: VaultRecord?, credential: CharArray) {
        try {
            val result = container.session.login(login.connectionIdentity, login.normalizedIdentifier, credential) { tunnel.adopt() }
            VaultDiagnostics.trace(
                "login.result",
                when (result) {
                    is ApiResult.Success -> "success (stored credential)"
                    is ApiResult.Problem -> "problem HTTP ${result.status} code=${result.code}"
                    is ApiResult.Transport -> "transport (stored credential)"
                },
            )
            when (result) {
                is ApiResult.Success -> {
                    rememberLogin(login)
                    // Only a vault record carries a "last used" stamp; the debug store has none.
                    record?.let { container.vault.markUsed(it, System.currentTimeMillis()) }
                    revision++
                }

                is ApiResult.Problem -> message = loginProblemMessage(result)
                is ApiResult.Transport -> message = loginTransportMessage(result)
            }
        } finally {
            credential.fill('\u0000')
        }
    }

    /**
     * Unseals the stored password, reusing a live device-unlock window when there is one.
     *
     * The fall-through is the point: an unattended read is an optimization, never a gate. If the window
     * has expired the read fails harmlessly and the user simply confirms again.
     */
    private suspend fun unseal(
        record: VaultRecord,
        activity: FragmentActivity,
        mode: VaultUnlockMode,
    ): VaultOperation<CharArray> {
        if (mode == VaultUnlockMode.DeviceUnlockWindow && selectedLogin.id in windowUnlocked) {
            val unattended = container.vaultAccess.loadWithoutPrompt(record)
            if (unattended is VaultOperation.Success) {
                return unattended
            }
        }
        return container.vaultAccess.load(
            mode = mode,
            record = record,
            activity = activity,
            title = promptTitle(),
            subtitle = promptSubtitle(record.serviceId),
            negativeButton = promptCancel(),
        )
    }

    /**
     * Stores the password after the sign-in succeeded, and only then (§8).
     *
     * A failure here is reported as "signed in, but the password was not saved" — never as a failed
     * sign-in — and an existing record is left alone rather than replaced by something the user did not
     * ask for (D9).
     */
    private suspend fun storeCredential(activity: FragmentActivity, login: SelectedLogin, credential: CharArray) {
        val mode = container.unlockMode(VaultKind.Connection)
        if (mode == null) {
            // The vault cannot exist on this device. A debug build can fall back to the plaintext store,
            // which is the entire reason it exists; the notice says out loud that nothing protects it.
            // Every other build — and every device that could host a key — keeps the honest refusal.
            if (debugFallbackAvailable) {
                container.debugCredentials?.save(login.serviceId, login.normalizedIdentifier, credential)
                container.profiles.setHasSavedCredential(login.serviceId, login.normalizedIdentifier, true)
                VaultDiagnostics.trace("login.debug-store", "saved unencrypted (debug build, device has no lock screen)")
                revision++
                container.showNotice(UiMessage(R.string.login_credential_saved_debug, tone = app.relaxkonos.mobile.ui.common.StatusTone.Warning))
                return
            }
            container.showNotice(
                UiMessage(
                    R.string.login_credential_not_saved,
                    tone = app.relaxkonos.mobile.ui.common.StatusTone.Warning,
                    // 这是本机的结构性结论：再登录多少次都一样，所以允许用户关掉它。
                    reminder = ReminderKind.LoginCredentialNotSavedDevice,
                ),
            )
            return
        }
        val outcome = try {
            container.vaultAccess.save(
                kind = VaultKind.Connection,
                mode = mode,
                serviceId = login.serviceId,
                account = login.normalizedIdentifier,
                password = credential,
                activity = activity,
                title = saveTitle(),
                subtitle = saveSubtitle(login.serviceId),
                negativeButton = promptCancel(),
                nowEpochMillis = System.currentTimeMillis(),
            )
        } catch (_: VaultKeyInvalidatedException) {
            VaultOperation.Failed(UnlockFailure.KeyInvalidated)
        }
        revision++
        when (outcome) {
            is VaultOperation.Success ->
                container.profiles.setHasSavedCredential(login.serviceId, login.normalizedIdentifier, true)

            VaultOperation.Cancelled -> container.showNotice(UiMessage(R.string.login_credential_not_saved, tone = app.relaxkonos.mobile.ui.common.StatusTone.Warning))

            is VaultOperation.Failed -> container.showNotice(
                UiMessage(
                    R.string.login_credential_not_saved_reason,
                    listOf(unlockFailureLabel(getApplication<Application>(), outcome.failure)),
                ).withReminder(
                    // 只有「本机没有可用的解锁方式」才是设备结论。锁定、密钥失效、被篡改都指望着用户
                    // 做点什么，一律保留每次提醒。
                    if (outcome.failure == UnlockFailure.Unavailable) ReminderKind.SavedPasswordUnavailable else null,
                ),
            )
        }
    }

    /** Records the login itself — never a secret — and keeps the credential projection truthful. */
    private fun rememberLogin(login: SelectedLogin) {
        val existing = container.profiles
            .all()
            .firstOrNull { it.serviceId == login.serviceId && it.identifier == login.normalizedIdentifier }
        container.profiles.upsert(
            SavedLogin(
                serviceId = login.serviceId,
                identifier = login.normalizedIdentifier,
                lastUsedEpochMillis = System.currentTimeMillis(),
                displayName = if (tunnel.enabled) runCatching { tunnel.profile(serverUrl, identifier).displayText }.getOrNull() else existing?.displayName,
                hasSavedCredential = container.vault
                    .record(VaultKind.Connection, login.serviceId, login.normalizedIdentifier) != null,
                // Signing in is not a reason to forget what the host already told us about itself.
                hostOperatingSystem = existing?.hostOperatingSystem,
            ),
        )
        revision++
    }

    /** The vault record for the identity in the form, if one exists. Reads no password. */
    private fun storedRecord(): VaultRecord? {
        val login = selectedLogin
        if (!login.isComplete) {
            return null
        }
        return container.vault.record(VaultKind.Connection, login.serviceId, login.normalizedIdentifier)
    }

    private fun loginIdOf(serviceId: String, identifier: String): String = loginId(serviceId, identifier)

    private fun directConnection() = if (!tunnel.enabled && managedHostName == null && serverUrl.isNotBlank()) {
        runCatching { app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules.direct(serverUrl) }.getOrNull()
    } else {
        null
    }

    private fun report(result: ApiResult<*>) {
        when (result) {
            is ApiResult.Success -> Unit
            is ApiResult.Problem -> message = loginProblemMessage(result)
            is ApiResult.Transport -> message = loginTransportMessage(result)
        }
    }

    /**
     * Release builds retain the localised, user-safe sentence. Debug builds additionally expose the
     * HTTP verdict so a rejected credential is distinguishable from throttling or a server failure
     * while testing Android against a real host.
     */
    private fun loginProblemMessage(result: ApiResult.Problem): UiMessage {
        val trace = result.traceId?.let { "; traceId=$it" }.orEmpty()
        return problemMessage(result.code).withDebugDetail("HTTP ${result.status}; problem=${result.code}$trace")
    }

    /**
     * A transport result is also used for malformed responses and non-JSON 429/5xx responses.
     *
     * When the address probe could not reach a login endpoint either, that is the more useful sentence:
     * it says "wrong address" instead of "network problem". The probe chooses the sentence, never
     * whether the request is sent — see [submit].
     */
    private fun loginTransportMessage(result: ApiResult.Transport): UiMessage = when (endpointDiscoveryState) {
        EndpointDiscoveryState.Unavailable -> UiMessage(R.string.login_server_unavailable)
        EndpointDiscoveryState.InvalidAddress -> UiMessage(R.string.login_server_invalid)
        else -> UiMessage(R.string.error_connectivity)
    }.withDebugDetail(result.detail)

    private fun promptTitle() = getApplication<Application>().getString(R.string.vault_unlock_title)
    private fun finishTunnelLogin() {
        if (container.session.state.value is app.relaxkonos.mobile.core.auth.SessionState.Active) tunnel.adopt()
        else tunnel.close()
    }
    /**
     * Shows a certificate review and waits for the answer.
     *
     * One prompt serves every TLS flow: the address probe, the SSH tunnel, owner-device pairing and
     * owner-device sign-in share one request-scoped prompt slot, so a second copy could only drift.
     */
    private suspend fun askCertificateConsent(review: app.relaxkonos.mobile.core.net.CertificateReview): Boolean {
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
    private suspend fun ensureCertificateTrusted(endpoint: String): Boolean {
        val review = app.relaxkonos.mobile.core.net.ServerCertificateConfirmation.reviewFor(
            ServerEndpointDiscovery.candidates(endpoint),
        ) { ServerEndpointDiscovery.discover(endpoint) } ?: return true
        return askCertificateConsent(review) &&
            app.relaxkonos.mobile.core.net.ServerCertificateConfirmation.consent(review)
    }

    private suspend fun openLoginTunnel(activity: FragmentActivity, testOnly: Boolean = false) {
        val password = if (tunnel.useServerCredentials) sharedTunnelPassword(activity) ?: throw TunnelCancelledException()
            else passwordText.toCharArray()
        try {
            tunnel.open(activity, serverUrl, identifier, password, testOnly, ::askCertificateConsent)
        } finally { password.fill('\u0000') }
    }

    /** One connection-vault authorization supplies both SSH and Server authentication. */
    private suspend fun sharedTunnelPassword(activity: FragmentActivity): CharArray? {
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

    private fun submitSharedTunnel(activity: FragmentActivity) {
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

    private fun validateTunnel(): Boolean {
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

    fun testTunnel(activity: FragmentActivity) {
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
    override fun onCleared() {
        try { tunnel.close() }
        catch (_: Exception) { container.showNotice(UiMessage(R.string.login_tunnel_cleanup_failed)) }
        finally {
            try { tunnel.clearCredential() }
            finally { super.onCleared() }
        }
    }

    private fun promptSubtitle(target: String) =
        getApplication<Application>().getString(R.string.vault_unlock_subtitle, target)

    private fun promptCancel() = getApplication<Application>().getString(R.string.common_cancel)

    private fun saveTitle() = getApplication<Application>().getString(R.string.vault_save_connection_title)

    private fun saveSubtitle(target: String) =
        getApplication<Application>().getString(R.string.vault_save_connection_subtitle, target)
}
