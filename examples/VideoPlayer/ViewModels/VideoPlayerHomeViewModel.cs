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
    private enum Failure { None, Video, Settings }
    private Failure _failure;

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
    public string OpenShortcut => OperatingSystem.IsMacOS() ? "⌘O" : "Ctrl+O";
    public string OpenHint => $"{OpenText} ({OpenShortcut})";
    public string SettingsText => _localizer.Get("command.permissions", "App permissions");
    public bool IsExpired => !_connection.IsCurrent;
    public bool ShowPickerFeedback => Available && (_failure != Failure.None || NeedsPermission);
    public string HintText => !_connection.IsCurrent ? _localizer.Get("status.expired", "Connection changed. Close this window and reopen the video.")
        : _failure == Failure.Settings ? _localizer.Get("home.settings_failed", "Could not open app permissions. Try again.")
        : _failure == Failure.Video ? _localizer.Get("home.failed", "Could not open the video. Try again.")
        : NeedsPermission ? _localizer.Get("home.denied", "Allow access to server files.")
        : string.Empty;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SettingsCommand))]
    private bool _needsPermission;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenCommand), nameof(SettingsCommand))]
    private bool _isBusy;
    private bool CanOpen => Available && !IsBusy;
    private bool CanOpenSettings => CanOpen && NeedsPermission;
    private bool Available => !_disposed && _connection.IsCurrent;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        if (!CanOpen) return;
        try
        {
            var picking = _pick();
            IsBusy = !picking.IsCompleted;
            var result = await picking;
            if (!Available) return;
            if (result.Status == AppCapabilityResult.Succeeded && string.IsNullOrWhiteSpace(result.Path)) return;
            NeedsPermission = result.Status == AppCapabilityResult.PermissionDenied;
            _failure = !NeedsPermission && result.Status != AppCapabilityResult.Succeeded ? Failure.Video : Failure.None;
            if (result.Status == AppCapabilityResult.Succeeded && !string.IsNullOrWhiteSpace(result.Path))
                _play(result.Path);
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (!Available) return;
            NeedsPermission = false;
            _failure = Failure.Video;
        }
        finally { IsBusy = false; }
        if (!_disposed) RefreshFeedback();
    }

    private void RefreshFeedback()
    {
        OnPropertyChanged(nameof(HintText));
        OnPropertyChanged(nameof(ShowPickerFeedback));
    }

    internal void ClearPlaybackFeedback()
    {
        NeedsPermission = false;
        _failure = Failure.None;
        RefreshFeedback();
    }

    internal void ReportPermissionDenied()
    {
        if (!Available) return;
        NeedsPermission = true;
        _failure = Failure.None;
        RefreshFeedback();
    }

    [RelayCommand(CanExecute = nameof(CanOpenSettings))]
    private async Task SettingsAsync()
    {
        if (!CanOpenSettings) return;
        try
        {
            var opening = _settings();
            IsBusy = !opening.IsCompleted;
            await opening;
            if (!Available || !NeedsPermission) return;
            _failure = Failure.None;
        }
        catch (OperationCanceledException) { return; }
        catch
        {
            if (!Available || !NeedsPermission) return;
            _failure = Failure.Settings;
        }
        finally { IsBusy = false; }
        RefreshFeedback();
    }

    private void OnExpired()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnExpired); return; }
        if (_disposed) return;
        NeedsPermission = false;
        OpenCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsExpired));
        RefreshFeedback();
    }

    public void Dispose()
    {
        _disposed = true;
        OpenCommand.NotifyCanExecuteChanged();
        SettingsCommand.NotifyCanExecuteChanged();
        _observation.Dispose();
        _localizer.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => OnPropertyChanged(string.Empty);
}
