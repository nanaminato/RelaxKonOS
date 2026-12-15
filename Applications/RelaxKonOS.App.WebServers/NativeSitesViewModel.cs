using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.App.WebServers;

public sealed record NativeSiteRow(string SiteRef, string Names, string Listeners, bool ExplicitTls, string CurrentLanguage);

public sealed partial class NativeSitesViewModel(ISystemLanguage language, Func<bool> canRead,
    Func<string, CancellationToken, Task<Observation<WebServerSiteItem>>> load) : ObservableObject, IDisposable
{
    public string CurrentLanguage => language.CurrentLanguage;
    private string? _instance;
    private CancellationTokenSource? _pending;
    private bool _disposed;
    private Observation<WebServerSiteItem>? _snapshot;
    [ObservableProperty] private IReadOnlyList<NativeSiteRow> _rows = [];
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _message = "";

    private string Text(string key) => WebServerLocalization.Resolve(language, "webservers.native." + key);

    public void Clear()
    {
        var pending = _pending;
        _pending = null;
        _instance = null;
        _snapshot = null;
        IsLoading = false;
        Rows = [];
        Message = "";
        pending?.Cancel();
    }

    public async Task SelectAsync(string? instance)
    {
        Clear();
        if (_disposed || instance == null || !canRead()) return;
        _instance = instance;
        using var request = new CancellationTokenSource();
        _pending = request;
        IsLoading = true;
        Message = Text("loading");
        try
        {
            var result = await load(instance, request.Token);
            if (_pending != request || _disposed) return;
            if (!canRead()) { Clear(); return; }
            _snapshot = result;
            RefreshLanguage();
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            if (_pending == request && canRead()) Message = Text("unavailable");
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

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshAsync() => SelectAsync(_instance);

    public void RefreshLanguage()
    {
        OnPropertyChanged(nameof(CurrentLanguage));
        if (_disposed || !canRead()) { Clear(); return; }
        if (_snapshot is not { } snapshot)
        {
            if (_instance != null) Message = Text(IsLoading ? "loading" : "unavailable");
            return;
        }
        Message = Text(snapshot.Summary.Outcome switch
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
