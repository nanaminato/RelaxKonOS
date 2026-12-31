using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.App.WebServers;

public sealed record NativeSiteOption(string Label, SiteChangeKind Kind, string? SiteRef,
    SiteFieldKind? Field, string? FieldRef, string? CertificateSlot = null, string? PortRef = null);

public sealed partial class NativeSiteEditor(ISystemLanguage language, INativeWebSites api, string instance,
    Func<bool> canManage, TimeProvider clock,
    Action<WebServerSiteObservation?> observed) : ObservableObject, IDisposable
{
    private WebServerSiteObservation? _snapshot;
    private CancellationTokenSource? _active;
    private (SiteChangeIntent Intent, SiteChangePreview Preview)? _review;
    private Guid? _pending;
    private SiteDirectoryReference? _directory;
    private bool _disposed;
    private string _state = "";
    private long _version;

    [ObservableProperty] private IReadOnlyList<NativeSiteOption> _options = [];
    [ObservableProperty] private NativeSiteOption? _selected;
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _port = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _summary = "";

    internal Guid? Pending => _pending;
    internal void Resume(Guid operation)
    {
        _pending = operation;
        State("unknown");
    }

    public string CurrentLanguage => language.CurrentLanguage;
    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(CurrentLanguage));
        if (_review is { } review) Render(review.Preview);
        State(_state);
    }

    public bool Locked => Busy || _pending != null;
    public bool CanEdit => !Locked && !_disposed && canManage();
    public bool HasOperation => _pending != null;
    public string Operation => _pending?.ToString("D") ?? "";
    public bool HasReview => _review != null;
    public bool ShowValue => Selected is { Kind: SiteChangeKind.Create }
        or { Kind: SiteChangeKind.Update, Field: not (SiteFieldKind.Root or SiteFieldKind.Certificate) };
    public bool ShowPort => Selected?.Kind == SiteChangeKind.Create || Selected?.PortRef != null;
    public bool ShowDirectory => Selected?.Kind == SiteChangeKind.Create || Selected?.Field == SiteFieldKind.Root;
    public string DirectoryLabel => Text(_directory == null ? "choose" : "chosen");

    private string Text(string key) => WebServerLocalization.Resolve(language, "webservers.native." + key);

    private void State(string key)
    {
        _state = key;
        Message = key == "" ? "" : Text(key);
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(Locked));
        OnPropertyChanged(nameof(HasOperation));
        OnPropertyChanged(nameof(Operation));
        OnPropertyChanged(nameof(HasReview));
        OnPropertyChanged(nameof(DirectoryLabel));
    }

    private void Invalidate()
    {
        _version++;
        _review = null;
        Summary = "";
        State(_pending == null ? "" : _state);
    }

    partial void OnSelectedChanged(NativeSiteOption? value)
    {
        _directory = null;
        Invalidate();
        OnPropertyChanged(nameof(ShowValue));
        OnPropertyChanged(nameof(ShowPort));
        OnPropertyChanged(nameof(ShowDirectory));
    }
    partial void OnValueChanged(string value) => Invalidate();
    partial void OnPortChanged(string value) => Invalidate();

    internal void Load(WebServerSiteObservation snapshot)
    {
        if (_disposed) return;
        _snapshot = snapshot;
        Selected = null;
        Invalidate();
        var options = new List<NativeSiteOption>();
        if (snapshot.Summary.Outcome == ObservationOutcome.Complete && snapshot.Revision != null && canManage())
        {
            if (snapshot.CreateTargetRef != null) options.Add(new(Text("create"), SiteChangeKind.Create, null, null, null));
            var number = 0;
            foreach (var item in snapshot.Items)
            {
                number++;
                bool Allowed(string action) => item.Actions.Any(a => a.Action == action && a.Availability == ActionAvailability.Allowed);
                var full = Allowed("preview") && !item.Actions.Any(a => a.Action is "previewName" or "previewPort" or "previewNamePort" or "previewCertificate");
                var label = $"#{number} {item.Names.FirstOrDefault()?.Value ?? Text("unnamed")}";
                void Fields(IEnumerable<WebServerSiteField> fields, SiteFieldKind kind)
                {
                    var index = 0;
                    foreach (var field in fields)
                    {
                        index++;
                        if (field.IsInherited || field.IsIncluded || field.Value == null && kind != SiteFieldKind.Root) continue;
                        if (kind == SiteFieldKind.ListenPort &&
                            (!full && item.Listeners.Count != 1 || !EditableListener(field.Value!, full))) continue;
                        options.Add(new($"{label} · {Text(kind.ToString())} {index} · {field.Value ?? Text("hidden")}",
                            SiteChangeKind.Update, item.SiteRef, kind, field.FieldRef));
                    }
                }
                if (full || Allowed("previewName")) Fields(item.Names, SiteFieldKind.ServerName);
                if (full || Allowed("previewPort")) Fields(item.Listeners, SiteFieldKind.ListenPort);
                if (Allowed("previewNamePort") && Allowed("previewName") && Allowed("previewPort")
                    && item.Names is [{ Value: not null, IsIncluded: false, IsInherited: false } name]
                    && item.Listeners is [{ Value: not null, IsIncluded: false, IsInherited: false } listener]
                    && EditableListener(listener.Value, false))
                    options.Add(new($"{label} · {Text("ServerName")} + {Text("ListenPort")} · {listener.Value}",
                        SiteChangeKind.Update, item.SiteRef, SiteFieldKind.ServerName, name.FieldRef, PortRef: listener.FieldRef));
                if (Allowed("previewCertificate") && item.ExplicitTls &&
                    item.Certificate is { Value: "primary" or "alternate", IsIncluded: false, IsInherited: false } cert)
                {
                    var destination = cert.Value == "primary" ? "alternate" : "primary";
                    options.Add(new($"{label} · {Text("Certificate")} · {Text(cert.Value)} → {Text(destination)}",
                        SiteChangeKind.Update, item.SiteRef, SiteFieldKind.Certificate, cert.FieldRef, destination));
                }
                if (!full) continue;
                Fields(item.Roots, SiteFieldKind.Root);
                Fields(item.Locations, SiteFieldKind.ProxyPass);
                options.Add(new($"{label} · {Text("Delete")}", SiteChangeKind.Delete, item.SiteRef, null, null));
            }
        }
        Options = options;
    }

    private static bool EditableListener(string value, bool full)
    {
        var separator = value.LastIndexOf(':');
        if (separator < 0 ? !full : !NativeNginxAddress.IsListenerHost(value[..separator])) return false;
        var digits = value[(separator + 1)..];
        return ushort.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port > 0 && (full || port >= 1024 && digits == port.ToString(CultureInfo.InvariantCulture));
    }

    private SiteChangeIntent? Intent()
    {
        if (Selected is not { } option || !Options.Contains(option) || _snapshot?.Revision is not { } revision) return null;
        int Parse(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        if (option.Kind == SiteChangeKind.Create)
            return new(option.Kind, revision, CreateTargetRef: _snapshot.CreateTargetRef,
                NewSite: new(Value, Parse(Port), _directory?.RootRef ?? ""));
        if (option.Kind == SiteChangeKind.Delete) return new(option.Kind, revision, option.SiteRef);
        if (option.PortRef != null)
            return new(option.Kind, revision, option.SiteRef, Changes:
                [new(option.FieldRef!, SiteFieldKind.ServerName, Name: Value),
                 new(option.PortRef, SiteFieldKind.ListenPort, Port: Parse(Port))]);
        var field = option.Field!.Value;
        return new(option.Kind, revision, option.SiteRef, Changes: [new(option.FieldRef!, field,
            Port: field == SiteFieldKind.ListenPort ? Parse(Value) : null,
            Name: field == SiteFieldKind.ServerName ? Value : null,
            RootRef: field == SiteFieldKind.Root ? _directory?.RootRef : null,
            Upstream: field == SiteFieldKind.ProxyPass ? Value : null, CertificateSlot: option.CertificateSlot)]);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (Busy || _disposed) return;
        if (!canManage()) { Dispose(); return; }
        using var current = new CancellationTokenSource();
        _active = current;
        Busy = true;
        State(_state);
        try { await action(current.Token); }
        catch (Exception) when (_disposed) { }
        catch (Exception) { State(_pending == null ? "failed" : "unknown"); }
        finally
        {
            _active = null;
            Busy = false;
            if (!canManage()) Dispose();
            State(_state);
        }
    }

    [RelayCommand]
    private Task ChooseAsync() => RunAsync(async ct =>
    {
        if (_pending != null || !ShowDirectory) return;
        Invalidate();
        var version = _version;
        _directory = null;
        var reference = await api.ChooseDirectoryAsync(instance,
            WebServerLocalization.Resolve(language, "webservers.site.dialog.choose_static_root"), ct);
        if (version == _version && !_disposed && canManage()) _directory = reference;
    });

    private bool MatchesField(SiteChangeIntent intent, SiteChangePreview preview)
    {
        if (!intent.IsStaticUpdate()) return true;
        var site = _snapshot?.Items.SingleOrDefault(row => row.SiteRef == intent.SiteRef);
        var changes = intent.Changes!;
        if (site == null || preview.Differences.Count != changes.Count) return false;
        for (var index = 0; index < changes.Count; index++)
            if (!MatchesChange(site, changes[index], preview.Differences[index])) return false;
        return true;
    }

    private static bool MatchesChange(WebServerSiteItem site, SiteFieldPatch change, SiteChangeDifference diff)
    {
        if (diff.Redacted || diff.Field != change.Kind.ToString()) return false;
        if (change.Kind == SiteFieldKind.Certificate)
            return site.Certificate is { } cert && cert.FieldRef == change.FieldRef && cert.Value == diff.Before &&
                diff.After == change.CertificateSlot && diff.After != diff.Before;
        var fields = change.Kind == SiteFieldKind.ListenPort ? site.Listeners : site.Names;
        var before = fields.SingleOrDefault(field => field.FieldRef == change.FieldRef)?.Value;
        if (before == null || before != diff.Before) return false;
        var after = change.Kind == SiteFieldKind.ServerName ? change.Name
            : before[..(before.LastIndexOf(':') + 1)] + change.Port!.Value.ToString(CultureInfo.InvariantCulture);
        return after == diff.After;
    }

    [RelayCommand]
    private Task PreviewAsync() => RunAsync(async ct =>
    {
        if (_pending != null) return;
        Invalidate();
        if (ShowDirectory && _directory?.ExpiresAtUtc <= clock.GetUtcNow())
        {
            _directory = null;
            State("expired");
            return;
        }
        if (Intent() is not { } intent || !intent.IsValid()) { State("invalid"); return; }
        var version = _version;
        try
        {
            var preview = await api.PreviewSiteChangeAsync(instance, intent, ct);
            if (_disposed || version != _version || !canManage()) return;
            if (preview.ExpectedRevision != intent.ExpectedRevision || preview.ExpiresAtUtc <= clock.GetUtcNow())
            { State("expired"); return; }
            if (!MatchesField(intent, preview)) { State("invalid"); return; }
            _review = (intent, preview);
            Render(preview);
        }
        catch (WebServerApiException error) when (error.StatusCode == HttpStatusCode.Conflict)
        {
            await RefreshAsync("Conflict", ct);
        }
    });

    private void Render(SiteChangePreview preview)
    {
        var lines = preview.Differences.Select(d => Text(d.Field) + "  " +
            (d.Field == "Certificate" ? $"{Text(d.Before!)} → {Text(d.After!)}" : d.Redacted ? Text("hidden") : $"{d.Before ?? "—"} → {d.After ?? "—"}"));
        Summary = $"{Text("lines")} {preview.FirstLine}–{preview.LastLine}\n" + string.Join("\n", lines)
            + $"\n{Text(preview.RequiresReload ? "reload" : "diskOnly")} · {Text("expires")} {preview.ExpiresAtUtc.LocalDateTime:T}";
    }

    [RelayCommand]
    private Task ConfirmAsync() => RunAsync(async ct =>
    {
        if (_pending != null || _review is not { } review) return;
        Invalidate();
        if (review.Preview.ExpiresAtUtc <= clock.GetUtcNow()) { State("expired"); return; }
        var request = new ApplySiteChangeRequest(Guid.NewGuid(), review.Preview.ReviewId, review.Intent);
        _pending = request.OperationId;
        State("InProgress");
        SiteChangeResult result;
        try
        {
            result = review.Intent.Kind == SiteChangeKind.Delete
                ? await api.DeleteSiteAsync(instance, review.Intent.SiteRef!, request, ct)
                : await api.ApplySiteChangeAsync(instance, request, ct);
        }
        catch (WebServerApiException error) when (error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest
            or HttpStatusCode.PreconditionRequired or HttpStatusCode.Forbidden)
        {
            _pending = null;
            await RefreshAsync(error.StatusCode == HttpStatusCode.Conflict ? "Conflict" : "Rejected", ct);
            return;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            await QueryCoreAsync(ct);
            return;
        }
        await AcceptAsync(result, ct);
    });

    [RelayCommand]
    private Task QueryAsync() => RunAsync(QueryCoreAsync);

    private async Task QueryCoreAsync(CancellationToken ct)
    {
        if (!_disposed && canManage() && _pending is { } id)
            await AcceptAsync(await api.GetSiteChangeAsync(id, ct), ct);
    }

    private async Task AcceptAsync(SiteChangeResult result, CancellationToken ct)
    {
        if (_disposed || !canManage()) return;
        if (result.OperationId != _pending) { State("unknown"); return; }
        var state = result.Outcome.ToString();
        if (result.Outcome == SiteChangeOutcome.InProgress) { State(state); return; }
        if (result.Outcome is not (SiteChangeOutcome.Unconfirmed or SiteChangeOutcome.RecoveryRequired)) _pending = null;
        if (result.Outcome is SiteChangeOutcome.Verified or SiteChangeOutcome.DiskVerified or SiteChangeOutcome.ReconciledCandidate) Value = Port = "";
        await RefreshAsync(state, ct);
    }

    private async Task RefreshAsync(string state, CancellationToken ct)
    {
        if (_disposed || !canManage()) return;
        Selected = null;
        Options = [];
        _snapshot = null;
        try
        {
            var latest = await api.ListSitesAsync(instance, ct);
            if (_disposed || !canManage()) return;
            Load(latest);
            observed(latest);
            State(state);
        }
        catch (Exception) when (!_disposed)
        {
            if (!canManage()) return;
            observed(null);
            State(state);
            Summary = Text("unavailable");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _active?.Cancel();
        _pending = null;
        _snapshot = null;
        Options = [];
        Selected = null;
        Value = Port = "";
        _directory = null;
        Invalidate();
    }
}
