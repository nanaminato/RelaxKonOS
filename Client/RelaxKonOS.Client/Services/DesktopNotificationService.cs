using RelaxKonOS.AppSDK;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Services.VirtualSystemDrive;

namespace RelaxKonOS.Client.Services;

/// <summary>One transient banner for automation notifications; no queue or notification centre.</summary>
public sealed partial class DesktopNotificationService : ObservableObject, IAutomationNotificationSink, IDisposable
{
    private readonly DesktopDevicePreferences _preferences;
    private readonly IAuthSession _session;
    private readonly IAppActivationDiagnostics _diagnostics;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _hasNotification;
    private bool _reading;
    internal bool IsAutoDismissScheduled => _timer.IsEnabled;
    private bool _disposed;
    private int _generation;

    public DesktopNotificationService(DesktopDevicePreferences preferences, IAuthSession session, IAppActivationDiagnostics diagnostics)
    {
        _preferences = preferences;
        _session = session;
        _diagnostics = diagnostics;
        preferences.Changed += OnPreferencesChanged;
        session.StateChanged += OnSessionChanged;
        _timer.Tick += OnTimer;
    }

    private bool Suppressed => _preferences.Value is { NotificationsEnabled: false } or { DoNotDisturb: true };

    public void Notify(string title, string message)
    {
        _diagnostics.Record($"Automation notification: title={title.Length}chars, message={message.Length}chars.");
        var generation = Volatile.Read(ref _generation);
        // Re-enabling notifications before the UI queue drains must not replay muted messages.
        if (Suppressed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || generation != Volatile.Read(ref _generation) || _session.State != AuthSessionState.Authenticated
                || Suppressed) return;
            Title = title;
            Message = message;
            HasNotification = true;
            RestartCountdown();
        });
    }

    [RelayCommand]
    private void Dismiss()
    {
        _timer.Stop();
        _reading = false;
        HasNotification = false;
        Title = "";
        Message = "";
    }

    internal void SetReading(bool reading)
    {
        if (_disposed || !HasNotification || _reading == reading) return;
        _reading = reading;
        RestartCountdown();
    }

    private void RestartCountdown()
    {
        _timer.Stop();
        if (!_reading && !_disposed) _timer.Start();
    }

    private void OnTimer(object? sender, EventArgs e) => Dismiss();
    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        if (Suppressed)
        {
            Interlocked.Increment(ref _generation);
            Dispatcher.UIThread.Post(Dismiss);
        }
    }
    private void OnSessionChanged(object? sender, AuthSessionStateChangedEventArgs e)
    {
        Interlocked.Increment(ref _generation);
        Dispatcher.UIThread.Post(Dismiss);
    }
    public void Dispose()
    {
        _disposed = true;
        _timer.Stop(); _timer.Tick -= OnTimer;
        _preferences.Changed -= OnPreferencesChanged;
        _session.StateChanged -= OnSessionChanged;
    }
}
