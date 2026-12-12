using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

internal sealed partial class NetworkOverviewEditor : ObservableObject, ISettingsNetworkEditor
{
    private readonly ISettingsSessionOverview _connection;
    private readonly ISystemLanguage _language;
    private readonly Func<string, string, string> _localize;
    private bool _disposed;

    public NetworkOverviewEditor(ISettingsSessionOverview connection, ISystemLanguage language,
        Func<string, string, string> localize, IHostNetworkEditor hostNetwork, IOutboundProxyEditor outboundProxy)
    {
        _connection = connection;
        _language = language;
        _localize = localize;
        HostNetwork = hostNetwork;
        OutboundProxy = outboundProxy;
        _connection.Changed += OnConnectionChanged;
        _language.LanguageChanged += OnLanguageChanged;
    }

    public IHostNetworkEditor HostNetwork { get; }
    public IOutboundProxyEditor OutboundProxy { get; }
    public Func<string, string> Labels => key => _localize(key, key);
    ICommand INetworkPage.TestConnectionCommand => TestConnectionCommand;

    public string ConnectionState => _connection.Snapshot.State switch
    {
        SettingsConnectionState.Connected => _localize("settings.value.connected", "Connected"),
        SettingsConnectionState.Connecting => _localize("settings.value.connecting", "Connecting…"),
        _ => _localize("settings.value.not_connected", "Not connected"),
    };

    public string ServerUrl => _connection.Snapshot.ServerUrl ?? "—";
    public string UserName => _connection.Snapshot.UserName ?? "—";
    public string WorkspaceName => _connection.Snapshot.WorkspaceName ?? "—";
    public string LatencyText => _latencyState switch
    {
        LatencyState.CannotTest => _localize("settings.network.cannot_test", "Not connected; unable to test."),
        LatencyState.Testing => _localize("settings.network.testing", "Testing…"),
        LatencyState.Measured => $"{_latencyMilliseconds} ms",
        LatencyState.Failed => string.Format(_localize("settings.network.test_failed", "Failed: {0}"), _latencyFailure),
        _ => _localize("settings.network.not_tested", "Not tested"),
    };

    private enum LatencyState { NotTested, CannotTest, Testing, Measured, Failed }
    private LatencyState _latencyState;
    private long _latencyMilliseconds;
    private string? _latencyFailure;
    private int _connectionRevision;
    [ObservableProperty] private bool _isTesting;

    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestConnectionAsync()
    {
        if (!CanTest()) return;
        if (_connection.Snapshot.State != SettingsConnectionState.Connected)
        {
            _latencyState = LatencyState.CannotTest;
            OnPropertyChanged(nameof(LatencyText));
            return;
        }

        var revision = _connectionRevision;
        IsTesting = true;
        _latencyState = LatencyState.Testing;
        OnPropertyChanged(nameof(LatencyText));
        try
        {
            var measured = await _connection.MeasureConnectionLatencyAsync();
            if (_disposed || revision != _connectionRevision) return;
            _latencyMilliseconds = measured.GetValueOrDefault();
            _latencyState = measured is null ? LatencyState.CannotTest : LatencyState.Measured;
        }
        catch (Exception error)
        {
            if (_disposed || revision != _connectionRevision) return;
            _latencyFailure = error.Message;
            _latencyState = LatencyState.Failed;
        }
        finally
        {
            IsTesting = false;
            OnPropertyChanged(nameof(LatencyText));
        }
    }

    private bool CanTest() => !_disposed && !IsTesting;
    partial void OnIsTestingChanged(bool value) => TestConnectionCommand.NotifyCanExecuteChanged();

    private void OnConnectionChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _connectionRevision++;
        _latencyState = LatencyState.NotTested;
        OnPropertyChanged(string.Empty);
    });

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        OutboundProxy.RefreshLanguage();
        OnPropertyChanged(string.Empty);
    }

    public void Dispose()
    {
        _disposed = true;
        _connection.Changed -= OnConnectionChanged;
        _language.LanguageChanged -= OnLanguageChanged;
    }
}
