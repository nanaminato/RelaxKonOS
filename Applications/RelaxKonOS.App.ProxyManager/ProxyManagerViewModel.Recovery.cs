using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Proxy;

namespace RelaxKonOS.App.ProxyManager;

public sealed partial class ProxyManagerViewModel
{
    public Func<ProxySubscriptionBackup, Task<bool>>? SaveSubscriptionFileAsync { get; set; }
    public Func<Task<byte[]?>>? OpenSubscriptionFileAsync { get; set; }
    public Func<Task<string?>>? ConfirmSubscriptionRestoreAsync { get; set; }

    private static byte[] CheckedSubscription(byte[] data) =>
        DefinitionEnvelope.Snapshot(data, ProxySubscriptionBackup.MaximumBytes, "mihomo.subscription");

    private bool RecoveryAllowed => HasManagePermission && !_lifetime.IsCancellationRequested;
    private bool CanRestoreSubscription => RecoveryAllowed && !IsBusy;
    private bool CanBackupSubscription(ProxySubscriptionDto? row) =>
        CanRestoreSubscription && row != null && Subscriptions.Contains(row);

    [RelayCommand(CanExecute = nameof(CanBackupSubscription))]
    private async Task BackupSubscriptionAsync(ProxySubscriptionDto? row)
    {
        if (row == null || !CanBackupSubscription(row) || SaveSubscriptionFileAsync == null) return;
        try
        {
            IsBusy = true;
            var backup = await _repository.BackupSubscriptionAsync(row.Id, _lifetime.Token);
            if (!RecoveryAllowed || !Subscriptions.Contains(row)) return;
            if (await SaveSubscriptionFileAsync(new(CheckedSubscription(backup.Data))) && RecoveryAllowed)
                StatusText = Label("proxy.subscription_saved");
        }
        catch (Exception error) { ReportRecoveryFailure(error, false); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRestoreSubscription))]
    private async Task RestoreSubscriptionAsync()
    {
        if (!CanRestoreSubscription || OpenSubscriptionFileAsync == null || ConfirmSubscriptionRestoreAsync == null) return;
        var dispatched = false;
        try
        {
            IsBusy = true;
            var bytes = await OpenSubscriptionFileAsync();
            if (bytes == null || !RecoveryAllowed) return;
            bytes = CheckedSubscription(bytes);
            var link = await ConfirmSubscriptionRestoreAsync();
            if (link == null || !RecoveryAllowed) return;
            if (link.Length > 8192 || link.Any(char.IsControl) || !Uri.TryCreate(link, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !uri.IsWellFormedOriginalString() || uri.IsLoopback ||
                uri.HostNameType != UriHostNameType.Dns || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            {
                StatusText = Label("proxy.problem.subscription_invalid");
                return;
            }
            dispatched = true;
            var row = await _repository.RestoreSubscriptionAsync(new(bytes, link, Confirmed: true), _lifetime.Token);
            if (!RecoveryAllowed) return;
            if (row.Id == Guid.Empty || row.ProfileId == Guid.Empty || row.IsActive || row.LastUpdatedAt != null ||
                string.IsNullOrWhiteSpace(row.Name) || Subscriptions.Any(old => old.Id == row.Id || old.ProfileId == row.ProfileId))
                throw new InvalidDataException();
            Subscriptions.Add(row);
            RaiseSummaryProperties();
            StatusText = Label("proxy.subscription_restored");
        }
        catch (Exception error) { ReportRecoveryFailure(error, dispatched); }
        finally { IsBusy = false; }
    }

    private void ReportRecoveryFailure(Exception error, bool dispatched)
    {
        if (!RecoveryAllowed) return;
        // The link can contain credentials. Never display a transport exception or echo an unknown problem.
        StatusText = error is ProxyRequestException request ? request.ProblemCode switch
        {
            ProxyProblemCodes.SubscriptionAuditUnavailable => Label("proxy.problem.subscription_audit_unavailable"),
            ProxyProblemCodes.SubscriptionRestoreAuditIncomplete when dispatched => Label("proxy.problem.subscription_restore_audit_incomplete"),
            ProxyProblemCodes.SubscriptionRecoveryUnavailable => Label("proxy.problem.subscription_recovery_unavailable"),
            ProxyProblemCodes.SubscriptionInvalid => Label("proxy.problem.subscription_invalid"),
            _ => Label(dispatched ? "proxy.subscription_unknown" : "proxy.subscription_file_error")
        } : Label(dispatched ? "proxy.subscription_unknown" : "proxy.subscription_file_error");
    }
}
