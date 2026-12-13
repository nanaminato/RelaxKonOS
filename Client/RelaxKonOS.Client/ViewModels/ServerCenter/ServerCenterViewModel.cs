using RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;
using RelaxKonOS.UI.ServerInstallation;
using RelaxKonOS.UI;
using System.Collections.ObjectModel;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;
using System.Collections;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.ViewModels.ServerCenter;

/// <summary>
/// Login-independent desktop host inventory. It keeps selectable SSH server-and-user targets;
/// credentials remain in platform secure storage and deployment remains a separate remote action.
/// </summary>
public partial class ServerCenterViewModel : ObservableObject, IServerCenterWorkspacePresentation, IServerCenterHistoryPresentation, IServerCenterHostsPresentation, IServerCenterDeploymentPresentation, IServerInstallationWizardHost, IServerCenterManagementPresentation
{
    private readonly IHostTargetStore _targets;
    private readonly IServerCenterConnectionResolver _connections;
    private readonly ISshHostKeyTrustStore _hostKeys;
    private readonly ISshCredentialStore _sshCredentials;
    private readonly SshDesktopSession _sshDesktop;
    private readonly IServerCenterReleaseSource _releaseSource;
    private readonly IServerCenterOperationJournal _operationJournal;
    private readonly LoginLocalizationService _localization;
    private ServerCenterHostKeyObservation? _pendingHostKey;
    private string? _selectedPlatformHostId;
    private bool _refreshingHostSelection;
    private readonly Dictionary<string, ServerHostSnapshotDto> _installationSnapshots = new();
    private readonly Dictionary<string, ServerHostProbeDto> _hostProbes = new();
    public string InstallationInfoTitle => T("server_center.installation.title", "Installed server details");
    public string RefreshActionDescription => T("login.local_manage_refresh_hint", "Check the current installation and service health");
    public string InstallActionDescription => T("login.local_manage_install_hint", "Choose a release package and review installation options");
    public string RepairActionDescription => T("login.local_manage_repair_hint", "Restore services, certificates and firewall rules");
    public string RollbackActionDescription => T("login.local_manage_rollback_hint", "Switch back to the last verified version");
    public string UninstallActionDescription => T("login.local_manage_uninstall_hint", "Remove Server; keep data by default");
    public string InstallationInfoNote => T("server_center.installation.note", "Last verified over SSH. Run host preflight to refresh.");
    public ServerInstallationDetail HostStatus
    {
        get
        {
            var snapshot = SelectedHost is { } host ? _installationSnapshots.GetValueOrDefault(host.HostId) : null;
            var installed = snapshot?.Installed ?? SelectedHost?.LastVerified?.Installed;
            var healthy = snapshot?.Healthy ?? SelectedHost?.LastVerified?.Healthy;
            return installed is null ? new ServerInstallationDetail("", T("server_center.installation.unknown", "Not provided"), ServerInstallationStatus.Unknown)
                : installed == false ? new ServerInstallationDetail("", T("server_center.installation.not_installed", "Not installed"), ServerInstallationStatus.Warning)
                : healthy == true ? new ServerInstallationDetail("", T("server_center.installation.healthy", "Health check passed"), ServerInstallationStatus.Positive)
                : new ServerInstallationDetail("", T("server_center.installation.unhealthy", "Health check did not pass"), ServerInstallationStatus.Negative);
        }
    }
    partial void OnVerifiedStateTextChanged(string value) => OnPropertyChanged(nameof(HostStatus));
    public IReadOnlyList<ServerInstallationDetail> InstallationDetails => SelectedHost is { } host
        ? ServerInstallationDetails.Build(host, _installationSnapshots.GetValueOrDefault(host.HostId),
            _hostProbes.GetValueOrDefault(host.HostId), T)
        : Array.Empty<ServerInstallationDetail>();

    public ServerCenterViewModel(
        IHostTargetStore targets,
        IServerCenterConnectionResolver connections,
        ISshHostKeyTrustStore hostKeys,
        ISshCredentialStore sshCredentials,
        SshDesktopSession sshDesktop,
        IServerCenterReleaseSource releaseSource,
        IServerCenterOperationJournal operationJournal,
        LoginLocalizationService localization)
    {
        _targets = targets;
        _connections = connections;
        _hostKeys = hostKeys;
        _sshCredentials = sshCredentials;
        _sshDesktop = sshDesktop;
        _releaseSource = releaseSource;
        _operationJournal = operationJournal;
        _localization = localization;
        HistoryLabels = CreateHistoryLabels();
        _localization.LanguageChanged += (_, _) =>
        {
            HistoryLabels = CreateHistoryLabels();
            OnPropertyChanged(string.Empty);
        };
    }

    public ObservableCollection<ServerHostTarget> Hosts { get; } = [];
    public ObservableCollection<ServerCenterOperationRecord> Operations { get; } = [];
    HostPlatformKind? IServerInstallationWizardHost.SelectedPlatformKind => SelectedPlatform?.Platform;

    public IReadOnlyList<HostPlatformOption> Platforms { get; } =
    [
        new(HostPlatformKind.Windows, "Windows"),
        new(HostPlatformKind.Linux, "Linux")
    ];
    public bool HasHosts => Hosts.Count > 0;
    public bool HasSelectedHost => SelectedHost is not null;
    public bool ShowMaintenanceSudoPassword => SelectedPlatform?.Platform == HostPlatformKind.Linux;
    public bool HasOperations => Operations.Count > 0;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddHostCommand))] private string _host = string.Empty;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddHostCommand))] private string _port = "22";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddHostCommand))] private string _userName = string.Empty;
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _newHostPassword = string.Empty;
    [ObservableProperty] private bool _saveNewHostPassword = true;
    [ObservableProperty] private ServerHostTarget? _selectedHost;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(AddHostCommand))] private bool _isBusy;
    [ObservableProperty] private double _deploymentTransferProgress;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeploymentProgressIndeterminate))]
    private bool _isDeploymentTransferActive;
    public bool IsDeploymentProgressIndeterminate => !IsDeploymentTransferActive;
    [ObservableProperty] private bool _installationWizardOpen;
    [ObservableProperty] private bool _hasPreviousVersion;
    [ObservableProperty] private bool _hasIncompleteInstallation;
    [ObservableProperty] private string _maintenanceSudoPassword = string.Empty;
    [ObservableProperty] private bool _maintenanceAddFirewallRule;
    public string FirewallChoiceText => T("server_center.firewall_choice", "Add a firewall rule for the server TCP port");
    public string FirewallHelpText => T("server_center.firewall_help", "Only an enabled firewall is changed. If disabled, a notice is shown and no rule is added.");
    [ObservableProperty] private bool _repairLanCertificate;
    [ObservableProperty] private string _repairCertificateIdentities = "localhost,127.0.0.1";
    public string RepairCertificateText => T("server_center.repair_certificate", "Regenerate the LAN self-signed certificate during repair");
    public string RepairCertificateNote => T("server_center.repair_certificate_note", "Enter the current LAN IP or DNS names, separated by commas. Repair restarts the service; clients must trust the new certificate again.");
    public bool CanManageCertificate => HasManagedInstallation && SelectedHost?.LastVerified?.Mode != ServerInstallMode.LinuxUser;
    public bool CanManageFirewall => HasManagedInstallation && SelectedHost?.LastVerified?.Mode is ServerInstallMode.WindowsSystem or ServerInstallMode.LinuxSystem;
    public bool HasManagedInstallation => SelectedHost?.LastVerified?.Installed == true;
    public string UpdateText => T("server_center.update", "Update RelaxKonOS");
    public string RecoverText => T("server_center.recover", "Recover installation");
    public string IncompleteInstallationText => T("server_center.incomplete_installation", "Services exist but the managed installation record is missing. Recover the installation before updating or uninstalling.");
    public string MaintenanceSudoPasswordText => T("server_center.wizard.sudo_password", "Administrator password (sudo user or root; blank uses SSH password)");
    [ObservableProperty] private string _operationDiagnostics = string.Empty;
    public bool ShowWorkspaceProgress => IsBusy && !InstallationWizardOpen;
    public IReadOnlyDictionary<Enum, string> HistoryLabels { get; private set; }

    private IReadOnlyDictionary<Enum, string> CreateHistoryLabels()
    {
        var labels = new Dictionary<Enum, string>();
        Add<ServerDeploymentKind>("kind");
        Add<ServerDeploymentState>("state");
        Add<ServerDeploymentPhase>("phase");
        return labels;

        void Add<TEnum>(string group) where TEnum : struct, Enum
        {
            foreach (var value in Enum.GetValues<TEnum>())
                labels[value] = T($"server_center.history.{group}.{value.ToString().ToLowerInvariant()}", value.ToString());
        }
    }

    private string HistoryLabel(Enum value) => HistoryLabels.GetValueOrDefault(value) ?? value.ToString();

    private string OperationStatus(ServerCenterOperationRecord operation) =>
        (operation.State, operation.Phase) switch
        {
            (ServerDeploymentState.Succeeded, ServerDeploymentPhase.Completed)
                or (ServerDeploymentState.Queued, ServerDeploymentPhase.Queued)
                or (ServerDeploymentState.Failed, ServerDeploymentPhase.Failed)
                or (ServerDeploymentState.Cancelled, ServerDeploymentPhase.Cancelled)
                or (ServerDeploymentState.Interrupted, ServerDeploymentPhase.Interrupted) => HistoryLabel(operation.State),
            _ => $"{HistoryLabel(operation.State)} · {HistoryLabel(operation.Phase)}"
        };

    public string OperationDetailsText => SelectedOperation is { } operation
        ? string.Join(Environment.NewLine, new[] { $"{operation.StartedAtLocalText} · {HistoryLabel(operation.Kind)} · {OperationStatus(operation)}",
            operation.SafeMessage, operation.ProblemCode, operation.OperationId.ToString(), OperationDiagnostics }
            .Where(line => !string.IsNullOrWhiteSpace(line)))
        : string.Empty;
    [ObservableProperty] private string _sshPassword = string.Empty;
    [ObservableProperty] private string _hostKeyFingerprint = string.Empty;
    [ObservableProperty] private bool _needsHostKeyConfirmation;

    /// <summary>本次核对是「替换已固定的密钥」，而不是「首次固定」。</summary>
    [ObservableProperty] private bool _hostKeyReplacesPinnedKey;

    [ObservableProperty] private bool _hostKeyChanged;
    [ObservableProperty] private string _previousHostKeyFingerprint = string.Empty;
    [ObservableProperty] private string _previousHostKeyConfirmedText = string.Empty;
    [ObservableProperty] private HostPlatformOption? _selectedPlatform;
    [ObservableProperty] private string _verifiedStateText = string.Empty;
    [ObservableProperty] private string _lastProbeText = string.Empty;
    [ObservableProperty] private bool _deleteServerData;
    [ObservableProperty] private bool _removeSmb;
    [ObservableProperty] private bool _removeNginx;
    [ObservableProperty] private bool _removeFrp;
    [ObservableProperty] private bool _removeMihomo;
    public string ComponentSelectionText => T("server_center.components_note", "Data is kept by default. Selected components can still be removed. Deleting data may also remove databases, backups and files used by containers.");
    public string RemoveSmbText => T("server_center.remove_smb", "Remove managed SMB shares");
    public string RemoveNginxText => T("server_center.remove_nginx", "Remove managed Nginx");
    public string RemoveFrpText => T("server_center.remove_frp", "Remove managed FRP");
    public string RemoveMihomoText => T("server_center.remove_mihomo", "Remove managed Mihomo");
    private long _selectionGeneration;
    private SelectionOrigin _selectionOrigin;
    private bool _linkingSelection;
    internal UninstallSelection CaptureUninstallSelection() => new(
        DeleteServerData ? ServerDataRetention.Delete : ServerDataRetention.Retain,
        (RemoveSmb ? Removal.Smb : 0) | (RemoveNginx ? Removal.Nginx : 0) |
        (RemoveFrp ? Removal.Frp : 0) | (RemoveMihomo ? Removal.Mihomo : 0), _selectionOrigin);
    [ObservableProperty] private ServerCenterOperationRecord? _selectedOperation;

    /// <summary>Workspace-owned modal presentation; the view model owns the deployment action only.</summary>
    public Func<Task>? ShowInstallationWizardAsync { get; set; }
    public Func<string, Task>? ShowManagementDialogAsync { get; set; }
    public Func<ServerRollbackReview, Task<bool>>? ConfirmRollbackAsync { get; set; }

    public string Title => T("server_center.title", "Server centre");
    public string Subtitle => T("server_center.subtitle", "Manage SSH hosts and RelaxKonOS server installations.");
    public string NavigationMenuTitle => T("common.view", "View");
    public string HostsPageTitle => T("server_center.page.hosts", "Hosts");
    public string DeploymentPageTitle => T("server_center.page.deployment", "Installation and maintenance");
    ICommand IServerCenterManagementPresentation.ConfigureCommand => ConfigureCommand;
    IEnumerable<IServerStatusBadgePresentation> IServerCenterManagementPresentation.CurrentConfigurationDetails => CurrentConfigurationDetails;
    ICommand IServerCenterManagementPresentation.EnsureFirewallCommand => EnsureFirewallCommand;
    IServerStatusBadgePresentation IServerCenterManagementPresentation.HostStatus => HostStatus;
    IEnumerable<IServerStatusBadgePresentation> IServerCenterManagementPresentation.InstallationDetails => InstallationDetails;
    ICommand IServerCenterManagementPresentation.RemoveFirewallCommand => RemoveFirewallCommand;
    ICommand IServerCenterManagementPresentation.RepairCommand => RepairCommand;
    ICommand IServerCenterManagementPresentation.UninstallCommand => UninstallCommand;

    IServerCenterDeploymentPresentation IServerCenterWorkspacePresentation.Deployment => this;
    IEnumerable<ServerHostTarget> IServerCenterDeploymentPresentation.Hosts => Hosts;
    IServerStatusBadgePresentation IServerCenterDeploymentPresentation.HostStatus => HostStatus;
    ICommand IServerCenterDeploymentPresentation.RecoverCommand => RecoverCommand;
    ICommand IServerCenterDeploymentPresentation.ProbeHostCommand => ProbeHostCommand;
    ICommand IServerCenterDeploymentPresentation.OpenInstallationWizardCommand => OpenInstallationWizardCommand;
    ICommand IServerCenterDeploymentPresentation.UpdateCommand => UpdateCommand;
    ICommand IServerCenterDeploymentPresentation.RollbackCommand => RollbackCommand;

    async Task IServerCenterDeploymentPresentation.ShowManagementSectionAsync(string section)
    {
        if (IsBusy || ShowManagementDialogAsync is not { } show) return;
        if (section is not ("settings" or "components" or "repair" or "details" or "uninstall")) return;

        if (section is "settings" or "components" or "repair")
        {
            await ProbeHostCommand.ExecuteAsync(null);
            if (section is "settings" or "components" && !PrepareConfiguration()) return;
        }
        await show(section);
    }

    IServerCenterHostsPresentation IServerCenterWorkspacePresentation.Hosts => this;
    IEnumerable<ServerHostTarget> IServerCenterHostsPresentation.Hosts => Hosts;
    ICommand IServerCenterHostsPresentation.ConfirmHostKeyCommand => ConfirmHostKeyCommand;
    ICommand IServerCenterHostsPresentation.RemoveHostCommand => RemoveHostCommand;
    ICommand IServerCenterHostsPresentation.AddHostCommand => AddHostCommand;

    IServerCenterHistoryPresentation IServerCenterWorkspacePresentation.History => this;
    IEnumerable IServerCenterHistoryPresentation.Platforms => Platforms;
    IEnumerable IServerCenterHistoryPresentation.Operations => Operations;
    object? IServerCenterHistoryPresentation.SelectedPlatform
    {
        get => SelectedPlatform;
        set => SelectedPlatform = (HostPlatformOption?)value;
    }
    object? IServerCenterHistoryPresentation.SelectedOperation
    {
        get => SelectedOperation;
        set => SelectedOperation = (ServerCenterOperationRecord?)value;
    }
    ICommand IServerCenterHistoryPresentation.LoadOperationHistoryCommand => LoadOperationHistoryCommand;
    ICommand IServerCenterHistoryPresentation.RefreshOperationCommand => RefreshOperationCommand;
    ICommand IServerCenterHistoryPresentation.ClearOperationHistoryCommand => ClearOperationHistoryCommand;

    public string HistoryTimeHeader => T("server_center.history.time", "Started at");
    public string HistoryKindHeader => T("server_center.history.kind", "Operation");
    public string HistoryStateHeader => T("server_center.history.state", "State");
    public string HistoryMessageHeader => T("server_center.history.message", "Message");
    public string HistoryPageTitle => T("server_center.page.history", "Operation history");
    public string SelectHostHint => T("server_center.select_host_hint", "Select a server in the hosts list.");
    public string HostsLabel => T("server_center.hosts", "Managed hosts");
    public string EmptyHostsText => T("server_center.empty", "No managed hosts have been added on this device.");
    public string AddHostLabel => T("server_center.add_host", "Add host");
    public string HostLabel => T("server_center.ssh_host", "SSH host");
    public string PortLabel => T("server_center.ssh_port", "Port");
    public string UserLabel => T("server_center.ssh_user", "SSH user");
    public string DisplayNameLabel => T("server_center.host_name", "Name (optional)");
    public string AddText => T("server_center.add", "Add host");
    public string RemoveText => T("server_center.remove", "Remove local host record");
    public string CloseText => T("common.close", "Close");
    public string CachedStateText => T("server_center.cached_state", "The status shown here is the last SSH verification, not a live health check.");
    public string SshPasswordLabel => T("server_center.ssh_password", "SSH password");
    public string NewHostPasswordLabel => T("server_center.new_host_password", "SSH password (optional)");
    public string SaveNewHostPasswordText => T("server_center.save_new_host_password", "Save this password securely on this device");
    public string DeploymentPasswordHint => T("server_center.deployment_password", "SSH password (leave blank to use the saved password)");
    public string SelectedTargetLabel => T("server_center.selected_target", "Server and user");
    // 首次固定与替换已固定的密钥共用一次核对，只有文案与是否需要并排展示旧指纹不同
    // （判定见 SshHostKeyReviewRules）。密钥变更曾经只是一行红字、没有任何出口——而 DHCP 地址漂移、
    // 克隆虚拟机或重装系统都会让指纹变化，用户必须有办法核对并接受新指纹后再继续。
    public string ConfirmHostKeyText => HostKeyReplacesPinnedKey
        ? T("server_center.host_key_replace_confirm", "Accept the new fingerprint")
        : T("server_center.confirm_host_key", "I verified this fingerprint");
    public string HostKeyReviewTitle => HostKeyReplacesPinnedKey
        ? T("server_center.host_key_replace_title", "SSH host key changed")
        : T("server_center.host_key_review_title", "Confirm SSH host key");
    public string HostKeyReviewText => HostKeyReplacesPinnedKey
        ? T("server_center.host_key_replace_message", "The fingerprint this host presented no longer matches the one saved on this device. A host rebuilt with new keys and another machine taking over this address under DHCP look exactly the same here. Accepting replaces the saved fingerprint; it is never replaced silently.")
        : T("server_center.host_key_review", "Verify this SSH host-key fingerprint with the host administrator before trusting it:");
    public string PinnedFingerprintLabel => T("server_center.pinned_fingerprint", "Fingerprint saved on this device");
    public string ObservedFingerprintLabel => T("server_center.observed_fingerprint", "Fingerprint this handshake presented");
    public string PlatformLabel => T("server_center.host_platform", "Host platform");
    public string ProbeText => T("server_center.probe", "Run host preflight");
    public string ProbeHelpText => T("server_center.probe_help", "Preflight uploads the fixed deployment launcher, reads OS, architecture, permissions and current installation status, then saves a timestamped SSH verification.");
    public string DeployText => SelectedHost?.LastVerified?.Installed == true
        ? T("server_center.update", "Install update")
        : T("server_center.install", "Install RelaxKonOS");
    public string RepairText => T("server_center.repair", "Repair current installation");
    public string RollbackText => T("server_center.rollback", "Restore previous version");
    public string UninstallText => T("server_center.uninstall", "Uninstall server");
    public string DeleteServerDataText => T("server_center.delete_data", "Also permanently delete managed data");
    public string OperationHistoryText => T("server_center.operation_history", "Operation history");
    public string LoadOperationHistoryText => T("server_center.load_operation_history", "Load operation history");
    public string ClearOperationHistoryText => T("server_center.clear_operation_history", "Clear completed records");
    public string RefreshOperationText => T("server_center.refresh_operation", "Refresh selected operation from host");
    public bool HasVerifiedState => !string.IsNullOrWhiteSpace(VerifiedStateText);
    public bool HasLastProbe => !string.IsNullOrWhiteSpace(LastProbeText);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedPlatformText))]
    private bool _detectingPlatform;
    public string SelectedPlatformText => SelectedPlatform?.DisplayName ?? (DetectingPlatform
        ? T("server_center.platform_detecting", "Detecting host platform…")
        : T("server_center.platform_unknown", "Not detected"));

    [RelayCommand]
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            var loaded = await _targets.LoadAsync(cancellationToken).ConfigureAwait(true);
            var connected = _sshDesktop.Endpoint;
            if (connected is not null && !loaded.Any(host =>
                    string.Equals(host.HostId, ServerHostTargetRules.HostId(connected.Host, connected.Port, connected.UserName), StringComparison.Ordinal)))
            {
                var currentTarget = ServerHostTargetRules.Create(
                    connected.Host, connected.Port, connected.UserName, null, DateTimeOffset.UtcNow);
                await _targets.UpsertAsync(currentTarget, cancellationToken).ConfigureAwait(true);
                loaded = [.. loaded, currentTarget];
                StatusMessage = T("server_center.current_host_added", "The current SSH server and user were added to managed hosts.");
            }
            Hosts.Clear();
            foreach (var target in loaded.OrderByDescending(target => target.LastUsedAtUtc))
                Hosts.Add(target);
            SelectedHost = Hosts.FirstOrDefault(host => connected is not null &&
                string.Equals(host.SshHost, connected.Host, StringComparison.OrdinalIgnoreCase) &&
                host.SshPort == connected.Port && host.SshUserName == connected.UserName)
                ?? Hosts.FirstOrDefault();
            OnPropertyChanged(nameof(HasHosts));
        }
        catch (Exception)
        {
            ErrorMessage = T("server_center.load_failed", "Unable to read local host records.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ClearPendingHostKey()
    {
        _pendingHostKey = null;
        NeedsHostKeyConfirmation = false;
        HostKeyReplacesPinnedKey = false;
        HostKeyChanged = false;
        HostKeyFingerprint = string.Empty;
        PreviousHostKeyFingerprint = string.Empty;
        PreviousHostKeyConfirmedText = string.Empty;
    }

    private bool CanProbeHost() => !IsBusy && SelectedHost is not null && !HostKeyChanged;
    private bool CanOpenInstallationWizard() => !IsBusy && SelectedHost is not null && SelectedPlatform is not null && !HostKeyChanged && !HasIncompleteInstallation;
    partial void OnHasIncompleteInstallationChanged(bool value)
    {
        OpenInstallationWizardCommand.NotifyCanExecuteChanged();
        RecoverCommand.NotifyCanExecuteChanged();
    }
    private bool CanMaintain() => CanProbeHost() && SelectedPlatform is not null && HasLastProbe && SelectedHost?.LastVerified?.Installed == true;
    private bool CanRollback() => CanMaintain() && HasPreviousVersion;
    partial void OnHasPreviousVersionChanged(bool value) => RollbackCommand.NotifyCanExecuteChanged();
    private bool CanUninstall() => CanMaintain();
    private bool CanLoadOperationHistory() => !IsBusy && SelectedHost is not null;
    private bool CanRefreshOperation() => !IsBusy && SelectedHost is not null && SelectedPlatform is not null &&
                                          SelectedOperation?.HostId == SelectedHost.HostId && !HostKeyChanged;
    private bool CanConfirmHostKey() => !IsBusy && SelectedHost is not null && NeedsHostKeyConfirmation && _pendingHostKey is not null;

    private async Task<ServerCenterSshCredential?> ResolveCredentialAsync(
        ServerHostTarget target, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(SshPassword))
            return new ServerCenterSshCredential.Password(SshPassword);

        var endpoint = ServerCenterSshEndpoint.Create(target.SshHost, target.SshPort, target.SshUserName);
        var saved = await _sshCredentials.FindAsync(endpoint, cancellationToken).ConfigureAwait(true);
        if (saved is not null) return saved.ToCredential();

        ErrorMessage = T("server_center.password_required", "No saved SSH credential exists for this server and user. Add one on the Hosts page or enter a one-time password.");
        return null;
    }

    partial void OnSelectedHostChanged(ServerHostTarget? value)
    {
        CloseUninstallPreview();
        // A selector may briefly clear its selection while its current item is replaced.
        // Refreshing the same SSH target must not reset its detected platform or trust state.
        OnPropertyChanged(nameof(HasSelectedHost));
        if (_refreshingHostSelection) return;
        var changedTarget = !string.Equals(_selectedPlatformHostId, value?.HostId, StringComparison.Ordinal);
        _selectedPlatformHostId = value?.HostId;
        ClearPendingHostKey();
        SshPassword = string.Empty;
        if (changedTarget)
        {
            SelectedPlatform = null;
            HasPreviousVersion = false;
            HasIncompleteInstallation = false;
            MaintenanceSudoPassword = string.Empty;
        }
        VerifiedStateText = value?.LastVerified is { } verified ? FormatSnapshot(verified) : string.Empty;
        LastProbeText = string.Empty;
        MaintenanceAddFirewallRule = false;
        DeleteServerData = false;
        RemoveSmb = RemoveNginx = RemoveFrp = RemoveMihomo = false;
        if (changedTarget)
        {
            _historyGeneration++;
            HistoryEmpty = false;
            Operations.Clear();
            SelectedOperation = null;
            OnPropertyChanged(nameof(HasOperations));
        }
        OnPropertyChanged(nameof(DeployText));
        OnPropertyChanged(nameof(HasManagedInstallation));
        OnPropertyChanged(nameof(CanManageFirewall));
        OnPropertyChanged(nameof(InstallationDetails));
        OnPropertyChanged(nameof(HostStatus));
        UpdateCommand.NotifyCanExecuteChanged();
        RemoveHostCommand.NotifyCanExecuteChanged();
        ConfirmHostKeyCommand.NotifyCanExecuteChanged();
        ProbeHostCommand.NotifyCanExecuteChanged();
        OpenInstallationWizardCommand.NotifyCanExecuteChanged();
        RecoverCommand.NotifyCanExecuteChanged();
        RepairCommand.NotifyCanExecuteChanged();
        ConfigureCommand.NotifyCanExecuteChanged();
        EnsureFirewallCommand.NotifyCanExecuteChanged();
        RemoveFirewallCommand.NotifyCanExecuteChanged();
        RollbackCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        LoadOperationHistoryCommand.NotifyCanExecuteChanged();
        ClearOperationHistoryCommand.NotifyCanExecuteChanged();
        RefreshOperationCommand.NotifyCanExecuteChanged();
    }
    partial void OnIsBusyChanged(bool value)
    {
        InvalidatePreview();
        if (!value) MaintenanceSudoPassword = string.Empty;
        UpdateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowWorkspaceProgress));
        ClearOperationHistoryCommand.NotifyCanExecuteChanged();
        RemoveHostCommand.NotifyCanExecuteChanged();
        ConfirmHostKeyCommand.NotifyCanExecuteChanged();
        ProbeHostCommand.NotifyCanExecuteChanged();
        OpenInstallationWizardCommand.NotifyCanExecuteChanged();
        RecoverCommand.NotifyCanExecuteChanged();
        RepairCommand.NotifyCanExecuteChanged();
        ConfigureCommand.NotifyCanExecuteChanged();
        EnsureFirewallCommand.NotifyCanExecuteChanged();
        RemoveFirewallCommand.NotifyCanExecuteChanged();
        RollbackCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        LoadOperationHistoryCommand.NotifyCanExecuteChanged();
        RefreshOperationCommand.NotifyCanExecuteChanged();
    }
    partial void OnErrorMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(HasManagementStatus));
    }
    partial void OnNeedsHostKeyConfirmationChanged(bool value)
    {
        InvalidatePreview();
        ConfirmHostKeyCommand.NotifyCanExecuteChanged();
    }
    partial void OnHostKeyReplacesPinnedKeyChanged(bool value)
    {
        OnPropertyChanged(nameof(ConfirmHostKeyText));
        OnPropertyChanged(nameof(HostKeyReviewTitle));
        OnPropertyChanged(nameof(HostKeyReviewText));
    }
    partial void OnHostKeyChangedChanged(bool value)
    {
        InvalidatePreview();
        ProbeHostCommand.NotifyCanExecuteChanged();
        OpenInstallationWizardCommand.NotifyCanExecuteChanged();
        RecoverCommand.NotifyCanExecuteChanged();
        RepairCommand.NotifyCanExecuteChanged();
        ConfigureCommand.NotifyCanExecuteChanged();
        EnsureFirewallCommand.NotifyCanExecuteChanged();
        RemoveFirewallCommand.NotifyCanExecuteChanged();
        RollbackCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        RefreshOperationCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedPlatformChanged(HostPlatformOption? value)
    {
        InvalidatePreview();
        OnPropertyChanged(nameof(SelectedPlatformText));
        OnPropertyChanged(nameof(ShowMaintenanceSudoPassword));
        ProbeHostCommand.NotifyCanExecuteChanged();
        OpenInstallationWizardCommand.NotifyCanExecuteChanged();
        RecoverCommand.NotifyCanExecuteChanged();
        RepairCommand.NotifyCanExecuteChanged();
        ConfigureCommand.NotifyCanExecuteChanged();
        EnsureFirewallCommand.NotifyCanExecuteChanged();
        RemoveFirewallCommand.NotifyCanExecuteChanged();
        RollbackCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
        RefreshOperationCommand.NotifyCanExecuteChanged();
    }
    partial void OnLastProbeTextChanged(string value)
    {
        UpdateCommand.NotifyCanExecuteChanged();
        RepairCommand.NotifyCanExecuteChanged();
        ConfigureCommand.NotifyCanExecuteChanged();
        EnsureFirewallCommand.NotifyCanExecuteChanged();
        RemoveFirewallCommand.NotifyCanExecuteChanged();
        RollbackCommand.NotifyCanExecuteChanged();
        UninstallCommand.NotifyCanExecuteChanged();
    }
    partial void OnDeleteServerDataChanged(bool value) => ChangeSelection(SelectionOrigin.Retention, value);
    partial void OnRemoveSmbChanged(bool value) => ChangeSelection(SelectionOrigin.Smb, value);
    partial void OnRemoveNginxChanged(bool value) => ChangeSelection(SelectionOrigin.Nginx, value);
    partial void OnRemoveFrpChanged(bool value) => ChangeSelection(SelectionOrigin.Frp, value);
    partial void OnRemoveMihomoChanged(bool value) => ChangeSelection(SelectionOrigin.Mihomo, value);

    private void ChangeSelection(SelectionOrigin origin, bool value)
    {
        if (_linkingSelection) return;
        _selectionOrigin = origin;
        _selectionGeneration++;
        _linkingSelection = true;
        try
        {
            if (origin == SelectionOrigin.Retention && value)
                RemoveSmb = RemoveNginx = RemoveFrp = RemoveMihomo = true;
            else if (!value) DeleteServerData = false;
        }
        finally { _linkingSelection = false; }
        InvalidatePreview();
        UninstallCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedOperationChanged(ServerCenterOperationRecord? value)
    {
        OperationDiagnostics = string.Empty;
        OnPropertyChanged(nameof(OperationDetailsText));
        RefreshOperationCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectedOperation));
    }

    private async Task ApplySnapshotAsync(
        ServerHostTarget target,
        ServerHostSnapshotDto snapshot,
        CancellationToken cancellationToken)
    {
        _installationSnapshots[target.HostId] = snapshot;
        if (_reviewedConfigurationHostId == target.HostId)
        {
            // Refresh the verified facts without replacing the user's editable draft.
            _reviewedConfiguration = snapshot;
            OnPropertyChanged(nameof(CurrentConfigurationDetails));
            OnPropertyChanged(nameof(CanConfigureFileAccess));
            OnPropertyChanged(nameof(CanConfigureAutoStart));
            OnPropertyChanged(nameof(CanConfigureGuardian));
            OnPropertyChanged(nameof(HasConfigurationFacts));
        }
        var verified = ServerHostTargetRules.ApplyVerifiedState(
            target, ServerHostTargetRules.VerifiedStateFrom(snapshot), DateTimeOffset.UtcNow);
        var saved = await _targets.UpsertAsync(verified, cancellationToken).ConfigureAwait(true);
        ReplaceHost(saved);
        if (SelectedHost?.HostId != target.HostId) return;
        SelectedHost = saved;
        VerifiedStateText = FormatSnapshot(saved.LastVerified!);
    }

    private void ReplaceHost(ServerHostTarget host)
    {
        var incumbent = Hosts.FirstOrDefault(item => item.HostId == host.HostId);
        var refreshSelection = SelectedHost?.HostId == host.HostId;
        _refreshingHostSelection = refreshSelection;
        try
        {
            if (incumbent is not null) Hosts[Hosts.IndexOf(incumbent)] = host;
            else Hosts.Insert(0, host);
            if (refreshSelection) SelectedHost = host;
        }
        finally { _refreshingHostSelection = false; }
        if (refreshSelection) OnSelectedHostChanged(host);
        OnPropertyChanged(nameof(HasHosts));
    }

    private string FormatProbe(ServerHostProbeDto probe)
    {
        if (SelectedHost is { } host) _hostProbes[host.HostId] = probe;
        OnPropertyChanged(nameof(InstallationDetails));
        OnPropertyChanged(nameof(HostStatus));
        return string.Format(
            T("server_center.probe_summary", "{0} · {1} · {2}"),
            probe.HostPlatform, probe.Architecture,
            probe.Elevated ? T("server_center.elevated", "elevated") : T("server_center.not_elevated", "not elevated"));
    }

    private string FormatSnapshot(ServerHostVerifiedState state) => string.Format(
        T("server_center.verified_state", "Verified through SSH at {0}: {1}"),
        state.VerifiedAtUtc.LocalDateTime.ToString("g"),
        !state.Installed ? T("server_center.not_installed", "RelaxKonOS is not installed") :
        state.Healthy ? string.Format(T("server_center.healthy_version", "Healthy · {0}"), state.Version ?? "?") :
        string.Format(T("server_center.unhealthy_version", "Installed but unhealthy · {0}"), state.Version ?? "?"));

    private static bool PlatformMatches(HostPlatformKind platform, HostPlatformKind observed) => platform == observed;

    private static async Task<HostPlatformKind?> DetectHostPlatformAsync(
        ServerCenterHostSession session, CancellationToken cancellationToken)
    {
        var linux = await session.Transport.RunAsync("uname -s", cancellationToken).ConfigureAwait(true);
        if (linux.Succeeded && string.Equals(linux.StandardOutput.Trim(), "Linux", StringComparison.OrdinalIgnoreCase))
            return HostPlatformKind.Linux;

        var windows = await session.Transport.RunAsync(
            "powershell.exe -NoProfile -NonInteractive -Command \"[Console]::Out.Write('Windows')\"", cancellationToken).ConfigureAwait(true);
        return windows.Succeeded && string.Equals(windows.StandardOutput.Trim(), "Windows", StringComparison.OrdinalIgnoreCase)
            ? HostPlatformKind.Windows
            : null;
    }

    private static bool HasUsableCertificate(ServerInstallationOptions installation) =>
        installation.CertificateMode != ServerCertificateMode.Custom ||
        (!string.IsNullOrWhiteSpace(installation.CertificatePath) && File.Exists(installation.CertificatePath) &&
         (installation.CertificateFormat != ServerCertificateFormat.Pem ||
          (!string.IsNullOrWhiteSpace(installation.CertificatePrivateKeyPath) && File.Exists(installation.CertificatePrivateKeyPath))));


    private static ServerInstallMode? StatusMode(HostPlatformKind platform, ServerHostProbeDto probe) =>
        probe.ExistingMode ?? RecommendedMode(platform, probe);

    private static ServerDeploymentOptions StatusOptions(ServerInstallMode mode) => new(
        ServerPackageSourceKind.OfficialStable,
        ServerNetworkProfile.Loopback,
        ServerDataRetention.Retain,
        mode);

    string IServerInstallationWizardHost.Text(string key, string fallback) => Text(key, fallback);

    internal string Text(string key, string fallback) => _localization.Get(key, fallback);

    private string T(string key, string fallback) => Text(key, fallback);
}

public sealed record HostPlatformOption(HostPlatformKind Platform, string DisplayName);
