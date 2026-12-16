using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.Tailscale;
using RelaxKonOS.App.Tailscale.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Tailscale;

public class ScopedRecoveryChecks : DispatchProxy
{
    private readonly Guid id = Guid.NewGuid();
    private bool closed, login, drop, blocked;
    private int closes, claims;
    private const string Link = "https://login.tailscale.com/a/testChallenge123";
    private TaskCompletionSource<TailscaleLoginChallengeResponse>? challenge;
    private TaskCompletionSource<TailscaleScopedRecovery>? pending;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IServerTailscaleObservation.ReadLoginChallengeAsync) when login:
                claims++;
                return challenge?.Task ?? Task.FromResult(new TailscaleLoginChallengeResponse(id, Link, DateTimeOffset.UtcNow.AddMinutes(1)));
            case nameof(IServerTailscaleObservation.GetReceiptAsync) when !login:
                return Task.FromResult(new TailscaleScopedReceipt(id, TailscaleAction.Disconnect, TailscaleOperationState.Unknown, closed));
            case nameof(IServerTailscaleObservation.GetLoginReceiptAsync) when login:
                return Task.FromResult(new TailscaleScopedLoginReceipt(id, TailscaleLoginState.Issued, closed));
            case nameof(IServerTailscaleObservation.ReadRecoveryAsync) when args![1] is bool domain && domain == login:
                return pending?.Task ?? Task.FromResult(Preview());
            case nameof(IServerTailscaleObservation.CloseLoginAsync) when login:
            case nameof(IServerTailscaleObservation.CloseAsync) when !login:
                if (args![0] is not TailscaleScopedRecovery preview || preview.OperationId != id || args[1] is not true)
                    throw new Exception("Invalid confirmation");
                closes++;
                closed = true;
                if (drop) throw new HttpRequestException("lost");
                return Task.FromResult(new TailscaleScopedLoginReceipt(id, TailscaleLoginState.Issued, true));
            default: throw new Exception("Unexpected SDK call");
        }
    }

    private TailscaleScopedRecovery Preview() =>
        new(id, login, login ? "NeedsLogin" : "Running", false, blocked ? null : new('D', 64),
            blocked ? null : DateTimeOffset.UtcNow.AddMinutes(1));

    internal static async Task RunAsync(TailscaleText text, Action<bool, string> check)
    {
        foreach (var login in new[] { false, true })
        {
            var client = Create<IServerTailscaleObservation, ScopedRecoveryChecks>();
            var server = (ScopedRecoveryChecks)(object)client;
            server.login = login;
            server.drop = !login;
            var active = true;
            var opens = 0;
            using var model = new TailscaleRecoveryViewModel(client, text, "fixture", server.id, login, () => active,
                uri => { if (uri.OriginalString == Link) opens++; return Task.FromResult(true); });
            var panel = new TailscaleRecoveryView { DataContext = model };
            var window = new Window { Content = panel, Width = 420, Height = 540 };
            window.Show();
            void Layout() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
            Layout();
            var close = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Command == model.CloseCommand);
            var accept = panel.GetVisualDescendants().OfType<CheckBox>().Single();
            check(!close.IsEffectivelyVisible && !model.InspectCommand.CanExecute(null), "No approval before reading the receipt");
            await model.ReadCommand.ExecuteAsync(null);
            check(model.InspectCommand.CanExecute(null) && model.Outcome == text.Labels(login
                ? "tailscale.login.state.Issued" : "tailscale.operation_state.Unknown"), "Separate original receipt");
            Layout();
            var open = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Command == model.OpenCommand);
            check(open.IsEffectivelyVisible == login && server.claims == 0, "Reading a receipt never consumes a challenge");
            if (login)
            {
                await model.OpenCommand.ExecuteAsync(null);
                await model.ReadCommand.ExecuteAsync(null);
                Layout();
                check(server.claims == 1 && opens == 1 && !open.IsEffectivelyVisible &&
                    !panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(Link) == true),
                    "Explicit handoff opens once and never binds the challenge");
            }
            server.blocked = true;
            await model.InspectCommand.ExecuteAsync(null);
            Layout();
            check(!close.IsEffectivelyVisible && !accept.IsEffectivelyVisible && panel.GetVisualDescendants()
                .OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == model.Observation),
                "A blocked recovery still shows the observed state");
            server.blocked = false;
            await model.InspectCommand.ExecuteAsync(null);
            Layout();
            check(close.IsEffectivelyVisible && !close.IsEffectivelyEnabled && model.Observation == text.Labels(login
                ? "tailscale.backend.NeedsLogin" : "tailscale.backend.Running"), "Observe without implicit acceptance");
            accept.IsChecked = true;
            Layout();
            check(close.IsEffectivelyEnabled && server.closes == 0, "Explicit acceptance enables closure only");
            await model.CloseCommand.ExecuteAsync(null);
            Layout();
            check(!close.IsEffectivelyVisible && !model.Accepted && server.closes == 1, "Confirmation consumed once");
            if (!login)
            {
                check(model.Status == text.Labels("tailscale.recovery.awaiting_receipt"), "Lost close needs receipt lookup");
                await model.ReadCommand.ExecuteAsync(null);
            }
            check(model.Status == text.Labels(login ? "tailscale.login.closed" : "tailscale.recovery.closed") &&
                !model.InspectCommand.CanExecute(null) && server.closes == 1, "Closure preserves original outcome");
            active = false;
            model.Refresh();
            check(model.Target == "" && model.Outcome == "" && !model.ReadCommand.CanExecute(null), "Invalidate retired panel");
            window.Close();
        }

        foreach (var scenario in new[] { "expired", "unsafe", "wrong-id", "revoked", "closed", "failed" })
        {
            var service = Create<IServerTailscaleObservation, ScopedRecoveryChecks>();
            var signIn = (ScopedRecoveryChecks)(object)service;
            signIn.login = true;
            signIn.challenge = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var valid = true;
            var launches = 0;
            using var model = new TailscaleRecoveryViewModel(service, text, "fixture", signIn.id, true, () => valid,
                _ => { launches++; return Task.FromResult(false); });
            await model.ReadCommand.ExecuteAsync(null);
            var handoff = model.OpenCommand.ExecuteAsync(null);
            if (scenario == "revoked") valid = false;
            if (scenario == "closed") model.Dispose();
            signIn.challenge.SetResult(new(scenario == "wrong-id" ? Guid.NewGuid() : signIn.id,
                scenario == "unsafe" ? Link + "?extra" : Link, DateTimeOffset.UtcNow.AddMinutes(scenario == "expired" ? -1 : 1)));
            await handoff;
            check(launches == (scenario == "failed" ? 1 : 0) && !model.CanOpen && !model.Status.Contains(Link),
                "Challenge handoff fails closed on " + scenario);
        }

        var delayed = Create<IServerTailscaleObservation, ScopedRecoveryChecks>();
        var host = (ScopedRecoveryChecks)(object)delayed;
        host.pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var vm = new TailscaleRecoveryViewModel(delayed, text, "fixture", host.id, false, () => true, _ => throw new Exception());
        var late = new Window { Content = new TailscaleRecoveryView { DataContext = vm } };
        late.Show();
        await vm.ReadCommand.ExecuteAsync(null);
        var inspect = vm.InspectCommand.ExecuteAsync(null);
        late.Close();
        host.pending.SetResult(host.Preview());
        await inspect;
        check(vm.Target == "" && !vm.Reviewing && vm.Observation == "", "A late preview cannot restore a detached panel");
    }
}
