package app.relaxkonos.mobile

import android.app.Application
import android.content.Context
import android.os.Build
import android.util.Log
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.OwnerDeviceAuthenticationService
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.RelaxKonApi
import app.relaxkonos.mobile.core.net.RelaxKonGateway
import app.relaxkonos.mobile.data.AndroidUploadDocuments
import app.relaxkonos.mobile.data.BitmapFactoryImageDecoder
import app.relaxkonos.mobile.data.ConnectionProfileStore
import app.relaxkonos.mobile.data.DownloadStore
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import app.relaxkonos.mobile.data.ElevationCoordinator
import app.relaxkonos.mobile.data.ElevationRepository
import app.relaxkonos.mobile.data.FileProfileStorage
import app.relaxkonos.mobile.data.FilesRepository
import app.relaxkonos.mobile.data.HostOperatingSystemLookup
import app.relaxkonos.mobile.data.NoticePreferenceStore
import app.relaxkonos.mobile.data.SharedPreferencesNoticeStorage
import app.relaxkonos.mobile.data.FileOperationIndexStorage
import app.relaxkonos.mobile.data.ImageDecoder
import app.relaxkonos.mobile.data.ImagePreviewCache
import app.relaxkonos.mobile.data.PREVIEW_CACHE_DIRECTORY
import app.relaxkonos.mobile.data.RecentOperationJournal
import app.relaxkonos.mobile.data.OperationIndex
import app.relaxkonos.mobile.data.OperationCenter
import app.relaxkonos.mobile.data.EventAlertRepository
import app.relaxkonos.mobile.data.BackupRecoveryRepository
import app.relaxkonos.mobile.data.BackupRecoveryRequestJournal
import app.relaxkonos.mobile.data.FileBackupRecoveryRequestStorage
import app.relaxkonos.mobile.data.AlertNotificationStore
import app.relaxkonos.mobile.data.ForegroundAlertNotifier
import app.relaxkonos.mobile.data.ScriptTaskRepository
import app.relaxkonos.mobile.data.SystemRepository
import app.relaxkonos.mobile.data.UploadCoordinator
import app.relaxkonos.mobile.data.UploadResumeJournal
import app.relaxkonos.mobile.data.UploadSourceStager
import app.relaxkonos.mobile.security.AndroidBiometricCapabilityDetector
import app.relaxkonos.mobile.security.AndroidBiometricUnlock
import app.relaxkonos.mobile.security.BiometricCapability
import app.relaxkonos.mobile.security.BiometricCapabilityDetector
import app.relaxkonos.mobile.security.BiometricUnlock
import app.relaxkonos.mobile.security.CredentialVault
import app.relaxkonos.mobile.security.DebugCredentialStore
import app.relaxkonos.mobile.security.FileDebugCredentialStorage
import app.relaxkonos.mobile.security.FileVaultStorage
import app.relaxkonos.mobile.security.OwnerDeviceKeyStore
import app.relaxkonos.mobile.security.VaultAccess
import app.relaxkonos.mobile.security.VaultDiagnostics
import app.relaxkonos.mobile.security.VaultKeyManager
import app.relaxkonos.mobile.security.VaultKind
import app.relaxkonos.mobile.security.VaultUnlockMode
import app.relaxkonos.mobile.security.unlockModeFor
import app.relaxkonos.mobile.servercenter.DefaultServerCenterConnectionResolver
import app.relaxkonos.mobile.servercenter.FileHostKeyStorage
import app.relaxkonos.mobile.servercenter.FileHostTargetStorage
import app.relaxkonos.mobile.servercenter.FileServerInstallOperationStorage
import app.relaxkonos.mobile.servercenter.PendingServerInstallStore
import app.relaxkonos.mobile.servercenter.JschServerCenterSshTransportFactory
import app.relaxkonos.mobile.servercenter.ManagedLoginResolver
import app.relaxkonos.mobile.servercenter.ServerCenterConnectionResolver
import app.relaxkonos.mobile.servercenter.ServerCenterCoordinator
import app.relaxkonos.mobile.servercenter.ServerCenterSshCredentialStore
import app.relaxkonos.mobile.servercenter.ServerHostKeyTrustStore
import app.relaxkonos.mobile.servercenter.ServerHostTargetStore
import app.relaxkonos.mobile.servercenter.ServerInstallOperationIndex
import app.relaxkonos.mobile.servercenter.SshDiagnostics
import app.relaxkonos.mobile.servercenter.SshTerminalSessions
import app.relaxkonos.mobile.servercenter.SshTerminalConnector
import app.relaxkonos.mobile.servercenter.SshTerminalConnection
import app.relaxkonos.mobile.servercenter.SshCredential
import app.relaxkonos.mobile.servercenter.SshCredentialKind
import app.relaxkonos.mobile.servercenter.StoreManagedLoginResolver
import app.relaxkonos.mobile.ui.theme.AppearancePreferences
import app.relaxkonos.mobile.ui.theme.AppearanceState
import app.relaxkonos.mobile.ui.common.UiMessage
import java.io.File
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * Composition root.
 *
 * Everything that must outlive a screen lives here: the in-memory session, the two credential vaults,
 * the connection profiles and the elevation coordinator. Screens receive this object and never build
 * their own gateways, so there is exactly one access token and one definition of "unlockable".
 *
 * It is owned by [RelaxKonApplication] rather than by an activity because a locale change or a
 * configuration change recreates the activity, and neither should cost the user a new fingerprint
 * confirmation.
 */
class AppContainer(context: Context) {
    private val appContext = context.applicationContext

    /**
     * Scope for work that must outlive every screen.
     *
     * Transfers and SSH terminals survive the page that started them being destroyed.
     */
    private val appScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    val preferences = AppearancePreferences(appContext)

    /** Observable appearance settings; the shell reads colour mode and language through this. */
    val appearance = AppearanceState(preferences)

    val biometrics: BiometricCapabilityDetector = AndroidBiometricCapabilityDetector(appContext)

    val keyManager = VaultKeyManager()

    val vault = CredentialVault(FileVaultStorage(appContext.noBackupFilesDir), keyManager)

    val vaultAccess = VaultAccess(vault, keyManager, AndroidBiometricUnlock())

    val profiles = ConnectionProfileStore(FileProfileStorage(appContext.noBackupFilesDir))

    /**
     * 服务器中心的宿主管理资料与主机密钥信任资料。
     *
     * 两者都落在 `noBackupFilesDir` 且不与 Workspace 同步：宿主目标只描述本机对某台宿主的管辖关系，
     * 固定主机密钥也只对本机有意义。它们都不含凭据——SSH 凭据另走 [VaultKind.Ssh] 保险箱域，
     * 与登录、提权凭据互不复用。
     */
    val serverHostTargets = ServerHostTargetStore(FileHostTargetStorage(appContext.noBackupFilesDir))

    val sshHostKeyTrust = ServerHostKeyTrustStore(FileHostKeyStorage(appContext.noBackupFilesDir))

    /** Pre-login deployment receipt IDs are local to this device and its pinned SSH host key. */
    val pendingServerInstalls = PendingServerInstallStore(appContext.noBackupFilesDir)
    val serverInstallOperations = ServerInstallOperationIndex(
        FileServerInstallOperationStorage(appContext.noBackupFilesDir), sshHostKeyTrust,
    )

    internal val maintenancePendingJournal = app.relaxkonos.mobile.servercenter.MaintenancePendingJournal(
        app.relaxkonos.mobile.servercenter.FileMaintenancePendingStorage(appContext.noBackupFilesDir))

    val sshCredentials = ServerCenterSshCredentialStore(vault, vaultAccess)
    val loginTunnels = app.relaxkonos.mobile.servercenter.LoginTunnelStore(appContext.noBackupFilesDir)
    private val loginTunnelOwnership = app.relaxkonos.mobile.servercenter.LoginTunnelOwnership(
        matchesActiveConnection = { identity ->
            val active = session.state.value as? SessionState.Active
            active?.serviceId == identity.serviceId && active.effectiveBaseUrl == identity.effectiveBaseUrl
        },
        isSignedOut = { session.state.value is SessionState.SignedOut },
        onCleanupFailure = { showNotice(UiMessage(R.string.login_tunnel_cleanup_failed)) },
    )
    fun adoptLoginTunnel(identity: app.relaxkonos.mobile.servercenter.ServerConnectionIdentity, close: () -> Unit) =
        loginTunnelOwnership.adopt(identity, close)

    /**
     * 连接解析器：把宿主目标与 SSH 凭据变成一条会话，并维护 loopback 隧道的稳定身份。
     * 传输由内置 JSch 提供，因此不需要外部 SSH App。
     */
    val serverCenterConnections: ServerCenterConnectionResolver = DefaultServerCenterConnectionResolver(
        hostKeyTrust = sshHostKeyTrust,
        hostTargets = serverHostTargets,
        transportFactory = JschServerCenterSshTransportFactory(),
    )

    /**
     * App-owned server-centre navigation; it remains available before and after authentication.
     *
     * It is handed [unlockMode] instead of the appearance and biometric sources, so the SSH vault can
     * never disagree with the account-and-security page about how a saved password is unlocked.
     */
    val serverCenter = ServerCenterCoordinator(
        serverHostTargets, serverCenterConnections, sshHostKeyTrust, serverInstallOperations,
        sshCredentials, ::unlockMode,
    )

    /** Each terminal has a dedicated transport and remains live across navigation/rotation. */
    val sshTerminals = SshTerminalSessions(
        CoroutineScope(appScope.coroutineContext + Dispatchers.Main.immediate),
        SshTerminalConnector { hostId ->
            val secret = serverCenter.verifiedPasswordCopy(hostId)
                ?: throw IllegalStateException("Verify the selected SSH host before connecting.")
            val credential = SshCredential(SshCredentialKind.Password, secret, null)
            try {
                val hostSession = serverCenterConnections.connect(hostId, credential, System.currentTimeMillis())
                try {
                    SshTerminalConnection(hostSession.sshTransport.openTerminal(), hostSession)
                } catch (error: Throwable) {
                    hostSession.close()
                    throw error
                }
            } finally { credential.clear() }
        },
        { serverHostTargets.find(it) != null },
    )

    val sshForwards = app.relaxkonos.mobile.servercenter.SshLocalForwardManager(
        serverCenterConnections, serverHostTargets, serverCenter::verifiedPasswordCopy,
        { serverCenter.sshFilesHostId }, CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate),
        { lease -> app.relaxkonos.mobile.service.SshForwardForegroundService.start(appContext, lease) },
        { appContext.stopService(android.content.Intent(appContext, app.relaxkonos.mobile.service.SshForwardForegroundService::class.java)) },
    )
    private val sshFilesPendingCleanup = mutableSetOf<app.relaxkonos.mobile.servercenter.ServerCenterHostSession>()
    fun createSshFilesController() = app.relaxkonos.mobile.ui.servercenter.SshFilesController(
        appContext as RelaxKonApplication, { serverCenter.sshFilesHostId },
        { serverCenter.workspaceRevision }, serverCenter::verifiedPasswordCopy,
        { hostId, secret -> serverCenterConnections.connect(hostId,
            app.relaxkonos.mobile.servercenter.SshCredential(app.relaxkonos.mobile.servercenter.SshCredentialKind.Password, secret, null), System.currentTimeMillis()) },
        sshFilesPendingCleanup,
        { lease -> app.relaxkonos.mobile.service.SshTransferForegroundService.start(appContext, lease) },
        kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.SupervisorJob() + kotlinx.coroutines.Dispatchers.Main.immediate),
    )
    val sshFiles by lazy { createSshFilesController() }
    init { serverCenter.onWorkspaceClosed = {
        try { sshForwards.clearWorkspace() }
        finally { sshFiles.stop() }
    } }

    /**
     * 受管登录的连接解析入口：把登录记录里的安装标识接到本机宿主资料。
     *
     * 与 [serverCenterConnections] 共用同一份宿主仓库，因此两端对「哪台宿主负责这条登录」的
     * 判断只有一个来源。它不建立隧道：那需要 SSH 凭据与一次用户确认，属于宿主详情页。
     */
    val managedLogins: ManagedLoginResolver = StoreManagedLoginResolver(serverHostTargets)

    /**
     * Plaintext fallback for a device that cannot host a Keystore key at all.
     *
     * `null` in every release build, which is what keeps it from being a shipping feature: with no
     * instance there is no code path that could write the file. It is offered to the sign-in screen
     * only while the device reports no lock screen at all, i.e. exactly when the vault is impossible —
     * never as a shortcut on a device that could use the vault (`DebugCredentialStore`).
     */
    val debugCredentials: DebugCredentialStore? =
        if (BuildConfig.DEBUG) DebugCredentialStore(FileDebugCredentialStorage(appContext.noBackupFilesDir)) else null

    /**
     * A user-visible notice that survives the sign-in-to-shell composition switch.
     *
     * Saving a credential happens while the login screen is still mounted, but its outcome is known
     * immediately before the successful session switches that screen out. Keeping the notice at the
     * process-owned composition root prevents a real "signed in, but password was not saved" result
     * from being lost with the login ViewModel.
     */
    var pendingNotice by mutableStateOf<UiMessage?>(null)
        private set

    /**
     * 本机的「不再提醒」偏好。只记键，不记文案、账号或地址；可在「账户与安全」里恢复。
     */
    val notices = NoticePreferenceStore(SharedPreferencesNoticeStorage(appContext))

    fun showNotice(notice: UiMessage) {
        // 静音在**源头**生效，而不是渲染时：一条已经关掉的提醒不该在被丢弃前先重组一遍，否则
        // 「不再提醒」只是把弹窗闪没了而已。带 reminder 的句子到此为止，不再有任何副作用。
        val reminder = notice.reminder
        if (reminder != null && notices.isSilenced(reminder)) return
        pendingNotice = notice
    }

    fun dismissNotice() {
        pendingNotice = null
    }

    /**
     * Reconciles the stored credential projection against the vault, once per process.
     *
     * The vault owns the answer to "is a password saved"; the projection in the profile file is only a
     * convenience for lists. Reconciling here means a projection left behind by an interrupted save, or
     * written by an older build, cannot outlive the record it describes
     * (`LoginCredentials.Design.md` §2.2, §4.2). Reading the vault is not a biometric
     * operation: only the payload is encrypted, and it stays encrypted.
     */
    init {
        val stored = vault.records(VaultKind.Connection).map { it.serviceId to it.account }.toSet()
        // The debug store counts as a credential here too: it is a real, readable password for this
        // device, and a list claiming "no password saved" while one sits in a file would be lying
        // about what is on disk.
        profiles.reconcileCredentialProjection { serviceId, identifier ->
            (serviceId to identifier) in stored || hasDebugCredential(serviceId, identifier)
        }
    }

    val gateway: RelaxKonGateway = RelaxKonApi(clientVersion = BuildConfig.VERSION_NAME)

    /**
     * 登录成功及列表打开时重新查询宿主系统，避免同一地址换系统后固定旧徽标。
     *
     * 它属于进程而不是某个页面：登录页的对话框与 Shell 内的连接管理读的是同一份记录，也就该走同一个入口。
     */
    val hostOperatingSystems = HostOperatingSystemLookup(profiles, gateway)

    /** Android private keys for the Windows workstation owner-device protocol. */
    val ownerDeviceKeys = OwnerDeviceKeyStore(appContext, biometrics)

    val ownerDevices = OwnerDeviceAuthenticationService(gateway, ownerDeviceKeys)

    val session = AuthSession(gateway, ownerDevices = ownerDevices)
    val serverModules = app.relaxkonos.mobile.data.ServerModuleRepository(session, gateway,
        app.relaxkonos.mobile.data.ServerModuleReferences(File(appContext.noBackupFilesDir, "module-plans")))
    init {
        appScope.launch {
            session.state.collect { state ->
                if (state is SessionState.SignedOut && session.state.value is SessionState.SignedOut) {
                    loginTunnelOwnership.releaseIfSignedOut()
                }
            }
        }
    }

    val usageMemory = app.relaxkonos.mobile.data.UsageMemoryStore(app.relaxkonos.mobile.data.SharedPreferencesUsageMemoryStorage(appContext))
    val elevations = ElevationRepository(gateway, session, vault, usageMemory)
    val tailscaleControl = app.relaxkonos.mobile.data.TailscaleControlRepository(gateway, session, elevations,
        app.relaxkonos.mobile.data.TailscaleOperationReferences(app.relaxkonos.mobile.data.FileTailscaleReferenceStorage(appContext.noBackupFilesDir)))
    val tailscaleLogin = app.relaxkonos.mobile.data.TailscaleLoginRepository(gateway, session, elevations,
        app.relaxkonos.mobile.data.TailscaleOperationReferences(app.relaxkonos.mobile.data.FileTailscaleReferenceStorage(appContext.noBackupFilesDir,"tailscale-login-operations")))

    val guardian = app.relaxkonos.mobile.data.GuardianRepository(gateway, session)

    val terminalSettings = app.relaxkonos.mobile.data.TerminalSettingsRepository(gateway, session)

    val files = FilesRepository(gateway, session, elevations)
    val textEditor = app.relaxkonos.mobile.data.TextEditorRepository(gateway, session)

    /** Resolves where a downloaded file lands on this device; see `DownloadStore`. */
    val downloads = DownloadStore(appContext)

    /**
     * Where the images the user looked at are cached.
     *
     * It lives in `cacheDir` on purpose: the platform may empty it, and a preview is only ever a copy
     * of a file that is still on the host (`ImagePreviewCache`).
     */
    val imagePreviews = ImagePreviewCache(File(appContext.cacheDir, PREVIEW_CACHE_DIRECTORY))

    /** Turns a cached preview file into a bitmap, subsampled to what the screen can actually show. */
    val imageDecoder: ImageDecoder = BitmapFactoryImageDecoder()

    val system = SystemRepository(gateway, session)
    val operationIndex = OperationIndex(FileOperationIndexStorage(appContext.noBackupFilesDir))
    val deployments = app.relaxkonos.mobile.data.DeploymentRepository(gateway, session, operationIndex,
        app.relaxkonos.mobile.data.DeploymentControlJournal(app.relaxkonos.mobile.data.FileDeploymentControlStorage(appContext.noBackupFilesDir)))
    val websitePublicationJournal = app.relaxkonos.mobile.data.WebsitePublicationJournal(
        app.relaxkonos.mobile.data.FileWebsitePublicationStorage(appContext.noBackupFilesDir))
    val webPublishing = app.relaxkonos.mobile.data.WebPublishingRepository(gateway, session, elevations, operationIndex)
    val scriptTasks = ScriptTaskRepository(gateway, session, operationIndex)
    val scriptRequests = app.relaxkonos.mobile.data.ScriptRequestJournal(
        app.relaxkonos.mobile.data.FileScriptRequestStorage(appContext.noBackupFilesDir))
    val backupRecovery = BackupRecoveryRepository(gateway, session, operationIndex,
        BackupRecoveryRequestJournal(FileBackupRecoveryRequestStorage(appContext.noBackupFilesDir)))
    val installations = app.relaxkonos.mobile.data.InstallationRepository(gateway, session, elevations, operationIndex,
        app.relaxkonos.mobile.data.InstallationRequestJournal(
            app.relaxkonos.mobile.data.FileInstallationRequestStorage(appContext.noBackupFilesDir)))
    val nativeNginx = app.relaxkonos.mobile.data.NativeNginxRepository(gateway, session, elevations, appContext.noBackupFilesDir)
    val webServers = app.relaxkonos.mobile.data.WebServerRepository(gateway, session, elevations, operationIndex,
        app.relaxkonos.mobile.data.WebServerRequestJournal(
            app.relaxkonos.mobile.data.FileWebServerRequestStorage(appContext.noBackupFilesDir)))
    val webSites = app.relaxkonos.mobile.data.WebSiteRepository(gateway, session, elevations,
        app.relaxkonos.mobile.data.WebSiteMutationJournal(
            app.relaxkonos.mobile.data.FileSiteMutationStorage(appContext.noBackupFilesDir)))
    val certificates = app.relaxkonos.mobile.data.CertificateRepository(gateway, session, operationIndex,
        app.relaxkonos.mobile.data.CertificateRequestJournal(
            app.relaxkonos.mobile.data.FileCertificateRequestStorage(appContext.noBackupFilesDir)), elevations)
    val tunnels = app.relaxkonos.mobile.data.TunnelRepository(gateway, session, elevations,
        app.relaxkonos.mobile.data.TunnelMutationJournal(app.relaxkonos.mobile.data.FileTunnelMutationStorage(appContext.noBackupFilesDir)))
    val squid = app.relaxkonos.mobile.data.SquidRepository(gateway, session, java.io.File(appContext.noBackupFilesDir, "squid-requests"))
    val proxy = app.relaxkonos.mobile.data.ProxyRepository(gateway, session, operationIndex,
        app.relaxkonos.mobile.data.ProxyRequestJournal(app.relaxkonos.mobile.data.FileProxyRequestStorage(appContext.noBackupFilesDir)))
    val hostSettings = app.relaxkonos.mobile.data.HostSettingsRepository(gateway, session, elevations,
        app.relaxkonos.mobile.data.HostSettingsJournal(app.relaxkonos.mobile.data.FileHostSettingsStorage(appContext.noBackupFilesDir)))
    val firewall = app.relaxkonos.mobile.data.FirewallRepository(gateway, session, elevations,
        app.relaxkonos.mobile.data.FirewallMutationJournal(app.relaxkonos.mobile.data.FileFirewallRequestStorage(appContext.noBackupFilesDir)))
    val components = app.relaxkonos.mobile.data.ComponentRepository(gateway, session) { owner, kind, request, provider ->
        installations.submit(installations.prepare(owner, kind, request), provider)
    }
    val databases = app.relaxkonos.mobile.data.DatabaseRepository(gateway, session)
    val smb = app.relaxkonos.mobile.data.SmbRepository(gateway, session, elevations,
        app.relaxkonos.mobile.data.SmbMutationJournal(app.relaxkonos.mobile.data.FileSmbMutationStorage(appContext.noBackupFilesDir)))
    private val dockerControlJournal = app.relaxkonos.mobile.data.DockerControlJournal(app.relaxkonos.mobile.data.FileDockerControlStorage(appContext.noBackupFilesDir))
    private val dockerResourceJournal = app.relaxkonos.mobile.data.DockerResourceJournal(app.relaxkonos.mobile.data.FileDockerResourceStorage(appContext.noBackupFilesDir))
    private val dockerComposeJournal = app.relaxkonos.mobile.data.DockerComposeJournal(app.relaxkonos.mobile.data.FileDockerComposeStorage(appContext.noBackupFilesDir))
    val dockerMutationGate = app.relaxkonos.mobile.data.DockerMutationGate(dockerControlJournal, dockerResourceJournal, dockerComposeJournal) { owner ->
        if (installations.pending(owner).any { it.service == app.relaxkonos.mobile.core.net.InstallationService.Docker })
            app.relaxkonos.mobile.core.net.ApiResult.Problem(409, "docker.resources.pending", null)
        else when (val active = installations.active(owner, app.relaxkonos.mobile.core.net.InstallationService.Docker)) {
            is app.relaxkonos.mobile.core.net.ApiResult.Success -> if (active.value == null) app.relaxkonos.mobile.core.net.ApiResult.Success(Unit)
                else app.relaxkonos.mobile.core.net.ApiResult.Problem(409, "docker.resources.installation_active", null)
            is app.relaxkonos.mobile.core.net.ApiResult.Problem -> active
            is app.relaxkonos.mobile.core.net.ApiResult.Transport -> active
        }
    }
    val docker = app.relaxkonos.mobile.data.DockerRepository(gateway, session, operationIndex, dockerMutationGate)
    val dockerControl = app.relaxkonos.mobile.data.DockerControlRepository(gateway, session, dockerControlJournal, dockerMutationGate)
    val dockerResources = app.relaxkonos.mobile.data.DockerResourceRepository(gateway, session, dockerResourceJournal, dockerMutationGate)
    val proxyServer = app.relaxkonos.mobile.data.ProxyServerRepository(gateway, session, operationIndex)
    val operationCenter = OperationCenter(session, operationIndex, deployments, webPublishing, docker, scriptTasks, backupRecovery, installations, webServers, webSites, certificates, tunnels, proxy, proxyServer, firewall, smb, dockerControl, dockerResources)
    val eventAlerts = EventAlertRepository(gateway, session) { target ->
        elevations.elevateHost("criticalAlertSuppress", target, elevationAnswers, tryAutomatic = true)
    }
    val alertNotificationStore = AlertNotificationStore(appContext)
    val foregroundAlertNotifier = ForegroundAlertNotifier(appContext, session, eventAlerts, alertNotificationStore, appScope)

    var pendingAlertOwnerToken by mutableStateOf<String?>(null)
        private set
    var openAlertsOnNextScreen by mutableStateOf(false)
        private set

    fun requestAlertOpen(ownerToken: String?) {
        if (ownerToken != null && ownerToken.length == 32 && ownerToken.all { it.isDigit() || it in 'a'..'f' }) {
            pendingAlertOwnerToken = ownerToken
        }
    }

    fun consumeAlertRequest() { pendingAlertOwnerToken = null }
    fun prepareAlertScreen() { openAlertsOnNextScreen = true }
    fun consumeAlertScreen() { openAlertsOnNextScreen = false }

    /**
     * Where an unfinished upload is remembered.
     *
     * Kept apart from the credential vault and deliberately not encrypted: it holds a session id, a
     * target path and a source URI, and no credential at all. Putting it in `noBackupFilesDir` also
     * keeps it off a restored device, where the sessions it names are long gone.
     */
    private val uploadJournal = UploadResumeJournal(File(appContext.noBackupFilesDir, UPLOAD_JOURNAL_FILE))

    /** Staging area for a document a provider cannot read from an offset. Emptied by the platform, as a cache should be. */
    private val uploadStager = UploadSourceStager(UploadSourceStager.defaultCacheRoot(appContext.cacheDir))

    /**
     * Opens the documents the picker returns.
     *
     * Exposed rather than hidden inside [uploads] because the single-request route needs the same
     * document description — name, length, a stream — and both routes must agree on what was picked.
     */
    val uploadDocuments = AndroidUploadDocuments(appContext)

    /** Small, memory-only success journal shown on the expanded home layout. */
    val recentOperations = RecentOperationJournal { activeSession?.sessionInstanceId }
    init { appScope.launch { session.state.collect { recentOperations.sessionChanged() } } }

    /** Pending elevation prompts; a screen renders the dialog and answers it. */
    internal val elevationPrompts = ElevationCoordinator(session, appScope)

    /** What the server said it can do, or an empty set before sign-in. */
    val capabilities: Set<String>
        get() = (session.state.value as? SessionState.Active)?.capabilities.orEmpty()

    val activeSession: SessionState.Active?
        get() = session.state.value as? SessionState.Active

    /**
     * How [kind] can be unlocked right now, or `null` when it must stay disabled.
     *
     * The fingerprint master switch gates both vaults, and [unlockModeFor] applies the product rules:
     * the elevation vault only ever accepts strong per-use biometrics (D1), while the connection
     * vault may fall back to the device-unlock window (D2, D3).
     *
     * The probe runs on every call on purpose. Caching it would let a "usable" answer survive the
     * user removing their fingerprints or turning the master switch off.
     */
    fun unlockMode(kind: VaultKind): VaultUnlockMode? {
        val mode = if (!appearance.fingerprintEnabled) {
            null
        } else {
            unlockModeFor(kind, biometrics.detect(), deviceUnlockWindowEnabled = true)
        }
        // Only transitions are logged: the probe above deliberately runs on every call, so logging
        // every answer would bury the one line that changed. Nothing about the answer is cached.
        val previous = lastUnlockModes[kind]
        val seen = lastUnlockModes.containsKey(kind)
        lastUnlockModes[kind] = mode
        if (!seen || previous != mode) {
            VaultDiagnostics.trace(
                "unlock.mode",
                "${kind.name} => ${mode ?: "null"} (fingerprintEnabled=${appearance.fingerprintEnabled})",
            )
        }
        return mode
    }

    /** Last `unlockMode` answer per vault, for log de-duplication only. Never read as a decision. */
    private val lastUnlockModes = mutableMapOf<VaultKind, VaultUnlockMode?>()

    /** The live authenticator tier, for the account and security page. */
    fun biometricCapability(): BiometricCapability = biometrics.detect()

    /**
     * The administrator account suggested by the elevation prompt.
     *
     * Only the last successfully authorized account is suggested; platform names do not prove administrator status.
     * The field stays editable; the password itself stays sealed inside the elevation vault and is released
     * exclusively through an authorized [VaultAccess.load].
     */
    private fun suggestedAdministratorAccount(owner: SessionState.Active): String =
        usageMemory.capture(owner) { activeSession }.administrator.orEmpty()

    /**
     * The debug-only plaintext credential for one identity, or `null` when there is none.
     *
     * Always `null` in a release build, where [debugCredentials] is `null`. The returned array belongs
     * to the caller, which zeroes it exactly like an unsealed vault record.
     */
    fun debugCredential(serviceId: String, identifier: String): CharArray? =
        debugCredentials?.reveal(serviceId, identifier)

    /** Whether the debug store holds a password for one identity. Never a security decision. */
    fun hasDebugCredential(serviceId: String, identifier: String): Boolean =
        debugCredentials?.exists(serviceId, identifier) == true

    /** Drops the debug-only credential, for the explicit "forget password" and delete actions. */
    fun forgetDebugCredential(serviceId: String, identifier: String) {
        debugCredentials?.delete(serviceId, identifier)
    }

    /**
     * The answer supplier handed to the repositories.
     *
     * The elevation dialog is its only implementation, which is what makes "nothing is elevated
     * without an explicit user answer" structural rather than conventional
     * (`Shell.Design.md` §5.3.8).
     */
    val elevationAnswers = ElevationAnswerProvider { owner, capability, target ->
        elevationPrompts.request(owner, capability, target, suggestedAdministratorAccount(owner))
    }

    /**
     * Runs resumable uploads for the lifetime of the process.
     *
     * Declared last because it depends on [elevationAnswers], which is itself declared here: an
     * initialiser that ran earlier would read a property that has not been assigned yet.
     *
     * App-scoped on purpose: a multi-gigabyte transfer must not be tied to the screen that started it,
     * and the foreground service that keeps it alive only renders progress — it does not own the work.
     */
    val uploads = UploadCoordinator(
        gateway = gateway,
        session = session,
        elevations = elevations,
        journal = uploadJournal,
        stager = uploadStager,
        documents = uploadDocuments,
        elevationAnswers = elevationAnswers,
        serverKey = ::uploadServerKey,
        scope = appScope,
    )

    val fileTransfers = app.relaxkonos.mobile.data.FileTransferCoordinator(
        scope = appScope,
        activeOwner = { activeSession },
        startKeeper = { lease -> app.relaxkonos.mobile.service.FileTransferForegroundService.start(appContext, lease) },
        onFailure = { kind, _ -> showNotice(UiMessage(if (kind == app.relaxkonos.mobile.data.TransferKind.Upload)
            R.string.files_mutation_unknown else R.string.files_download_failed)) },
    )

    init { appScope.launch { session.state.collect { fileTransfers.sessionChanged() } } }

    /**
     * The identity an unfinished upload belongs to: server, account, workspace and this device.
     *
     * Same shape as the desktop client's session key, and for the same reason: a session id is only
     * meaningful to the identity that opened it, so an entry from another server — or another account on
     * the same server — must never be offered as something to continue.
     */
    private fun uploadServerKey(): String? {
        val active = session.state.value as? SessionState.Active ?: return null
        val device = "${Build.MANUFACTURER} ${Build.MODEL}".trim()
        return "upload-v2|${active.serviceId}|${active.userId}|${active.workspaceId}|$device"
    }

    /**
     * Keeps the unfinished-upload list in step with the signed-in identity.
     *
     * Signing in drops entries belonging to another server and any cache copy nothing owns; signing out
     * empties the list, because an entry that cannot be sent to anywhere is not something to offer. This
     * runs here rather than in a screen so it happens even when the user never opens Files.
     */
    init {
        appScope.launch {
            session.state.collect { state ->
                uploads.sessionChanged()
                if (state is SessionState.Active) uploads.forgetOtherServers() else uploads.restore()
            }
        }
    }

    private companion object {
        const val UPLOAD_JOURNAL_FILE = "upload-resume.txt"
    }
}

/**
 * Holds the process-wide [AppContainer] so a recreated activity reuses the same session and vaults.
 *
 * It also installs the vault's diagnostic sink, and only in a debug build: the Keystore behaviour
 * behind the credential vaults cannot be reproduced in a JVM test, so a real device needs a way to
 * report which platform refusal it hit. A release build leaves the sink unset, so the security
 * package never reaches for `android.util.Log` at all.
 */
class RelaxKonApplication : Application() {
    lateinit var container: AppContainer
        private set

    override fun onCreate() {
        super.onCreate()
        // Network clients can run before a login screen exists. Recreating that screen
        // must not reset pending certificate reviews for other requests.
        app.relaxkonos.mobile.core.net.ServerCertificateTrust.initialize(this)
        if (BuildConfig.DEBUG) {
            VaultDiagnostics.sink = { event, detail ->
                Log.d(VaultDiagnostics.TAG, if (detail == null) event else "$event: $detail")
            }
            SshDiagnostics.sink = { event, detail ->
                Log.d(SshDiagnostics.TAG, if (detail == null) event else "$event: $detail")
            }
        }
        container = AppContainer(this)
    }
}
