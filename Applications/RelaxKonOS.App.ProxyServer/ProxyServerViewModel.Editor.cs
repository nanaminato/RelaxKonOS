namespace RelaxKonOS.App.ProxyServer;

public partial class ProxyServerViewModel
{
    private string? _editorName;
    private EditorBaseline? _baseline;

    private sealed record EditorBaseline(Func<bool> Changed, Action Restore);

    private readonly Dictionary<(string, Guid?), (EditorBaseline Original, EditorBaseline Draft)> _drafts = [];
    private (string, Guid?) EditorKey => (_editorName ?? "", _editorName switch
    {
        "InboundEditor" => SelectedInbound?.Id,
        "PrincipalEditor" => SelectedPrincipal?.Id,
        "CredentialEditor" => SelectedCredential?.Id,
        _ => null
    });

    public bool HasEditorConflict => _drafts.ContainsKey(EditorKey);
    public bool HasEditorChanges => _baseline?.Changed() == true || HasEditorConflict;

    public void BeginEditor(string name)
    {
        _editorName = name;
        _baseline = CaptureEditor();
        if (_drafts.TryGetValue(EditorKey, out var saved) && !saved.Original.Changed())
        {
            _drafts.Remove(EditorKey);
            saved.Draft.Restore();
        }
        UpdateDraftState();
    }

    public void EndEditor()
    {
        if (!_invalidated && _baseline is { } baseline && baseline.Changed() && !_drafts.ContainsKey(EditorKey))
        {
            _drafts[EditorKey] = (baseline, CaptureEditor()!);
            // A closed editor must not leak unsaved fields into other requests.
            baseline.Restore();
        }
        _editorName = null;
        _baseline = null;
        UpdateDraftState();
    }

    private void UpdateDraftState()
    {
        HasUnsavedChanges = _drafts.Count > 0 || _baseline?.Changed() == true;
        OnPropertyChanged(nameof(HasEditorConflict));
        OnPropertyChanged(nameof(HasEditorChanges));
        OnPropertyChanged(nameof(CanEdit));
    }

    private void AcceptEditorChanges()
    {
        _baseline = CaptureEditor();
        UpdateDraftState();
    }

    private EditorBaseline? CaptureEditor() =>
        _editorName switch
        {
            "PrincipalEditor" => Capture(() => (PrincipalName, PrincipalUserId),
                value => (PrincipalName, PrincipalUserId) = value),
            "BaseUrlEditor" => Capture(() => SubscriptionBaseUrl, value => SubscriptionBaseUrl = value),
            "InboundEditor" => Capture(() => (ProtocolIndex, InboundName, ListenAddress, ListenPort, PublicHost,
                    PublicPort, ServerName, CertificateId, HandshakeHost, HandshakePort, WebSocketPath, InboundEnabled),
                value => (ProtocolIndex, InboundName, ListenAddress, ListenPort, PublicHost,
                    PublicPort, ServerName, CertificateId, HandshakeHost, HandshakePort, WebSocketPath, InboundEnabled) = value),
            "CredentialEditor" => CaptureCredential(),
            _ => null
        };

    private static EditorBaseline Capture<T>(Func<T> read, Action<T> write)
    {
        var initial = read();
        return new(() => !EqualityComparer<T>.Default.Equals(initial, read()), () => write(initial));
    }

    private EditorBaseline CaptureCredential()
    {
        var fields = Capture(() => (CredentialOwner, CredentialName, CredentialExpiresAt, CredentialEnabled),
            value => (CredentialOwner, CredentialName, CredentialExpiresAt, CredentialEnabled) = value);
        var selected = CredentialGrants.Where(g => g.IsSelected).Select(g => g.Inbound.Id).ToHashSet();
        var available = CredentialGrants.Select(g => g.Inbound.Id).ToHashSet();
        var owners = Principals.Select(p => p.Id).ToHashSet();
        return new(() => fields.Changed() || !available.SetEquals(CredentialGrants.Select(g => g.Inbound.Id))
            || !owners.SetEquals(Principals.Select(p => p.Id))
            || CredentialGrants.Any(g => g.IsSelected != selected.Contains(g.Inbound.Id)),
            () =>
            {
                fields.Restore();
                foreach (var grant in CredentialGrants) grant.IsSelected = selected.Contains(grant.Inbound.Id);
            });
    }

    public async Task<bool> DiscardEditorAsync(Func<Task<bool>> confirm)
    {
        if (IsBusy) return false;
        var baseline = _baseline;
        if (baseline is null) return true;
        if (HasEditorChanges)
        {
            if (!await confirm() || IsBusy || !ReferenceEquals(baseline, _baseline)) return false;
            _drafts.Remove(EditorKey);
            baseline.Restore();
        }
        UpdateDraftState();
        return true;
    }
}
