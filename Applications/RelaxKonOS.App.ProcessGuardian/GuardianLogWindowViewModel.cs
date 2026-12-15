using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Input;
using RelaxKonOS.Protocol.ProcessGuardian;

namespace RelaxKonOS.App.ProcessGuardian;

public sealed class GuardianLogWindowViewModel(
    IServerGuardian guardian, GuardianWorkloadDto workload, Func<string, string> localize) : ObservableObject, IAsyncDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private Task? _reading;
    private bool _disposed;
    private string _statusKey = "guardian.logs.connecting";
    public bool CanReconnect => !_disposed && _statusKey is "guardian.logs.disconnected" or "guardian.logs.failed" or "guardian.logs.denied";

    private string[] _latest = [];
    private string[] _displayed = [];
    private string _query = string.Empty;
    public bool Paused { get; private set; }
    public bool CanTogglePause => Paused || _statusKey == "guardian.logs.live";
    public ObservableCollection<string> Lines { get; } = [];
    public bool NoMatches => _query.Length > 0 && Lines.Count == 0 && _displayed.Length > 0;

    public void Filter(string? query)
    {
        _query = SearchText.FoldWidth(query?.Trim() ?? string.Empty);
        UpdateLines();
    }

    public void TogglePause()
    {
        if (!CanTogglePause) return;
        Paused = !Paused;
        if (!Paused)
        {
            _displayed = _latest;
            UpdateLines();
        }
        OnPropertyChanged(nameof(Paused));
        if (_statusKey == "guardian.logs.live") OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanTogglePause));
    }

    private void UpdateLines()
    {
        var index = 0;
        foreach (var line in _displayed)
        {
            if (_query.Length > 0 && !SearchText.FoldWidth(line).Contains(_query, StringComparison.OrdinalIgnoreCase)) continue;
            if (index == Lines.Count) Lines.Add(line);
            else if (Lines[index] != line) Lines[index] = line;
            index++;
        }
        while (Lines.Count > index) Lines.RemoveAt(Lines.Count - 1);
        OnPropertyChanged(nameof(NoMatches));
    }

    public string Title => string.Format(CultureInfo.CurrentCulture, localize("guardian.logs.title"), workload.Name);
    public string StatusText => localize(_statusKey != "guardian.logs.live" ? _statusKey
        : Paused ? "guardian.logs.paused"
        : _displayed.Length == 0 ? "guardian.logs.empty" : "guardian.logs.live");

    public void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args) =>
        OnPropertyChanged(string.Empty);

    public Task StartAsync()
    {
        if (_disposed) return Task.CompletedTask;
        if (_reading is { IsCompleted: false }) return _reading;
        SetStatus("guardian.logs.connecting");
        return _reading = ReadAsync(_closed.Token);
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var snapshot in guardian.WatchLogsAsync(workload.Id, cancellationToken))
            {
                if (cancellationToken.IsCancellationRequested) return;
                _latest = snapshot.Select(log => $"{log.Timestamp.LocalDateTime:G} [{log.Stream}] {log.Message}").ToArray();
                if (!Paused)
                {
                    var wasEmpty = _displayed.Length == 0;
                    _displayed = _latest;
                    UpdateLines();
                    if (_statusKey == "guardian.logs.live" && wasEmpty != (_displayed.Length == 0))
                        OnPropertyChanged(nameof(StatusText));
                }
                SetStatus("guardian.logs.live");
            }
            if (!cancellationToken.IsCancellationRequested) SetStatus("guardian.logs.disconnected");
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested) SetStatus("guardian.logs.disconnected");
        }
        catch (UnauthorizedAccessException)
        {
            if (cancellationToken.IsCancellationRequested) return;
            _displayed = _latest = [];
            Lines.Clear();
            Paused = false;
            OnPropertyChanged(nameof(Paused));
            OnPropertyChanged(nameof(NoMatches));
            SetStatus("guardian.logs.denied");
        }
        catch (Exception)
        {
            if (!cancellationToken.IsCancellationRequested) SetStatus("guardian.logs.failed");
        }
    }

    private void SetStatus(string key)
    {
        if (_statusKey == key) return;
        _statusKey = key;
        OnPropertyChanged(nameof(CanReconnect));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanTogglePause));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _closed.Cancel();
            if (_reading is not null) await _reading;
        }
        finally { _closed.Dispose(); }
    }
}
