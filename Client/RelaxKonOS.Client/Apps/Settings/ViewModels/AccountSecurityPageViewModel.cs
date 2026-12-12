using System.Windows.Input;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Identity;
using QRCoder;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

public sealed partial class AccountSecurityPageViewModel : SettingsPageViewModel, IAccountSecurityPage
{
    private readonly AccountSecurityClient _client;
    private readonly IAuthSession _session;
    private readonly IRememberedSessionStore _remembered;
    private readonly IOwnerDevicePairingEndpointStore _pairingEndpoints;
    private CancellationTokenSource _lifetime = new();
    private bool _disposed;
    public AccountSecurityPageViewModel(ShellSettings settings, AccountSecurityClient client, IAuthSession session,
        IRememberedSessionStore remembered, IOwnerDevicePairingEndpointStore pairingEndpoints) : base(settings, null)
    {
        this._client = client; this._session = session; this._remembered = remembered; this._pairingEndpoints = pairingEndpoints;
        session.StateChanged += OnSessionChanged;
        _ = LoadPairingServerUrlAsync();
    }
    protected override void OnLanguageChanged(object? sender, RelaxKonOS.AppSDK.SystemLanguageChangedEventArgs e)
    {
        base.OnLanguageChanged(sender, e);
        OnPropertyChanged(string.Empty);
    }

    public Func<string, string> Labels => key => T(key, key);
    object? IAccountSecurityPage.Status => Status;
    ICommand IAccountSecurityPage.CreateOwnerDevicePairingCommand => CreateOwnerDevicePairingCommand;
    ICommand IAccountSecurityPage.LoadCommand => LoadCommand;
    ICommand IAccountSecurityPage.OperateCommand => OperateCommand;

    public override string Route => "account-security";
    public override string DisplayNameKey => "settings.account.title";
    public override string DisplayName => T("settings.account.title", "Account & Security");
    [ObservableProperty] private AliasConfigurationDto? _configuration;
    [ObservableProperty] private LocalizedStatus _status;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _pairingCode = string.Empty;
    [ObservableProperty] private Bitmap? _pairingQrCode;
    [ObservableProperty] private string _pairingServerUrl = string.Empty;
    public string SystemUsername => Configuration?.SystemUsername ?? _session.CurrentUser?.Username ?? "—";
    public string Alias => Configuration is null
        ? T("settings.account.not_loaded", "Not loaded")
        : (Configuration.Alias ?? T("settings.account.not_configured_loaded", "Loaded, not configured"));
    public string Method => _session.CurrentSession is null
        ? T("settings.account.method_unknown", "Login method unknown")
        : _session.CurrentSession.AuthenticationMethod == "owner-device-key"
            ? T("settings.account.method_device", "Paired device key")
        : _session.CurrentSession.AuthenticationMethod == "alias"
            ? T("settings.account.method_alias", "Login alias")
            : _session.CurrentSession.AuthenticationMethod == "system"
                ? T("settings.account.method_system", "System account")
                : T("settings.account.method_unknown", "Login method unknown");
    public string SystemLogin => Configuration is null
        ? T("settings.account.value_unknown", "Unknown")
        : T(Configuration.SystemLoginEnabled ? "settings.account.value_on" : "settings.account.value_off",
            Configuration.SystemLoginEnabled ? "On" : "Off");
    public bool HasAlias => Configuration?.Alias is not null;
    public string LoginAction => Configuration?.SystemLoginEnabled == true
        ? T("settings.account.disable_login", "Disable OS login") : T("settings.account.enable_login", "Enable OS login");
    public bool CanCreate => !Busy && Configuration is { Available: true, Alias: null } && _session.CurrentSession?.AuthenticationMethod == "system";
    public bool CanManage => !Busy && Configuration is { Available: true, Alias: not null };
    public bool CanRestore => !Busy && Configuration is { Alias: not null };
    public bool CanCreateOwnerDevicePairing => !Busy && _session.State == AuthSessionState.Authenticated
        && _session.CurrentSession?.AuthenticationMethod == "owner-device-key";
    public bool OwnerDevicePairingSignInRequired => _session.State == AuthSessionState.Authenticated
        && _session.CurrentSession?.AuthenticationMethod != "owner-device-key";
    public string OwnerDevicePairingRequirement => T("settings.account.owner_devices.sign_in_required",
        "Sign in with a paired device key before creating a pairing QR code.");
    public string Capability => Configuration is { Available: false } ? T("settings.account.unavailable." + Configuration.UnavailableReason,
        T("settings.account.unavailable", "Account eligibility could not be confirmed. System login remains available when enabled; contact the server operator.")) : "";
    public Func<string, AliasConfigurationDto, CancellationToken, Task<object?>>? RequestOperationAsync { get; set; }
    partial void OnConfigurationChanged(AliasConfigurationDto? value) => OnPropertyChanged(string.Empty);
    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(string.Empty);
        CreateOwnerDevicePairingCommand.NotifyCanExecuteChanged();
    }
    partial void OnPairingQrCodeChanged(Bitmap? value) => OnPropertyChanged(nameof(HasPairingQrCode));
    public bool HasPairingQrCode => PairingQrCode is not null;

    private IDisposable? _expiry;
    private long _addressRevision;
    partial void OnPairingServerUrlChanged(string value)
    {
        _addressRevision++;
        ClearPairing();
    }

    private void ClearPairing()
    {
        _expiry?.Dispose();
        _expiry = null;
        var old = PairingQrCode;
        PairingQrCode = null;
        PairingCode = "";
        old?.Dispose();
        if (old is not null) Status = "";
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var current = _lifetime;
        try
        {
            var connection = _client.Capture();
            var result = await _client.ReadAsync(connection, current.Token);
            if (!_disposed && current == _lifetime && _client.IsCurrent(connection)) { Configuration = result; Status = ""; }
        }
        catch (OperationCanceledException) { }
        catch { if (current == _lifetime && !_disposed) Status = Ref("settings.account.load_failed", "Could not read account security. Reconnect or reload."); }
    }

    [RelayCommand(CanExecute = nameof(CanCreateOwnerDevicePairing))]
    private async Task CreateOwnerDevicePairingAsync(CancellationToken ct)
    {
        if (!CanCreateOwnerDevicePairing || _disposed) return;
        var lifetime = _lifetime;
        var revision = _addressRevision;
        var address = PairingServerUrl;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        var token = linked.Token;
        var sessionId = _session.CurrentSession?.Id;
        bool Current() => !_disposed && !token.IsCancellationRequested && lifetime == _lifetime
            && revision == _addressRevision && _session.State == AuthSessionState.Authenticated
            && _session.CurrentSession?.Id == sessionId;
        ClearPairing();
        Status = "";
        Busy = true;
        try
        {
            if (_session.ServiceId is not { } serviceId) throw new InvalidOperationException("Not connected.");
            await _pairingEndpoints.SaveAsync(serviceId, address, token);
            if (!Current()) return;
            var payload = await _session.CreateOwnerDevicePairingPayloadAsync(address, token);
            if (!Current()) return;
            var expiresAt = OwnerDeviceAuthenticationService.ParsePairingPayload(payload).ExpiresAt;
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
            using var qr = new PngByteQRCode(data);
            var png = qr.GetGraphic(8);
            await using var stream = new MemoryStream(png, writable: false);
            var bitmap = new Bitmap(stream);
            var remaining = expiresAt - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                bitmap.Dispose();
                Status = Ref("settings.account.pairing_expired", "Code expired. Create a new code.");
                return;
            }
            _expiry = DispatcherTimer.RunOnce(() =>
            {
                if (!ReferenceEquals(PairingQrCode, bitmap)) return;
                ClearPairing();
                Status = Ref("settings.account.pairing_expired", "Code expired. Create a new code.");
            }, remaining);
            PairingQrCode = bitmap;
            PairingCode = payload;
            Status = Ref("settings.account.owner_device_pairing_ready", "Pairing QR code is ready. It expires in 10 minutes and can be used once.");
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException) { if (Current()) Status = Ref("settings.account.owner_device_pairing_address_invalid", "Enter a reachable LAN or public HTTP(S) address; localhost cannot be used for another device."); }
        catch (Exception) { if (Current()) Status = Ref("settings.account.owner_device_pairing_failed", "Could not create a pairing code. Confirm that this session was signed in with a paired owner device."); }
        finally { if (!_disposed && lifetime == _lifetime) Busy = false; }
    }

    [RelayCommand]
    private async Task OperateAsync(string operation)
    {
        if (Busy || Configuration is not { } config || RequestOperationAsync is null) return;
        var current = _lifetime;
        var connection = _client.Capture();
        Busy = true;
        try
        {
            var request = await RequestOperationAsync(operation, config, current.Token);
            if (request is null || !_client.IsCurrent(connection)) return;
            var result = await _client.ChangeAsync(connection, request, current.Token);
            if (current != _lifetime || !_client.IsCurrent(connection)) return;
            var cleanupFailed = false;
            if (config.Alias is not null && request is RenameAliasRequest or ChangeAliasPasswordRequest or DeleteAliasRequest)
            {
                var profiles = await _remembered.LoadAsync(current.Token);
                var old = profiles.FirstOrDefault(p => SavedLoginProfile.SameProfile(p.ServiceId, p.Identifier, connection.ServiceId, config.Alias));
                var save = await _remembered.RemoveAsync(connection.ServiceId, config.Alias, current.Token);
                cleanupFailed = save != RememberedProfileSaveResult.Saved;
                if (old is not null && request is RenameAliasRequest rename)
                    cleanupFailed |= await _remembered.UpsertAsync(old with { Identifier = rename.Alias }, current.Token) != RememberedProfileSaveResult.Saved;
                if (_disposed || current != _lifetime || !_client.IsCurrent(connection)) return;
            }
            if (request is ChangeAliasPasswordRequest or DeleteAliasRequest)
            {
                await _session.LogoutAsync(current.Token);
                return;
            }
            Configuration = result;
            Status = cleanupFailed
                ? Ref("settings.account.saved_cleanup_failed", "Update the saved login for this server manually.")
                : Ref("settings.account.saved", "Account security updated.");
        }
        catch (OperationCanceledException) { if (current == _lifetime && _client.IsCurrent(connection)) await LoadAsync(); }
        catch (RelaxKonOsAuthException exception)
        {
            if (current != _lifetime) return;
            await LoadAsync();
            Status = T("settings.account.error." + exception.Type.Split('/').Last(), T("settings.account.failed", "The operation was not confirmed. Review the refreshed configuration before trying again."));
        }
        catch { if (current == _lifetime) { await LoadAsync(); Status = Ref("settings.account.failed", "The operation was not confirmed. Review the refreshed configuration before trying again."); } }
        finally { if (current == _lifetime) Busy = false; }
    }
    private void OnSessionChanged(object? sender, AuthSessionStateChangedEventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _lifetime.Cancel(); _lifetime.Dispose(); _lifetime = new CancellationTokenSource(); Configuration = null; Status = ""; Busy = false;
        ClearPairing();
        PairingServerUrl = "";
        OnPropertyChanged(nameof(Method));
        OnPropertyChanged(nameof(SystemUsername));
        OnPropertyChanged(nameof(Alias));
        OnPropertyChanged(nameof(SystemLogin));
        OnPropertyChanged(nameof(Capability));
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(CanRestore));
        OnPropertyChanged(nameof(CanCreateOwnerDevicePairing));
        OnPropertyChanged(nameof(OwnerDevicePairingSignInRequired));
        OnPropertyChanged(nameof(OwnerDevicePairingRequirement));
        CreateOwnerDevicePairingCommand.NotifyCanExecuteChanged();
        _ = LoadPairingServerUrlAsync();
        if (_session.State == AuthSessionState.Authenticated) _ = LoadAsync();
    });
    private async Task LoadPairingServerUrlAsync()
    {
        if (_session.State != AuthSessionState.Authenticated || _session.ServiceId is not { } serviceId) return;
        var current = _lifetime;
        var revision = _addressRevision;
        try
        {
            var address = await _pairingEndpoints.GetAsync(serviceId, current.Token);
            if (!_disposed && current == _lifetime && _session.ServiceId == serviceId && revision == _addressRevision)
                PairingServerUrl = address ?? "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // An unreadable saved address must not prevent manual entry.
        }
    }

    protected override void DisposeCore()
    {
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _session.StateChanged -= OnSessionChanged;
        ClearPairing();
    }
}
