using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Examples.VideoPlayer.Services;

namespace RelaxKonOS.Examples.VideoPlayer.ViewModels;

public sealed partial class VideoPlayerHomeViewModel : ObservableObject, IDisposable
{
    private readonly VideoPlayerLocalizer _localizer;
    private readonly IExternalServerConnection _connection;
    private readonly Func<Task<ServerFilePickResult>> _pick;
    private readonly Func<Task> _settings;
    private readonly Action<string> _play;
    private readonly IDisposable _observation;
    private bool _disposed;
    private bool _failed;

    public VideoPlayerHomeViewModel(VideoPlayerLocalizer localizer, IExternalServerConnection connection,
        Func<Task<ServerFilePickResult>> pick, Func<Task> settings, Action<string> play)
    {
        _localizer = localizer;
        _connection = connection;
        _pick = pick;
        _settings = settings;
        _play = play;
        _localizer.LanguageChanged += OnLanguageChanged;
        _observation = connection.ObserveInvalidation(OnExpired);
    }

    public string OpenText => _localizer.Get("command.open", "Open video");
    public string SettingsText => _localizer.Get("command.permissions", "App permissions");
    public bool ShowPickerFeedback => Available && (_failed || NeedsPermission);
    public string HintText => !_connection.IsCurrent ? _localizer.Get("status.expired", "Connection changed. Reopen the video.")
        : _failed ? _localizer.Get("home.failed", "Could not open the video. Try again.")
        : NeedsPermission ? _localizer.Get("home.denied", "Allow access to server files.")
        : string.Empty;
    [ObservableProperty] private bool _needsPermission;
    private bool Available => !_disposed && _connection.IsCurrent;

    [RelayCommand(CanExecute = nameof(Available))]
    private async Task OpenAsync()
    {
        if (!Available) return;
        try
        {
            var result = await _pick();
            if (!Available) return;
            if (result.Status == AppCapabilityResult.Succeeded && string.IsNullOrWhiteSpace(result.Path)) return;
            NeedsPermission = result.Status == AppCapabilityResult.PermissionDenied;
            _failed = !NeedsPermission && result.Status != AppCapabilityResult.Succeeded;
            if (result.Status == AppCapabilityResult.Succeeded && !string.IsNullOrWhiteSpace(result.Path))
                _play(result.Path);
        }
        catch (OperationCanceledException) { }
        catch { _failed = true; }
        if (!_disposed) RefreshFeedback();
    }

    private void RefreshFeedback()
    {
        OnPropertyChanged(nameof(HintText));
        OnPropertyChanged(nameof(ShowPickerFeedback));
    }

    internal void ReportPermissionDenied()
    {
        if (!Available) return;
        NeedsPermission = true;
        _failed = false;
        RefreshFeedback();
    }

    [RelayCommand]
    private async Task SettingsAsync()
    {
        if (!Available || !NeedsPermission) return;
        try { await _settings(); }
        catch (OperationCanceledException) { }
        catch { _failed = true; RefreshFeedback(); }
    }

    private void OnExpired()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnExpired); return; }
        if (_disposed) return;
        NeedsPermission = false;
        OpenCommand.NotifyCanExecuteChanged();
        RefreshFeedback();
    }

    public void Dispose()
    {
        _disposed = true;
        _observation.Dispose();
        _localizer.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => OnPropertyChanged(string.Empty);
}
