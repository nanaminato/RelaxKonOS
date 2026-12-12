using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.App.Tunnels;

public sealed partial class ManagedFrpsEditor : TunnelObservableObject, IDisposable
{
    private readonly IServerTunnels _client;
    private readonly Action<ManagedFrpsConfigurationDto> _publish;
    private readonly Func<string, string, Task<bool>> _confirm;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationTokenRegistration _registration;
    private long _revision;
    private object? _saved;
    [ObservableProperty] private string _frpsBindAddress = "";
    [ObservableProperty] private string _frpsBindPort = "";
    [ObservableProperty] private string _frpsAllowPorts = "";
    [ObservableProperty] private string _frpsHttpPort = "";
    [ObservableProperty] private string _frpsHttpsPort = "";
    [ObservableProperty] private bool _frpsForceTls;
    [ObservableProperty] private string _frpsToken = "";
    [ObservableProperty] private bool _frpsDashboardEnabled;
    [ObservableProperty] private string _frpsDashboardAddress = "";
    [ObservableProperty] private string _frpsDashboardPort = "";
    [ObservableProperty] private string _frpsDashboardUser = "";
    [ObservableProperty] private string _frpsDashboardPassword = "";
    [ObservableProperty] private TunnelMessage _statusText;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _revealSecrets;

    public ManagedFrpsEditor(IServerTunnels client, Func<string, string> localize, CancellationToken lifetime,
        Action<ManagedFrpsConfigurationDto> publish, Func<string, string, Task<bool>> confirm) : base(localize)
    {
        _client = client;
        _publish = publish;
        _confirm = confirm;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _registration = _lifetime.Token.Register(Invalidate);
    }

    private object Snapshot() => (FrpsBindAddress, FrpsBindPort, FrpsAllowPorts, FrpsHttpPort, FrpsHttpsPort,
        FrpsForceTls, FrpsToken, FrpsDashboardEnabled, FrpsDashboardAddress, FrpsDashboardPort,
        FrpsDashboardUser, FrpsDashboardPassword);
    private bool Dirty => _saved is not null && !_saved.Equals(Snapshot());
    private bool CanReload => !IsBusy && !_lifetime.IsCancellationRequested;
    public bool CanEdit => CanReload && _saved is not null;
    private bool CanSave => CanEdit && Dirty;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            OnPropertyChanged(nameof(CanEdit));
            ReloadCommand.NotifyCanExecuteChanged();
        }
        if (!IsBusy && e.PropertyName?.StartsWith("Frps", StringComparison.Ordinal) == true)
            StatusText = Message("tunnels.frps.revision", _revision);
        SaveCommand.NotifyCanExecuteChanged();
    }

    public async Task<bool> CanCancelAsync()
    {
        if (_lifetime.IsCancellationRequested) return true;
        if (IsBusy) return _saved is null;
        if (!Dirty) return true;
        IsBusy = true;
        try { return await _confirm(Localize("tunnels.tunnel.discard"), Localize("tunnels.tunnel.discard_prompt")); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanReload))]
    private async Task ReloadAsync()
    {
        if (!CanReload) return;
        IsBusy = true;
        try
        {
            if (Dirty && !await _confirm(Localize("common.refresh"), Localize("tunnels.frps.reload_confirmation"))) return;
            if (_lifetime.IsCancellationRequested) return;
            StatusText = Message("tunnels.status.loading");
            Apply(await _client.GetManagedFrpsForEditingAsync(_lifetime.Token), false);
        }
        catch (Exception ex) { if (!_lifetime.IsCancellationRequested) StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (!CanSave) return;
        IsBusy = true;
        try
        {
            var request = BuildRequest();
            if (!await _confirm(Localize("common.save"), Localize("tunnels.frps.save_confirmation"))
                || _lifetime.IsCancellationRequested) return;
            Apply(await _client.UpdateManagedFrpsAsync(request, _lifetime.Token), true);
        }
        catch (Exception ex) { if (!_lifetime.IsCancellationRequested) StatusText = Problem(ex); }
        finally { IsBusy = false; }
    }

    private void Apply(ManagedFrpsConfigurationDto value, bool saved)
    {
        if (_lifetime.IsCancellationRequested) return;
        RevealSecrets = false;
        _revision = value.Revision;
        FrpsBindAddress = value.BindAddress;
        FrpsBindPort = value.BindPort.ToString();
        FrpsAllowPorts = string.Join(", ", value.AllowPorts.Select(x => x.Start == x.End ? x.Start.ToString() : $"{x.Start}-{x.End}"));
        FrpsHttpPort = value.VhostHttpPort?.ToString() ?? "";
        FrpsHttpsPort = value.VhostHttpsPort?.ToString() ?? "";
        FrpsForceTls = value.ForceTls;
        FrpsToken = value.Token ?? "";
        FrpsDashboardEnabled = value.DashboardEnabled;
        FrpsDashboardAddress = value.DashboardAddress;
        FrpsDashboardPort = value.DashboardPort?.ToString() ?? "";
        FrpsDashboardUser = value.DashboardUser ?? "";
        FrpsDashboardPassword = value.DashboardPassword ?? "";
        _saved = Snapshot();
        StatusText = saved ? Message("tunnels.status.frps_saved") : Message("tunnels.frps.revision", _revision);
        _publish(value with { Token = null, DashboardPassword = null });
    }

    private UpdateManagedFrpsConfigurationRequest BuildRequest()
    {
        static string? Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text;
        static int Port(string text, string error = "tunnel.frps_invalid_port") =>
            int.TryParse(text, out var port) && port is >= 1 and <= 65535 ? port : throw new TunnelRequestException(error);
        static int? OptionalPort(string text) => Optional(text) is null ? null : Port(text);
        if (!IPAddress.TryParse(FrpsBindAddress.Trim(), out _)) throw new TunnelRequestException("tunnel.frps_invalid_bind");
        var bind = Port(FrpsBindPort, "tunnel.frps_invalid_bind");
        var http = OptionalPort(FrpsHttpPort);
        var https = OptionalPort(FrpsHttpsPort);
        var dashboard = FrpsDashboardEnabled ? Port(FrpsDashboardPort) : OptionalPort(FrpsDashboardPort);
        if (FrpsDashboardEnabled && !IPAddress.TryParse(FrpsDashboardAddress.Trim(), out _))
            throw new TunnelRequestException("tunnel.frps_invalid_port");
        var ports = new int?[] { bind, http, https, FrpsDashboardEnabled ? dashboard : null }.Where(x => x.HasValue).ToArray();
        if (ports.Distinct().Count() != ports.Length) throw new TunnelRequestException("tunnel.frps_port_conflict");
        const string invalid = "tunnel.frps_invalid_allow_ports";
        var ranges = new List<TunnelPortRangeDto>();
        foreach (var item in FrpsAllowPorts.Split(','))
        {
            var parts = item.Split('-');
            if (parts.Length > 2 || ranges.Count == 64) throw new TunnelRequestException(invalid);
            var start = Port(parts[0], invalid);
            var end = Port(parts[^1], invalid);
            if (end < start) throw new TunnelRequestException(invalid);
            ranges.Add(new(start, end));
        }
        return new(true, FrpsBindAddress.Trim(), bind, ranges, http, https, FrpsForceTls, Optional(FrpsToken),
            FrpsDashboardEnabled, FrpsDashboardAddress.Trim(), dashboard, Optional(FrpsDashboardUser),
            Optional(FrpsDashboardPassword), _revision);
    }

    private void Invalidate()
    {
        RevealSecrets = false;
        _saved = null;
        FrpsToken = FrpsDashboardPassword = "";
        StatusText = Message("tunnels.login_required");
        OnPropertyChanged(nameof(CanEdit));
        ReloadCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (!_lifetime.IsCancellationRequested) _lifetime.Cancel();
        _registration.Dispose();
        _lifetime.Dispose();
    }
}
