using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Firewall;

namespace RelaxKonOS.App.Firewall;

public sealed partial class FirewallObservationViewModel
{
    private CancellationTokenSource? dispatch;
    private Guid? operation;
    private string? outcome;
    private bool unresolved;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LookupCommand))]
    private string receiptId = "";

    public bool HasOperation => outcome != null && !Editing;
    public bool ShowLookup => ShowActions && dispatch == null;
    public bool ShowRecovery => Management && unresolved;
    public string OperationStatus => outcome == null ? "" :
        (operation is { } id ? $"{id:D}\n" : "") + label("firewall.observe." + outcome);

    private bool CanSubmit() => Ready && Management && Confirmed && !unresolved &&
        Expiry > DateTimeOffset.UtcNow;
    private bool CanRecover() => ShowRecovery && operation != null && dispatch == null;
    private bool CanLookup() => ShowLookup && reading == null && Guid.TryParseExact(ReceiptId, "D", out var id) && id != Guid.Empty;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public async Task SubmitAsync()
    {
        if (!CanSubmit()) return;
        var review = approval;
        var policyReview = policyApproval;
        operation = Guid.NewGuid();
        unresolved = true;
        ReceiptId = "";
        CloseEditor();
        await TrackAsync(operation.Value, review, policyReview);
    }

    [RelayCommand(CanExecute = nameof(CanRecover))]
    public async Task RecoverAsync()
    {
        if (CanRecover()) await TrackAsync(operation!.Value, null);
    }

    [RelayCommand(CanExecute = nameof(CanLookup))]
    public async Task LookupAsync()
    {
        if (!CanLookup()) return;
        operation = Guid.ParseExact(ReceiptId, "D");
        await TrackAsync(operation.Value, null);
    }

    private async Task TrackAsync(Guid id, FirewallRulePreview? request, FirewallPolicyReviewResult? policyReview = null)
    {
        using var attempt = new CancellationTokenSource();
        dispatch = attempt;
        outcome = request == null && policyReview == null ? "querying" : "sending";
        NotifyChange();
        var refresh = false;
        try
        {
            var receipt = (request, policyReview) switch
            {
                ({ } rule, null) => await client.ApplyRuleChangeAsync(id, rule, attempt.Token),
                (null, { } reviewed) => await client.ApplyPolicyAsync(id, reviewed, attempt.Token),
                _ when PolicyPage => await client.GetPolicyOperationAsync(id, attempt.Token),
                _ => await client.GetOperationAsync(id, attempt.Token)
            };
            if (retired) return;
            receipt.OnDeserialized();
            if (receipt.OperationId != id) throw new InvalidDataException();
            ReceiptId = "";
            outcome = receipt.Phase switch
            {
                FirewallOperationPhase.NotDispatched => "unsent",
                FirewallOperationPhase.Verified => "verified",
                FirewallOperationPhase.Restored => "restored",
                FirewallOperationPhase.RecoveryRequired => "recovery",
                FirewallOperationPhase.Unconfirmed => "unknown",
                _ => "pending"
            };
            unresolved = receipt.Phase is not (FirewallOperationPhase.Verified or FirewallOperationPhase.Restored
                or FirewallOperationPhase.NotDispatched);
            refresh = !unresolved;
        }
        catch (FirewallNotSubmittedException) when (request != null || policyReview != null)
        {
            if (retired) return;
            operation = null;
            unresolved = false;
            outcome = "unsent";
        }
        catch (Exception error)
        {
            if (retired) return;
            if (error is InvalidOperationException) { Retire(); return; }
            outcome = "unknown";
        }
        finally
        {
            dispatch = null;
            NotifyChange();
        }
        if (refresh) await RefreshAsync();
    }

    private void ClearOperations()
    {
        dispatch?.Cancel();
        ReceiptId = "";
        outcome = null;
        operation = null;
        unresolved = false;
        CloseEditor();
    }
}
