using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.Tailscale;
using RelaxKonOS.App.Tailscale.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;

public class ScopedWorkspaceChecks : DispatchProxy
{
    private sealed class References : ITailscaleOperationReferences
    {
        internal bool fail;
        internal readonly List<Guid> ids = [];
        public IReadOnlyList<Guid> Read(HostSettingsConnection connection) => fail ? throw new IOException() : ids;
        public void Remember(HostSettingsConnection connection, Guid operationId)
        {
            if (fail) throw new IOException();
            ids.Add(operationId);
        }
    }

    private readonly References loginHistory = new(), controlHistory = new();
    private bool login, granted, partial, lost, failRead;
    private int submitted, claims, grants;
    private static readonly string Scope = new('A', 64), Revision = new('B', 64);
    private readonly TailscalePreferences prefs = new(true, false, false, null, false, false, false, false);
    private TailscaleNodeState State => login ? TailscaleNodeState.NeedsLogin : TailscaleNodeState.Connected;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IServerTailscaleObservation.RequestAccessAsync):
                grants++;
                return Task.FromResult(granted = true);
            case nameof(IServerTailscaleObservation.ObserveAsync):
                if (failRead) throw new IOException("private-node");
                var item = new TailscaleNodeItem(State, TailscaleServiceState.Running, !granted, granted ? Scope : null, "1.0",
                    login || !granted ? null : new("node", "private-node", "host.test", [], true, false),
                    login || !granted ? null : "network", null, login || !granted ? null : []);
                var summary = ObservationSummary.Create(DateTimeOffset.UtcNow,
                    [new("tailscale.service", ObservationSourceStatus.Succeeded, []),
                    partial ? new("tailscale.peers", ObservationSourceStatus.Failed, [new("tailscale.peers","peer_coverage_unknown",true)])
                        : new("tailscale.peers", ObservationSourceStatus.Succeeded, [])]);
                var actions = new[] { "login", "connect", "disconnect", "logout", "preferences" }.Select(a =>
                    (login ? a == "login" : a is "disconnect" or "logout" || !partial && a == "preferences")
                        ? new ActionDecision(a, ActionAvailability.RequiresConfirmation, "review_required")
                        : new ActionDecision(a, ActionAvailability.Denied, "blocked")).ToArray();
                return Task.FromResult(new TailscaleWorkspaceObservation(new(summary, [item]),
                    granted ? new(Scope, Revision, State, login ? null : "linux", login ? null : prefs, actions) : null));
            case nameof(IServerTailscaleObservation.PrepareAsync):
                var action = (string)args![2]!;
                return Task.FromResult(new TailscaleScopedPlan(new((Guid)args[1]!, Scope, Revision, action,
                    (TailscalePreferences?)args[3]), State, action == "preferences" ? prefs : null,
                    DateTimeOffset.UtcNow.AddMinutes(1), new('F', 64)));
            case nameof(IServerTailscaleObservation.ExecuteAsync) when !login:
            case nameof(IServerTailscaleObservation.ExecuteLoginAsync) when login:
                var execution = (TailscaleScopedExecution)args![0]!;
                if (!execution.Confirmed || !(login ? loginHistory : controlHistory).ids.Contains(execution.Plan.Request.OperationId))
                    throw new InvalidOperationException();
                submitted++;
                if (lost) throw new HttpRequestException();
                return Task.FromResult(new TailscaleScopedLoginReceipt(execution.Plan.Request.OperationId, TailscaleLoginState.Issued, false));
            case nameof(IServerTailscaleObservation.GetReceiptAsync) when controlHistory.ids.Contains((Guid)args![0]!):
                return Task.FromResult(new TailscaleScopedReceipt((Guid)args![0]!, TailscaleAction.Disconnect, TailscaleOperationState.Unknown, false));
            case nameof(IServerTailscaleObservation.GetLoginReceiptAsync) when loginHistory.ids.Contains((Guid)args![0]!):
                return Task.FromResult(new TailscaleScopedLoginReceipt((Guid)args![0]!, TailscaleLoginState.Issued, false));
            case nameof(IServerTailscaleObservation.ReadLoginChallengeAsync):
                claims++;
                return Task.FromResult(new TailscaleLoginChallengeResponse((Guid)args![0]!,
                    "https://login.tailscale.com/a/testChallenge123", DateTimeOffset.UtcNow.AddMinutes(1)));
            default: throw new InvalidOperationException();
        }
    }

    internal static async Task RunAsync(TailscaleText text, Action<bool, string> check)
    {
        var client = Create<IServerTailscaleObservation, ScopedWorkspaceChecks>();
        var host = (ScopedWorkspaceChecks)(object)client;
        var current = true;
        var opened = 0;
        using var model = new TailscaleObservationViewModel(client, text, new("fixture", Guid.NewGuid(), Guid.NewGuid()),
            host.controlHistory, host.loginHistory, () => current, _ => { opened++; return Task.FromResult(true); },
            (prefs, _, platform) => Task.FromResult<TailscalePreferences?>(platform == "linux" ? prefs with { AcceptDns = false } : null));
        var panel = new TailscaleObservationView { DataContext = model };
        var window = new Window { Content = panel, Width = 580, Height = 740 };
        window.Show();
        void Layout() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
        await model.RefreshCommand.ExecuteAsync(null);
        check(host.grants == 0 && model.Identity == "" && !model.CanDisconnect, "Read without elevation");
        host.partial = host.controlHistory.fail = true;
        await model.AuthorizeCommand.ExecuteAsync(null);
        check(host.grants == 1 && model.Identity.Contains("private-node") && model.CanDisconnect && !model.CanEdit &&
            model.Devices == text.Labels("tailscale.observe.peers_incomplete"), "History failure or peer gap hid node");
        await model.PrepareCommand.ExecuteAsync("disconnect");
        await model.ConfirmCommand.ExecuteAsync(null);
        check(host.submitted == 0 && model.Status == text.Labels("tailscale.operation_reference_failed"), "Missing durable reference");
        host.partial = host.controlHistory.fail = false;
        await model.RefreshCommand.ExecuteAsync(null);
        await model.PrepareCommand.ExecuteAsync("preferences");
        check(model.Changes.Contains("→") && !model.CanLogin, "Preferences review missing");
        model.CancelCommand.Execute(null);
        await model.PrepareCommand.ExecuteAsync("disconnect");
        host.lost = true;
        await model.ConfirmCommand.ExecuteAsync(null);
        Layout();
        check(model.Recovery?.Outcome == text.Labels("tailscale.operation_state.Unknown") && host.submitted == 1 &&
            host.controlHistory.ids.Count == 1 && host.loginHistory.ids.Count == 0, "Unknown control receipt recovery");
        host.login = true;
        host.lost = false;
        await model.RefreshCommand.ExecuteAsync(null);
        Layout();
        var login = panel.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter as string == "login");
        check(login.IsEffectivelyVisible && !model.CanDisconnect && model.Recovery == null, "Trusted login action missing");
        await model.PrepareCommand.ExecuteAsync("login");
        check(model.Reviewing && host.submitted == 1 && !model.CanLogin, "Login occurred before confirmation");
        await model.ConfirmCommand.ExecuteAsync(null);
        Layout();
        var recovery = panel.GetVisualDescendants().OfType<TailscaleRecoveryView>().Single();
        check(recovery.DataContext == model.Recovery && model.Recovery?.CanOpen == true &&
            host.loginHistory.ids.Count == 1 && host.claims == 0, "Login receipt was not isolated");
        await model.Recovery!.OpenCommand.ExecuteAsync(null);
        check(host.claims == 1 && opened == 1, "Explicit handoff failed");
        var previous = model.Recovery;
        model.Selected = model.History.Single(i => !i.Login);
        check(model.Recovery == null && previous.Target == "", "History switch did not retire the previous receipt");
        await model.ReopenCommand.ExecuteAsync(null);
        check(model.Recovery?.Outcome == text.Labels("tailscale.operation_state.Unknown") && host.submitted == 2,
            "Historical receipt lookup followed current node state instead of its own domain");
        host.failRead = true;
        await model.RefreshCommand.ExecuteAsync(null);
        check(model.State == "" && !model.CanLogin && model.History.Count == 2, "Observation failure lost recovery or enabled login");
        host.failRead = false;
        await model.RefreshCommand.ExecuteAsync(null);
        await model.PrepareCommand.ExecuteAsync("login");
        current = false;
        await model.ConfirmCommand.ExecuteAsync(null);
        check(!model.Reviewing && host.submitted == 2 && host.loginHistory.ids.Count == 1,
            "Changed scope retained or submitted a pending review");
        model.Tick();
        check(model.History.Count == 0 && model.Host == "" && !model.Idle, "Scope loss retained workspace state");
        window.Close();
    }
}
