using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using RelaxKonOS.Client.Services.Auth;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Client.ViewModels.Shell;

public partial class DesktopShellViewModel
{
    private HostSettingsConnection? _clockConnection;
    private DateTimeOffset _serverTime;
    private TimeZoneInfo? _serverTimeZone;
    private readonly Stopwatch _clockElapsed = new();
    private CancellationTokenSource? _clockRequest;
    private long _lastClockAttempt = -60000;

    [ObservableProperty] private string _clock = string.Empty;
    [ObservableProperty] private string _dateText = string.Empty;
    [ObservableProperty] private string _compactDateText = "—";
    [ObservableProperty] private string _fullDateText = "—";
    [ObservableProperty] private string _hostZoneText = string.Empty;

    private void StartClock()
    {
        void Tick()
        {
            if (Environment.TickCount64 - _lastAvailabilityRefresh >= 30000 && !_availabilityRefreshRunning)
                _ = RefreshApplicationAvailabilityAsync(force: true);
            if (_clockConnection is not null && !_hostTime.IsCurrent(_clockConnection))
            {
                ResetHostClock();
                return;
            }
            if (Environment.TickCount64 - _lastClockAttempt >= 60000 && _clockRequest is null)
                _ = SynchronizeClockAsync();
            DisplayHostClock();
        }

        Tick();
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Tick());
        timer.Start();
    }

    internal void ResetHostClock()
    {
        var previous = _clockRequest;
        _clockRequest = null;
        _clockConnection = null;
        _serverTimeZone = null;
        _clockElapsed.Reset();
        DisplayHostClock();
        previous?.Cancel();
        _ = SynchronizeClockAsync();
    }

    private void DisplayHostClock()
    {
        if (_clockConnection is null || _serverTimeZone is null)
        {
            Clock = "—:—";
            DateText = CompactDateText = FullDateText = "—";
            HostZoneText = string.Empty;
            return;
        }
        var now = TimeZoneInfo.ConvertTime(_serverTime + _clockElapsed.Elapsed, _serverTimeZone);
        var culture = SafeCulture(_localization.CurrentLanguage);
        var timeFmt = _settings.TimeFormat == "12h" ? "h:mm tt" : "HH:mm";
        Clock = now.ToString(timeFmt, culture);
        var dateFmt = string.IsNullOrWhiteSpace(_settings.DateFormat) ? "M/d ddd" : _settings.DateFormat;
        CompactDateText = now.ToString("M/d", culture);
        DateText = now.ToString(dateFmt, culture);
        FullDateText = now.ToString("D", culture);
        HostZoneText = FormattableString.Invariant($"UTC{now:zzz} · {_serverTimeZone.Id}");

        static CultureInfo SafeCulture(string name)
        {
            try { return CultureInfo.GetCultureInfo(name); }
            catch { return CultureInfo.InvariantCulture; }
        }
    }

    private async Task SynchronizeClockAsync()
    {
        _lastClockAttempt = Environment.TickCount64;
        if (_session.State != AuthSessionState.Authenticated || _sshDesktop.IsConnected) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _clockRequest = request;
        try
        {
            var connection = _hostTime.CaptureConnection();
            var snapshot = await _hostTime.ReadAsync(connection, request.Token);
            if (_clockRequest != request || !_hostTime.IsCurrent(connection)) return;
            request.Token.ThrowIfCancellationRequested();
            var zone = TimeZoneInfo.FindSystemTimeZoneById(snapshot.Value.TimeZoneId);
            _serverTime = snapshot.Value.ObservedAt;
            _serverTimeZone = zone;
            _clockElapsed.Restart();
            _clockConnection = connection;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_clockRequest == request) _clockConnection = null;
        }
        finally
        {
            if (_clockRequest == request)
            {
                _clockRequest = null;
                DisplayHostClock();
            }
        }
    }
}
