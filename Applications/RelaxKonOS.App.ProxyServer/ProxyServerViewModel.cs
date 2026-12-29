using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;

namespace RelaxKonOS.App.ProxyServer;

/// <summary>One authorized-inbound checkbox in the credential editor.</summary>
public sealed partial class InboundGrant(ProxyServerInbound inbound, ApplicationMessage protocolLabel) : ObservableObject
{
    public ProxyServerInbound Inbound { get; } = inbound;
    public string Name => Inbound.Name;
    public ApplicationMessage ProtocolLabel { get; } = protocolLabel;
    public string Endpoint => $"{Inbound.ListenAddress}:{Inbound.ListenPort}";
    [ObservableProperty] private bool _isSelected;
}

/// <summary>One client format offered by the export or subscription page.</summary>
public sealed partial class FormatChoice(string format, ApplicationMessage label) : ObservableObject
{
    public string Format { get; } = format;
    public ApplicationMessage Label { get; } = label;
    public bool Supported { get; init; } = true;
    public ApplicationMessage Reason { get; init; } = ApplicationMessage.Literal("");
    [ObservableProperty] private bool _isSelected;
}

/// <summary>One inbound protocol preset in the create/edit form.</summary>
public sealed record ProtocolChoice(ProxyServerProtocol Protocol, ApplicationMessage Label);

public partial class ProxyServerViewModel(IServerProxyServer client, Func<string, string, string> localize) : ObservableObject, IDisposable
{
    public Func<string, string> Labels => key => localize(key, key);

    public void RefreshLanguage() => OnPropertyChanged(string.Empty);

    private readonly CancellationTokenSource _lifetime = new();
    private ProxyServerSnapshot? _snapshot;
    private bool _invalidated;
    private bool _loading;
    private bool _exportOptionsLoaded;
    private bool _subscriptionFormatsBuilt;

    private static readonly string[] DerivedProperties =
    [
        nameof(CanEdit), nameof(CanHandOffCredential), nameof(CanHandOffPrincipal), nameof(CanHandOffSubscription), nameof(CanHandOffDraft), nameof(ShowRetirement), nameof(IsSupported), nameof(IsInstalled), nameof(IsRunning), nameof(IsRecoveryRequired),
        nameof(ShowInstall), nameof(ShowUninstall), nameof(ShowRuntimeActions), nameof(ShowRecovery), nameof(ShowRollback),
        nameof(HasExport), nameof(HasIssuedToken), nameof(HasPrincipals), nameof(HasCredentials), nameof(HasSubscriptions),
        nameof(HasInbounds), nameof(Protocol), nameof(ShowCertificateField), nameof(ShowRealityFields), nameof(ShowWebSocketField),
        nameof(ServiceStateText), nameof(BootText), nameof(AppliedText), nameof(VersionText), nameof(RevisionText), nameof(StatisticsText),
        nameof(UriEnabled), nameof(SingBoxEnabled), nameof(MihomoEnabled), nameof(AllFormatsEnabled), nameof(ExportReasons)
    ];

    private void NotifyDerived() { foreach (var name in DerivedProperties) OnPropertyChanged(name); }

    public Func<ApplicationMessage, ApplicationMessage, Task<bool>>? ConfirmAsync { get; set; }

    [ObservableProperty] private bool _canRead;
    [ObservableProperty] private bool _canManage;
    [ObservableProperty] private bool _canExport;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private ApplicationMessage _statusText = ApplicationMessage.Literal("");
    [ObservableProperty] private ApplicationMessage _outcomeText = ApplicationMessage.Literal("");
    [ObservableProperty] private ApplicationMessage _operationText = ApplicationMessage.Literal("");
    [ObservableProperty] private ApplicationMessage _exportWarning = ApplicationMessage.Literal("");

    [ObservableProperty] private ProxyServerInbound? _selectedInbound;
    [ObservableProperty] private ProxyServerPrincipal? _selectedPrincipal;
    [ObservableProperty] private ProxyServerCredential? _selectedCredential;
    [ObservableProperty] private ProxyServerPrincipal? _credentialOwner;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRevokedSubscription), nameof(CanHandOffSubscription))]
    private ProxyServerSubscription? _selectedSubscription;
    public bool HasRevokedSubscription => SelectedSubscription is { Revoked: true };

    [ObservableProperty] private int _protocolIndex;
    [ObservableProperty] private string _inboundName = "";
    [ObservableProperty] private string _listenAddress = "0.0.0.0";
    [ObservableProperty] private string _listenPort = "24443";
    [ObservableProperty] private string _publicHost = "";
    [ObservableProperty] private string _publicPort = "24443";
    [ObservableProperty] private string _serverName = "";
    [ObservableProperty] private string _certificateId = "";
    [ObservableProperty] private string _handshakeHost = "";
    [ObservableProperty] private string _handshakePort = "443";
    [ObservableProperty] private string _webSocketPath = "/proxy";
    [ObservableProperty] private bool _inboundEnabled = true;

    [ObservableProperty] private string _principalName = "";
    [ObservableProperty] private string _principalUserId = "";

    [ObservableProperty] private string _credentialName = "";
    [ObservableProperty] private string _credentialExpiresAt = "";
    [ObservableProperty] private bool _credentialEnabled = true;

    [ObservableProperty] private string _subscriptionBaseUrl = "";
    [ObservableProperty] private string _issuedToken = "";
    [ObservableProperty] private string _issuedUrls = "";
    [ObservableProperty] private string _exportText = "";
    [ObservableProperty] private string _previewText = "";
    [ObservableProperty] private Bitmap? _qrCode;

    public ObservableCollection<ProxyServerInbound> Inbounds { get; } = [];
    public ObservableCollection<ProxyServerPrincipal> Principals { get; } = [];
    public ObservableCollection<ProxyServerCredential> Credentials { get; } = [];
    public ObservableCollection<ProxyServerSubscription> Subscriptions { get; } = [];
    public ObservableCollection<InboundGrant> CredentialGrants { get; } = [];
    public ObservableCollection<FormatChoice> SubscriptionFormats { get; } = [];
    public ObservableCollection<ProtocolChoice> ProtocolChoices { get; } =
        new(Enum.GetValues<ProxyServerProtocol>().Select(protocol => new ProtocolChoice(protocol, new ApplicationMessage(() => localize("proxy_server.protocol." + protocol, protocol.ToString())))));
    public ObservableCollection<FormatChoice> ExportFormats { get; } = [];

    public ProxyServerSnapshot? Snapshot => _snapshot;
    public bool CanEdit => CanManage && !IsBusy && !_invalidated && !HasEditorConflict;
    public bool IsSupported => _snapshot?.Capabilities.Supported == true;
    public bool IsInstalled => _snapshot?.Status.Installed == true;
    public bool IsRunning => _snapshot?.Status.Running == true;
    public bool IsRecoveryRequired => _snapshot?.Status.RecoveryRequired == true;
    public bool ShowInstall => CanManage && IsSupported && !IsInstalled;
    public bool ShowUninstall => CanManage && IsInstalled;
    public bool ShowRuntimeActions => CanManage && IsInstalled && !IsRecoveryRequired;
    public bool ShowRecovery => CanManage && IsRecoveryRequired;
    public bool ShowRollback => CanManage && IsInstalled && _snapshot?.PreviousRevision is not null;
    public bool HasExport => !string.IsNullOrEmpty(ExportText);
    public bool UriEnabled => ExportFormats.FirstOrDefault(f => f.Format == ProxyServerExportFormats.Uri)?.Supported == true;
    public bool SingBoxEnabled => ExportFormats.FirstOrDefault(f => f.Format == ProxyServerExportFormats.SingBox)?.Supported == true;
    public bool MihomoEnabled => ExportFormats.FirstOrDefault(f => f.Format == ProxyServerExportFormats.Mihomo)?.Supported == true;
    public bool AllFormatsEnabled => UriEnabled && SingBoxEnabled && MihomoEnabled;
    public ApplicationMessage ExportReasons => ApplicationMessage.Join("\n", ExportFormats
        .Where(format => !format.Supported && !format.Reason.IsEmpty).Select(format => format.Reason));
    public bool HasIssuedToken => !string.IsNullOrEmpty(IssuedToken);
    public bool HasPrincipals => Principals.Count > 0;
    public bool HasCredentials => Credentials.Count > 0;
    public bool HasSubscriptions => Subscriptions.Count > 0;
    public bool HasInbounds => Inbounds.Count > 0;
    public ProxyServerProtocol Protocol => ProtocolChoices[Math.Clamp(ProtocolIndex, 0, ProtocolChoices.Count - 1)].Protocol;
    public bool ShowCertificateField => Protocol != ProxyServerProtocol.VlessReality;
    public bool ShowRealityFields => Protocol == ProxyServerProtocol.VlessReality;
    public bool ShowWebSocketField => Protocol == ProxyServerProtocol.VlessWebSocket;
    public ApplicationMessage ServiceStateText => _snapshot is null ? Key("proxy_server.state.unavailable")
        : !_snapshot.Capabilities.Supported ? Key("proxy_server.state.unsupported")
        : _snapshot.Status.RecoveryRequired ? Key("proxy_server.state.recovery")
        : !_snapshot.Status.Installed ? Key("proxy_server.state.not_installed")
        : _snapshot.Status.Running ? Key("proxy_server.state.running")
        : Key("proxy_server.state.stopped");
    public ApplicationMessage BootText => _snapshot?.Status.BootEnabled switch
    {
        true => Key("proxy_server.state.boot_enabled"),
        false => Key("proxy_server.state.boot_disabled"),
        _ => Key("proxy_server.state.unknown")
    };
    public ApplicationMessage AppliedText => _snapshot?.Status.Applied == true
        ? Key("proxy_server.state.applied") : Key("proxy_server.state.not_applied");
    public ApplicationMessage VersionText => ApplicationMessage.Literal(_snapshot?.Status.Version ?? SingBoxManifest.Version);
    public ApplicationMessage RevisionText => Format("proxy_server.revisions",
        _snapshot?.Configuration.Revision ?? 0, _snapshot?.PublishedRevision?.ToString() ?? "—", _snapshot?.PreviousRevision?.ToString() ?? "—");
    public ApplicationMessage StatisticsText => _snapshot?.Capabilities.Statistics == true
        ? Key("proxy_server.state.statistics_available") : Key("proxy_server.state.statistics_unavailable");

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is nameof(InboundName) or nameof(ListenAddress) or nameof(ListenPort) or nameof(PublicHost)
            or nameof(PublicPort) or nameof(ServerName) or nameof(CertificateId) or nameof(HandshakeHost) or nameof(HandshakePort)
            or nameof(WebSocketPath) or nameof(InboundEnabled) or nameof(ProtocolIndex) or nameof(PrincipalName)
            or nameof(PrincipalUserId) or nameof(CredentialOwner) or nameof(CredentialName) or nameof(CredentialExpiresAt) or nameof(CredentialEnabled)
            or nameof(SubscriptionBaseUrl))
            MarkEditorChanged();
        if (e.PropertyName is nameof(CredentialName) or nameof(CredentialOwner) or nameof(CredentialExpiresAt)
            or nameof(CanEdit) or nameof(CanManage) or nameof(IsBusy))
        {
            NotifyCredentialValidation();
            OnPropertyChanged(nameof(CanHandOffPrincipal));
            OnPropertyChanged(nameof(CanHandOffCredential));
            OnPropertyChanged(nameof(CanHandOffSubscription));
            OnPropertyChanged(nameof(CanHandOffDraft));
        }
        if (e.PropertyName is nameof(HasEditorChanges) or nameof(SelectedInbound)) OnPropertyChanged(nameof(CanHandOffDraft));
        if (e.PropertyName == nameof(HasEditorChanges)) OnPropertyChanged(nameof(ShowRetirement));
        if (e.PropertyName is nameof(ProtocolIndex) or nameof(CanManage))
        {
            NotifyDerived();
        }
    }

    partial void OnSelectedInboundChanged(ProxyServerInbound? value) => LoadInboundEditor(value);
    partial void OnSelectedPrincipalChanged(ProxyServerPrincipal? value)
    {
        OnPropertyChanged(nameof(CanHandOffPrincipal));
        if (value is null) return;
        _loading = true; PrincipalName = value.DisplayName; PrincipalUserId = value.RelaxKonOSUserId ?? ""; _loading = false;
    }
    partial void OnSelectedCredentialChanged(ProxyServerCredential? value)
    {
        LoadCredentialEditor(value);
        OnPropertyChanged(nameof(CanHandOffCredential));
    }

    private void LoadInboundEditor(ProxyServerInbound? value)
    {
        ClearExport();
        if (value is null) return;
        _loading = true;
        ProtocolIndex = Math.Max(0, ProtocolChoices.ToList().FindIndex(choice => choice.Protocol == value.Protocol));
        InboundName = value.Name; ListenAddress = value.ListenAddress; ListenPort = value.ListenPort.ToString();
        PublicHost = value.PublicHost; PublicPort = value.PublicPort.ToString(); ServerName = value.ServerName;
        CertificateId = value.CertificateId?.ToString("D") ?? "";
        HandshakeHost = value.HandshakeHost; HandshakePort = value.HandshakePort.ToString();
        WebSocketPath = value.WebSocketPath; InboundEnabled = value.Enabled;
        _loading = false;
    }

    private void LoadCredentialEditor(ProxyServerCredential? value)
    {
        ClearExport();
        _exportOptionsLoaded = false;
        var loading = _loading;
        _loading = true;
        foreach (var grant in CredentialGrants) grant.PropertyChanged -= GrantChanged;
        CredentialGrants.Clear();
        foreach (var inbound in Inbounds)
        {
            var grant = new InboundGrant(inbound, Key("proxy_server.protocol." + inbound.Protocol))
            {
                IsSelected = value?.InboundIds.Contains(inbound.Id) == true
            };
            grant.PropertyChanged += GrantChanged;
            CredentialGrants.Add(grant);
        }
        CredentialName = value?.Name ?? "";
        CredentialEnabled = value?.Enabled ?? true;
        CredentialExpiresAt = value?.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? "";
        CredentialOwner = value is null ? SelectedPrincipal : Principals.FirstOrDefault(p => p.Id == value.PrincipalId);
        _loading = loading;
        NotifyCredentialValidation();
    }

    private void MarkEditorChanged()
    {
        if (_baseline is null) HasUnsavedChanges = true;
        else UpdateDraftState();
    }

    private void GrantChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_loading) MarkEditorChanged();
        NotifyCredentialValidation();
    }

    private void NotifyCredentialValidation()
    {
        OnPropertyChanged(nameof(CredentialFeedback));
        OnPropertyChanged(nameof(CanSaveCredential));
    }

    private string? CredentialProblem()
    {
        if (CredentialOwner is null || !Principals.Contains(CredentialOwner)) return "proxy_server.principal_required";
        if (string.IsNullOrWhiteSpace(CredentialName)) return "proxy_server.credential_name_required";
        if (SelectedCredential?.InboundIds.Any(id => !CredentialGrants.Any(g => g.Inbound.Id == id)) == true)
            return "proxy_server.grant_missing";
        var selected = CredentialGrants.Where(g => g.IsSelected).ToArray();
        if (selected.Length == 0) return "proxy_server.grants_required";
        if (selected.Select(g => ProxyServerPresets.CredentialKind(g.Inbound.Protocol)).Distinct().Count() > 1)
            return "proxy_server.grants_hint";
        return TryParseExpiry(CredentialExpiresAt, out _) ? null : "proxy_server.expiry_invalid";
    }

    public bool CanSaveCredential => CanEdit && CredentialProblem() is null;
    public ApplicationMessage CredentialFeedback => CredentialProblem() is { } key ? Key(key) : ApplicationMessage.Literal("");

    [RelayCommand] private Task RefreshAsync() => RunAsync(LoadAsync);

    private async Task LoadAsync()
    {
        var snapshot = await client.ReadAsync(_lifetime.Token);
        var inboundId = SelectedInbound?.Id; var credentialId = SelectedCredential?.Id;
        var principalId = SelectedPrincipal?.Id; var subscriptionId = SelectedSubscription?.Id;
        _snapshot = snapshot;
        _loading = true;
        Inbounds.Clear(); foreach (var inbound in snapshot.Configuration.Inbounds) Inbounds.Add(inbound);
        Principals.Clear(); foreach (var principal in snapshot.Principals) Principals.Add(principal);
        Credentials.Clear(); foreach (var credential in snapshot.Credentials) Credentials.Add(credential);
        Subscriptions.Clear(); foreach (var subscription in snapshot.Subscriptions) Subscriptions.Add(subscription);
        SubscriptionBaseUrl = snapshot.Configuration.SubscriptionBaseUrl ?? "";
        SelectedPrincipal = Principals.FirstOrDefault(p => p.Id == principalId) ?? Principals.FirstOrDefault();
        SelectedInbound = Inbounds.FirstOrDefault(i => i.Id == inboundId);
        SelectedCredential = Credentials.FirstOrDefault(c => c.Id == credentialId);
        SelectedSubscription = Subscriptions.FirstOrDefault(s => s.Id == subscriptionId);
        if (!_subscriptionFormatsBuilt) { BuildSubscriptionFormats(); _subscriptionFormatsBuilt = true; }
        _loading = false;
        StatusText = ApplicationMessage.Join(" · ", [
            ServiceStateText,
            Format("proxy_server.status_version", snapshot.Status.Version ?? SingBoxManifest.Version),
            RevisionText, AppliedText]);
        if (snapshot.Status.ProblemCode is { } problem && OutcomeText.IsEmpty) OutcomeText = ProblemText(problem);
        NotifyDerived();
        if (SelectedCredential is not null && CanExport && !_exportOptionsLoaded) await UpdateExportFormatsAsync();
    }

    private void BuildSubscriptionFormats()
    {
        SubscriptionFormats.Clear();
        foreach (var format in ProxyServerExportFormats.All)
            SubscriptionFormats.Add(new FormatChoice(format, FormatLabel(format)) { IsSelected = true });
    }

    [RelayCommand] private void NewInbound()
    {
        SelectedInbound = null;
        _loading = true;
        ProtocolIndex = 0; InboundName = Labels("proxy_server.new_inbound_name");
        ListenAddress = "0.0.0.0"; ListenPort = "24443"; PublicHost = ""; PublicPort = "24443";
        ServerName = ""; CertificateId = ""; HandshakeHost = ""; HandshakePort = "443"; WebSocketPath = "/proxy"; InboundEnabled = true;
        _loading = false;
        HasUnsavedChanges = true;
    }

    [RelayCommand] private Task SaveInboundAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (_snapshot is null) return;
        if (!int.TryParse(ListenPort, out var listenPort) || !int.TryParse(PublicPort, out var publicPort)
            || !int.TryParse(HandshakePort, out var handshakePort)) throw new InvalidOperationException("proxy_server.port_invalid");
        if (ShowCertificateField && !Guid.TryParse(CertificateId, out _)) throw new InvalidOperationException("proxy_server.certificate_invalid");
        var inbound = new ProxyServerInbound(SelectedInbound?.Id ?? Guid.NewGuid(), InboundName.Trim(), Protocol,
            ListenAddress.Trim(), listenPort, PublicHost.Trim(), publicPort, ServerName.Trim(),
            ShowCertificateField ? Guid.Parse(CertificateId) : null,
            ShowRealityFields ? HandshakeHost.Trim() : "", ShowRealityFields ? handshakePort : 443,
            ShowWebSocketField ? WebSocketPath.Trim() : "/proxy", InboundEnabled);
        var all = _snapshot.Configuration.Inbounds.Where(i => i.Id != inbound.Id).Append(inbound).ToArray();
        var validation = SingBoxConfiguration.Validate(new ProxyServerConfiguration(_snapshot.Configuration.Revision, all, NullIfEmpty(SubscriptionBaseUrl)));
        if (!validation.Valid) throw new InvalidOperationException(validation.Problems[0]);
        await SubmitAsync(key => client.SaveConfigurationAsync(new SaveProxyServerConfiguration(_snapshot.Configuration.Revision, all, NullIfEmpty(SubscriptionBaseUrl)), key, _lifetime.Token), "proxy_server.saved");
        SelectedInbound = Inbounds.FirstOrDefault(i => i.Id == inbound.Id);
        AcceptEditorChanges();
    });

    /// <summary>
    /// A destructive command without a confirm host does nothing. Publishing or deleting must never
    /// proceed silently just because the shell did not wire a dialog.
    /// </summary>
    private Task<bool> ConfirmDestructiveAsync(string titleKey, string messageKey) =>
        ConfirmAsync is { } confirm
            ? confirm(Key(titleKey), Key(messageKey))
            : Task.FromResult(false);

    [RelayCommand] private Task DeleteInboundAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (_snapshot is null || SelectedInbound is null) return;
        if (!await ConfirmDestructiveAsync("proxy_server.delete_inbound", "proxy_server.delete_inbound_warning")) return;
        var all = _snapshot.Configuration.Inbounds.Where(i => i.Id != SelectedInbound.Id).ToArray();
        await SubmitAsync(key => client.SaveConfigurationAsync(new SaveProxyServerConfiguration(_snapshot.Configuration.Revision, all, NullIfEmpty(SubscriptionBaseUrl)), key, _lifetime.Token), "proxy_server.saved");
        AcceptEditorChanges();
        SelectedInbound = null;
    });

    [RelayCommand] private Task SaveBaseUrlAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (_snapshot is null) return;
        await SubmitAsync(key => client.SaveConfigurationAsync(new SaveProxyServerConfiguration(_snapshot.Configuration.Revision, _snapshot.Configuration.Inbounds, NullIfEmpty(SubscriptionBaseUrl)), key, _lifetime.Token), "proxy_server.saved");
        AcceptEditorChanges();
    });

    [RelayCommand] private void NewPrincipal()
    {
        SelectedPrincipal = null; _loading = true; PrincipalName = ""; PrincipalUserId = ""; _loading = false;
        HasUnsavedChanges = true;
    }

    [RelayCommand] private Task SavePrincipalAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (string.IsNullOrWhiteSpace(PrincipalName)) throw new InvalidOperationException("proxy_server.principal_invalid");
        await SubmitAsync(key => client.SavePrincipalAsync(new SaveProxyServerPrincipal(SelectedPrincipal?.Id, PrincipalName.Trim(), NullIfEmpty(PrincipalUserId)), key, _lifetime.Token), "proxy_server.saved");
        AcceptEditorChanges();
    });

    [RelayCommand] private Task DeletePrincipalAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedPrincipal is not { } selected || ConfirmAsync is not { } confirm) return;
        var request = new DeleteProxyServerRecord(true, selected.RemovalRevision);
        if (selected.CredentialCount != 0 || selected.Id == Guid.Empty || !request.Valid())
        {
            OutcomeText = ProblemText(selected.CredentialCount > 0
                ? "proxy_server.principal_has_credentials" : "proxy_server.principal_changed");
            return;
        }
        if (!await confirm(Key("proxy_server.delete_principal"), Format("proxy_server.delete_principal_warning",
                selected.DisplayName, selected.Id, selected.RelaxKonOSUserId ?? "—")) ||
            _invalidated || !ReferenceEquals(selected, SelectedPrincipal)) return;
        RequireManage();
        await SubmitAsync(key => client.DeletePrincipalAsync(selected.Id, request, key, _lifetime.Token), "proxy_server.saved");
        AcceptEditorChanges();
    });

    [RelayCommand] private void NewCredential()
    {
        if (SelectedCredential is null) LoadCredentialEditor(null);
        else SelectedCredential = null;
        HasUnsavedChanges = true;
    }

    [RelayCommand] private Task SaveCredentialAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (CredentialProblem() is { } problem)
        {
            OutcomeText = Key(problem);
            return;
        }
        var grants = CredentialGrants.Where(g => g.IsSelected).Select(g => g.Inbound.Id).ToArray();
        var expires = ParseExpiry(CredentialExpiresAt);
        var request = new ProxyServerCredentialRequest(SelectedCredential?.Id, CredentialOwner!.Id, CredentialName.Trim(), grants, CredentialEnabled, expires);
        await SubmitAsync(key => client.SaveCredentialAsync(request, key, _lifetime.Token), "proxy_server.credential_saved");
        AcceptEditorChanges();
    });

    [RelayCommand] private Task RotateCredentialAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedCredential is null) return;
        if (!await ConfirmDestructiveAsync("proxy_server.rotate", "proxy_server.rotate_warning")) return;
        var rotation = new ProxyServerCredentialRotation(CredentialEnabled, ParseExpiry(CredentialExpiresAt), string.IsNullOrWhiteSpace(CredentialExpiresAt));
        await SubmitAsync(key => client.RotateCredentialAsync(SelectedCredential.Id, rotation, key, _lifetime.Token), "proxy_server.credential_saved");
        ClearExport();
    });

    public sealed record InboundCode(string TitleKey, Guid RecordId, string PlanId, string AuthorizationId, DateTimeOffset ExpiresAt)
    {
        public override string ToString() => TitleKey;
    }

    public Func<InboundCode, Func<bool>, Task>? ShowInboundCodeAsync { get; set; }
    public bool CanHandOffCredential => CanEdit && SelectedCredential is
        { Enabled: false, Applied: false, SubscriptionsToRevoke: 0, RemovalRevision.Length: 64 };
    private bool DraftSelected(ProxyServerInbound item) => !HasEditorChanges && !item.Enabled &&
        _snapshot is { } snapshot && snapshot.Configuration.Inbounds.Count(i => i.Id == item.Id) == 1 &&
        snapshot.Configuration.Inbounds.Contains(item) && !snapshot.Credentials.Any(c => c.InboundIds.Contains(item.Id));
    private long? _retiredRevision;
    public bool ShowRetirement => CanManage && !HasEditorChanges && !HasEditorConflict && IsSupported && !IsRecoveryRequired &&
        _snapshot is { Configuration: { Inbounds.Count: 0, SubscriptionBaseUrl: null }, Principals.Count: 0,
            Credentials.Count: 0, Subscriptions.Count: 0, PublishedRevision: null, PreviousRevision: null } snapshot &&
        snapshot.Configuration.Revision != _retiredRevision;

    [RelayCommand]
    private Task RetireLedgerAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (!ShowRetirement || _snapshot is not { } snapshot || ConfirmAsync is not { } confirm) return;
        bool Current() => !_invalidated && ReferenceEquals(snapshot, _snapshot) && ShowRetirement;
        var message = Key("proxy_server.retire_unavailable");
        try
        {
            var review = await client.ReviewRetirementAsync(_lifetime.Token);
            if (!Current() || review.ConfigurationRevision != snapshot.Configuration.Revision ||
                review.ConfigurationRevision is < 0 or long.MaxValue || review.RetainedReceiptCount is < 0 or > 10000 ||
                !RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
                review.Generation is not { Length: 64 } || !review.Generation.All(char.IsAsciiHexDigitUpper) ||
                review.Proof is not { Length: 64 } || !review.Proof.All(char.IsAsciiHexDigitUpper)) return;
            var expires = DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds);
            if (expires <= DateTimeOffset.UtcNow || expires > DateTimeOffset.UtcNow.AddMinutes(5).AddSeconds(5)) return;
            if (!await confirm(Key("proxy_server.retire"), Format("proxy_server.retire_confirm",
                    review.ConfigurationRevision, review.RetainedReceiptCount, review.PlanId)))
            {
                message = ApplicationMessage.Literal("");
                return;
            }
            if (!Current() || expires <= DateTimeOffset.UtcNow) return;
            message = Format("proxy_server.retire_unknown", review.PlanId);
            InboundRetirementReceipt receipt;
            try { receipt = await client.ConfirmRetirementAsync(new(review, true), _lifetime.Token); }
            catch (Exception) when (Current() && !_lifetime.IsCancellationRequested)
            {
                // An interrupted response never authorizes a second submission.
                receipt = await client.ReadRetirementReceiptAsync(review.PlanId, _lifetime.Token);
            }
            if (!Current() || receipt != new InboundRetirementReceipt(review.PlanId,
                    review.ConfigurationRevision + 1, review.RetainedReceiptCount)) return;
            _retiredRevision = receipt.ConfigurationRevision;
            await LoadAsync();
            if (_snapshot?.Configuration.Revision == _retiredRevision)
                message = Format("proxy_server.retire_done", receipt.ConfigurationRevision, receipt.RetainedReceiptCount);
        }
        catch (Exception) { /* Never expose the signed review or an untrusted error body. */ }
        finally { if (!_invalidated) OutcomeText = message; }
    });

    public bool CanHandOffDraft => CanEdit && SelectedInbound is { } draft && DraftSelected(draft);
    public bool CanHandOffSubscription => CanEdit && SelectedSubscription is { Revoked: true, RemovalRevision.Length: 64 };
    public bool CanHandOffPrincipal => CanEdit && SelectedPrincipal is { CredentialCount: 0, RemovalRevision.Length: 64 };

    private sealed record Review(string PlanId, string Proof, long ExpiresUnixSeconds, string RemovalRevision,
        ApplicationMessage Prompt, Func<Task<InboundCode>> Authorize);

    [RelayCommand]
    private Task AuthorizeRetirementUninstallAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (!ShowRetirement || _snapshot is not { } snapshot) return;
        const string title = "proxy_server.retire_handoff";
        // An empty ledger has no record ID. Its handoff is scoped to the reviewed plan.
        await HandOffAsync(null, title, "proxy_server.retire_unavailable",
            () => ReferenceEquals(snapshot, _snapshot) && ShowRetirement,
            ProxyServerRoutes.IsRetirementAuthorization, (code, ct) => client.RevokeRetirementUninstallAsync(new(code), ct), async () =>
            {
                var review = await client.ReviewRetirementUninstallAsync(_lifetime.Token);
                if (review.ConfigurationRevision != snapshot.Configuration.Revision ||
                    review.ConfigurationRevision is < 0 or long.MaxValue || review.RetainedReceiptCount is < 0 or > 10000)
                    return null;
                return new Review(review.PlanId, review.Proof, review.ExpiresUnixSeconds, review.Generation,
                    Format("proxy_server.retire_handoff_confirm", review.ConfigurationRevision, review.RetainedReceiptCount,
                        review.PlanId), async () =>
                    {
                        var grant = await client.AuthorizeRetirementUninstallAsync(new(review, true), _lifetime.Token);
                        return new(title, Guid.ParseExact(review.PlanId.AsSpan(6), "N"), grant.PlanId, grant.AuthorizationId, grant.ExpiresAt);
                    });
            });
    });

    [RelayCommand]
    private Task AuthorizeDraftUninstallAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedInbound is not { } selected || _snapshot is not { } snapshot || !DraftSelected(selected)) return;
        const string title = "proxy_server.draft_handoff";
        await HandOffAsync(selected.Id, title, "proxy_server.draft_handoff_failed",
            () => ReferenceEquals(selected, SelectedInbound) && ReferenceEquals(snapshot, _snapshot) && DraftSelected(selected),
            ProxyServerRoutes.IsDraftAuthorization, (code, ct) => client.RevokeDraftUninstallAsync(new(code), ct), async () =>
            {
                var review = await client.ReviewDraftUninstallAsync(selected.Id, _lifetime.Token);
                if (review.DraftId != selected.Id || review.Name != selected.Name ||
                    review.CertificateId != selected.CertificateId || review.ConfigurationRevision != snapshot.Configuration.Revision ||
                    (selected.Protocol == ProxyServerProtocol.VlessReality && !review.RemovesKey)) return null;
                return new Review(review.PlanId, review.Proof, review.ExpiresUnixSeconds, review.RemovalRevision,
                    Format(review.RemovesKey ? "proxy_server.draft_handoff_key" : "proxy_server.draft_handoff_confirm",
                        selected.Name, selected.Id, review.ConfigurationRevision, review.CertificateId?.ToString() ?? "—", review.PlanId), async () =>
                    {
                        var grant = await client.AuthorizeDraftUninstallAsync(new(review, true), _lifetime.Token);
                        return new(title, grant.DraftId, grant.PlanId, grant.AuthorizationId, grant.ExpiresAt);
                    });
            });
    });

    [RelayCommand]
    private Task AuthorizeSubscriptionUninstallAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedSubscription is not { Revoked: true } selected) return;
        const string title = "proxy_server.subscription_handoff";
        await HandOffAsync(selected.Id, title, "proxy_server.subscription_handoff_failed",
            () => ReferenceEquals(selected, SelectedSubscription), ProxyServerRoutes.IsSubscriptionAuthorization,
            (code, ct) => client.RevokeSubscriptionUninstallAsync(new(code), ct), async () =>
            {
                var review = await client.ReviewSubscriptionUninstallAsync(selected.Id, _lifetime.Token);
                if (review.SubscriptionId != selected.Id || review.CredentialId != selected.CredentialId ||
                    selected.CredentialId == Guid.Empty || review.RemovalRevision != selected.RemovalRevision) return null;
                return new Review(review.PlanId, review.Proof, review.ExpiresUnixSeconds, review.RemovalRevision,
                    Format("proxy_server.subscription_handoff_confirm", selected.Id, selected.CredentialId, review.PlanId), async () =>
                    {
                        var grant = await client.AuthorizeSubscriptionUninstallAsync(new(review, true), _lifetime.Token);
                        return new(title, grant.SubscriptionId, grant.PlanId, grant.AuthorizationId, grant.ExpiresAt);
                    });
            });
    });

    [RelayCommand]
    private Task AuthorizePrincipalUninstallAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedPrincipal is not { CredentialCount: 0 } selected) return;
        const string title = "proxy_server.principal_handoff";
        await HandOffAsync(selected.Id, title, "proxy_server.principal_handoff_failed",
            () => ReferenceEquals(selected, SelectedPrincipal), ProxyServerRoutes.IsPrincipalAuthorization,
            (code, ct) => client.RevokePrincipalUninstallAsync(new(code), ct), async () =>
            {
                var review = await client.ReviewPrincipalUninstallAsync(selected.Id, _lifetime.Token);
                if (review.PrincipalId != selected.Id || review.DisplayName != selected.DisplayName ||
                    review.RelaxKonOSUserId != selected.RelaxKonOSUserId || review.RemovalRevision != selected.RemovalRevision) return null;
                return new Review(review.PlanId, review.Proof, review.ExpiresUnixSeconds, review.RemovalRevision,
                    Format("proxy_server.principal_handoff_confirm", selected.DisplayName, selected.Id,
                        selected.RelaxKonOSUserId ?? "—", review.PlanId), async () =>
                    {
                        var grant = await client.AuthorizePrincipalUninstallAsync(new(review, true), _lifetime.Token);
                        return new(title, grant.PrincipalId, grant.PlanId, grant.AuthorizationId, grant.ExpiresAt);
                    });
            });
    });

    [RelayCommand]
    private Task AuthorizeCredentialUninstallAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedCredential is not { Enabled: false, Applied: false, SubscriptionsToRevoke: 0 } selected) return;
        const string title = "proxy_server.credential_handoff";
        await HandOffAsync(selected.Id, title, "proxy_server.handoff_failed",
            () => ReferenceEquals(selected, SelectedCredential), ProxyServerRoutes.IsCredentialAuthorization,
            (code, ct) => client.RevokeCredentialUninstallAsync(new(code), ct), async () =>
            {
                var review = await client.ReviewCredentialUninstallAsync(selected.Id, _lifetime.Token);
                if (review.CredentialId != selected.Id || review.Name != selected.Name ||
                    review.RemovalRevision != selected.RemovalRevision) return null;
                return new Review(review.PlanId, review.Proof, review.ExpiresUnixSeconds, review.RemovalRevision,
                    Format("proxy_server.handoff_confirm", selected.Name, selected.Id, review.PlanId), async () =>
                    {
                        var grant = await client.AuthorizeCredentialUninstallAsync(new(review, true), _lifetime.Token);
                        return new(title, grant.CredentialId, grant.PlanId, grant.AuthorizationId, grant.ExpiresAt);
                    });
            });
    });

    private async Task HandOffAsync(Guid? id, string title, string failure, Func<bool> selected,
        Func<string?, bool> isCode, Func<string, CancellationToken, Task<bool>> cancel, Func<Task<Review?>> inspect)
    {
        if (id == Guid.Empty ||
            ConfirmAsync is not { } confirm || ShowInboundCodeAsync is not { } show) return;
        bool Current() => !_invalidated && CanManage && !HasEditorConflict && selected();
        string? revoke = null;
        string? outcome = failure;
        try
        {
            var review = await inspect();
            var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
            if (!Current() || review == null || !new DeleteProxyServerRecord(true, review.RemovalRevision).Valid() ||
                review.Proof is not { Length: 64 } ||
                !review.Proof.All(char.IsAsciiHexDigitUpper) ||
                !RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(review.PlanId)) return;
            var target = id ?? Guid.ParseExact(review.PlanId.AsSpan(6), "N");
            if (target == Guid.Empty) return;
            var expiry = DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds);
            if (expiry <= DateTimeOffset.UtcNow || expiry > deadline.AddSeconds(5)) return;
            if (expiry < deadline) deadline = expiry;
            if (!await confirm(Key(title), review.Prompt))
            {
                outcome = null;
                return;
            }
            if (!Current() || deadline <= DateTimeOffset.UtcNow) return;
            outcome = "proxy_server.uninstall_uncertain";
            var grant = await review.Authorize();
            if (!isCode(grant.AuthorizationId) || grant.AuthorizationId[4..36] != target.ToString("N")) return;
            revoke = grant.AuthorizationId;
            if (grant.ExpiresAt < deadline) deadline = grant.ExpiresAt;
            bool Valid() => Current() && deadline > DateTimeOffset.UtcNow;
            if (!Valid() || grant.PlanId != review.PlanId || grant.RecordId != target || grant.ExpiresAt > expiry) return;
            await show(grant with { ExpiresAt = deadline }, Valid);
        }
        catch (Exception) { /* Never surface a raw response or retry an uncertain authorization. */ }
        finally
        {
            if (revoke != null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try
                {
                    if (await cancel(revoke, timeout.Token)) outcome = "proxy_server.uninstall_closed";
                }
                catch (Exception) { outcome = "proxy_server.uninstall_uncertain"; }
            }
            if (!_invalidated && outcome != null) OutcomeText = Key(outcome);
        }
    }

    [RelayCommand] private Task DeleteCredentialAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedCredential is not { } selected || ConfirmAsync is not { } confirm) return;
        var request = new DeleteProxyServerRecord(true, selected.RemovalRevision);
        if (!request.Valid() || selected.SubscriptionsToRevoke < 0)
        {
            OutcomeText = ProblemText("proxy_server.credential_changed");
            return;
        }
        if (!await confirm(Key("proxy_server.delete_credential"), Format("proxy_server.delete_credential_warning",
                selected.Name, selected.Id, selected.SubscriptionsToRevoke)) || !ReferenceEquals(selected, SelectedCredential)) return;
        RequireManage();
        await SubmitAsync(key => client.DeleteCredentialAsync(selected.Id, request, key, _lifetime.Token), "proxy_server.credential_saved");
        AcceptEditorChanges();
    });

    [RelayCommand] private Task ValidateAsync() => RunAsync(async () =>
    {
        RequireManage();
        var validation = await client.ValidateAsync(_lifetime.Token);
        PreviewText = validation.Preview ?? "";
        OutcomeText = validation.Valid ? Key("proxy_server.validation_ok")
            : ApplicationMessage.Join("\n", validation.Problems.Select(ProblemText));
    });

    [RelayCommand] private Task ApplyAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (!await ConfirmDestructiveAsync("proxy_server.apply", "proxy_server.apply_warning")) return;
        await SubmitAsync(key => client.ApplyAsync(key, _lifetime.Token), "proxy_server.published");
    });

    [RelayCommand] private Task RollbackAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (!await ConfirmDestructiveAsync("proxy_server.rollback", "proxy_server.rollback_warning")) return;
        await SubmitAsync(key => client.RollbackAsync(key, _lifetime.Token), "proxy_server.rolled_back");
    });

    [RelayCommand] private Task RuntimeAsync(string? action) => RunAsync(async () =>
    {
        RequireManage();
        if (!Enum.TryParse<ProxyServerAction>(action, true, out var parsed)
            || parsed is not (ProxyServerAction.Start or ProxyServerAction.Stop or ProxyServerAction.Restart or ProxyServerAction.Enable or ProxyServerAction.Disable))
            return;
        if (parsed is ProxyServerAction.Restart && !await ConfirmDestructiveAsync("proxy_server.restart", "proxy_server.restart_warning")) return;
        await SubmitAsync(key => client.RunLifecycleAsync(parsed, key, _lifetime.Token), "proxy_server.action_done");
    });

    [RelayCommand] private Task LoadExportFormatsAsync() => RunAsync(UpdateExportFormatsAsync);

    private async Task UpdateExportFormatsAsync()
    {
        if (!CanExport || SelectedCredential is null) return;
        var options = await client.ExportFormatsAsync(SelectedCredential.Id, _lifetime.Token);
        ExportFormats.Clear();
        foreach (var option in options)
            ExportFormats.Add(new FormatChoice(option.Format, FormatLabel(option.Format))
            {
                Supported = option.Supported,
                Reason = option.Reason is null ? ApplicationMessage.Literal("") : ProblemText(option.Reason)
            });
        _exportOptionsLoaded = true;
        NotifyDerived();
    }

    [RelayCommand] private Task ExportAsync(string? format) => RunAsync(async () =>
    {
        if (!CanExport || SelectedCredential is null || string.IsNullOrEmpty(format)) return;
        ClearExport();
        var export = await client.ExportAsync(SelectedCredential.Id, format, _lifetime.Token);
        ExportText = export.Content;
        ExportWarning = export.Warning is null ? ApplicationMessage.Literal("") : ProblemText(export.Warning);
        if (export.Format == ProxyServerExportFormats.Uri && export.Content.Length < 2000 && !export.Content.Contains('\n'))
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(export.Content, QRCodeGenerator.ECCLevel.Q);
            using var qr = new PngByteQRCode(data);
            using var stream = new MemoryStream(qr.GetGraphic(8));
            QrCode = new Bitmap(stream);
        }
        NotifyDerived();
    });

    [RelayCommand] private void ClearExport()
    {
        ExportText = "";
        ExportWarning = ApplicationMessage.Literal("");
        QrCode?.Dispose(); QrCode = null;
        NotifyDerived();
    }

    [RelayCommand] private Task IssueSubscriptionAsync() => RunAsync(async () =>
    {
        if (!CanExport || SelectedCredential is null) return;
        var formats = SubscriptionFormats.Where(f => f.IsSelected).Select(f => f.Format).ToArray();
        if (formats.Length == 0) throw new InvalidOperationException("proxy_server.formats_required");
        var issued = await client.IssueSubscriptionAsync(new IssueProxyServerSubscription(SelectedCredential.Id, formats, null), _lifetime.Token);
        IssuedToken = issued.Token;
        IssuedUrls = string.Join('\n', issued.Urls);
        OutcomeText = Key("proxy_server.subscription_issued");
        await LoadAsync();
    });

    [RelayCommand] private Task RevokeSubscriptionAsync() => RunAsync(async () =>
    {
        if (SelectedSubscription is not { Revoked: false } selected) return;
        if (!await ConfirmDestructiveAsync("proxy_server.revoke", "proxy_server.revoke_warning") ||
            _invalidated || !ReferenceEquals(selected, SelectedSubscription)) return;
        RequireManage();
        await SubmitAsync(key => client.RevokeSubscriptionAsync(selected.Id, key, _lifetime.Token), "proxy_server.subscription_revoke_done");
    });

    [RelayCommand] private Task DeleteSubscriptionAsync() => RunAsync(async () =>
    {
        RequireManage();
        if (SelectedSubscription is not { Revoked: true } selected || ConfirmAsync is not { } confirm) return;
        var request = new DeleteProxyServerRecord(true, selected.RemovalRevision);
        if (!request.Valid() || selected.Id == Guid.Empty)
        {
            OutcomeText = ProblemText("proxy_server.subscription_changed");
            return;
        }
        if (!await confirm(Key("proxy_server.delete_subscription"), Format("proxy_server.delete_subscription_warning",
                selected.Id, selected.CredentialId)) || _invalidated || !ReferenceEquals(selected, SelectedSubscription)) return;
        RequireManage();
        await SubmitAsync(key => client.DeleteSubscriptionAsync(selected.Id, request, key, _lifetime.Token), "proxy_server.saved");
    });

    private async Task SubmitAsync(Func<string, Task<ProxyOperationAcceptedDto>> submit, string successKey)
    {
        var accepted = await submit(Guid.NewGuid().ToString("N"));
        OperationText = Format("proxy_server.operation_pending", accepted.OperationId.ToString("D"));
        for (var attempt = 0; attempt < 180; attempt++)
        {
            var operation = await client.OperationAsync(accepted.OperationId, _lifetime.Token);
            OperationText = Format("proxy_server.operation_state", operation.OperationId.ToString("D"), operation.State, operation.Stage);
            if (operation.State is ProxyOperationState.Failed)
                throw new InvalidOperationException(string.IsNullOrEmpty(operation.ProblemCode) ? "proxy_server.operation_failed" : operation.ProblemCode);
            if (operation.State is ProxyOperationState.Succeeded) break;
            if (attempt == 179) throw new InvalidOperationException("proxy_server.operation_pending");
            await Task.Delay(1000, _lifetime.Token);
        }
        await LoadAsync();
        OutcomeText = Key(successKey);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy || _invalidated) return;
        IsBusy = true; OutcomeText = ApplicationMessage.Literal("");
        NotifyDerived();
        try { await action(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (UnauthorizedAccessException) { OutcomeText = ProblemText("proxy_server.permission_denied"); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or InvalidDataException or FormatException)
        { OutcomeText = ProblemText(ex.Message); }
        finally { IsBusy = false; NotifyDerived(); }
    }

    private void RequireManage()
    {
        if (!CanManage) throw new InvalidOperationException("proxy_server.permission_denied");
        if (HasEditorConflict) throw new InvalidOperationException("proxy_server.draft_conflict");
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryParseExpiry(string value, out DateTimeOffset? expires)
    {
        expires = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return false;
        expires = parsed.ToUniversalTime();
        return true;
    }

    private static DateTimeOffset? ParseExpiry(string value) => TryParseExpiry(value, out var expires)
        ? expires : throw new InvalidOperationException("proxy_server.expiry_invalid");

    private ApplicationMessage Key(string key, string? fallback = null) => new(() => localize(key, fallback ?? key));

    private ApplicationMessage Format(string key, params object?[] arguments) =>
        new(() => string.Format(CultureInfo.CurrentCulture, localize(key, key), arguments));

    private ApplicationMessage FormatLabel(string format) => Key("proxy_server.format." + format.Replace('-', '_'));

    private ApplicationMessage ProblemText(string code) => Key("proxy_server.problem." + code.Replace("proxy_server.", ""), code);

    public void InvalidateSession()
    {
        _drafts.Clear();
        _invalidated = true; CanManage = CanExport = false; ClearExport();
        IssuedToken = ""; IssuedUrls = "";
        _lifetime.Cancel(); OutcomeText = Key("proxy_server.session_changed");
        NotifyDerived();
    }

    public void Dispose() { InvalidateSession(); _lifetime.Dispose(); QrCode?.Dispose(); }
}
