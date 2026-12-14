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
    private bool _clockSyncRunning;
    private long _lastClockAttempt = -60000;

    [ObservableProperty] private string _clock = string.Empty;
    [ObservableProperty] private string _dateText = string.Empty;
    [ObservableProperty] private string _fullDateText = "—";
    [ObservableProperty] private string _hostZoneText = string.Empty;

    private void StartClock()
    {
        void Tick()
        {
            if (Environment.TickCount64 - _lastAvailabilityRefresh >= 30000 && !_availabilityRefreshRunning)
                _ = RefreshApplicationAvailabilityAsync(force: true);
            if (_clockConnection is not null && !_hostTime.IsCurrent(_clockConnection)) _clockConnection = null;
            if (Environment.TickCount64 - _lastClockAttempt >= 60000 && !_clockSyncRunning)
                _ = SynchronizeClockAsync();
            if (_clockConnection is null || _serverTimeZone is null)
            {
                Clock = "—:—";
                DateText = FullDateText = "—";
                HostZoneText = string.Empty;
                return;
            }
            var now = TimeZoneInfo.ConvertTime(_serverTime + _clockElapsed.Elapsed, _serverTimeZone);
            var culture = SafeCulture(_localization.CurrentLanguage);
            var timeFmt = _settings.TimeFormat == "12h" ? "h:mm tt" : "HH:mm";
            Clock = now.ToString(timeFmt, culture);
            var dateFmt = string.IsNullOrWhiteSpace(_settings.DateFormat) ? "M/d ddd" : _settings.DateFormat;
            DateText = now.ToString(dateFmt, culture);
            FullDateText = now.ToString("D", culture);
            HostZoneText = FormattableString.Invariant($"UTC{now:zzz} · {_serverTimeZone.Id}");
        }

        Tick();
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Tick());
        timer.Start();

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
        _clockSyncRunning = true;
        try
        {
            var connection = _hostTime.CaptureConnection();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var snapshot = await _hostTime.ReadAsync(connection, timeout.Token);
            if (!_hostTime.IsCurrent(connection)) return;
            var zone = TimeZoneInfo.FindSystemTimeZoneById(snapshot.Value.TimeZoneId);
            _serverTime = snapshot.Value.ObservedAt;
            _serverTimeZone = zone;
            _clockElapsed.Restart();
            _clockConnection = connection;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _clockConnection = null;
        }
        finally { _clockSyncRunning = false; }
    }
}
