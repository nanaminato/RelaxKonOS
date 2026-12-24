using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.App.WebServers;

public sealed record NativeSiteRow(string SiteRef, string Names, string Listeners, bool ExplicitTls, string CurrentLanguage);

public sealed partial class NativeSitesViewModel(ISystemLanguage language, Func<bool> canRead,
    Func<bool> canManage, INativeWebSites api, TimeProvider clock) : ObservableObject, IDisposable
{
    public string CurrentLanguage => language.CurrentLanguage;
    private string? _instance;
    private readonly Dictionary<string, Guid> _operations = new(StringComparer.Ordinal);
    private bool _stale;
    private CancellationTokenSource? _pending;
    private bool _disposed;
    private WebServerSiteObservation? _snapshot;
    [ObservableProperty] private IReadOnlyList<NativeSiteRow> _rows = [];
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private NativeSiteEditor? _editor;

    private string Text(string key) => WebServerLocalization.Resolve(language, "webservers.native." + key);

    public void Clear()
    {
        _operations.Clear();
        SetInstances(null, null);
        ResetSelection();
    }

    private void ResetSelection()
    {
        _stale = false;
        var pending = _pending;
        _pending = null;
        _instance = null;
        _snapshot = null;
        Editor?.Dispose();
        Editor = null;
        IsLoading = false;
        Rows = [];
        Message = "";
        pending?.Cancel();
    }

    public async Task SelectAsync(string? instance)
    {
        if (_instance == instance && Editor is { Locked: true } && canRead() && canManage()) return;
        if (_instance != null && Editor?.Pending is { } pending) _operations[_instance] = pending;
        if (!canRead() || !canManage()) _operations.Clear();
        ResetSelection();
        if (_disposed || instance == null || !canRead()) return;
        _instance = instance;
        using var request = new CancellationTokenSource();
        _pending = request;
        IsLoading = true;
        Message = Text("loading");
        try
        {
            var result = await api.ListSitesAsync(instance, request.Token);
            if (_pending != request || _disposed) return;
            if (!canRead()) { Clear(); return; }
            _snapshot = result;
            RefreshLanguage();
            OpenEditor(instance, result);
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            if (_pending == request && canRead())
            {
                Message = Text("unavailable");
                OpenEditor(instance, null);
            }
            else if (_pending == request) Clear();
        }
        finally
        {
            if (_pending == request)
            {
                _pending = null;
                IsLoading = false;
            }
        }
    }

    private void OpenEditor(string instance, WebServerSiteObservation? result)
    {
        if (!canRead() || !canManage()) { _operations.Clear(); return; }
        var resume = _operations.Remove(instance, out var operation);
        if (!resume && result?.Summary.Outcome != ObservationOutcome.Complete) return;
        var editor = new NativeSiteEditor(language, api, instance, () => canRead() && canManage(),
            clock, latest =>
            {
                _stale = latest == null;
                _snapshot = latest ?? _snapshot;
                if (_snapshot != null) Render(_snapshot);
            });
        if (result != null) editor.Load(result);
        if (resume) editor.Resume(operation);
        if (resume || editor.Options.Count > 0) Editor = editor;
        else editor.Dispose();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshAsync() => _useInventory ? DiscoverAsync() : SelectAsync(_instance);

    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(CurrentLanguage));
        if (_disposed || !canRead()) { Clear(); return; }
        if (_inventory != null) SetInstances(_inventory, _instance);
        if (!canManage()) { _operations.Clear(); Editor?.Dispose(); Editor = null; }
        else Editor?.RefreshLanguage();
        if (_snapshot is not { } snapshot)
        {
            if (_instance != null) Message = Text(IsLoading ? "loading" : "unavailable");
            return;
        }
        Render(snapshot);
    }

    private void Render(WebServerSiteObservation snapshot)
    {
        Message = _stale ? $"{Text("stale")} {snapshot.Summary.ObservedAtUtc.LocalDateTime:g}"
            : Text(snapshot.Summary.Outcome switch
        {
            ObservationOutcome.Complete => snapshot.Items.Count == 0 ? "empty" : "disk",
            ObservationOutcome.Partial => "partial",
            ObservationOutcome.Unsupported => "unsupported",
            _ => "unavailable"
        });
        string Render(IReadOnlyList<WebServerSiteField> fields, string omitted) =>
            fields.Count == 0 ? Text(omitted) : string.Join(", ", fields.Select(field => field.Value ?? Text("hidden")));
        Rows = snapshot.Items.Select(item => new NativeSiteRow(item.SiteRef, Render(item.Names, "unnamed"),
            Render(item.Listeners, "implicit"), item.ExplicitTls, CurrentLanguage)).ToArray();
    }

    public void Dispose()
    {
        _disposed = true;
        Clear();
    }
}
