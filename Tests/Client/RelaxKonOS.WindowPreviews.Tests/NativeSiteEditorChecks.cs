using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.WebServers;
using RelaxKonOS.App.WebServers.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;

internal sealed class NativeSiteEditorChecks : INativeWebSites
{
    public Task<Observation<WebServerInstanceItem>> ListInstancesAsync(CancellationToken ct) => throw new NotSupportedException();
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();
    private readonly string _revision = new('1', 64);
    private SiteChangeIntent? _draft;
    private ApplySiteChangeRequest? _submitted;
    private int _dispatches, _queries, _loads;
    private bool _loseResponse, _offline, _swapDiff;
    private string _listener = "127.0.0.1:18084";
    private SiteChangeOutcome? _reconciled;
    private TaskCompletionSource<SiteChangePreview>? _delayed;

    public Task<WebServerSiteObservation> ListSitesAsync(string instanceRef, CancellationToken ct)
    {
        _loads++;
        if (_offline) throw new IOException("secret");
        var snapshot = Snapshot();
        if (instanceRef == "certificate-only")
            snapshot = snapshot with { CreateTargetRef = null, Items = [snapshot.Items.Single() with
                { ExplicitTls = true, Certificate = new("nf_" + new string('f', 64), "primary", false, false),
                    Actions = [new("previewCertificate", ActionAvailability.Allowed, null)] }] };
        if (instanceRef == "rename-only")
            snapshot = snapshot with { CreateTargetRef = null, Items = [snapshot.Items.Single() with
                { Actions = [new("previewName", ActionAvailability.Allowed, null)] }] };
        if (instanceRef == "joint")
            snapshot = snapshot with { CreateTargetRef = null, Items = [snapshot.Items.Single() with
                { Listeners = [new("nf_" + new string('b', 64), _listener, false, false)],
                  Actions = [new("previewName", ActionAvailability.Allowed, null), new("previewPort", ActionAvailability.Allowed, null),
                      new("previewNamePort", ActionAvailability.Allowed, null)] }] };
        if (instanceRef is "port-only" or "tls-port-only")
            snapshot = snapshot with { CreateTargetRef = null, Items = [snapshot.Items.Single() with
                { ExplicitTls = instanceRef == "tls-port-only",
                    Listeners = [new("nf_" + new string('b', 64), _listener, false, false)],
                    Actions = [new("previewPort", ActionAvailability.Allowed, null)] }] };
        return Task.FromResult(snapshot);
    }

    private WebServerSiteObservation Snapshot() =>
        new(ObservationSummary.Create(_clock.Now,
            [new("nginx.config", ObservationSourceStatus.Succeeded, [])]),
            [new("ns_" + new string('a', 64), _revision,
                [new("nf_" + new string('b', 64), "8080", false, false)],
                [new("nf_" + new string('c', 64), "demo.example", false, false)],
                [new("nf_" + new string('d', 64), null, false, true)], [], false,
                [new("preview", ActionAvailability.Allowed, null)])], _revision, "nc_" + new string('e', 64));

    private static readonly string RootReference = "nd_" + new string('e', 64);
    public Task<SiteDirectoryReference?> ChooseDirectoryAsync(string instanceRef, string title, CancellationToken ct) =>
        Task.FromResult<SiteDirectoryReference?>(new(RootReference, _clock.Now.AddMinutes(10)));

    private SiteChangePreview Preview() => new("nr_" + new string('a', 80), _clock.Now.AddMinutes(5),
        _revision, 3, 5, [new("ServerName", "demo.example", "new.example", false)], true);

    public Task<SiteChangePreview> PreviewSiteChangeAsync(string instanceRef, SiteChangeIntent intent, CancellationToken ct)
    {
        _draft = intent;
        if (intent.Changes is [{ Kind: SiteFieldKind.ServerName }, { Kind: SiteFieldKind.ListenPort }])
        {
            var name = new SiteChangeDifference("ServerName", "demo.example", "new.example", false);
            var portDiff = new SiteChangeDifference("ListenPort", _listener, _listener.Replace(":18084", ":18085"), false);
            return Task.FromResult(Preview() with { Differences = _swapDiff ? [portDiff, name] : [name, portDiff] });
        }
        if (intent.Changes is [{ Kind: SiteFieldKind.Certificate, CertificateSlot: "alternate" }])
            return Task.FromResult(Preview() with { Differences = [new("Certificate", "primary", "alternate", false)] });
        if (intent.Changes is [{ Kind: SiteFieldKind.ListenPort, Port: 18085 or 18087 } port])
            return Task.FromResult(Preview() with
                { Differences = [new("ListenPort", _listener, port.Port == 18087 ? "127.0.0.1:18087" : _listener.Replace(":18084", ":18085"), false)] });
        return _delayed?.Task ?? Task.FromResult(Preview());
    }

    public Task<SiteChangeResult> ApplySiteChangeAsync(string instanceRef, ApplySiteChangeRequest request, CancellationToken ct)
    {
        _dispatches++;
        _submitted = request;
        if (_loseResponse) throw new IOException("secret");
        return Task.FromResult(new SiteChangeResult(request.OperationId, SiteChangeOutcome.Conflict, "Conflict", false,
            null, null, null, true));
    }

    public Task<SiteChangeResult> DeleteSiteAsync(string instanceRef, string siteRef, ApplySiteChangeRequest request,
        CancellationToken ct)
    {
        if (request.Intent.SiteRef != siteRef || request.Intent.Kind != SiteChangeKind.Delete) throw new Exception("Wrong target.");
        _dispatches++;
        _submitted = request;
        return Task.FromResult(new SiteChangeResult(request.OperationId, SiteChangeOutcome.RecoveryRequired, "Restoring",
            true, false, null, null, true));
    }

    public Task<SiteChangeResult> GetSiteChangeAsync(Guid id, CancellationToken ct)
    {
        _queries++;
        if (_submitted?.OperationId != id) throw new Exception("Wrong operation.");
        if (_queries == 1) throw new IOException("secret");
        if (_reconciled is { } state)
            return Task.FromResult(new SiteChangeResult(id, state, state.ToString(), null, true, null, true, true));
        return Task.FromResult(new SiteChangeResult(id, SiteChangeOutcome.Verified, "Verified", true, true, true, true, true));
    }

    internal void Run()
    {
        static void Assert(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException(reason);
        }
        var allowed = true;
        var language = CurrentNginxChecks.Language;
        foreach (var outcome in new[] { SiteChangeOutcome.ReconciledCandidate, SiteChangeOutcome.ReconciledOriginal })
        {
            var recovery = new NativeSiteEditorChecks { _loseResponse = true, _reconciled = outcome };
            using var source = new NativeSitesViewModel(language, () => true, () => allowed, recovery, _clock);
            source.SelectAsync("rename-only").GetAwaiter().GetResult();
            var draft = source.Editor!;
            draft.Selected = draft.Options.Single();
            draft.Value = "new.example";
            draft.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            draft.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(draft.HasOperation && draft.Locked, "Interrupted operation lost its query reference.");
            draft.QueryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(!draft.HasOperation && !draft.Locked && draft.Selected == null && recovery._dispatches == 1
                && draft.Message == WebServerLocalization.Resolve(language, "webservers.native." + outcome)
                && draft.Value == (outcome == SiteChangeOutcome.ReconciledCandidate ? "" : "new.example"),
                "Current state was reported as an earlier successful dispatch or the draft was lost.");
        }
        var restricted = new NativeSiteEditorChecks();
        using (var certificates = new NativeSitesViewModel(language, () => true, () => allowed, restricted, _clock))
        {
            certificates.SelectAsync("certificate-only").GetAwaiter().GetResult();
            var tls = certificates.Editor!;
            tls.Selected = tls.Options.Single();
            tls.Value = "must-not-forward.key";
            tls.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(!tls.ShowDirectory && !tls.ShowValue && tls.HasReview && !tls.Summary.Contains(".key") &&
                restricted._draft?.Changes is [{ Kind: SiteFieldKind.Certificate, CertificateSlot: "alternate", Name: null,
                    Port: null, Upstream: null, RootRef: null } change] && change.FieldRef == "nf_" + new string('f', 64),
                "Certificate review exposed file input or submitted an unrelated value.");
        }
        foreach (var address in new[] { "127.0.0.1:18084", "[::1]:18084", "10.90.0.2:18084", "172.16.0.7:18084", "192.168.1.2:18084", "[fd87:3::1]:18084" })
        {
            var joint = new NativeSiteEditorChecks { _listener = address, _swapDiff = true };
            using var combined = new NativeSitesViewModel(language, () => true, () => allowed, joint, _clock);
            combined.SelectAsync("joint").GetAwaiter().GetResult();
            var draft = combined.Editor!;
            draft.Selected = draft.Options.Single(o => o.PortRef != null);
            Assert(draft.ShowValue && draft.ShowPort && !draft.ShowDirectory, "Expected only the domain and port inputs.");
            draft.Value = "new.example";
            draft.Port = "18085";
            draft.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(!draft.HasReview, "Reordered joint differences accepted.");
            joint._swapDiff = false;
            draft.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(draft.HasReview && draft.Summary.Contains("new.example") && draft.Summary.Contains(address.Replace("18084","18085")),
                "Joint review omitted a change.");
            draft.Port = "18086";
            draft.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(joint._dispatches == 0, "Edited port reused a joint review.");
            draft.Port = "18085";
            draft.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            draft.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(joint._dispatches == 1 && joint._submitted?.Intent.Changes is
                [{ Kind: SiteFieldKind.ServerName, Name: "new.example" }, { Kind: SiteFieldKind.ListenPort, Port: 18085 }],
                "Joint site edits must share one request.");
        }
        Console.WriteLine("PASS desktop IPv4 and IPv6 joint site review, reordered differences and stale draft refused.");
        foreach (var invalid in new[] { "18084", "10.1:18084", "10.08.0.1:18084", "172.32.0.1:18084", "203.0.113.1:18084", "[::]:18084",
            "[fd87:3::1%0]:18084", "[fd87:03::1]:18084", "[fc00::1]:18084", "fd87:3::1:18084", "[::1]:18084:18084", "[::1]:08084", "127.0.0.1:80" })
        {
            restricted._listener = invalid;
            using var blocked = new NativeSitesViewModel(language, () => true, () => allowed, restricted, _clock);
            blocked.SelectAsync("port-only").GetAwaiter().GetResult();
            Assert(blocked.Rows.Count == 1 && blocked.Editor == null, "Invalid restricted listener exposed port editing.");
        }
        foreach (var listener in new[] { "127.0.0.1:18084", "[::1]:18084", "10.90.0.2:18084", "172.16.0.7:18084", "192.168.1.2:18084", "[fd87:3::1]:18084" })
        foreach (var instance in new[] { "port-only", "tls-port-only" })
        using (var ports = new NativeSitesViewModel(language, () => true, () => allowed, restricted, _clock))
        {
            restricted._listener = listener;
            ports.SelectAsync(instance).GetAwaiter().GetResult();
            Assert(ports.Rows.Single().ExplicitTls == (instance == "tls-port-only"), "TLS indicator lost.");
            var portEditor = ports.Editor!;
            Assert(portEditor.Options is [{ Field: SiteFieldKind.ListenPort }], "Port scope exposed other controls.");
            portEditor.Selected = portEditor.Options.Single();
            portEditor.Value = "18086";
            portEditor.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(!portEditor.HasReview, "Unrelated name difference accepted for a port change.");
            if (!listener.StartsWith("127.0.0.1:", StringComparison.Ordinal))
            {
                portEditor.Value = "18087";
                portEditor.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert(!portEditor.HasReview, "Port review accepted a substituted address.");
            }
            portEditor.Value = "18085";
            portEditor.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(portEditor.HasReview && portEditor.Summary.Contains(listener.Replace(":18084", ":18085")) && restricted._draft?.Changes is [{ Kind: SiteFieldKind.ListenPort, Port: 18085, Name: null } patch]
                && patch.FieldRef == "nf_" + new string('b', 64), "Port preview lost its exact listener reference.");
        }
        Console.WriteLine("PASS restricted loopback and private IPv4 port previews, address substitution and malformed listener rejection.");
        using var model = new NativeSitesViewModel(language, () => true, () => allowed, this, _clock);
        model.SelectAsync("rename-only").GetAwaiter().GetResult();
        Assert(model.Editor!.Options is [{ Field: SiteFieldKind.ServerName }], "A rename grant exposed unrelated writes.");
        model.SelectAsync("instance").GetAwaiter().GetResult();
        var editor = model.Editor!;
        var view = new NativeSitesView { DataContext = model };
        var window = new Window { Width = 420, Height = 580, Content = view };
        window.Show();
        try
        {
            Assert(editor.Options.Count == 4 && !editor.Options.Any(o => o.Field == SiteFieldKind.Root),
                "Inherited fields cannot be edited.");
            editor.Selected = editor.Options.Single(o => o.Kind == SiteChangeKind.Create);
            editor.Value = "new.example";
            editor.Port = "8090";
            editor.ChooseCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            void Review() => editor.PreviewCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            void Confirm() => editor.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Review();
            Dispatcher.UIThread.RunJobs();
            Assert(_draft?.NewSite is { Port: 8090 } && _draft.NewSite.RootRef == RootReference && editor.HasReview
                && editor.Summary.Contains("new.example") && !editor.Summary.Contains(RootReference)
                && view.GetVisualDescendants().OfType<Button>().Any(b => b.Command == editor.ConfirmCommand && b.IsVisible),
                "A creation review needs a visible confirmation and a private directory grant.");
            editor.Port = "8091";
            Confirm();
            Assert(!editor.HasReview && _dispatches == 0, "Changed drafts invalidate the review.");
            Review();
            _clock.Now = _clock.Now.AddMinutes(5);
            Confirm();
            Assert(!editor.HasReview && _dispatches == 0, "Expired review dispatched.");
            editor.Selected = editor.Options.Single(o => o.Field == SiteFieldKind.ServerName);
            editor.Value = "new.example";
            Review();
            Confirm();
            Assert(_dispatches == 1 && _loads == 3 && editor.Value == "new.example"
                && editor.Selected == null && !editor.HasReview && _submitted?.Intent == _draft,
                "Conflict must retain the draft and require explicit reselection.");
            editor.Selected = editor.Options.Single(o => o.Field == SiteFieldKind.ServerName);
            _loseResponse = true;
            Review();
            Confirm();
            Confirm();
            model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(model.Editor == editor && editor.Locked && editor.HasOperation && _queries == 1 && _dispatches == 2
                && !editor.Message.Contains("secret"), "A lost result must not lead to another submit.");
            var unresolved = editor.Operation;
            model.SelectAsync("other").GetAwaiter().GetResult();
            Assert(model.Editor is { HasOperation: false }, "A different instance inherited the operation.");
            model.SelectAsync("instance").GetAwaiter().GetResult();
            editor = model.Editor!;
            Assert(editor.Locked && editor.Operation == unresolved, "Selecting the instance again lost the pending operation.");
            editor.QueryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert(!editor.Locked && _loads == 6 && editor.Value == "" && _queries == 2, "Verified outcome must refresh.");
            editor.Selected = editor.Options.Single(o => o.Kind == SiteChangeKind.Delete);
            Review();
            _offline = true;
            Confirm();
            Assert(editor.Locked && editor.HasOperation && editor.Options.Count == 0 && _dispatches == 3
                && model.Message.Contains(WebServerLocalization.Resolve(language, "webservers.native.stale"))
                && !editor.Summary.Contains("secret"), "Recovery is blocked even when re-observation fails.");
            _offline = false;
            model.Clear();
            model.SelectAsync("another").GetAwaiter().GetResult();
            editor = model.Editor!;
            editor.Selected = editor.Options.Single(o => o.Kind == SiteChangeKind.Delete);
            _delayed = new();
            var task = editor.PreviewCommand.ExecuteAsync(null);
            allowed = false;
            model.RefreshLanguage();
            _delayed.SetResult(Preview());
            Dispatcher.UIThread.RunJobs();
            task.GetAwaiter().GetResult();
            Assert(model.Editor == null && editor.Options.Count == 0 && !editor.HasReview && !editor.HasOperation,
                "A late preview cannot recreate revoked state.");
        }
        finally { window.Close(); }
    }
}
