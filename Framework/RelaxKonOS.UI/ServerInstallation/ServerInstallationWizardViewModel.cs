using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.UI.ServerInstallation;

/// <summary>Short, modal install flow. It collects only supported package and mode choices before touching the host.</summary>
public sealed partial class ServerInstallationWizardViewModel : ObservableObject
{
    private readonly IServerInstallationWizardHost _serverCenter;
    private readonly Action _close;
    private readonly Func<Task<bool>> _cancelRequested;
    private object?[] _initialDraft;
    private readonly Func<Task<string?>> _chooseServerBundle;
    private readonly Func<Task> _showHostAddresses;
    private readonly Func<ServerInstallationOptions, Task<bool>> _deploy;
    public bool IsLocalInstallation { get; }
    public bool CanShowHostAddresses => !IsLocalInstallation;

    public ServerInstallationWizardViewModel(IServerInstallationWizardHost serverCenter, Action close, Func<Task<bool>> cancelRequested,
        Func<Task<string?>> chooseServerBundle, Func<Task> showHostAddresses,
        Func<ServerInstallationOptions, Task<bool>>? localDeploy = null)
    {
        _serverCenter = serverCenter;
        _close = close;
        _cancelRequested = cancelRequested;
        _chooseServerBundle = chooseServerBundle;
        _showHostAddresses = showHostAddresses;
        IsLocalInstallation = localDeploy is not null;
        IsUpgrade = !IsLocalInstallation && serverCenter.SelectedHost?.LastVerified?.Installed == true;
        _deploy = localDeploy ?? (options => serverCenter.DeployAsync(options));
        Sources =
        [
            new InstallationSourceOption(ServerPackageSourceKind.OfficialStable, Text("server_center.wizard.source_official", "Official release")),
            new InstallationSourceOption(ServerPackageSourceKind.LocalBundle, Text("server_center.wizard.source_local", "Local release bundle")),
            new InstallationSourceOption(ServerPackageSourceKind.RemoteBundle, Text("server_center.wizard.source_server", "Bundle on this SSH server")),
            new InstallationSourceOption(ServerPackageSourceKind.DirectUrl, Text("server_center.wizard.source_url", "Custom HTTPS download"))
        ];
        if (IsLocalInstallation) Sources = Sources.Where(source => source.Source != ServerPackageSourceKind.RemoteBundle).ToArray();
        SelectedSource = Sources[0];

        Modes = BuildModes(IsLocalInstallation ? HostPlatformKind.Windows : serverCenter.SelectedPlatformKind);
        Networks =
        [
            new NetworkOption(ServerNetworkProfile.Loopback, Text("server_center.wizard.network_loopback", "Local only (recommended)")),
            new NetworkOption(ServerNetworkProfile.Lan, Text("server_center.wizard.network_lan", "0.0.0.0 (all network interfaces)"))
        ];
        SelectedNetwork = Networks[0];
        CertificateModes =
        [
            new CertificateModeOption(ServerCertificateMode.None, Text("server_center.wizard.certificate_none", "No TLS certificate")),
            new CertificateModeOption(ServerCertificateMode.Custom, Text("server_center.wizard.certificate_custom", "Use a custom certificate")),
            new CertificateModeOption(ServerCertificateMode.SelfSigned, Text("server_center.wizard.certificate_self_signed", "Generate a self-signed certificate"))
        ];
        var installedUrl = IsLocalInstallation ? null : serverCenter.SelectedHost?.LastVerified?.ListenUrl;
        SelectedCertificateMode = CertificateModes[installedUrl?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true ? 2 : 0];
        if (Uri.TryCreate(installedUrl, UriKind.Absolute, out var installedUri)) ServerPortText = installedUri.Port.ToString();
        SelectedCertificateFormat = CertificateFormats[0];
        SelectedMode = Modes.FirstOrDefault(option => option.Mode == serverCenter.SelectedHost?.LastVerified?.Mode) ?? Modes[0];
        _initialDraft = CaptureDraft();
    }

    public bool HasDraftChanges => !_initialDraft.SequenceEqual(CaptureDraft());
    public void ResetDraftBaseline() => _initialDraft = CaptureDraft();

    private object?[] CaptureDraft() =>
    [
        GuardianEnabled,
        SelectedSource?.Source, SelectedMode?.Mode, LocalBundlePath, RemoteBundlePath,
        SelectedNetwork?.Profile, SelectedCertificateMode?.Mode, SelectedCertificateFormat?.Format,
        CertificatePath, CertificatePrivateKeyPath, CertificatePassword, SudoPassword, SelfSignedIdentities,
        ServerPortText, PackageUri, PackageDigest, ReleaseCatalogBaseUri, InstallRoot, DataRoot, ConfigRoot, StateRoot, CacheRoot,
        AddFirewallRule, DockerAccess, AllowUnsupportedSystem
    ];

    public void ClearSecrets() => SudoPassword = CertificatePassword = string.Empty;

    public IReadOnlyList<InstallationSourceOption> Sources { get; }
    public IReadOnlyList<InstallationModeOption> Modes { get; }
    public IReadOnlyList<NetworkOption> Networks { get; }
    public IReadOnlyList<CertificateModeOption> CertificateModes { get; }
    public IReadOnlyList<CertificateFormatOption> CertificateFormats { get; } =
    [
        new(ServerCertificateFormat.Pfx, "PFX / P12"),
        new(ServerCertificateFormat.Pem, "PEM certificate chain + private key")
    ];

    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private InstallationSourceOption? _selectedSource;
    [ObservableProperty] private InstallationModeOption? _selectedMode;
    [ObservableProperty] private string? _localBundlePath;
    [ObservableProperty] private string? _remoteBundlePath;
    [ObservableProperty] private NetworkOption? _selectedNetwork;
    [ObservableProperty] private CertificateModeOption? _selectedCertificateMode;
    [ObservableProperty] private CertificateFormatOption? _selectedCertificateFormat;
    [ObservableProperty] private string? _certificatePath;
    [ObservableProperty] private string? _certificatePrivateKeyPath;
    [ObservableProperty] private string _certificatePassword = string.Empty;
    [ObservableProperty] private string _sudoPassword = string.Empty;
    [ObservableProperty] private string _selfSignedIdentities = "localhost,127.0.0.1";
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private string _serverPortText = "5000";
    [ObservableProperty] private string? _packageUri;
    [ObservableProperty] private string? _packageDigest;
    [ObservableProperty] private string? _releaseCatalogBaseUri;
    [ObservableProperty] private string? _installRoot;
    [ObservableProperty] private string? _dataRoot;
    [ObservableProperty] private string? _configRoot;
    [ObservableProperty] private string? _stateRoot;
    [ObservableProperty] private string? _cacheRoot;
    [ObservableProperty] private bool _addFirewallRule;
    public string FirewallChoiceText => Text("server_center.firewall_choice", "Add an inbound firewall rule for the server TCP port");
    public string FirewallHelpText => Text("server_center.firewall_help", "Applies to network access. If the host firewall is disabled, you will be notified and no rule will be added.");
    [ObservableProperty] private bool _dockerAccess;
    [ObservableProperty] private bool _allowUnsupportedSystem;
    public bool IsOfficialSource => SelectedSource?.Source == ServerPackageSourceKind.OfficialStable;
    public bool IsDirectUrl => SelectedSource?.Source == ServerPackageSourceKind.DirectUrl;
    [ObservableProperty] private bool _guardianEnabled = true;
    [ObservableProperty] private bool _isUpgrade;
    partial void OnIsUpgradeChanged(bool value)
    {
        OnPropertyChanged(nameof(CanChooseGuardian));
        OnPropertyChanged(nameof(ReviewStepTitle));
        OnPropertyChanged(nameof(StepTitle));
        OnPropertyChanged(nameof(InstallText));
    }
    public bool CanChooseGuardian => CanInstallGuardian && !IsUpgrade;
    public bool CanInstallGuardian => SelectedMode?.Mode != ServerInstallMode.WindowsUser;
    public string GuardianChoiceText => Text("server_center.guardian_choice", "Install process guardian");
    public bool IsSystemMode => SelectedMode?.Mode != ServerInstallMode.LinuxUser;
    public bool IsWindowsUserMode => SelectedMode?.Mode == ServerInstallMode.WindowsUser;
    public bool CanEditDataRoot => !IsWindowsUserMode;
    public string PersonalModeHint => Text("server_center.wizard.windows_personal_hint", "Your account owns this installation and is its RelaxKonOS administrator. Installation and maintenance request UAC; daily operations use an owner-bound privileged helper. Administrator terminals run as LocalSystem. Paired devices share this identity.");
    public bool IsUserMode => SelectedMode?.Mode == ServerInstallMode.LinuxUser;
    public bool IsLinuxSystemMode => SelectedMode?.Mode == ServerInstallMode.LinuxSystem;
    public bool IsLinuxHost => !IsLocalInstallation && _serverCenter.SelectedPlatformKind == HostPlatformKind.Linux;
    // Automatic mode can resolve to System after SSH preflight. User modes do not configure
    // privileged host file access; the deployment layer discards system-only settings for them.
    public ServerFileAccessScope FileAccess => IsWindowsUserMode || IsUserMode
        ? ServerFileAccessScope.Restricted : ServerFileAccessScope.Full;
    public bool HasFullFileAccess => FileAccess == ServerFileAccessScope.Full;
    public string FileAccessSummary => HasFullFileAccess
        ? Text("server_center.wizard.file_access_full", "All local files")
        : Text("server_center.wizard.file_access_user", "Current account permissions");
    public string FullFileAccessDescription => Text("server_center.wizard.file_access_system_hint",
        "System installation manages all local files. Ordinary operations use the signed-in account's permissions; root and administrator operations require the existing authorization.");
    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public bool IsSourceStep => StepIndex == 0;
    public bool IsModeStep => StepIndex == 1;
    public bool IsReviewStep => StepIndex == 2;
    public bool IsLocalBundle => SelectedSource?.Source == ServerPackageSourceKind.LocalBundle;
    public bool IsRemoteBundle => SelectedSource?.Source == ServerPackageSourceKind.RemoteBundle;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public string StepCounter => string.Format(Text("server_center.wizard.step_counter", "Step {0} of 3"), StepIndex + 1);
    public string BundleFileName => Path.GetFileName(IsRemoteBundle ? RemoteBundlePath : LocalBundlePath) ?? string.Empty;
    public bool HasBundle => IsRemoteBundle ? !string.IsNullOrWhiteSpace(RemoteBundlePath) : !string.IsNullOrWhiteSpace(LocalBundlePath);
    public string SelectedSourceText => (IsLocalBundle || IsRemoteBundle) && HasBundle
        ? $"{SelectedSource?.Label} · {BundleFileName}"
        : IsDirectUrl ? $"{SelectedSource?.Label} · {PackageUri}" : SelectedSource?.Label ?? string.Empty;
    public string SelectedModeText => SelectedMode?.Label ?? string.Empty;
    public bool ShowsSudoPassword => SelectedMode?.Mode == ServerInstallMode.LinuxSystem;
    public string SudoPasswordText => Text("server_center.wizard.sudo_password", "Administrator password (sudo user or root; blank uses SSH password)");
    public string TargetText => IsLocalInstallation ? Environment.MachineName : _serverCenter.SelectedHost is { } target
        ? $"{target.DisplayName} · {target.SshUserName}"
        : string.Empty;

    public string AdvancedLabel => Text("server_center.wizard.advanced", "Advanced installation options");
    public string ServerPortLabel => Text("server_center.wizard.server_port", "Server port (1–65535)");
    public string PackageUriLabel => Text("server_center.wizard.package_uri", "Release ZIP HTTPS URL");
    public string PackageDigestLabel => Text("server_center.wizard.package_digest", "Release ZIP SHA-256");
    public string ReleaseCatalogLabel => Text("server_center.wizard.release_catalog", "Release catalog HTTPS base (blank = official)");
    public string InstallRootLabel => Text("server_center.wizard.install_root", "Program directory (blank = default)");
    public string DataRootLabel => Text("server_center.wizard.data_root", "Data directory (blank = default)");
    public string ConfigRootLabel => Text("server_center.wizard.config_root", "Configuration directory (User Mode)");
    public string StateRootLabel => Text("server_center.wizard.state_root", "State directory (User Mode)");
    public string CacheRootLabel => Text("server_center.wizard.cache_root", "Cache directory (User Mode)");
    public string DockerAccessLabel => Text("server_center.wizard.docker_access", "Authorize server access to Docker (Linux System)");
    public string AllowUnsupportedLabel => Text("server_center.wizard.allow_unsupported", "Allow a Linux system outside the supported matrix");
    internal enum Field { Bundle, Url, Digest, Port, Certificate, PrivateKey }
    internal event Action<Field>? ValidationFailed;
    private Field? _invalidField;

    private void Reject(Field field, string message)
    {
        _invalidField = field;
        ErrorMessage = message;
        ValidationFailed?.Invoke(field);
    }

    private void ClearValidation(Field field)
    {
        if (_invalidField == field) ErrorMessage = string.Empty;
    }

    partial void OnPackageUriChanged(string? value) => ClearValidation(Field.Url);
    partial void OnPackageDigestChanged(string? value) => ClearValidation(Field.Digest);
    partial void OnServerPortTextChanged(string value) => ClearValidation(Field.Port);
    public string SourceUrlLabel => Text("server_center.wizard.source_url", "Custom HTTPS download");
    public bool CanAddFirewallRule => IsSystemMode && SelectedNetwork?.Profile == ServerNetworkProfile.Lan;
    partial void OnSelectedNetworkChanged(NetworkOption? value) { OnPropertyChanged(nameof(CanAddFirewallRule)); if (!CanAddFirewallRule) AddFirewallRule = false; }
    private string Choice(bool value) => value ? Text("server_center.installation.yes", "Yes") : Text("server_center.installation.no", "No");
    private static string? Detail(string label, string? value) => Optional(value) is { } text ? $"{label} · {text}" : null;

    public string AdvancedReviewText => string.Join("\n", new[]
    {
        Detail(ServerPortLabel, ServerPortText),
        Detail(DataRootLabel, DataRoot),
        IsSystemMode ? Detail(InstallRootLabel, InstallRoot) : null,
        IsUserMode ? Detail(ConfigRootLabel, ConfigRoot) : null,
        IsUserMode ? Detail(StateRootLabel, StateRoot) : null,
        IsUserMode ? Detail(CacheRootLabel, CacheRoot) : null,
        CanAddFirewallRule ? Detail(FirewallChoiceText, Choice(AddFirewallRule)) : null,
        CanChooseGuardian ? Detail(GuardianChoiceText, Choice(GuardianEnabled)) : null,
        IsLinuxSystemMode ? Detail(DockerAccessLabel, Choice(DockerAccess)) : null,
        IsLinuxHost ? Detail(AllowUnsupportedLabel, Choice(AllowUnsupportedSystem)) : null,
        IsOfficialSource ? Detail(ReleaseCatalogLabel, ReleaseCatalogBaseUri) : null,
        IsDirectUrl ? Detail("SHA-256", PackageDigest) : null,
        HasFullFileAccess ? FullFileAccessDescription : null
    }.Where(value => value is not null));

    public string StepTitle => IsSourceStep ? SourceStepTitle : IsModeStep ? ModeStepTitle : ReviewStepTitle;
    public string Title => IsLocalInstallation ? Text("login.local_install", "Install on this computer") : Text("server_center.wizard.title", "Install RelaxKonOS");
    public IServerInstallationWizardHost Progress => _serverCenter;
    public string SourceStepTitle => Text("server_center.wizard.source_title", "Choose the release source");
    public string ModeStepTitle => Text("server_center.wizard.mode_title", "Choose the installation mode");
    public string SourceChecksText => IsWindowsUserMode ? PersonalModeHint : IsLocalInstallation
        ? Text("login.local_install_review", "Windows will request administrator permission when you install. Server runs as a system service on this computer. Official packages are verified; selected ZIPs receive layout and architecture checks.")
        : Text("server_center.wizard.source_checks", "Official packages are downloaded and verified on the server. Selected ZIPs receive layout and architecture checks.");
    public string ReviewStepTitle => IsUpgrade
        ? Text("server_center.wizard.review_update", "Review and update")
        : Text("server_center.wizard.review_title", "Review and install");
    public string ServerAndUserText => Text("server_center.wizard.server_and_user", "Server and user");
    public string ReleaseText => Text("server_center.wizard.release", "Release");
    public string ModeText => Text("server_center.wizard.mode", "Mode");
    public string FileAccessText => Text("server_center.wizard.file_access", "Privileged file access");
    public string NetworkText => Text("server_center.wizard.network", "Network access");
    public string ShowHostAddressesText => Text("server_center.wizard.show_host_addresses", "View this host's IP addresses");
    public string CertificateText => Text("server_center.wizard.certificate", "TLS certificate");
    public string CertificateFormatText => Text("server_center.wizard.certificate_format", "Certificate format");
    public string CertificateFileText => Text("server_center.wizard.certificate_file", "Certificate file");
    public string CertificatePrivateKeyFileText => Text("server_center.wizard.certificate_private_key_file", "Private key file");
    public string ChooseCertificateText => IsPemCertificate
        ? Text("server_center.wizard.choose_pem_certificate", "Choose PEM certificate chain")
        : Text("server_center.wizard.choose_certificate", "Choose PFX certificate");
    public string ChoosePrivateKeyText => Text("server_center.wizard.choose_private_key", "Choose PEM private key");
    public bool IsCustomCertificate => SelectedCertificateMode?.Mode == ServerCertificateMode.Custom;
    public bool IsSelfSignedCertificate => SelectedCertificateMode?.Mode == ServerCertificateMode.SelfSigned;
    public bool IsPemCertificate => SelectedCertificateFormat?.Format == ServerCertificateFormat.Pem;
    public string SelfSignedNamesText => Text("server_center.wizard.certificate_names", "Certificate names (comma-separated)");
    public bool HasCertificate => !string.IsNullOrWhiteSpace(CertificatePath) &&
        (!IsPemCertificate || !string.IsNullOrWhiteSpace(CertificatePrivateKeyPath));
    public string CertificateFileName => string.IsNullOrWhiteSpace(CertificatePath) ? string.Empty : Path.GetFileName(CertificatePath);
    public string CertificatePrivateKeyFileName => string.IsNullOrWhiteSpace(CertificatePrivateKeyPath)
        ? string.Empty : Path.GetFileName(CertificatePrivateKeyPath);
    public string LocalBundleText => Text("server_center.wizard.local_bundle", "Local release bundle");
    public string ChooseBundleText => Text("server_center.wizard.choose_bundle", "Choose bundle");
    public string ChooseServerBundleText => Text("server_center.wizard.choose_server_bundle", "Browse server files");
    public string ServerBundleText => Text("server_center.wizard.server_bundle", "Release bundle on this SSH server");
    public string BundleFileTypeText => Text("server_center.wizard.bundle_file_type", "RelaxKonOS release bundle");
    public string BundleRequiredText => Text("server_center.wizard.bundle_required", "Choose a .zip release bundle to continue.");
    public string BackText => Text("server_center.wizard.back", "Back");
    public string NextText => Text("server_center.wizard.next", "Next");
    public string CancelText => Text("server_center.wizard.cancel", "Cancel");
    public string CertificatePasswordPlaceholder => Text("server_center.wizard.certificate_password_placeholder", "Certificate password");
    public string InstallText => IsUpgrade
        ? Text("server_center.wizard.update_action", "Update")
        : Text("server_center.wizard.install_action", "Install");

    public void SetLocalBundle(string? path)
    {
        LocalBundlePath = string.IsNullOrWhiteSpace(path) ? null : path;
        ErrorMessage = string.Empty;
    }

    public void SetCertificate(string? path)
    {
        CertificatePath = string.IsNullOrWhiteSpace(path) ? null : path;
        ErrorMessage = string.Empty;
    }

    public void SetCertificatePrivateKey(string? path)
    {
        CertificatePrivateKeyPath = string.IsNullOrWhiteSpace(path) ? null : path;
        ErrorMessage = string.Empty;
    }

    [RelayCommand]
    private async Task ChooseServerBundleAsync()
    {
        var path = await _chooseServerBundle();
        if (string.IsNullOrWhiteSpace(path)) return;
        RemoteBundlePath = path;
        ErrorMessage = string.Empty;
    }

    [RelayCommand]
    private Task ShowHostAddressesAsync() => _showHostAddresses();

    [RelayCommand(CanExecute = nameof(CanMoveNext))]
    private void MoveNext()
    {
        if (!CanMoveNext()) return;
        if (IsSourceStep && (IsLocalBundle || IsRemoteBundle) && !HasBundle)
        {
            Reject(Field.Bundle, BundleRequiredText);
            return;
        }
        if (IsSourceStep && IsDirectUrl)
        {
            if (!Uri.TryCreate(Optional(PackageUri), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host.Length == 0)
            {
                Reject(Field.Url, Text("server_center.wizard.invalid_url", "Enter an HTTPS URL for the release ZIP."));
                return;
            }
            if (!ServerDeploymentInputRules.IsSha256(Optional(PackageDigest)))
            {
                Reject(Field.Digest, Text("server_center.wizard.invalid_digest", "Enter the 64 hexadecimal digits of the ZIP SHA-256."));
                return;
            }
        }
        if (IsModeStep && (!int.TryParse(ServerPortText, out var port) || port is < 1 or > 65535))
        {
            Reject(Field.Port, Text("server_center.wizard.invalid_port", "Enter a port from 1 to 65535."));
            return;
        }
        if (IsModeStep && IsCustomCertificate && !HasCertificate)
        {
            var missingKey = !string.IsNullOrWhiteSpace(CertificatePath);
            Reject(missingKey ? Field.PrivateKey : Field.Certificate,
                missingKey ? ChoosePrivateKeyText : ChooseCertificateText);
            return;
        }
        ErrorMessage = string.Empty;
        StepIndex++;
    }

    [RelayCommand(CanExecute = nameof(CanMoveBack))]
    private void MoveBack()
    {
        if (CanMoveBack()) StepIndex--;
    }

    [RelayCommand]
    private async Task CancelAsync()
    {
        if (IsBusy || _serverCenter.IsBusy) return;
        if (await _cancelRequested()) ClearSecrets();
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (!CanInstall()) return;
        if ((IsLocalBundle || IsRemoteBundle) && !HasBundle)
        {
            ErrorMessage = BundleRequiredText;
            return;
        }
        if (IsCustomCertificate && !HasCertificate)
        {
            ErrorMessage = Text("server_center.wizard.certificate_required", "Choose the certificate files to continue.");
            return;
        }

        IsBusy = true;
        ErrorMessage = string.Empty;
        var succeeded = false;
        try
        {
            succeeded = await _deploy(new ServerInstallationOptions(
                SelectedSource?.Source ?? ServerPackageSourceKind.OfficialStable,
                SelectedMode?.Mode,
                LocalBundlePath,
                RemoteBundlePath,
                FileAccess,
                SelectedNetwork?.Profile ?? ServerNetworkProfile.Loopback,
                SelectedCertificateMode?.Mode ?? ServerCertificateMode.None,
                SelectedCertificateFormat?.Format ?? ServerCertificateFormat.Pfx,
                CertificatePath,
                CertificatePrivateKeyPath,
                CertificatePassword,
                SelfSignedIdentities,
                SudoPassword, int.Parse(ServerPortText), Optional(PackageUri), Optional(PackageDigest), IsOfficialSource ? Optional(ReleaseCatalogBaseUri) : null,
                Optional(InstallRoot), Optional(DataRoot), Optional(ConfigRoot), Optional(StateRoot), Optional(CacheRoot),
                FileRoots: null, AdministratorFileAccess: IsLinuxHost && !IsUserMode ? ServerFileAccessScope.Full : null,
                AdministratorFileRoots: null, RootFileAccess: IsLinuxHost && !IsUserMode ? ServerFileAccessScope.Full : null,
                RootFileRoots: null, DockerAccess: DockerAccess, AllowUnsupportedSystem: AllowUnsupportedSystem,
                AddFirewallRule: IsSystemMode && SelectedNetwork?.Profile == ServerNetworkProfile.Lan && AddFirewallRule,
                GuardianEnabled: CanInstallGuardian && GuardianEnabled));
            if (!succeeded)
                ErrorMessage = string.IsNullOrWhiteSpace(_serverCenter.ErrorMessage)
                    ? Text("server_center.wizard.install_blocked", "Installation is blocked until the SSH host key is confirmed on the Hosts page.")
                    : _serverCenter.ErrorMessage;
        }
        finally
        {
            SudoPassword = string.Empty;
            if (succeeded) CertificatePassword = string.Empty;
            IsBusy = false;
        }
        if (succeeded) _close();
    }

    private bool CanMoveNext() => !IsBusy && StepIndex < 2;
    private bool CanMoveBack() => !IsBusy && StepIndex > 0;
    private bool CanInstall() => !IsBusy && IsReviewStep;

    partial void OnStepIndexChanged(int value)
    {
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsSourceStep));
        OnPropertyChanged(nameof(IsModeStep));
        OnPropertyChanged(nameof(IsReviewStep));
        OnPropertyChanged(nameof(StepTitle));
        OnPropertyChanged(nameof(StepCounter));
        OnPropertyChanged(nameof(AdvancedReviewText));
        OnPropertyChanged(nameof(SelectedSourceText));
        MoveNextCommand.NotifyCanExecuteChanged();
        MoveBackCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedSourceChanged(InstallationSourceOption? value)
    {
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsOfficialSource));
        OnPropertyChanged(nameof(AdvancedReviewText));
        OnPropertyChanged(nameof(SelectedSourceText));
        OnPropertyChanged(nameof(IsLocalBundle));
        OnPropertyChanged(nameof(IsDirectUrl));
        OnPropertyChanged(nameof(IsRemoteBundle));
        OnPropertyChanged(nameof(BundleFileName));
        OnPropertyChanged(nameof(HasBundle));
    }

    partial void OnSelectedModeChanged(InstallationModeOption? value)
    {
        OnPropertyChanged(nameof(IsWindowsUserMode)); OnPropertyChanged(nameof(CanEditDataRoot)); OnPropertyChanged(nameof(SourceChecksText));
        if (value?.Mode == ServerInstallMode.WindowsUser) { InstallRoot = string.Empty; DataRoot = string.Empty; AddFirewallRule = false; }
        OnPropertyChanged(nameof(CanAddFirewallRule));
        OnPropertyChanged(nameof(FileAccess)); OnPropertyChanged(nameof(HasFullFileAccess)); OnPropertyChanged(nameof(FileAccessSummary));
        OnPropertyChanged(nameof(SelectedModeText));
        OnPropertyChanged(nameof(ShowsSudoPassword));
        OnPropertyChanged(nameof(CanChooseGuardian));
        OnPropertyChanged(nameof(CanInstallGuardian));
        OnPropertyChanged(nameof(IsSystemMode)); OnPropertyChanged(nameof(IsUserMode)); OnPropertyChanged(nameof(IsLinuxSystemMode));
        if (value?.Mode == ServerInstallMode.LinuxUser) { SelectedNetwork = Networks[0]; SelectedCertificateMode = CertificateModes[0]; }
    }

    partial void OnSelectedCertificateModeChanged(CertificateModeOption? value)
    {
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsCustomCertificate));
        OnPropertyChanged(nameof(IsSelfSignedCertificate));
    }

    partial void OnCertificatePathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasCertificate));
        OnPropertyChanged(nameof(CertificateFileName));
    }

    partial void OnCertificatePrivateKeyPathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasCertificate));
        OnPropertyChanged(nameof(CertificatePrivateKeyFileName));
    }

    partial void OnSelectedCertificateFormatChanged(CertificateFormatOption? value)
    {
        // A file chosen for one format cannot satisfy the other format's requirements.
        CertificatePath = null;
        CertificatePrivateKeyPath = null;
        CertificatePassword = string.Empty;
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(IsPemCertificate));
        OnPropertyChanged(nameof(ChooseCertificateText));
        OnPropertyChanged(nameof(HasCertificate));
    }

    partial void OnLocalBundlePathChanged(string? value)
    {
        OnPropertyChanged(nameof(SelectedSourceText));
        OnPropertyChanged(nameof(BundleFileName));
        OnPropertyChanged(nameof(HasBundle));
    }

    partial void OnRemoteBundlePathChanged(string? value)
    {
        OnPropertyChanged(nameof(SelectedSourceText));
        OnPropertyChanged(nameof(BundleFileName));
        OnPropertyChanged(nameof(HasBundle));
    }

    partial void OnErrorMessageChanged(string value)
    {
        if (string.IsNullOrEmpty(value)) _invalidField = null;
        OnPropertyChanged(nameof(HasError));
    }
    partial void OnIsBusyChanged(bool value)
    {
        MoveNextCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        MoveBackCommand.NotifyCanExecuteChanged();
    }

    private IReadOnlyList<InstallationModeOption> BuildModes(HostPlatformKind? platform) => platform switch
    {
        HostPlatformKind.Windows =>
        IsLocalInstallation
            ? [new InstallationModeOption(ServerInstallMode.WindowsUser, Text("server_center.wizard.mode_windows_user", "Personal mode (current Windows account)")),
               new InstallationModeOption(ServerInstallMode.WindowsSystem, Text("server_center.wizard.mode_windows_system", "Windows system service"))]
            : [new InstallationModeOption(ServerInstallMode.WindowsSystem, Text("server_center.wizard.mode_windows_system", "Windows system service"))],
        HostPlatformKind.Linux =>
        [
            new InstallationModeOption(null, Text("server_center.wizard.mode_automatic", "Automatic (recommended after preflight)")),
            new InstallationModeOption(ServerInstallMode.LinuxUser, Text("server_center.wizard.mode_linux_user", "Linux user mode")),
            new InstallationModeOption(ServerInstallMode.LinuxSystem, Text("server_center.wizard.mode_linux_system", "Linux system service"))
        ],
        _ => [new InstallationModeOption(null, Text("server_center.wizard.mode_automatic", "Automatic (recommended after preflight)"))]
    };

    private string Text(string key, string fallback) => _serverCenter.Text(key, fallback);
}

public sealed record InstallationSourceOption(ServerPackageSourceKind Source, string Label);
public sealed record InstallationModeOption(ServerInstallMode? Mode, string Label);
public sealed record FileAccessOption(ServerFileAccessScope Scope, string Label);
public sealed record NetworkOption(ServerNetworkProfile Profile, string Label);
public sealed record CertificateModeOption(ServerCertificateMode Mode, string Label);
public enum ServerCertificateFormat { Pfx, Pem }
public sealed record CertificateFormatOption(ServerCertificateFormat Format, string Label);
