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


internal fun LoginViewModel.submitLogin(activity: FragmentActivity) {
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
internal fun LoginViewModel.pairOwnerDeviceInvitation(activity: FragmentActivity, payload: String) {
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
                    signInWithOwnerDeviceFlow(activity, paired.value)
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
internal fun LoginViewModel.signInWithOwnerDeviceFlow(activity: FragmentActivity) {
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
            signInWithOwnerDeviceFlow(activity, connection)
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
internal suspend fun LoginViewModel.signInWithOwnerDeviceFlow(activity: FragmentActivity, connection: app.relaxkonos.mobile.servercenter.ServerConnectionIdentity) {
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

internal fun LoginViewModel.submitResolved(activity: FragmentActivity) {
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
internal fun LoginViewModel.signInWithTypedPassword(activity: FragmentActivity, credential: CharArray) {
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
internal fun LoginViewModel.signInWithSavedPassword(activity: FragmentActivity) {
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
internal suspend fun LoginViewModel.submitUnsealed(login: SelectedLogin, record: VaultRecord?, credential: CharArray) {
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
internal suspend fun LoginViewModel.unseal(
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
internal suspend fun LoginViewModel.storeCredential(activity: FragmentActivity, login: SelectedLogin, credential: CharArray) {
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
internal fun LoginViewModel.rememberLogin(login: SelectedLogin) {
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
internal fun LoginViewModel.storedRecord(): VaultRecord? {
    val login = selectedLogin
    if (!login.isComplete) {
        return null
    }
    return container.vault.record(VaultKind.Connection, login.serviceId, login.normalizedIdentifier)
}

internal fun LoginViewModel.loginIdOf(serviceId: String, identifier: String): String = loginId(serviceId, identifier)

internal fun LoginViewModel.directConnection() = if (!tunnel.enabled && managedHostName == null && serverUrl.isNotBlank()) {
    runCatching { app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules.direct(serverUrl) }.getOrNull()
} else {
    null
}

internal fun LoginViewModel.report(result: ApiResult<*>) {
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
internal fun LoginViewModel.loginProblemMessage(result: ApiResult.Problem): UiMessage {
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
internal fun LoginViewModel.loginTransportMessage(result: ApiResult.Transport): UiMessage = when (endpointDiscoveryState) {
    EndpointDiscoveryState.Unavailable -> UiMessage(R.string.login_server_unavailable)
    EndpointDiscoveryState.InvalidAddress -> UiMessage(R.string.login_server_invalid)
    else -> UiMessage(R.string.error_connectivity)
}.withDebugDetail(result.detail)

