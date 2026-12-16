using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.App.Tailscale;

// A panel belongs to one connection and operation. The workspace retires it when that scope changes.
public sealed partial class TailscaleRecoveryViewModel(IServerTailscaleObservation client, TailscaleText text,
    string host, Guid operationId, bool login, Func<bool> current, Func<Uri, Task<bool>> openLocal) : ObservableObject, IDisposable
{
    private enum Step { Receipt, Inspect, Close }
    private readonly CancellationTokenSource lifetime = new();
    private bool retired, busy, unresolved, closed, issued, challengeRequested;
    public bool CanOpen => Ready() && login && issued && !closed && !challengeRequested && preview == null;
    private string? outcome, action, problem;
    private TailscaleScopedRecovery? preview;
    [ObservableProperty] private bool accepted;

    public Func<string, string> Labels => text.Labels;
    public string Target => retired ? "" : $"{host} · {operationId:D}";
    public string Action => action == null ? "" : Labels(action);
    public string Outcome => outcome == null ? "" : Labels(outcome);
    public string Status => busy ? Labels("tailscale.loading") : problem != null ? Labels(problem)
        : closed ? Labels(login ? "tailscale.login.closed" : "tailscale.recovery.closed") : "";
    public string Observation => preview?.ObservedState switch
    {
        null => "",
        "Unavailable" => Labels("tailscale.state.unavailable"),
        "Unauthenticated" => Labels("tailscale.backend.Unauthenticated"),
        var state => Labels("tailscale.backend." + state)
    };
    public string Risk => Labels(login ? "tailscale.login.close_risk" : "tailscale.recovery.confirm_effect");
    public bool HasObservation => preview != null;
    public bool Reviewing => !retired && !busy && unresolved && !closed &&
        preview is { Closed: false, ReviewId: not null } && preview.ExpiresAt > DateTimeOffset.UtcNow;
    private bool Ready() => !retired && !busy && operationId != Guid.Empty && !string.IsNullOrWhiteSpace(host);
    private bool CanInspect() => Ready() && unresolved && !closed;
    private bool CanClose() => CanInspect() && Reviewing && Accepted;
    partial void OnAcceptedChanged(bool value) => CloseCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(Ready))]
    private Task ReadAsync() => RunAsync(Step.Receipt);
    [RelayCommand(CanExecute = nameof(CanInspect))]
    private Task InspectAsync() => RunAsync(Step.Inspect);
    [RelayCommand(CanExecute = nameof(CanClose))]
    private Task CloseAsync() => RunAsync(Step.Close);

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        Refresh();
        if (!CanOpen) return;
        busy = challengeRequested = true;
        problem = null;
        Notify();
        try
        {
            var challenge = await client.ReadLoginChallengeAsync(operationId, lifetime.Token);
            if (retired || !current()) return;
            if (challenge.OperationId != operationId || challenge.ExpiresAt <= DateTimeOffset.UtcNow ||
                !TailscaleLoginUrl.IsOfficial(challenge.AuthenticationUrl))
            {
                problem = "tailscale.login.challenge_unavailable";
                return;
            }
            // Keep the link out of bindings, operation references, clipboard and error messages.
            var opened = await openLocal(new Uri(challenge.AuthenticationUrl));
            if (!retired) problem = opened ? "tailscale.login.start_hint" : "tailscale.login.handoff_failed";
        }
        catch (Exception)
        {
            if (!retired) problem = "tailscale.login.challenge_unavailable";
        }
        finally
        {
            busy = false;
            Refresh();
            Notify();
        }
    }

    private async Task RunAsync(Step step)
    {
        Refresh();
        if (!Ready() || step == Step.Inspect && !CanInspect() || step == Step.Close && !CanClose()) return;
        var approval = preview;
        var ct = lifetime.Token;
        busy = true;
        Clear();
        Notify();
        try
        {
            if (login)
            {
                var receipt = step == Step.Close ? await client.CloseLoginAsync(approval!, true, ct)
                    : await client.GetLoginReceiptAsync(operationId, ct);
                if (retired) return;
                closed = receipt.Closed;
                issued = receipt.State == TailscaleLoginState.Issued;
                action = "tailscale.login.title";
                outcome = "tailscale.login.state." + receipt.State;
                unresolved = receipt.State is TailscaleLoginState.Unknown or TailscaleLoginState.Issued or TailscaleLoginState.ApprovalRequired;
            }
            else
            {
                var receipt = step == Step.Close ? await client.CloseAsync(approval!, true, ct)
                    : await client.GetReceiptAsync(operationId, ct);
                if (retired) return;
                closed = receipt.Closed;
                action = "tailscale.action." + receipt.Action;
                outcome = "tailscale.operation_state." + receipt.State;
                unresolved = receipt.State == TailscaleOperationState.Unknown;
            }
            if (step == Step.Inspect && unresolved && !closed && current())
            {
                var result = await client.ReadRecoveryAsync(operationId, login, ct);
                if (retired) return;
                preview = result;
                closed = result.Closed;
                if (!closed && result.ReviewId == null) problem = "tailscale.recovery.not_ready";
            }
        }
        catch (Exception)
        {
            if (!retired)
            {
                Clear();
                problem = step == Step.Close ? "tailscale.recovery.awaiting_receipt" : "tailscale.recovery.unavailable";
            }
        }
        finally
        {
            busy = false;
            Refresh();
            Notify();
        }
    }

    public void Refresh()
    {
        if (retired) return;
        if (!current()) { Dispose(); return; }
        if (preview?.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            preview = null;
            Accepted = false;
            problem = "tailscale.recovery.preview_required";
            Notify();
        }
    }

    private void Clear()
    {
        issued = unresolved = closed = Accepted = false;
        outcome = action = problem = null;
        preview = null;
    }

    private void Notify()
    {
        OnPropertyChanged(string.Empty);
        OpenCommand.NotifyCanExecuteChanged();
        ReadCommand.NotifyCanExecuteChanged();
        InspectCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (retired) return;
        retired = true;
        busy = false;
        Clear();
        lifetime.Cancel();
        lifetime.Dispose();
        Notify();
    }
}
