using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.App.Docker;

public sealed partial class DockerNativeInventoryViewModel
{
    private ComposeDeployIntent? intent;
    private CancellationTokenSource? dispatch;
    private Guid? operation;
    private string operationProject = "";
    private string? operationMessage;
    private bool unresolved;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand))]
    private bool confirmed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LookupCommand))]
    private string receiptId = "";

    public bool ShowLookup => !retired && !Editing && !unresolved;
    public bool LookupEnabled => ShowLookup && dispatch == null;
    public bool ShowRecovery => unresolved;

    private bool CanLookup() => LookupEnabled && owner?.Closed.IsCancellationRequested != true &&
        Guid.TryParseExact(ReceiptId, "D", out var id) && id != Guid.Empty;

    [RelayCommand(CanExecute = nameof(CanLookup))]
    public async Task LookupAsync()
    {
        if (!CanLookup()) return;
        var id = Guid.ParseExact(ReceiptId, "D");
        operationProject = "";
        operation = id;
        // Only a matching receipt can attach a pending operation to this window.
        // A mistyped or inaccessible ID must remain editable.
        await TrackAsync(id, null, Timeout.InfiniteTimeSpan);
    }

    public bool ShowConfirmation => intent != null && !unresolved && dispatch == null;
    public bool HasOperation => operationMessage != null;
    public string OperationStatus => operationMessage == null ? "" :
        operation == null ? text.Get(operationMessage) :
        (operationProject.Length == 0 ? "" : operationProject + " · ") + $"{operation:D}\n{text.Get(operationMessage)}";

    private void NotifyOperation()
    {
        OnPropertyChanged(nameof(ShowLookup));
        OnPropertyChanged(nameof(LookupEnabled));
        OnPropertyChanged(nameof(ShowRecovery));
        LookupCommand.NotifyCanExecuteChanged();
        OpenSourceCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowConfirmation));
        OnPropertyChanged(nameof(HasOperation));
        OnPropertyChanged(nameof(OperationStatus));
        DeployCommand.NotifyCanExecuteChanged();
        RecoverCommand.NotifyCanExecuteChanged();
    }

    private bool CanDeploy() => !retired && Editing && Confirmed && ShowConfirmation &&
        preview?.ExpiresAt > DateTimeOffset.UtcNow && owner?.Closed.IsCancellationRequested != true;

    private bool CanRecover() => !retired && unresolved && operation != null && dispatch == null;

    [RelayCommand(CanExecute = nameof(CanDeploy))]
    public async Task DeployAsync()
    {
        if (!CanDeploy() || intent is not { } approved || preview?.ExpiresAt is not { } expiry) return;
        var remaining = expiry - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return;
        var request = new ApplyReviewedCompose(Guid.NewGuid(), approved);
        ReceiptId = "";
        operationProject = ProjectName;
        operation = request.OperationId;
        unresolved = true;
        InvalidateReview();
        await TrackAsync(request.OperationId, request, remaining);
    }

    [RelayCommand(CanExecute = nameof(CanRecover))]
    public async Task RecoverAsync()
    {
        if (CanRecover() && operation is { } id) await TrackAsync(id, null, Timeout.InfiniteTimeSpan);
    }

    private async Task TrackAsync(Guid id, ApplyReviewedCompose? request, TimeSpan timeout)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(owner?.Closed ?? default);
        attempt.CancelAfter(timeout);
        dispatch = attempt;
        operationMessage = request == null ? "docker.dispatch.querying" : "docker.dispatch.sending";
        NotifyReview();
        try
        {
            attempt.Token.ThrowIfCancellationRequested();
            var receipt = request == null
                ? await resources.GetReviewedComposeOperationAsync(id, attempt.Token)
                : await resources.ApplyReviewedComposeAsync(request, attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            if (retired) return;
            receipt.OnDeserialized();
            if (receipt.OperationId != id) throw new InvalidDataException();
            if (!unresolved) ReceiptId = "";
            unresolved = receipt.Phase is not (ComposePhase.Verified or ComposePhase.NotDispatched);
            operationMessage = receipt.Phase switch
            {
                ComposePhase.Verified => "docker.dispatch.verified",
                ComposePhase.NotDispatched => "docker.dispatch.unsent",
                ComposePhase.Prepared or ComposePhase.Dispatching => "docker.dispatch.pending",
                _ => "docker.dispatch.unknown"
            };
        }
        catch (ComposeAuthorizationException) when (request != null)
        {
            if (retired) return;
            unresolved = false;
            operation = null;
            operationMessage = "docker.dispatch.denied";
        }
        catch (Exception)
        {
            if (!retired) operationMessage = "docker.dispatch.unknown";
        }
        finally
        {
            dispatch = null;
            NotifyReview();
        }
    }

    private void ForgetOperation()
    {
        dispatch?.Cancel();
        ReceiptId = "";
        operation = null;
        operationProject = "";
        operationMessage = null;
        unresolved = false;
    }
}
