using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.App.Tailscale.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.App.Tailscale;

public sealed record TailscaleHistoryItem(Guid Id, bool Login, string Title)
{
    public override string ToString() => $"{Title} · {Id:D}";
}

// One instance per authorized desktop scope. Recreate on connection or permission changes.
public sealed partial class TailscaleObservationViewModel(IServerTailscaleObservation client, TailscaleText text,
    HostSettingsConnection connection, ITailscaleOperationReferences operations, ITailscaleOperationReferences logins,
    Func<bool> current, Func<Uri, Task<bool>> openLocal,
    Func<TailscalePreferences, IReadOnlyList<TailscalePeerDto>, string?, Task<TailscalePreferences?>> edit)
    : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private TailscaleWorkspaceObservation? snapshot;
    internal Observation<TailscaleNodeItem>? CurrentStatus => snapshot?.Status;
    private TailscaleScopedPlan? plan;
    private string? message;
    private bool busy, retired;
    private TailscaleNodeItem? Node => snapshot?.Status.Items.SingleOrDefault();
    public Func<string, string> Labels => text.Labels;
    public string Host => retired ? "" : connection.ServiceId;
    public string Status => busy ? Labels("tailscale.loading") : message == null ? "" : Labels(message);
    public string State => snapshot == null ? "" : Labels("tailscale." + (Node?.State switch
    {
        TailscaleNodeState.NotInstalled => "state.not-installed",
        TailscaleNodeState.ServiceStopped => "observe.service_stopped",
        TailscaleNodeState.TimedOut => "state.timeout",
        TailscaleNodeState.Changed => "recovery.observation_changed",
        TailscaleNodeState.InvalidResponse => "state.invalid-response",
        TailscaleNodeState.Starting => "backend.Starting",
        TailscaleNodeState.NeedsLogin => "backend.NeedsLogin",
        TailscaleNodeState.NeedsMachineAuth => "backend.NeedsMachineAuth",
        TailscaleNodeState.Expired => "key_expired",
        TailscaleNodeState.Offline => "backend.Stopped",
        TailscaleNodeState.Connected => "backend.Running",
        TailscaleNodeState.Unsupported => "state.unsupported",
        _ when snapshot.Status.Summary.Outcome == ObservationOutcome.Unsupported => "state.unsupported",
        _ => "state.unavailable"
    }));
    public string Identity => Node is { IdentitiesRestricted: false } node
        ? string.Join(" · ", new[] { node.Self?.HostName, node.Network, node.Account?.LoginName, node.Version }
            .Where(s => !string.IsNullOrWhiteSpace(s))) : "";
    public string Devices => Node switch
    {
        { IdentitiesRestricted: true } => Labels("tailscale.peers_restricted"),
        { Self: not null } when snapshot!.Status.Summary.Sources.Any(s => s.SourceId == "tailscale.peers" &&
            s.Status != ObservationSourceStatus.Succeeded) => Labels("tailscale.observe.peers_incomplete"),
        { Peers.Count: > 0 } item => string.Join("\n", item.Peers.Select(p => $"{p.HostName} · {string.Join(", ", p.Addresses)}")),
        { Peers.Count: 0 } => Labels("tailscale.no_peers"),
        _ => ""
    };
    public IReadOnlyList<TailscaleHistoryItem> History { get; private set; } = [];
    [ObservableProperty] private TailscaleHistoryItem? selected;
    public TailscaleRecoveryViewModel? Recovery { get; private set; }
    public bool Reviewing => plan != null;
    public bool Idle => !retired && !busy;
    public bool CanLogin => Node?.State == TailscaleNodeState.NeedsLogin && Allowed("login");
    public bool CanConnect => Allowed("connect");
    public bool CanDisconnect => Allowed("disconnect");
    public bool CanLogout => Allowed("logout");
    public bool CanEdit => Allowed("preferences");
    public string ReviewTitle => plan == null ? "" : Labels(plan.Request.Action switch
    {
        "login" => "tailscale.login.title", "logout" => "tailscale.action.Logout",
        "connect" => "tailscale.action.Connect", "disconnect" => "tailscale.action.Disconnect",
        _ => "tailscale.action.ConfigurePreferences"
    }) + " · " + plan.Request.OperationId.ToString("D");
    public string Risk => Labels(plan?.Request.Action switch
    {
        "login" => "tailscale.observe.login_risk", "logout" => "tailscale.logout_risk", _ => "tailscale.network_risk"
    });
    public string Changes => plan is { PreviousPreferences: { } before, Request.Preferences: { } after }
        ? TailscaleConfirmationText.DescribePreferences(before, after, Labels) : "";

    private bool Allowed(string action) => Idle && plan == null && Recovery == null &&
        snapshot?.Control is { ScopeRef: not null, Revision: not null } control && Node?.ScopeRef == control.ScopeRef &&
        Node.State == control.State && control.Actions.Any(a => a.Action == action && a.Availability == ActionAvailability.RequiresConfirmation);

    private void Clear()
    {
        snapshot = null;
        plan = null;
        Recovery?.Dispose();
        Recovery = null;
        message = null;
    }

    public void Tick()
    {
        if (retired) return;
        if (connection.SessionId == Guid.Empty || connection.UserId == Guid.Empty || string.IsNullOrWhiteSpace(Host) || !current()) { Dispose(); return; }
        if (plan?.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            Clear();
            message = "tailscale.plan_expired";
            Notify();
        }
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        Tick();
        if (!Idle) return;
        busy = true;
        message = null;
        Notify();
        try { await work(lifetime.Token); }
        catch (Exception)
        {
            Clear();
            if (!retired) message = "tailscale.control_unavailable";
        }
        finally
        {
            busy = false;
            Tick();
            Notify();
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => ObserveAsync(false);
    [RelayCommand]
    private Task AuthorizeAsync() => ObserveAsync(true);

    private Task ObserveAsync(bool authorize) => RunAsync(async ct =>
    {
        Clear();
        Selected = null;
        History = [];
        Notify();
        if (authorize && !await client.RequestAccessAsync(ct))
        {
            if (!retired) message = "tailscale.authorization_required";
            return;
        }
        if (retired || !current()) return;
        IReadOnlyList<Guid> ReadReferences(ITailscaleOperationReferences store)
        {
            try { return store.Read(connection).ToArray(); }
            catch { message = "tailscale.operation.not_found"; return []; }
        }
        History = ReadReferences(operations).Select(id => new TailscaleHistoryItem(id, false, Labels("tailscale.control")))
            .Concat(ReadReferences(logins).Select(id => new TailscaleHistoryItem(id, true, Labels("tailscale.login.title"))))
            .Where(item => item.Id != Guid.Empty).ToArray();
        var result = await client.ObserveAsync(ct);
        if (retired || !current()) return;
        snapshot = result;
        if (result.Control?.Actions.All(a => a.Availability == ActionAvailability.Denied) == true)
            message = result.Control.Actions.Any(a => a.ReasonCode == "recovery_unverified")
                ? "tailscale.observe.recovery_required" : "tailscale.control_unavailable";
    });

    [RelayCommand]
    private Task PrepareAsync(string action)
    {
        if (!Allowed(action) || action == "login" && !CanLogin || snapshot == null) return Task.CompletedTask;
        var observed = snapshot;
        return RunAsync(async ct =>
        {
            TailscalePreferences? desired = null;
            if (action == "preferences")
            {
                if (observed.Control?.Preferences is not { } before) return;
                desired = await edit(before, Node?.Peers ?? [], observed.Control.Platform);
                if (desired == null || desired == before || retired || !current()) return;
            }
            var result = await client.PrepareAsync(observed, Guid.NewGuid(), action, desired, ct);
            if (!retired && current()) plan = result;
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!Idle) return;
        plan = null;
        Notify();
    }

    [RelayCommand]
    private Task ConfirmAsync() => RunAsync(async ct =>
    {
        if (plan is not { } confirmed) return;
        var id = confirmed.Request.OperationId;
        var login = confirmed.Request.Action == "login";
        Clear();
        Notify();
        try { (login ? logins : operations).Remember(connection, id); }
        catch { message = "tailscale.operation_reference_failed"; return; }
        if (retired || !current()) return;
        if (confirmed.ExpiresAt <= DateTimeOffset.UtcNow) { message = "tailscale.plan_expired"; return; }
        var item = new TailscaleHistoryItem(id, login, Labels(login ? "tailscale.login.title" : "tailscale.control"));
        History = [item, .. History];
        Selected = item;
        try
        {
            if (login) await client.ExecuteLoginAsync(new(confirmed, true), ct);
            else await client.ExecuteAsync(new(confirmed, true), ct);
        }
        catch
        {
            if (!retired) message = "tailscale.awaiting_receipt";
        }
        if (!retired && current()) await ShowReceiptAsync(item);
    });

    [RelayCommand]
    private Task ReopenAsync() => RunAsync(async _ =>
    {
        if (Selected is not { } item || !History.Contains(item)) return;
        Clear();
        await ShowReceiptAsync(item);
    });

    private async Task ShowReceiptAsync(TailscaleHistoryItem item)
    {
        Recovery = new(client, text, Host, item.Id, item.Login, current, openLocal);
        await Recovery.ReadCommand.ExecuteAsync(null);
        if (Recovery?.Outcome.Length > 0) message = null;
    }

    partial void OnSelectedChanged(TailscaleHistoryItem? value)
    {
        if (busy || Recovery == null && plan == null) return;
        plan = null;
        Recovery?.Dispose();
        Recovery = null;
        Notify();
    }

    private void Notify() => OnPropertyChanged(string.Empty);

    public void Dispose()
    {
        if (retired) return;
        retired = true;
        busy = false;
        Clear();
        History = [];
        Selected = null;
        lifetime.Cancel();
        lifetime.Dispose();
        Notify();
    }
}
